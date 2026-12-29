param(
    [string]$RepoRoot = "$PSScriptRoot/..",
    [string]$Node = (Get-Command node.exe).Source,
    [string]$TestTempRoot = [IO.Path]::GetTempPath()
)
$ErrorActionPreference = 'Stop'
$RepoRoot = (Resolve-Path -LiteralPath $RepoRoot).Path
$modsBuilt = Join-Path $RepoRoot 'build/mods'
if (-not (Test-Path -LiteralPath (Join-Path $modsBuilt 'zSpotifyRadioTrial.dll'))) {
    throw "Compiled mod binaries not found in $modsBuilt. Run build.cmd first."
}
if (-not (Test-Path -LiteralPath $Node)) {
    throw "node.exe not found at $Node"
}

$build = Join-Path $PSScriptRoot ('build-' + [Guid]::NewGuid().ToString('N'))
$payload = Join-Path $build 'payload'
$engineDir = Join-Path $payload 'engine'
$null = New-Item -ItemType Directory -Path "$engineDir/mods","$engineDir/assets","$engineDir/tools","$PSScriptRoot/dist" -Force

try {
    Copy-Item -LiteralPath "$PSScriptRoot/third-party/VISE" -Destination "$engineDir/VISE" -Recurse
    Copy-Item -LiteralPath $Node -Destination "$payload/node.exe"
    Copy-Item -LiteralPath "$RepoRoot/Instalar-JaxeSpotifyRadio.bat" -Destination "$payload/Instalar-JaxeSpotifyRadio.bat"
    Copy-Item -LiteralPath "$RepoRoot/SpotifyRadio.cmd" -Destination "$payload/SpotifyRadio.cmd"
    Copy-Item -LiteralPath "$RepoRoot/README.md" -Destination "$payload/README.md"
    if (Test-Path -LiteralPath "$PSScriptRoot/third-party/NODE-LICENSE.txt") {
        Copy-Item -LiteralPath "$PSScriptRoot/third-party/NODE-LICENSE.txt" -Destination "$payload/NODE-LICENSE.txt"
    } else {
        Set-Content -LiteralPath "$payload/NODE-LICENSE.txt" -Value "Node.js MIT License"
    }

    foreach ($f in 'RunnerPatterns.txt', 'Install.mjs', 'LICENSE', 'README.txt') {
        if (Test-Path -LiteralPath (Join-Path $RepoRoot $f)) {
            Copy-Item -LiteralPath (Join-Path $RepoRoot $f) -Destination "$engineDir/$f"
        }
    }
    Copy-Item -LiteralPath "$PSScriptRoot/src/audio-setup.mjs" -Destination "$engineDir/audio-setup.mjs"
    Copy-Item -LiteralPath "$RepoRoot/assets/SpotifyRadio.rgb" -Destination "$engineDir/assets/SpotifyRadio.rgb"
    Copy-Item -LiteralPath "$RepoRoot/tools/prepare-wktt-logo.mjs" -Destination "$engineDir/tools/prepare-wktt-logo.mjs"
    Copy-Item -LiteralPath "$RepoRoot/tools/reencode-chunk.mjs" -Destination "$engineDir/tools/reencode-chunk.mjs"
    Copy-Item -LiteralPath "$RepoRoot/tools/import-music.mjs" -Destination "$engineDir/tools/import-music.mjs"
    foreach ($name in 'zSpotifyRadioTrial.dll', 'SpotifySpatialAudio.exe', 'SpotifyRadioMetadata.exe', 'RadioControlPanel.exe', 'SpotifyRadio.ini') {
        Copy-Item -LiteralPath (Join-Path $modsBuilt $name) -Destination "$engineDir/mods/$name"
    }
    $viceHook = Join-Path $PSScriptRoot 'third-party/ViceHook.dll'
    $viceHookHash = 'A3BAF57EBE495979EE49126096110A0F1BD1DB4A056108F329834700AB0981C3'
    $digest = [Security.Cryptography.SHA256]::Create()
    try { $actual = [BitConverter]::ToString($digest.ComputeHash([IO.File]::ReadAllBytes($viceHook))).Replace('-', '') }
    finally { $digest.Dispose() }
    if ($actual -ne $viceHookHash) { throw 'Unexpected ViceHook 0.3.2 loader digest.' }
    Copy-Item -LiteralPath $viceHook -Destination "$engineDir/mods/ViceHook.dll" -Force
    foreach ($notice in 'ViceHook-LICENSE', 'ViceHook-NOTICE.md') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot "third-party/$notice") -Destination "$payload/$notice"
    }
    $include = (Resolve-Path -LiteralPath "$RepoRoot/src/spatial-radio").Path
    $buildResolved = (Resolve-Path -LiteralPath $build).Path
    $check = [IO.Path]::Combine($buildResolved, 'payload', 'engine', 'audio-check.exe')
    & "$PSScriptRoot/src/Build-AudioCheck.cmd" $include $buildResolved $check
    if ($LASTEXITCODE -ne 0) { throw 'Could not compile the standalone audio check.' }

    $zip = "$buildResolved/payload.zip"
    # Jaxe matches ZIP entry names literally. Windows PowerShell's Compress-Archive
    # can emit backslashes, which makes the launcher skip every mod file.
    Add-Type -AssemblyName System.IO.Compression.FileSystem, System.IO.Compression
    $archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
    try {
        foreach ($file in Get-ChildItem -LiteralPath $payload -File -Recurse | Sort-Object FullName) {
            $entry = $file.FullName.Substring($payload.Length + 1).Replace('\', '/')
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $entry)
        }
    } finally { $archive.Dispose() }
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        if (!$archive.GetEntry('engine/mods/zSpotifyRadioTrial.dll')) { throw 'Missing Jaxe-compatible mod entry.' }
    } finally { $archive.Dispose() }
    $csc = "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    $exe = [IO.Path]::Combine($PSScriptRoot, 'dist', 'SpotifyRadioBridgeSetup.exe')
    $zip = (Resolve-Path -LiteralPath $zip).Path
    $source = (Resolve-Path -LiteralPath "$PSScriptRoot/src/Setup.cs").Path
    $updater = (Resolve-Path -LiteralPath "$PSScriptRoot/src/ReleaseUpdater.cs").Path
    $manifest = (Resolve-Path -LiteralPath "$PSScriptRoot/src/Setup.manifest").Path
    $locales = (Resolve-Path -LiteralPath "$PSScriptRoot/src/Locales.json").Path
    & $csc /nologo /warnaserror /optimize+ /target:winexe /platform:x64 /codepage:65001 "/out:$exe" "/win32manifest:$manifest" "/resource:$zip,SpotifyRadio.Payload" "/resource:$locales,SpotifyRadio.Locales" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:System.Web.Extensions.dll "/resource:$RepoRoot\RunnerPatterns.txt,Radio.Runners" "$RepoRoot\src\radio-trial\RunnerCatalog.cs" $source $updater
    if ($LASTEXITCODE -ne 0) { throw 'Could not compile the GUI.' }

    $temp = Join-Path $TestTempRoot ('sr-' + [Guid]::NewGuid().ToString('N').Substring(0,12))
    $null = New-Item -ItemType Directory -Path $temp
    $originalTemp = $env:TEMP
    $originalTmp = $env:TMP
    try {
        $env:TEMP = $env:TMP = $temp
        $testError = Join-Path $buildResolved 'self-test.error'
        $test = Start-Process -FilePath $exe -ArgumentList '--self-test' -WindowStyle Hidden -Wait -PassThru -RedirectStandardError $testError
        if ($test.ExitCode -ne 0) { throw "Installer self-test failed: $($test.ExitCode) $(Get-Content -LiteralPath $testError -Raw)" }
    } finally {
        $env:TEMP = $originalTemp
        $env:TMP = $originalTmp
        Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
    }
    Write-Host "Built: $exe"
    certutil -hashfile $exe SHA256
    $cli = Join-Path $PSScriptRoot ('dist/SpotifyRadioBridgeCLI-v' + (& $Node "$engineDir/Install.mjs" --version) + '.zip')
    if ($LASTEXITCODE -ne 0) { throw 'Could not read the CLI version.' }
    Copy-Item -LiteralPath $zip -Destination $cli -Force
    Write-Host "Built: $cli"
    certutil -hashfile $cli SHA256
} finally {
    Remove-Item -LiteralPath $build -Recurse -Force -ErrorAction SilentlyContinue
}
