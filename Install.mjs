import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createHash } from 'node:crypto';
import { spawnSync } from 'node:child_process';
import { inflateSync } from 'node:zlib';
import { prepareWkttLogo } from './tools/prepare-wktt-logo.mjs';
import { reencodeChunk } from './tools/reencode-chunk.mjs';
import { importMusic } from './tools/import-music.mjs';

const packageRoot = path.dirname(fileURLToPath(import.meta.url));
const version = '1.9.6';
const legacyPlugin = 'SpotifyRadioTrial.dll';
const plugin = 'zSpotifyRadioTrial.dll';
const asiPlugin = 'zSpotifyRadioTrial.asi';
const pluginNames = [plugin, asiPlugin, legacyPlugin];
// Runner discovery only. Desktop launchers and installers cannot load plugins.
const patterns = fs.readFileSync(path.join(packageRoot, 'RunnerPatterns.txt'), 'utf8')
    .split(/\r?\n/).filter(line => line && !line.startsWith('#'));
const masks = patterns.filter(p => !p.startsWith('!'));
const compile = list => new RegExp('^(?:' + list.map(p => p.replaceAll('.', '\\.').replaceAll('*', '.*')).join('|') + ')$', 'i');
const runnerName = compile(masks);
const nonRunner = compile(patterns.filter(p => p.startsWith('!')).map(p => p.slice(1)));
const isRunner = name => runnerName.test(name) && !nonRunner.test(name);
const hasVise = dir => !(exists(path.join(dir,'xinput1_4.dll.off')) && !exists(path.join(dir,'xinput1_4.dll'))) &&
    ['vise_core.dll', 'ViceHook.dll'].every(n => fs.statSync(path.join(dir,n), {throwIfNoEntry:false})?.isFile());
const rawGame = dir => fs.readdirSync(dir).some(n => /^(game_scarlett_master\.exe|.*\.rpf)$/i.test(n));
function marked(dir) {
    const files = fs.readdirSync(dir, {withFileTypes:true});
    return files.some(e => e.isFile() && /^(config\.toml|victory\.toml|larp\.toml|pengvin\.toml|\.larp-root|game-dir\.txt|PLAY\.cmd|START\.cmd|MAKE\.cmd|render\.pack|made\.txt|(?:xinput|d3d12|xenon|scarlett|xmem|hustler_game|darner_native).*\.dll)$/i.test(e.name)) ||
        files.filter(e => e.isDirectory() && /^(game|larp|xenon|scarlett|xmem|mods|shaders)$/i.test(e.name)).length >= 2;
}
function runners(directory) {
    try {
        const files = fs.readdirSync(directory, {withFileTypes:true}).filter(e => e.isFile()).map(e => e.name);
        if (nativeTitle(directory)) return ['game_scarlett_master.exe'];
        const eligible = files.filter(n => /\.exe$/i.test(n) && !nonRunner.test(n));
        const known = eligible.filter(isRunner);
        if (known.length || eligible.length !== 1 || rawGame(directory)) return known;
        if (hasVise(directory) || /\/AmericasLauncher\/sources\/[^/]+\/target\/(x86_64-pc-windows-msvc\/)?(release|diag|dist|fast)$/i.test(directory.split(path.sep).join('/')) || files.some(n => /^(?:(?:lmb_native|larp_native|larpmorebetter_native|lmb_game|larp_game|hustler_game|darner_native)\.dll|render\.pack)$/i.test(n))) return eligible;
        const parent = path.dirname(directory);
        if (path.basename(directory).toLowerCase() === 'bin' && !rawGame(parent) && (marked(directory) || marked(parent))) return eligible;
    } catch { /* Missing or inaccessible search directory. */ }
    return [];
}
const nested = ['Larp/bin','runtime/bin','native','amd','vesper','LARPSLOP','engine','runtime',
    ...['','target','target/x86_64-pc-windows-msvc','runtime/target'].flatMap(dir =>
        ['release','diag','dist','fast'].map(name => path.join(dir,name)))];
const runnerKind = n => /^(jaxe|vodka|tequila|larp)\.exe$/i.test(n) ? n.slice(0,-4).toLowerCase() :
    /^(jaxe|vodka|tequila)/i.exec(n)?.[1].toLowerCase() ?? 'vise';
const viaVise = mods => path.basename(mods).toLowerCase() === 'plugins';
const loaderPresent = mods => viaVise(mods) ? hasVise(path.dirname(mods)) : exists(path.join(mods, 'ViceHook.dll'));
const suspectRuntime = dir => path.basename(dir).toLowerCase() === 'native' &&
    exists(path.join(path.dirname(dir),'suspect-native.exe')) &&
    ['darner_native.dll','suspect_native.dll'].some(name => exists(path.join(dir,name)));
const hasHost = dir => suspectRuntime(dir) || runners(dir).length > 0;
const hookHost = dir => exists(path.join(dir,'vise_kelvaroq_hook.dll')) && hasVise(dir);
const wrapper = name => /^(?:vodka(?:-continued)?-launcher|tequila-launcher(?:-x64)?|anachronic|larpsandwich|(?:coroq|kelvaroq).*)\.exe$/i.test(name);
const nativeTitle = dir => exists(path.join(dir,'game_scarlett_master.exe')) &&
    ['hustler_game.dll','darner_native.dll','lmb_native.dll','larp_native.dll','larpmorebetter_native.dll','lmb_game.dll','larp_game.dll','render.pack'].some(n => exists(path.join(dir,n)));
const familyConfigs = [
    ['vodka', 'app.skuza.vodka', 'VODKA'],
    ['tequila', 'app.tequila.launcher', 'Tequila'],
];
const exeKeys = ['larpExe','larp_exe','vodkaExe','vodka_exe','exePath','exe_path'];
function configuredPaths(settings) {
    return [settings?.paths, settings].flatMap(obj => exeKeys.map(key => obj?.[key]))
        .filter(value => typeof value === 'string' && value.trim()).map(value => value.trim());
}
function configDirs([prefix, id, brand]) {
    const dirs = new Set();
    for (const base of [process.env.APPDATA, process.env.LOCALAPPDATA].filter(Boolean)) {
        for (const container of [base, path.join(base,'Programs')]) {
            for (const name of [id,brand,...(prefix === 'vodka' ? ['vodka-continued','app.vglalala.vodka-rdna'] : [])])
                dirs.add(path.join(container,name));
            try {
                for (const item of fs.readdirSync(container,{withFileTypes:true}))
                    if (item.isDirectory() && item.name.toLowerCase().includes(prefix)) dirs.add(path.join(container,item.name));
            } catch { /* Optional app directory. */ }
        }
    }
    return [...dirs];
}
function readConfig(directory) {
    try {
        const file = path.join(directory, 'launcher-config.json');
        if (fs.statSync(file).size > 2 ** 20) return null;
        return JSON.parse(fs.readFileSync(file, 'utf8').replace(/^\uFEFF/, ''));
    } catch { return null; }
}
function configuredExe(settings, family) {
    for (const file of configuredPaths(settings)) try {
        if (typeof file !== 'string' || !path.isAbsolute(file) || !fs.statSync(file).isFile()) continue;
        const name = path.basename(file).toLowerCase();
        if (name.startsWith(family[0]) && isRunner(name)) return fs.realpathSync(file);
    } catch { /* Invalid or stale config. */ }
    return null;
}
// Darner generates a child runtime. Match VISE Manager's darner_bundle precedence.
function darnerBundle(dir) {
    if (suspectRuntime(dir)) return dir;
    if (suspectRuntime(path.join(dir,'native'))) return path.join(dir,'native');
    if (path.basename(dir).toLowerCase() === 'native' && exists(path.join(path.dirname(dir),'darner.exe')))
        dir = path.dirname(dir);
    if (!exists(path.join(dir,'darner.exe'))) return dir;
    const child = path.join(dir,'native');
    const proxy = 'xinput1_4.dll';
    if (hasHost(child) && (exists(path.join(child,proxy)) ||
        (exists(path.join(child,proxy+'.off')) && !exists(path.join(dir,proxy))))) return child;
    return dir;
}
function discover() {
    const found = new Map();
    function add(dir) {
        if (!dir || (!hasHost(dir) && !hookHost(dir))) return;
        const real = fs.realpathSync(darnerBundle(dir));
        const root = path.basename(real).toLowerCase() === 'bin' ? path.dirname(real) : real;
        found.set(root.toLowerCase(), root);
    }
    for (const family of familyConfigs) {
        for (const dir of configDirs(family)) {
            const exe = configuredExe(readConfig(dir), family);
            if (exe) add(path.dirname(exe));
            for (const sub of ['', 'bin', ...nested.filter(n => n !== 'native')]) add(path.join(dir,sub));
        }
    }
    for (const base of [process.cwd(), process.env.LOCALAPPDATA, process.env.ProgramFiles].filter(Boolean)) {
        for (const name of ['', 'Jaxe', 'LARP', 'Nerr', 'VODKA', 'Tequila']) {
            const dir = path.join(base, name);
            for (const sub of ['', 'bin', 'VISE-Hook', ...nested]) add(path.join(dir, sub));
        }
    }
    const home = process.env.USERPROFILE;
    const drives = process.platform === 'win32' ? ['C', 'D', 'E', 'F'].map(letter => letter + ':\\') : [];
    const places = [home && path.join(home, 'Downloads'), home && path.join(home, 'Desktop'),
        process.env.LOCALAPPDATA, process.env.APPDATA, process.env.ProgramFiles, ...drives.flatMap(d => [path.join(d, 'Games'), path.join(d, 'Games', 'Grand Theft Auto VI'), path.join(d, 'GTA VI')])];
    for (const place of places.filter(Boolean)) {
        try {
            for (const child of fs.readdirSync(place, {withFileTypes: true})) {
                if (!child.isDirectory() || !(/^(nerr|coroq|kelvaroq)/i.test(child.name) ||
                    masks.some(mask => child.name.toLowerCase().startsWith(mask.split('.')[0].replaceAll('*',''))))) continue;
                const dir = path.join(place, child.name);
                for (const sub of ['', 'bin', 'VISE-Hook', ...nested]) add(path.join(dir, sub));
            }
        } catch { /* Optional search location. */ }
    }
    for (const app of [process.env.LOCALAPPDATA, process.env.APPDATA].filter(Boolean)) {
        const launcher = path.join(app, 'AmericasLauncher');
        let custom;
        try {
            const cfg = JSON.parse(fs.readFileSync(path.join(launcher,'config.json'),'utf8').replace(/^\uFEFF/,''));
            custom = cfg.CustomRunnersDir;
            const candidates = Object.entries(cfg).filter(([key]) =>
                /Folder$|^LauncherInstalled.*Exe$|^GameExe$/i.test(key)).map(([,value]) => value);
            for (const location of [...candidates,...Object.values(cfg.PlayerRunnerFolders ?? {})]) {
                if (typeof location !== 'string' || !path.isAbsolute(location) || location.startsWith('\\\\')) continue;
                const dir = /\.exe$/i.test(location) ? path.dirname(location) : location;
                for (const sub of ['', 'bin', 'VISE-Hook', ...nested]) add(path.join(dir,sub));
            }
        } catch { /* Optional AmericasLauncher config. */ }
        for (const parent of [launcher, custom]) {
            if (typeof parent !== 'string' || !path.isAbsolute(parent)) continue;
            const sources = path.join(parent, 'sources');
            if (!fs.existsSync(sources)) continue;
            try {
                for (const child of fs.readdirSync(sources,{withFileTypes:true})) {
                    if (child.isDirectory()) for (const sub of nested) add(path.join(sources,child.name,sub));
                }
            } catch { /* Optional launcher cache. */ }
        }
    }
    return [...found.values()];
}
const helpers = ['SpotifySpatialAudio.exe', 'SpotifyRadioMetadata.exe', 'RadioControlPanel.exe'];
const viceHook = 'ViceHook.dll';
// ViceHook 0.3.2, bin/ViceHook.dll from the official release archive.
const viceHookSha256 = 'a3baf57ebe495979ee49126096110a0f1bd1db4a056108f329834700ab0981c3';
const configFile = 'SpotifyRadio.ini';
const musicFolders = ['User Music', 'Music Sources'];
const logs = ['SpotifyRadioStartup.log', 'SpotifyRadioDesktop.log', 'SpotifySpatialAudio.log'];
const resources = [
    ['data.rpf', 'e5af629ef458bb7be55cae3dc890c69613c8028060ac765d54a4ccd73991640c'],
    ['data/ttdb/ui/ttdb_ui.ttpf', 'dc983ed7f6b78d1693fa5757f17c03bafb790e851594fdf4d412579b61d867f6'],
];
const exists = filename => fs.existsSync(filename);
const assert = (condition, message) => { if (!condition) throw new Error(message); };

function resolveModsSource() {
    const direct = path.join(packageRoot, 'mods');
    if (exists(path.join(direct, plugin))) return direct;
    const built = path.join(packageRoot, 'build', 'mods');
    if (exists(path.join(built, plugin))) return built;
    throw new Error('Compiled mod files not found in mods/ or build/mods/. Run build.cmd first.');
}

async function hash(filename) {
    const digest = createHash('sha256');
    for await (const bytes of fs.createReadStream(filename)) digest.update(bytes);
    return digest.digest('hex');
}

async function bundledViceHook(mods, modsSource) {
    if (exists(path.join(mods, viceHook))) return null;
    const source = [path.join(modsSource, viceHook), path.join(packageRoot, 'installer', 'third-party', viceHook)].find(exists);
    assert(source && await hash(source) === viceHookSha256, 'Bundled ViceHook.dll could not be verified.');
    return source;
}

function runnerPlugin(root, mods) {
    if (viaVise(mods)) return asiPlugin;
    if (isVodka(root) || isJaxe(root)) return plugin;
    const parent = path.dirname(root);
    const runtime = path.basename(root).toLowerCase() === 'runtime' &&
        (exists(path.join(root, 'bin', 'xinput1_4.dll')) || exists(path.join(parent, 'Nerr.exe')) ||
            path.basename(parent).toLowerCase().startsWith('nerr'));
    return runtime ? asiPlugin : plugin;
}

function familyFor(root) {
    const names = [...runners(root), ...runners(path.join(root, 'bin'))];
    return familyConfigs.find(([prefix]) => names.some(n => n.toLowerCase().startsWith(prefix)));
}
function isVodka(root) { return !!familyFor(root); }

function readVodkaSettings(root) {
    const family = familyFor(root);
    if (!family) return null;
    for (const directory of [root, path.join(root, 'bin'), ...configDirs(family)]) {
        const settings = readConfig(directory);
        if (!settings) continue;
        const exe = configuredExe(settings, family);
        if (exe && [root, path.join(root, 'bin')].some(dir =>
            path.dirname(exe).toLowerCase() === dir.toLowerCase())) return settings;
        if ([root,path.join(root,'bin')].includes(directory) && !configuredPaths(settings).length) return settings;
    }
    return null;
}

function familyMods(root) {
    const family = familyFor(root);
    if (!family) return null;
    const dirs = [root, path.join(root,'bin')].filter(dir => runners(dir).some(name => name.toLowerCase().startsWith(family[0])));
    if (dirs.length === 1) return path.join(dirs[0], 'mods');
    const active = configuredExe(readVodkaSettings(root), family);
    assert(active, 'Multiple runtimes found in root and bin. Select the active runner in the launcher configuration.');
    return path.join(path.dirname(active), 'mods');
}
function familyLabel(root) {
    const dir = path.dirname(familyMods(root));
    return runners(dir).some(n => /^vodka-continued/i.test(n)) ? 'VODKA Continued' : familyFor(root)[2];
}
function vodkaGameDir(root) {
    const settings = readVodkaSettings(root);
    const paths = settings?.paths ?? settings;
    const game = paths?.gameDir || paths?.game_dir;
    return typeof game === 'string' && game && exists(path.join(game, 'data.rpf')) ? fs.realpathSync(game) : null;
}

async function chooseLoader(mods, modsSource, target) {
    if (viaVise(mods)) {
        assert(hasHost(path.dirname(mods)) || hookHost(path.dirname(mods)), 'The runner executable has moved. Check the VISE directory.');
        assert(loaderPresent(mods), 'VISE required. Install the VISE Windows bundle beside the runner before installing Spotify Radio.');
        assert(!exists(path.join(mods, viceHook)), 'Conflicting ViceHook.dll in plugins. Resolve the duplicate in VISE first.');
        return null;
    }
    if (target === plugin) return bundledViceHook(mods, modsSource);
    assert(exists(path.join(mods, viceHook)),
        'Enable the runner’s ViceHook/ASI loader first. Setup will use its mods directory without replacing the loader.');
    return null;
}

function payloadName(name) { return name === asiPlugin ? plugin : name; }

function powershellPath() {
    if (process.env.SystemRoot) {
        const full = path.join(process.env.SystemRoot, 'System32', 'WindowsPowerShell', 'v1.0', 'powershell.exe');
        if (exists(full)) return full;
    }
    return 'powershell.exe';
}

const viseVersion = '1.2.1';
async function prepareVise(directory, release = viseVersion, bridgeOnly = false, runtimeOnly = false) {
    const asset = 'VISE-Runner-Bundle-' + release + '-windows-x64.zip';
    let expected = 'b874dc72a866b4664751e998f58dc87a9cf3fdd95afe233f6984e1f7f20348aa';
    if (release !== viseVersion) {
        const info = await fetch('https://api.github.com/repos/letilav0/VISE/releases/tags/v' + release,
            {signal:AbortSignal.timeout(15000)});
        assert(info.ok, 'Could not locate the matching VISE release. Use the VISE link.');
        const metadata = await info.json();
        const entry = metadata.assets?.find(item => item.name === asset);
        assert(!metadata.prerelease && !metadata.draft && metadata.tag_name === 'v'+release &&
            /^sha256:[a-f0-9]{64}$/.test(entry?.digest), 'No verified stable VISE package for this version.');
        expected = entry.digest.slice(7);
    }
    const url = 'https://github.com/letilav0/VISE/releases/download/v' + release + '/' + asset;
    const response = await fetch(url, {signal: AbortSignal.timeout(60000)});
    assert(response.ok, 'Could not download the official VISE Windows bundle (HTTP ' + response.status + ').');
    const parts = [];
    let size = 0;
    for await (const part of response.body) {
        size += part.length;
        assert(size <= 96 * 1024 * 1024, 'The VISE download exceeded its published size.');
        parts.push(part);
    }
    const bytes = Buffer.concat(parts);
    assert(createHash('sha256').update(bytes).digest('hex') === expected, 'The VISE download failed SHA-256 verification.');
    const output = fs.mkdtempSync(path.join(fs.realpathSync(directory), 'VISE-' + release + '-'));
    const archive = path.join(output, asset);
    const extracted = path.join(output, 'Runner Bundle');
    fs.writeFileSync(archive, bytes, {flag: 'wx'});
    fs.mkdirSync(extracted);
    const bundle = asset.slice(0,-4);
    const entries = bridgeOnly ? [bundle+'/vise_core.dll',bundle+'/ViceHook.dll'] : runtimeOnly ? viseFiles.map(name => bundle+'/'+name) : [];
    const tar = path.join(process.env.SystemRoot,'System32','tar.exe');
    const result = spawnSync(tar,['-xf',archive,'-C',extracted,...entries],{windowsHide:true});
    assert(result.status === 0, 'Could not extract the verified VISE bundle. Check Windows tar.exe.');
    if (bridgeOnly || runtimeOnly) return path.join(extracted,bundle);
    const installer = fs.readdirSync(extracted, {recursive: true})
        .find(name => path.basename(name).toLowerCase() === 'install-vise.cmd');
    assert(installer, 'Install-VISE.cmd is missing from the extracted bundle.');
    console.log('Official VISE installer verified and extracted. Open this file when ready:');
    console.log(path.join(extracted, installer));
}

async function installBridge(root, mods) {
    assert(viaVise(mods), 'This button requires an existing VISE installation.');
    const dir = path.dirname(mods);
    const core = path.join(dir,'vise_core.dll'), target = path.join(dir,viceHook);
    const check = () => {
        requireStopped(root);
        assert(fs.lstatSync(core).isFile(), 'VISE core missing.');
        assert(!exists(target) && !exists(path.join(mods,viceHook)), 'A ViceHook DLL already exists. No files were replaced.');
        assert(!exists(path.join(dir,'xinput1_4.dll.off')) || exists(path.join(dir,'xinput1_4.dll')), 'Enable VISE first.');
    };
    check();
    const identity = await hash(core);
    let temp, source, expected;
    try {
        if (identity === 'ef2056659feab5996bb1c9841cc847735baa4422e0e71f9a4d4e041b7d3df818') {
            source = path.join(packageRoot,'VISE',viceHook);
            if (!exists(source)) source = path.join(packageRoot,'installer','third-party','VISE',viceHook);
            expected = '269ead21c13ac73069191a5b5827a78ffabc15b787dab1cec468daf1e809dc54';
        } else if (identity === 'bbb8b306ed886cd30922f2fbd83bc285bdf7997b7f33a95a947345b541e2b18e') {
            const viceHook = 'ViceHook-1.2.0.dll';
            source = path.join(packageRoot,'VISE',viceHook);
            if (!exists(source)) source = path.join(packageRoot,'installer','third-party','VISE',viceHook);
            expected = 'ee5c80b4337bf01fdfe83039ac97c76df7bece5ef1ccfb4f554f9900eb07ef1e';
        } else {
            const info = JSON.parse(fs.readFileSync(path.join(dir,'vise-bundle.json'),'utf8'));
            assert(typeof info.version === 'string' && /^[0-9]+\.[0-9]+\.[0-9]+$/.test(info.version) &&
                info.platform === 'windows-x64' && info.version !== viseVersion, 'Unverified VISE core. Repair VISE with the official bundle.');
            temp = fs.mkdtempSync(path.join(os.tmpdir(),'radio-vise-'));
            const bundle = await prepareVise(temp,info.version,true);
            assert(await hash(path.join(bundle,'vise_core.dll')) === identity,'VISE core differs from the official release.');
            source = path.join(bundle,viceHook);
            expected = await hash(source);
        }
        const bytes = fs.readFileSync(source);
        assert(createHash('sha256').update(bytes).digest('hex') === expected, 'ViceHook failed SHA-256 verification.');
        check();
        assert(await hash(core) === identity,'VISE changed during installation.');
        const stage = fs.mkdtempSync(path.join(dir,'.radio-bridge-'));
        try {
            const file = path.join(stage,'bridge.tmp');
            fs.writeFileSync(file,bytes,{flag:'wx'});
            assert(await hash(file) === expected,'Bridge write verification failed.');
            fs.linkSync(file,target);
        } finally { fs.rmSync(stage,{recursive:true,force:true}); }
        console.log('Installed the verified VISE bridge at ' + target);
    } finally { if (temp) fs.rmSync(temp,{recursive:true,force:true}); }
}

const viseFiles = ['profiles/1.0.2.1.json','profiles/natives.1.0.2.1.json',
    'vise-bundle.json','vise.ini','vise_core.dll','ViceHook.dll','xinput1_4.dll'];

function dependencyMode(mods) {
    if (!viaVise(mods) || loaderPresent(mods)) return '';
    const dir = path.dirname(mods);
    if (['xinput1_4.dll.off','ViceHook.dll','plugins/ViceHook.dll','vise_core.dll.off','ViceHook.dll.off']
        .some(name => exists(path.join(dir,name)))) return 'manual';
    if (exists(path.join(dir,'vise_core.dll'))) return 'bridge';
    if ((!suspectRuntime(dir) && !runners(dir).some(isRunner)) || exists(path.join(dir,'vise_kelvaroq_hook.dll')) ||
        viseFiles.some(name => exists(path.join(dir,name))) ||
        ['plugins','profiles'].some(name => fs.lstatSync(path.join(dir,name),{throwIfNoEntry:false})?.isSymbolicLink()))
        return 'manual';
    return 'bundle';
}

async function withDependencies(root,mods,apply) {
    const mode = dependencyMode(mods);
    if (!mode) return apply();
    assert(mode !== 'manual','Existing or disabled loader detected. Check VISE before installing.');
    const dir = path.dirname(mods);
    const created = [];
    let temp;
    try {
        if (mode === 'bridge') {
            await installBridge(root,mods);
            created.push(path.join(dir,viceHook));
        } else {
            temp = fs.mkdtempSync(path.join(os.tmpdir(),'radio-vise-'));
            const extracted = await prepareVise(temp,viseVersion,false,true);
            requireStopped(root);
            assert(dependencyMode(mods) === mode,'Runner changed during download. Run Detect again.');
            for (const name of viseFiles) {
                const source = path.join(extracted,name), dest = path.join(dir,name);
                fs.mkdirSync(path.dirname(dest),{recursive:true});
                fs.copyFileSync(source,dest,fs.constants.COPYFILE_EXCL);
                created.push(dest);
                assert(await hash(source) === await hash(dest),'VISE file verification failed: '+name);
            }
        }
        return await apply();
    } catch (error) {
        for (const file of created.reverse()) fs.rmSync(file,{force:true});
        throw error;
    } finally {
        if (temp) fs.rmSync(temp,{recursive:true,force:true});
    }
}

function requireStopped(root) {
    if (process.platform !== 'win32') throw new Error('This package requires Windows.');
    const list = spawnSync(powershellPath(), ['-NoProfile', '-NonInteractive', '-Command',
        '(Get-Process -ErrorAction Stop).ProcessName'], {encoding: 'utf8', windowsHide: true});
    assert(list.status === 0, 'Unable to check running programs.');
    const hosts = [...runners(root), ...runners(path.join(root, 'bin'))].map(n => n.toLowerCase());
    const active = list.stdout.split(/\r?\n/).map(name => name.trim()).filter(name =>
        hosts.includes(name.toLowerCase() + '.exe') || /^(?:suspect-native|darner-native|larp(?!gpufixer$)\S*|coroq\S*|kelvaroq\S*|game_scarlett\S*|SpotifySpatialAudio|SpotifyRadioMetadata|RadioControlPanel)$/i.test(name));
    assert(!active.length, 'Setup stopped before making changes. Close Jaxe/LARP/VODKA/Tequila and wait for the Spotify Radio helpers to exit. ' +
        'Keep Spotify desktop open for the audio command. Running: ' + [...new Set(active)].join(', ') + '.');
}

function readJaxeIni(root) {
    if (!isJaxe(root)) return {};
    const iniPath = path.join(root, 'jaxe.ini');
    if (!exists(iniPath)) return {};
    const out = {};
    for (const line of fs.readFileSync(iniPath, 'utf8').split(/\r?\n/)) {
        const idx = line.indexOf('=');
        if (idx > 0) {
            const key = line.slice(0, idx).trim();
            const val = line.slice(idx + 1).trim();
            out[key] = val;
        }
    }
    return out;
}

function radioSettings(mods, section = 'Radio', key = 'Source') {
    const file = path.join(mods, 'SpotifyRadio.ini');
    const data = exists(file) ? fs.readFileSync(file) : Buffer.alloc(0);
    const utf16 = data[0] === 0xff && data[1] === 0xfe;
    const utf8Bom = data[0] === 0xef && data[1] === 0xbb && data[2] === 0xbf;
    const bom = data.subarray(0, utf16 ? 2 : utf8Bom ? 3 : 0);
    // Preserve ANSI and UTF-8 bytes verbatim. Only the ASCII section and key are edited.
    const encoding = utf16 ? 'utf16le' : 'latin1';
    const text = data.subarray(bom.length).toString(encoding);
    const header = new RegExp('^[\\t ]*\\[' + section + '\\][\\t ]*(?:\\r?\\n|$)', 'im').exec(text);
    const start = header ? header.index + header[0].length : text.length;
    const tail = text.slice(start);
    const next = tail.search(/^[\t ]*\[/m);
    const end = next < 0 ? text.length : start + next;
    const body = text.slice(start, end);
    const entry = new RegExp('^[\\t ]*' + key + '[\\t ]*=[\\t ]*([^\\r\\n]*)', 'im').exec(body);
    const value = entry?.[1].trim().replace(/^"(.*)"$|^'(.*)'$/, '$1$2');
    const normalized = value?.toLowerCase();
    const source = ['Local', 'YouTube', 'Plex'].find(name => name.toLowerCase() === normalized) ?? 'Spotify';
    return {file, text, encoding, bom, header, start, end, body, entry, value: normalized, source};
}

function musicDirectory(mods) {
    const encoded = radioSettings(mods, 'Radio', 'MusicFolderUtf8').value;
    if (encoded && /^(?:[0-9a-f]{2})+$/.test(encoded)) {
        const folder = Buffer.from(encoded, 'hex').toString('utf8');
        if (path.isAbsolute(folder) && !/[\x00-\x1f]/.test(folder)) return folder;
    }
    return path.join(mods, 'User Music');
}

function editRadioSetting(settings, section, key, value) {
    const {text, encoding, bom, header, start, end, body, entry} = settings;
    assert(!text.includes('\0'), 'SpotifyRadio.ini uses an unsupported character encoding.');
    const newline = /\r?\n/.exec(text)?.[0] ?? '\r\n';
    const prefix = text.slice(0, start);
    const separator = prefix && !prefix.endsWith('\n') ? newline : '';
    const setting = key + '=' + value;
    const updated = entry
        ? prefix + body.slice(0, entry.index) + setting + body.slice(entry.index + entry[0].length) + text.slice(end)
        : prefix + separator + (header ? '' : '[' + section + ']' + newline) + setting + newline + text.slice(start);
    return text === updated ? null : Buffer.concat([bom, Buffer.from(updated, encoding)]);
}

function saveRadioSetting(mods, section, key, value) {
    const settings = radioSettings(mods, section, key);
    const {file} = settings;
    assert(exists(file), 'SpotifyRadio.ini is missing. Run Update / Repair first.');
    const updated = editRadioSetting(settings, section, key, value);
    if (!updated) return;
    const stage = fs.mkdtempSync(path.join(mods, '.spotify-radio-source-'));
    const temporary = path.join(stage, 'SpotifyRadio.ini');
    try {
        fs.writeFileSync(temporary, updated);
        fs.renameSync(temporary, file);
    } finally {
        if (exists(temporary)) fs.unlinkSync(temporary);
        fs.rmdirSync(stage);
    }
}

function ensureJaxeModsEnabled(root) {
    if (!isJaxe(root)) return false;
    const iniPath = path.join(root, 'jaxe.ini');
    if (!exists(iniPath)) return false;
    const raw = fs.readFileSync(iniPath, 'utf8');
    if (/^Mods\s*=\s*Off\s*$/mi.test(raw)) {
        const updated = raw.replace(/^Mods\s*=\s*Off\s*$/gmi, 'Mods=On');
        fs.writeFileSync(iniPath, updated, 'utf8');
        return true;
    }
    return false;
}

function resolveGameDir(root, gameArg) {
    if (gameArg && gameArg.trim()) return fs.realpathSync(gameArg.trim());
    if (isVodka(root)) {
        const fromVodka = vodkaGameDir(root);
        if (fromVodka) return fromVodka;
    }
    if (isJaxe(root) && process.env.JAXE_GAME_DIR && exists(path.join(process.env.JAXE_GAME_DIR, 'data.rpf'))) {
        return fs.realpathSync(process.env.JAXE_GAME_DIR);
    }
    const ini = readJaxeIni(root);
    if (ini.GameDir) {
        const configured = path.resolve(root, ini.GameDir.replace(/^"(.*)"$/, '$1'));
        assert(exists(path.join(configured, 'data.rpf')), 'The configured game folder does not contain data.rpf.');
        return fs.realpathSync(configured);
    }
    for (const marker of ['game-folder.txt','play.txt']) {
        const file = path.join(root,marker);
        if (fs.statSync(file,{throwIfNoEntry:false})?.isFile()) {
            const dir = fs.readFileSync(file,'utf8').trim().replace(/^"|"$/g,'');
            if (path.isAbsolute(dir) && exists(path.join(dir,'data.rpf'))) return fs.realpathSync(dir);
        }
    }
    const gameDirTxt = path.join(root, 'game-dir.txt');
    if (exists(gameDirTxt)) {
        const dir = fs.readFileSync(gameDirTxt, 'utf8').trim();
        if (dir && exists(path.join(dir, 'data.rpf'))) return fs.realpathSync(dir);
    }
    for (const candidate of [root, path.dirname(root), path.join(path.dirname(root), 'game')]) {
        if (exists(path.join(candidate, 'data.rpf'))) return fs.realpathSync(candidate);
    }
    throw new Error('Could not locate GTA VI game folder (data.rpf). Select the game directory containing data.rpf or pass it as the last argument.');
}

function prepareName(original, stage) {
    const offset = 0x7a24010;
    const packed = Buffer.alloc(1408914);
    const fd = fs.openSync(original, 'r');
    try {
        assert(fs.readSync(fd, packed, 0, packed.length, offset) === packed.length, 'Truncated localization chunk.');
    } finally { fs.closeSync(fd); }
    const text = inflateSync(packed);
    const oldName = Buffer.from('WKTT (Sabemos la verdad)\0', 'utf8');
    for (const position of [1521970, 1595087]) {
        assert(text.subarray(position, position + oldName.length).equals(oldName), 'Unexpected Spanish localization.');
        text.fill(0, position, position + oldName.length);
        text.write('Spotify Radio', position, 'utf8');
    }
    const edited = reencodeChunk(packed, text, 24);
    assert(edited.length === packed.length && inflateSync(edited).equals(text), 'Invalid localization output.');
    fs.copyFileSync(original, stage, fs.constants.COPYFILE_EXCL);
    const out = fs.openSync(stage, 'r+');
    try {
        assert(fs.writeSync(out, edited, 0, edited.length, offset) === edited.length, 'Incomplete localization write.');
    } finally { fs.closeSync(out); }
}

function checkOtherModFolders(root, mods) {
    const folders = ['mods','bin/mods','plugins','bin/plugins'].map(dir => path.join(root,dir));
    if (!viaVise(mods) && !isVodka(root) && process.env.LOCALAPPDATA) {
        folders.push(path.join(process.env.LOCALAPPDATA, 'jaxe', 'mods'));
        folders.push(path.join(process.env.LOCALAPPDATA, 'larp', 'mods'));
    }
    const primary = exists(mods) ? fs.realpathSync(mods).toLowerCase() : path.resolve(mods).toLowerCase();
    for (const folder of folders) {
        if (!exists(folder) || fs.realpathSync(folder).toLowerCase() === primary) continue;
        assert(pluginNames.every(name => !exists(path.join(folder, name))),
            'Another mods folder contains Spotify Radio. Remove that duplicate separately: ' + folder);
    }
}

function isJaxe(root) {
    return !!jaxeBinaryMods(root) || runners(root).some(n => /^jaxe/i.test(n));
}

function jaxeBinaryMods(root) {
    const bin = path.join(root, 'bin');
    // New Jaxe launchers manage the Kerosene loader in root/mods on every launch.
    // The host scans bin/mods as well and deduplicates ViceHook.dll by filename.
    return runners(bin).some(n => /^jaxe/i.test(n)) ? path.join(bin, 'mods') : null;
}

function installationLayout(argument) {
    let selected = fs.realpathSync(argument.trim().replace(/^"(.*)"$/, '$1')
        .replace(/%(LOCALAPPDATA|APPDATA|USERPROFILE)%/gi, (token, key) => process.env[key.toUpperCase()] || token));
    if (fs.statSync(selected).isFile() && (runners(path.dirname(selected)).includes(path.basename(selected)) || wrapper(path.basename(selected)) || path.basename(selected).toLowerCase() === 'vise_kelvaroq_hook.dll')) {
        selected = path.dirname(selected);
    }
    if (hookHost(path.join(selected,'VISE-Hook'))) selected = path.join(selected,'VISE-Hook');
    const baseName = path.basename(selected).toLowerCase();
    let root = selected;
    if (baseName === 'bin' && hasHost(selected)) {
        root = path.dirname(selected);
    } else if (['mods','plugins'].includes(baseName)) {
        const parent = path.dirname(selected);
        if (path.basename(parent).toLowerCase() === 'bin') root = path.dirname(parent);
        else root = parent;
    }
    if (!hasHost(root) && !hasHost(path.join(root,'bin'))) {
        const choices = nested.map(n => path.join(root,n)).filter(hasHost);
        assert(choices.length <= 1, 'Multiple runtimes found. Select the active executable directly.');
        if (choices.length) root = path.basename(choices[0]).toLowerCase() === 'bin' ? path.dirname(choices[0]) : choices[0];
    }
    if (!exists(path.join(root,'SpotifyRadio-install.json'))) root = darnerBundle(root);
    const bin = path.join(root, 'bin');
    const preferBin = ['Anachronic.exe','LarpSandwich.exe'].some(n => exists(path.join(root,n))) && hasHost(bin);
    const types = new Set(preferBin || suspectRuntime(root) || hookHost(root) ? ['vise'] : [...runners(root), ...runners(bin)].map(runnerKind));
    // AmericasLauncher can keep victory.exe alongside a Jaxe build.
    if (types.size === 2 && types.has('jaxe') && types.has('vise') &&
        ['jaxe.exe', 'jaxe.ps1', 'jaxe.ini'].every(n => exists(path.join(root,n))) &&
        [...runners(root), ...runners(bin)].every(n => /^(jaxe|victory)\.exe$/i.test(n))) types.delete('vise');
    assert(types.size <= 1, 'Multiple runner families in the same folder. Select a separate installation.');
    const locations = [root, bin].map(folder => ({
        journal: path.join(folder, 'SpotifyRadio-install.json'),
        mods: path.join(folder, 'mods'),
    }));
    const installed = locations.filter(location => exists(location.journal));
    assert(installed.length <= 1, 'Multiple Spotify Radio installation manifests found. Resolve the duplicate before continuing.');
    if (installed.length) {
        const location = installed[0];
        const manifest = JSON.parse(fs.readFileSync(location.journal, 'utf8'));
        if (manifest.modsFolder !== undefined) {
            if (['plugins','bin/plugins'].includes(manifest.modsFolder)) {
                assert(manifest.runtimeOnly === true && manifest.mods?.[asiPlugin], 'Invalid VISE installation manifest.');
            }
            if (['mods','bin/mods','plugins','bin/plugins'].includes(manifest.modsFolder)) {
                location.mods = path.join(root, manifest.modsFolder);
            } else {
                throw new Error('The installation manifest points outside the supported mods folders.');
            }
        }
        return {root, ...location};
    }
    const hasBinHost = hasHost(bin);
    if (types.has('vise') || (types.has('larp') && [root,bin].some(dir => hasHost(dir) && hasVise(dir)) &&
        ![root,bin].some(dir => exists(path.join(dir,'mods',viceHook))))) {
        const dirs = preferBin ? [bin] : hookHost(root) ? [root] : [root,bin].filter(hasHost);
        const ready = dirs.filter(hasVise);
        assert(ready.length <= 1, 'Multiple VISE installations under one launcher. Select a separate runtime.');
        assert(ready.length || dirs.length === 1, 'Multiple runtime directories. Enable VISE beside the active executable first.');
        const host = ready[0] ?? dirs[0];
        return {root, mods:path.join(host,'plugins'), journal:locations[0].journal};
    }
    const eligible = hasBinHost ? locations : locations.slice(0, 1);
    const chosen = eligible.find(location => exists(path.join(location.mods, 'ViceHook.dll'))) ?? locations[0];
    return {root, mods: familyMods(root) ?? jaxeBinaryMods(root) ?? chosen.mods, journal: locations[0].journal};
}

function resourceTargets(game, manifest) {
    if (manifest?.runtimeOnly === true) return [];
    return resources.map(([name, original]) => {
        const gameFile = path.join(game, name);
        return {name, original, gameFile, patched: manifest?.patched?.[name],
            backup: gameFile + '.spotify-radio-original', stage: gameFile + '.spotify-radio-stage',
            held: gameFile + '.spotify-radio-remove'};
    });
}

async function resourceState(item) {
    if (!exists(item.gameFile)) return 'missing';
    const digest = await hash(item.gameFile);
    if (digest === item.original) return 'stock';
    return digest === item.patched ? 'patched' : 'unknown';
}

function requireClearResourceTransaction(item) {
    assert(!exists(item.stage) && !exists(item.held), 'An unfinished resource transaction needs recovery: ' + item.name);
}

function stageResource(item) {
    if (item.name === 'data.rpf') prepareName(item.gameFile, item.stage);
    else prepareWkttLogo(item.gameFile, path.join(packageRoot, 'assets', 'SpotifyRadio.rgb'), item.stage);
}

async function update(root, mods, journal, modsSource, gameArg) {
    assert(exists(journal), 'No managed Spotify Radio installation found. Use install for a clean installation.');
    checkOtherModFolders(root, mods);
    assert(!exists(path.join(mods, 'SpotifyAudioRouteRecovery.ini')),
        'Restore the pending Spotify audio route before updating.');
    const manifest = JSON.parse(fs.readFileSync(journal, 'utf8'));
    const game = fs.realpathSync(manifest.game);
    if (gameArg || readJaxeIni(root).GameDir || (isVodka(root) && vodkaGameDir(root))) {
        assert(resolveGameDir(root, gameArg).toLowerCase() === game.toLowerCase(),
            'The launcher uses a different game folder. Uninstall from this installation before installing for the new game folder.');
    }
    assert(pluginNames.some(name => manifest.mods?.[name]), 'Installation manifest does not identify Spotify Radio.');
    const target = runnerPlugin(root, mods);
    const destinationMods = viaVise(mods) ? mods : familyMods(root) ?? jaxeBinaryMods(root) ?? mods;
    const migrating = path.resolve(destinationMods).toLowerCase() !== path.resolve(mods).toLowerCase();
    if (migrating) {
        for (const name of helpers) assert(!exists(path.join(destinationMods,name)), 'A helper already exists in the destination folder: ' + name);
    }
    const relocate = migrating ? musicFolders.filter(name => exists(path.join(mods, name))).map(name => {
        const from = path.join(mods, name);
        const to = path.join(destinationMods, name);
        const occupied = exists(to);
        assert(!occupied || (fs.lstatSync(to).isDirectory() && fs.readdirSync(to).length === 0),
            'Both mods directories contain ' + name + '. Merge the libraries before repairing.');
        return {name, from, to, occupied};
    }) : [];
    const settings = 'SpotifyRadio.ini';
    const installedSettings = path.join(mods, settings);
    const targetSettings = path.join(destinationMods, settings);
    const priorNotice = radioSettings(mods, 'UI', 'TrackNotifications');
    const adjustedSettings = ['1.8.0', '1.9.0'].includes(manifest.version) && priorNotice.value === '1'
        ? editRadioSetting(priorNotice, 'UI', 'TrackNotifications', '0') : null;
    const outgoing = [...pluginNames, ...helpers, ...(migrating || adjustedSettings ? [settings] : [])]
        .filter(name => exists(path.join(mods, name)));
    const newManifest = {
        ...manifest,
        version,
        patched: {...manifest.patched},
        modsFolder: path.relative(root, destinationMods).split(path.sep).join('/'),
        mods: {...manifest.mods},
    };
    for (const name of pluginNames) delete newManifest.mods[name];
    const incoming = [target, ...helpers];
    const loader = await chooseLoader(destinationMods, modsSource, target);
    for (const name of incoming) newManifest.mods[name] = await hash(path.join(modsSource, payloadName(name)));
    if (migrating && exists(installedSettings)) {
        assert(!exists(targetSettings), 'Another SpotifyRadio.ini exists in the destination folder: ' + targetSettings);
    }
    if (!exists(targetSettings) || adjustedSettings) incoming.push(settings);
    const settingsSource = exists(installedSettings) ? installedSettings : path.join(modsSource, settings);
    newManifest.mods[settings] = adjustedSettings
        ? createHash('sha256').update(adjustedSettings).digest('hex')
        : await hash(incoming.includes(settings) ? settingsSource : targetSettings);
    requireStopped(root);
    console.log('@stage:files');
    fs.mkdirSync(destinationMods, {recursive: true});

    const staging = fs.mkdtempSync(path.join(root, '.spotify-radio-update-'));
    const moved = [];
    const repair = [];
    const stages = [];
    let cleanupAllowed = true;
    try {
        console.log('@stage:resources');
        for (const item of resourceTargets(game, manifest)) {
            requireClearResourceTransaction(item);
            const state = await resourceState(item);
            assert(state === 'stock' || state === 'patched', 'Unsupported or modified game resource: ' + item.name);
            if (state === 'patched' || exists(item.backup)) {
                assert(exists(item.backup) && await hash(item.backup) === item.original,
                    'Original backup is missing or invalid: ' + item.name);
            }
            if (state === 'stock') repair.push(item);
        }
        for (const item of repair) {
            stages.push(item.stage);
            stageResource(item);
            newManifest.patched[item.name] = await hash(item.stage);
        }
        console.log('@stage:files');
        for (const name of incoming) {
            const stagedFile = path.join(staging, name);
            if (name === settings && adjustedSettings) fs.writeFileSync(stagedFile, adjustedSettings, {flag: 'wx'});
            else fs.copyFileSync(name === settings ? settingsSource : path.join(modsSource, payloadName(name)), stagedFile);
        }
        if (loader) fs.copyFileSync(loader, path.join(staging, viceHook));
        fs.writeFileSync(path.join(staging, 'next.json'), JSON.stringify(newManifest, null, 2), {flag: 'wx'});
        requireStopped(root);
        for (const item of repair) {
            move(item.gameFile, exists(item.backup) ? item.held : item.backup, moved);
            move(item.stage, item.gameFile, moved);
        }
        for (const library of relocate) {
            if (library.occupied) move(library.to, path.join(staging, 'empty-' + library.name), moved);
            move(library.from, library.to, moved);
        }
        for (const name of outgoing) move(path.join(mods, name), path.join(staging, name + '.old'), moved);
        for (const name of incoming) move(path.join(staging, name), path.join(destinationMods, name), moved);
        if (loader && !exists(path.join(destinationMods, viceHook))) {
            move(path.join(staging, viceHook), path.join(destinationMods, viceHook), moved);
        }
        move(journal, path.join(staging, 'previous.json'), moved);
        move(path.join(staging, 'next.json'), journal, moved);
        ensureJaxeModsEnabled(root);
    } catch (error) {
        cleanupAllowed = false;
        rollback(moved);
        cleanupAllowed = true;
        throw error;
    } finally {
        if (cleanupAllowed) {
            for (const stage of stages) if (exists(stage)) fs.unlinkSync(stage);
            for (const item of repair) if (exists(item.held)) fs.unlinkSync(item.held);
            for (const library of relocate) {
                const empty = path.join(staging, 'empty-' + library.name);
                if (exists(empty)) fs.rmdirSync(empty);
            }
            for (const name of [...incoming, ...outgoing.map(name => name + '.old'), viceHook, 'next.json', 'previous.json']) {
                const file = path.join(staging, name);
                if (exists(file)) fs.unlinkSync(file);
            }
            fs.rmdirSync(staging);
        }
    }
    console.log('Updated Spotify Radio and preserved your settings and music.');
    if (adjustedSettings) console.log('Automatic track notifications are now off. Press Ctrl+Shift+I to show the current track.');
}

async function main() {
    const args = process.argv.slice(2);
    const [action, hostArg = '.', gameArg] = args;
    if (action === 'detect') {
        console.log(hostArg === "--json" ? JSON.stringify(discover()) : discover().join("\n"));
        return;
    }
    if (!action || ['--help', '-h', '/?'].includes(action)) {
        console.log([
            'Spotify Radio Bridge ' + version,
            'Usage: SpotifyRadio.cmd <command> "<launcher directory>" ["<game directory>"]',
            '  detect                           List configured and local launcher directories',
            '  install, update, uninstall       Manage the mod (close the game and launcher first)',
            '  status, diagnose                 Show paths or shareable diagnostics',
            '  source-local, source-spotify     Choose the radio source',
            '  source-youtube, source-plex      Choose an imported music library at startup',
            '  import-youtube "<launcher directory>" "<video or playlist URL>"',
            '  import-plex "<launcher directory>" "<numeric playlist ID>"',
            '  prepare-vise "<output directory>"  Download and verify the official VISE installer',
            '  output-direct, output-auto       Choose Spotify output behavior',
            '  shuffle-on, shuffle-off          Shuffle tracks when there is no playlist',
            '  music-folder "<launcher directory>" "<music directory>"  Set the local library',
            '  music-folder-default             Use the installed User Music directory',
            '  subfolders-on, subfolders-off    Include folders inside the local library',
            '  scan-audio, audio, verify-audio   Inspect, confirm or preview spatial audio',
            '  --version                        Print the package version',
        ].join('\n'));
        return;
    }
    if (action === '--version') { console.log(version); return; }
    if (action === 'prepare-vise') {
        assert(args.length <= 2, 'Usage: SpotifyRadio.cmd prepare-vise "<output directory>"');
        await prepareVise(hostArg);
        return;
    }
    assert(args.length <= 3, 'Too many arguments. Run SpotifyRadio.cmd --help.');
    assert(['install-bridge', 'install', 'update', 'audio', 'verify-audio', 'scan-audio', 'uninstall', 'status', 'diagnose',
        'source-local', 'source-spotify', 'source-youtube', 'source-plex', 'import-youtube', 'import-plex',
        'output-direct', 'output-auto', 'shuffle-on', 'shuffle-off', 'music-folder', 'music-folder-default',
        'subfolders-on', 'subfolders-off'].includes(action),
        'Unknown command. Run SpotifyRadio.cmd --help.');
    const {root, mods, journal} = installationLayout(hostArg);
    assert((hookHost(root) || hasHost(root) || hasHost(path.join(root, 'bin'))),
        'Select the VISE runner folder containing the game runtime executable. A launcher or setup alone is insufficient. Try the detect command.');

    if (action === 'install-bridge') return await installBridge(root,mods);
    if (action === 'status') {
        const installed = exists(journal);
        const manifest = installed ? JSON.parse(fs.readFileSync(journal, 'utf8')) : null;
        let game = '';
        if (installed) {
            game = manifest.game ?? '';
        } else {
            try { game = resolveGameDir(root, gameArg); } catch { game = ''; }
        }
        const ini = readJaxeIni(root);
        console.log(JSON.stringify({
            version,
            root,
            mods,
            game,
            installed,
            installedVersion: manifest?.version ?? null,
            source: installed ? radioSettings(mods).source : 'Spotify',
            viceHook: loaderPresent(mods),
            dependency: dependencyMode(mods),
            needsVise: viaVise(mods) && !loaderPresent(mods),
            missingBridge: viaVise(mods) && exists(path.join(path.dirname(mods),'vise_core.dll')) && !exists(path.join(path.dirname(mods),'ViceHook.dll')),
            launcher: viaVise(mods) ? (suspectRuntime(root) ? 'Suspect 3' : exists(path.join(root,'darner.exe')) ? 'Darner' : hookHost(root) ? 'VISE Hook' : exists(path.join(root,'Anachronic.exe')) ? 'Anachronic' : 'VISE') : isVodka(root) ? familyLabel(root) : (isJaxe(root) ? 'Jaxe' : 'LARP'),
            isJaxe: isJaxe(root),
            modsEnabled: !modsDisabled(ini) && readVodkaSettings(root)?.launch?.disableNativeMods !== true,
            filesPresent: [runnerPlugin(root, mods), ...helpers, configFile].every(name => exists(path.join(mods, name))),
            spotifyOutput: radioSettings(mods, 'AudioRouting', 'Playback').value === 'direct' ? 'Direct' : 'Auto',
            shuffle: radioSettings(mods, 'Radio', 'Shuffle').value === '1',
            musicFolder: musicDirectory(mods),
            subfolders: radioSettings(mods, 'Radio', 'IncludeSubfolders').value === '1',
        }));
        return;
    }

    if (action === 'diagnose') {
        const { collectDiagnostics } = await import('./audio-setup.mjs');
        const report = collectDiagnostics(packageRoot, root, mods, journal);
        const manifest = exists(journal) ? JSON.parse(fs.readFileSync(journal, 'utf8')) : null;
        let game = manifest?.game;
        try { game = resolveGameDir(root, gameArg); } catch {}
        const ini = readJaxeIni(root);
        const versionFile = path.join(root, 'version.txt');
        const launcher = exists(versionFile) ? fs.readFileSync(versionFile, 'utf8').trim() : '';
        report.setup = version;
        report.installation = {
            jaxe: /^\d{4}\.\d{2}\.\d{2}\.\d+$/.test(launcher) ? launcher : null,
            console: ['series x', 'series s', 'profile'].includes(ini.Console?.toLowerCase()) ? ini.Console.toLowerCase() : null,
            modsDisabled: modsDisabled(ini) || readVodkaSettings(root)?.launch?.disableNativeMods === true,
            pluginPresent: pluginNames.some(name => exists(path.join(mods, name))),
            helpersPresent: helpers.every(name => exists(path.join(mods, name))),
            selectedSource: radioSettings(mods).source,
            spotifyOutput: radioSettings(mods, 'AudioRouting', 'Playback').value === 'direct' ? 'Direct' : 'Auto',
            routeRecoveryPending: exists(path.join(mods, 'SpotifyAudioRouteRecovery.ini')),
            gameFolderChanged: !!(manifest && game && path.resolve(manifest.game).toLowerCase() !== game.toLowerCase()),
            resources: game ? await Promise.all(resourceTargets(game, manifest).map(async item =>
                ({name: item.name, state: await resourceState(item).catch(() => 'unreadable')}))) : null,
        };
        console.log(JSON.stringify(report, null, 2));
        return;
    }

    if (action === 'scan-audio') {
        const { runAudioCheck } = await import('./audio-setup.mjs');
        const probe = runAudioCheck(packageRoot, mods, '--inventory');
        if (probe.stdout) console.log(probe.stdout.trim());
        assert(probe.status === 0, probe.error?.message ?? 'Could not inspect Windows audio.');
        return;
    }

    const importing = action === 'import-youtube' || action === 'import-plex';
    if (!importing) requireStopped(root);
    const lock = path.join(root, '.spotify-radio-setup-lock');
    try { fs.mkdirSync(lock); } catch (error) {
        if (error.code !== 'EEXIST') throw error;
        throw new Error('Another Spotify Radio setup operation is active. Close setup before retrying.');
    }
    try {
        const current = installationLayout(root);
        if (importing) {
            assert(exists(current.journal), 'Install Spotify Radio first.');
            assert(gameArg, 'Specify a YouTube URL or Plex playlist ID. Run SpotifyRadio.cmd --help.');
            const source = action === 'import-youtube' ? 'YouTube' : 'Plex';
            const count = await importMusic(source, current.mods, gameArg);
            console.log('Imported ' + count + ' track(s) into ' + source + ' Radio.');
            return;
        }
        if (['install', 'update', 'uninstall'].includes(action)) {
            const game = exists(current.journal) ? fs.realpathSync(JSON.parse(fs.readFileSync(current.journal, 'utf8')).game)
                : resolveGameDir(root, gameArg);
            const resourceLock = path.join(game, '.spotify-radio-resource-lock');
            try { fs.mkdirSync(resourceLock); } catch (error) {
                if (error.code !== 'EEXIST') throw error;
                throw new Error('Another Spotify Radio setup operation is using this game folder.');
            }
            try {
                const apply = () => change(action,root,current.mods,current.journal,gameArg,game);
                if (action === 'uninstall') await apply();
                else await withDependencies(root,current.mods,apply);
            } finally {
                fs.rmdirSync(resourceLock);
            }
        } else {
            await change(action, root, current.mods, current.journal, gameArg);
        }
    } finally {
        fs.rmdirSync(lock);
    }
}

function modsDisabled(ini) {
    return ini.Mods?.toLowerCase() === 'off' || /(?:^|;)\s*JAXE_NO_MODS=1\s*(?:;|$)/i.test(ini.Extra ?? '');
}

async function change(action, root, mods, journal, gameArg, game) {
    console.log('@stage:checks');

    if (action === 'music-folder' || action === 'music-folder-default') {
        assert(exists(journal), 'Install Spotify Radio first.');
        let encoded = '';
        if (action === 'music-folder') {
            assert(gameArg && !/[\x00-\x1f]/.test(gameArg), 'Specify an existing music directory.');
            const folder = fs.realpathSync(path.resolve(gameArg));
            assert(fs.statSync(folder).isDirectory(), 'Specify an existing music directory.');
            if (folder.toLowerCase() !== path.join(mods, 'User Music').toLowerCase()) {
                encoded = Buffer.from(folder, 'utf8').toString('hex');
                assert(encoded.length < 65535, 'The path to the music directory is too long.');
            }
        }
        saveRadioSetting(mods, 'Radio', 'MusicFolderUtf8', encoded);
        console.log('Local Radio directory saved. Start the game to use it.');
        return;
    }

    const option = {
        'source-local': ['Radio', 'Source', 'Local'],
        'source-spotify': ['Radio', 'Source', 'Spotify'],
        'source-youtube': ['Radio', 'Source', 'YouTube'],
        'source-plex': ['Radio', 'Source', 'Plex'],
        'output-direct': ['AudioRouting', 'Playback', 'Direct'],
        'output-auto': ['AudioRouting', 'Playback', 'Auto'],
        'shuffle-on': ['Radio', 'Shuffle', '1'],
        'shuffle-off': ['Radio', 'Shuffle', '0'],
        'subfolders-on': ['Radio', 'IncludeSubfolders', '1'],
        'subfolders-off': ['Radio', 'IncludeSubfolders', '0'],
    }[action];
    if (option) {
        assert(exists(journal), 'Install Spotify Radio first.');
        saveRadioSetting(mods, ...option);
        console.log(option[1] + ' = ' + option[2] + '. Start the game to apply.');
        return;
    }

    if (action === 'update') {
        const modsSource = resolveModsSource();
        return update(root, mods, journal, modsSource, gameArg);
    }

    if (action === 'audio' || action === 'verify-audio') {
        assert(exists(journal), 'Install Spotify Radio first.');
        assert(!exists(path.join(mods, 'SpotifyAudioRouteRecovery.ini')),
            'Restore the pending Spotify route before choosing another one.');
        console.log('@stage:audio');
        const audioCheckExe = path.join(packageRoot, 'audio-check.exe');
        if (exists(audioCheckExe)) {
            const { runAudioCheck } = await import('./audio-setup.mjs');
            const result = runAudioCheck(packageRoot, mods, action === 'verify-audio' ? '--preview' : '--confirm');
            if (result.stdout) console.log(result.stdout.trim());
            assert(result.status === 0, result.error?.message ?? 'The Spotify audio check did not pass.');
        } else {
            const helper = path.join(mods, 'SpotifySpatialAudio.exe');
            const result = spawnSync(helper, ['--confirm-silent-route'], {windowsHide: true});
            const log = path.join(mods, 'SpotifySpatialAudio.log');
            if (exists(log)) console.log(fs.readFileSync(log, 'utf8').trim());
            assert(result.status === 0, result.error?.message ?? 'Could not confirm the Spotify output. See README.txt.');
        }
        return;
    }

    if (action === 'uninstall') {
        assert(exists(journal), 'Installation manifest missing.');
        assert(!exists(path.join(mods, 'SpotifyAudioRouteRecovery.ini')),
            'Spotify route restoration is pending. Start Spotify and allow the mod to recover its saved route first.');
        const manifest = JSON.parse(fs.readFileSync(journal, 'utf8'));
        const installedPlugin = pluginNames.find(name => manifest.mods?.[name]);
        assert(installedPlugin, 'Installation manifest does not identify Spotify Radio.');
        const installedFiles = [installedPlugin, ...helpers, 'SpotifyRadio.ini'];
        const targets = resourceTargets(game, manifest);
        const restore = [];
        for (const item of targets) {
            requireClearResourceTransaction(item);
            const state = await resourceState(item);
            assert(state === 'stock' || state === 'patched', 'Unsupported or modified game resource: ' + item.name);
            if (state === 'patched') {
                assert(exists(item.backup) && await hash(item.backup) === item.original,
                    'Original backup is missing or invalid: ' + item.name);
                restore.push(item);
            }
        }
        requireStopped(root);
        console.log('@stage:restore');
        const held = fs.mkdtempSync(path.join(root, '.spotify-radio-remove-'));
        const moved = [];
        try {
            for (const item of restore) {
                move(item.gameFile, item.held, moved);
                move(item.backup, item.gameFile, moved);
                assert(await hash(item.gameFile) === item.original, 'Restored resource failed verification.');
            }
            for (const name of [...installedFiles, ...logs]) {
                const source = path.join(mods, name);
                if (exists(source)) move(source, path.join(held, name), moved);
            }
            move(journal, path.join(held, 'install.json'), moved);
        } catch (error) {
            rollback(moved);
            throw error;
        }
        for (const item of restore) fs.unlinkSync(item.held);
        for (const item of targets) {
            if (exists(item.backup) && await hash(item.backup) === item.original) fs.unlinkSync(item.backup);
        }
        for (const name of fs.readdirSync(held)) fs.unlinkSync(path.join(held, name));
        fs.rmdirSync(held);
        console.log(manifest.runtimeOnly ? 'Removed the radio from the launcher mods directory.'
            : 'Uninstalled. Both original game resources were restored and verified.');
        return;
    }

    // Fresh install
    assert(!exists(journal), 'Spotify Radio is already installed here. Use update instead.');
    checkOtherModFolders(root, mods);
    const modsSource = resolveModsSource();
    const target = runnerPlugin(root, mods);
    const files = [target, ...helpers, configFile];
    const loader = await chooseLoader(mods, modsSource, target);
    const manifest = {version, game, modsFolder: path.relative(root, mods).split(path.sep).join('/'), patched: {}, mods: {}};
    if (viaVise(mods) || isVodka(root)) {
        assert(exists(path.join(game, 'data.rpf')), 'Select a game directory that contains data.rpf.');
        manifest.runtimeOnly = true;
    }
    const targets = resourceTargets(game, manifest);
    for (const item of targets) {
        requireClearResourceTransaction(item);
        assert(await resourceState(item) === 'stock', 'Unsupported or modified game resource: ' + item.name);
        assert(!exists(item.backup), 'An existing Spotify Radio backup needs recovery: ' + item.name);
    }
    for (const name of [...pluginNames, ...helpers, 'SpotifyAudioRouteRecovery.ini']) {
        assert(!exists(path.join(mods, name)), 'Unmanaged Spotify Radio file found: ' + name);
    }
    const moved = [], installed = [];
    try {
        console.log('@stage:resources');
        for (const item of targets) stageResource(item);
        for (const item of targets) {
            manifest.patched[item.name] = await hash(item.gameFile + '.spotify-radio-stage');
        }
        for (const name of files) manifest.mods[name] = await hash(path.join(modsSource, payloadName(name)));
        requireStopped(root);
        fs.mkdirSync(mods, {recursive: true});
        for (const item of targets) {
            move(item.gameFile, item.backup, moved);
            move(item.stage, item.gameFile, moved);
        }
        for (const name of files) {
            const destination = path.join(mods, name);
            if (name === 'SpotifyRadio.ini' && exists(destination)) continue;
            fs.copyFileSync(path.join(modsSource, payloadName(name)), destination, fs.constants.COPYFILE_EXCL);
            installed.push(destination);
        }
        const loaderPath = path.join(mods, viceHook);
        if (loader && !exists(loaderPath)) {
            fs.copyFileSync(loader, loaderPath, fs.constants.COPYFILE_EXCL);
            installed.push(loaderPath);
        }
        ensureJaxeModsEnabled(root);
        fs.writeFileSync(journal, JSON.stringify(manifest, null, 2), {flag: 'wx'});
    } catch (error) {
        for (const filename of installed) { if (exists(filename)) fs.unlinkSync(filename); }
        rollback(moved);
        throw error;
    } finally {
        for (const item of targets) {
            const stage = item.gameFile + '.spotify-radio-stage';
            if (exists(stage)) fs.unlinkSync(stage);
        }
    }
    console.log('Installed. Start the game and tune to Spotify Radio in the WKTT slot.');
}

function move(from, to, transaction) {
    assert(!exists(to), 'Destination exists: ' + to);
    fs.renameSync(from, to);
    transaction.push([from, to]);
}

function rollback(transaction) {
    for (const [from, to] of transaction.reverse()) {
        if (exists(to) && !exists(from)) fs.renameSync(to, from);
    }
}

main().catch(error => { console.error(error.message); process.exitCode = 1; });
