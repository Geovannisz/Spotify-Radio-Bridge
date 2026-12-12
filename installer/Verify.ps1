param([Parameter(Mandatory=$true)][string]$GameFolder)
$ErrorActionPreference = 'Stop'
$work = Join-Path $PSScriptRoot ('verification-' + [Guid]::NewGuid().ToString('N'))
$temp = Join-Path $work 'temp'
$game = Join-Path $work 'game'
$null = New-Item -ItemType Directory -Path "$game/data/ttdb/ui",$temp -Force
$paths = @('data.rpf','data/ttdb/ui/ttdb_ui.ttpf')
foreach ($name in $paths) {
    $from = Join-Path $GameFolder $name
    if (Test-Path -LiteralPath "$from.spotify-radio-original") { $from += '.spotify-radio-original' }
    Copy-Item -LiteralPath $from -Destination (Join-Path $game $name)
}
function Digest($file) { (Get-FileHash -LiteralPath $file).Hash }
$original = $paths | ForEach-Object { Digest (Join-Path $game $_) }
$exe = Join-Path $PSScriptRoot 'dist/SpotifyRadioBridgeSetup.exe'
$assembly = [Reflection.Assembly]::LoadFrom($exe)
$driver = [Activator]::CreateInstance($assembly.GetType('Engine'), $true)
$processSource = Join-Path $work 'ProcessFixture.cs'
Set-Content -LiteralPath $processSource -Value 'class ProcessFixture { static void Main() { System.Threading.Thread.Sleep(25000); } }' -Encoding ascii
$fixtureExe = Join-Path $work 'larp.exe'
$csc = "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe"
& $csc /nologo /target:winexe /platform:x64 "/out:$fixtureExe" $processSource
if ($LASTEXITCODE -ne 0) { throw 'Could not compile the process fixture.' }
function RunEngine($action,$root,$gameFolder) {
    $driver.Run($action,$root,$gameFolder,$null)
}
$originalTemp = $env:TEMP
$originalTmp = $env:TMP
$originalPath = $env:PATH
try {
    $env:TEMP = $temp
    $env:TMP = $temp
    $env:PATH = Join-Path $env:SystemRoot 'System32'
    foreach ($kind in 'root','bin') {
        $root = Join-Path $work "Jaxe $kind é"
        $mods = if ($kind -eq 'bin') { "$root/bin/mods" } else { "$root/mods" }
        $originalMods = $mods
        $null = New-Item -ItemType Directory -Path $mods,"$root/bin" -Force
        $hostExe = if ($kind -eq 'bin') { "$root/bin/jaxe.exe" } else { "$root/jaxe.exe" }
        Copy-Item -LiteralPath $fixtureExe -Destination $hostExe
        if ($kind -eq 'bin') { Set-Content -LiteralPath "$mods/ViceHook.dll" -Value 'Test fixture' }
        Set-Content -LiteralPath "$mods/OtherMod.asi" -Value 'Independent fixture'
        $other = Digest "$mods/OtherMod.asi"
        $status = RunEngine 'status' $root $null | ConvertFrom-Json
        if ($status.installed -or $status.viceHook -ne ($kind -eq 'bin') -or $status.mods -ne (Resolve-Path $mods).Path) {
            throw "Incorrect initial status for $kind."
        }
        RunEngine 'install' $root $game
        $status = RunEngine 'status' $root $null | ConvertFrom-Json
        if (!$status.installed -or !$status.viceHook -or $status.source -ne 'Spotify') {
            throw 'Installation, loader or default source was not detected.'
        }
        $loader = Digest "$mods/ViceHook.dll"
        if ($kind -eq 'root' -and $loader -ne 'A3BAF57EBE495979EE49126096110A0F1BD1DB4A056108F329834700AB0981C3') {
            throw 'Fresh installation did not install the verified loader.'
        }
        $patch = $paths | ForEach-Object { Digest (Join-Path $game $_) }
        $music = "$mods/User Music"
        $null = New-Item -ItemType Directory -Path $music
        Set-Content -LiteralPath "$music/audio.wav" -Value 'File fixture'
        Set-Content -LiteralPath "$music/playlist.m3u8" -Value 'audio.wav'
        $playlist = Digest "$music/playlist.m3u8"
        Add-Content -LiteralPath "$mods/SpotifyRadio.ini" -Value '# fixture user setting'
        $ini = Digest "$mods/SpotifyRadio.ini"
        if ($kind -eq 'root') {
            Copy-Item -LiteralPath $fixtureExe -Destination "$root/bin/jaxe.exe"
            $mods = "$root/bin/mods"
        } else {
            foreach ($name in $paths) {
                $resource = Join-Path $game $name
                Copy-Item -LiteralPath "$resource.spotify-radio-original" -Destination $resource -Force
            }
            Remove-Item -LiteralPath "$game/data/ttdb/ui/ttdb_ui.ttpf.spotify-radio-original"
        }
        RunEngine 'update' $root $null
        $status = RunEngine 'status' $root $null | ConvertFrom-Json
        if ($status.mods -ne (Resolve-Path $mods).Path) { throw 'Update picked the wrong mods location.' }
        if ($kind -eq 'root' -and (Test-Path -LiteralPath "$originalMods/zSpotifyRadioTrial.dll")) {
            throw 'Update left a duplicate radio plugin in the legacy folder.'
        }
        if ((Digest "$mods/SpotifyRadio.ini") -ne $ini -or (Digest "$mods/ViceHook.dll") -ne $loader -or
            (Compare-Object $patch ($paths | ForEach-Object { Digest (Join-Path $game $_) }))) {
            throw 'Update changed configuration or resources.'
        }
        if (!(Test-Path -LiteralPath "$mods/User Music/audio.wav") -or
            (Digest "$mods/User Music/playlist.m3u8") -ne $playlist) {
            throw 'Update did not preserve the library and playlist.'
        }
        $iniFile = "$mods/SpotifyRadio.ini"
        $beforeSource = [IO.File]::ReadAllText($iniFile)
        if ($kind -eq 'root') {
            $beforeSource = [regex]::Replace($beforeSource, '(?ms)\A\[Radio\].*?(?=^\[Spatial\])', '')
            [IO.File]::WriteAllText($iniFile, $beforeSource)
        } else {
            [IO.File]::WriteAllText($iniFile, $beforeSource, [Text.Encoding]::Unicode)
        }
        $originalSource = Digest $iniFile
        RunEngine 'source-local' $root $null
        $local = RunEngine 'status' $root $null | ConvertFrom-Json
        $updatedSource = [IO.File]::ReadAllText($iniFile)
        if ($local.source -ne 'Local' -or $updatedSource -notmatch '(?m)^Source=Local\r?$') {
            throw "Could not select Local Radio for $kind."
        }
        if ($kind -eq 'root' -and !$updatedSource.StartsWith($beforeSource, [StringComparison]::Ordinal)) {
            throw 'Adding a missing Radio section modified existing settings.'
        }
        RunEngine 'source-spotify' $root $null
        $spotify = RunEngine 'status' $root $null | ConvertFrom-Json
        if ($spotify.source -ne 'Spotify' -or ($kind -eq 'bin' -and (Digest $iniFile) -ne $originalSource)) {
            throw 'Changing the source back did not preserve the other settings or the INI encoding.'
        }
        RunEngine 'output-direct' $root $null
        RunEngine 'shuffle-on' $root $null
        $options = RunEngine 'status' $root $null | ConvertFrom-Json
        if ($options.spotifyOutput -ne 'Direct' -or !$options.shuffle) { throw 'CLI options were not saved.' }
        RunEngine 'output-auto' $root $null
        RunEngine 'shuffle-off' $root $null
        $ini = Digest $iniFile
        if ($kind -eq 'bin') {
            $fake = Start-Process -FilePath $fixtureExe -WindowStyle Hidden -PassThru
            try {
                if ((Get-Process -Id $fake.Id).ProcessName -ne 'larp') { throw 'Process fixture did not start.' }
                $blocked = $false
                try { RunEngine 'audio' $root $null } catch {
                    if ($_.Exception.Message -notmatch 'Setup stopped before making changes') { throw }
                    $blocked = $true
                }
                if (!$blocked -or (Digest "$mods/SpotifyRadio.ini") -ne $ini) { throw 'Audio setup was not blocked.' }
                $blocked = $false
                try { RunEngine 'source-local' $root $null } catch {
                    if ($_.Exception.Message -notmatch 'Setup stopped before making changes') { throw }
                    $blocked = $true
                }
                if (!$blocked -or (Digest $iniFile) -ne $ini) { throw 'Source change was not blocked.' }
            } finally {
                if (!$fake.HasExited) { Stop-Process -Id $fake.Id }
            }
        }
        if ($kind -eq 'bin') {
            $gameUi = "$game/data/ttdb/ui/ttdb_ui.ttpf"
            $savedUi = [IO.File]::ReadAllBytes($gameUi)
            [IO.File]::AppendAllText($gameUi, 'Third party change')
            $otherUi = Digest $gameUi
            foreach ($operation in 'update','uninstall') {
                $blocked = $false
                try { RunEngine $operation $root $null } catch {
                    if ($_.Exception.Message -notmatch 'Unsupported or modified game resource') { throw }
                    $blocked = $true
                }
                if (!$blocked -or (Digest $gameUi) -ne $otherUi) { throw "$operation modified an unknown resource." }
            }
            [IO.File]::WriteAllBytes($gameUi, $savedUi)
        }
        Remove-Item -LiteralPath "$mods/ViceHook.dll"
        RunEngine 'uninstall' $root $null
        if ((Compare-Object $original ($paths | ForEach-Object { Digest (Join-Path $game $_) })) -or
            (Digest "$originalMods/OtherMod.asi") -ne $other -or
            !(Test-Path -LiteralPath "$mods/User Music/audio.wav") -or
            @(Get-ChildItem $mods -Name | Where-Object { $_ -notin 'OtherMod.asi','User Music' }).Count) {
            throw 'Uninstall did not preserve the independent mod and original resources.'
        }
        Write-Host "Verified $kind layout."
    }
    foreach ($kind in 'Nerr','Vodka') {
        $launcher = Join-Path $work "$kind fixture"
        $root = if ($kind -eq 'Nerr') { "$launcher/runtime" } else { $launcher }
        $null = New-Item -ItemType Directory -Path "$root/bin","$root/mods" -Force
        $hostExe = if ($kind -eq 'Nerr') { "$root/bin/larp.exe" } else { "$root/vodka.exe" }
        Copy-Item -LiteralPath $fixtureExe -Destination $hostExe
        $loaderPath = "$root/mods/ViceHook.dll"
        $expectedPlugin = if ($kind -eq 'Nerr') { 'zSpotifyRadioTrial.asi' } else { 'zSpotifyRadioTrial.dll' }
        $otherPlugin = if ($kind -eq 'Nerr') { 'zSpotifyRadioTrial.dll' } else { 'zSpotifyRadioTrial.asi' }
        if ($kind -eq 'Nerr') {
            Set-Content -LiteralPath $loaderPath -Value 'Existing runner loader'
            $loader = Digest $loaderPath
            RunEngine 'install' $launcher $game
        } else {
            $loader = 'A3BAF57EBE495979EE49126096110A0F1BD1DB4A056108F329834700AB0981C3'
            @{paths=@{gameDir=$game; larpExe=$hostExe}} | ConvertTo-Json |
                Set-Content -LiteralPath "$root/launcher-config.json" -Encoding UTF8
            RunEngine 'install' $launcher $null
            if (Compare-Object $original ($paths | ForEach-Object { Digest (Join-Path $game $_) })) {
                throw 'Vodka changed the shared game resources.'
            }
        }
        $status = RunEngine 'status' $launcher $null | ConvertFrom-Json
        if (!$status.installed -or !$status.filesPresent -or !(Test-Path "$root/mods/$expectedPlugin") -or
            (Test-Path "$root/mods/$otherPlugin") -or (Digest $loaderPath) -ne $loader) {
            throw "$kind installation did not select the correct loader and plugin."
        }
        RunEngine 'update' $launcher $null
        RunEngine 'uninstall' $launcher $null
        if ((Digest $loaderPath) -ne $loader -or (Test-Path "$root/mods/$expectedPlugin") -or
            (Compare-Object $original ($paths | ForEach-Object { Digest (Join-Path $game $_) }))) {
            throw "$kind uninstall did not preserve the runner loader and restore the stock resources."
        }
        Write-Host "Verified $kind installation layout."
    }
    foreach ($name in $paths) { Remove-Item -LiteralPath (Join-Path $game $name) }
} finally {
    $driver.Dispose()
    $env:TEMP = $originalTemp
    $env:TMP = $originalTmp
    $env:PATH = $originalPath
}
