import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import os from 'node:os';
import {fileURLToPath} from 'node:url';

const script = process.argv[2] ? path.resolve(process.argv[2]) : fileURLToPath(new URL('../Install.mjs', import.meta.url));
const temp = fs.mkdtempSync(path.join(os.tmpdir(), 'radio runner '));
const env = {...process.env, APPDATA: path.join(temp,'roaming'), LOCALAPPDATA: path.join(temp,'local')};
function put(file, text = '') {
    fs.mkdirSync(path.dirname(file), {recursive:true});
    fs.writeFileSync(file, text);
}
function run(...args) {
    return spawnSync(process.execPath, [script, ...args], {cwd:temp, env, encoding:'utf8'});
}
function json(...args) {
    const r = run(...args);
    assert.equal(r.status, 0, r.stderr);
    return JSON.parse(r.stdout);
}
try {
    const game = path.join(temp, 'game');
    put(path.join(game, 'data.rpf'));
    const outer = path.join(temp,'arbitrary','game'), native = path.join(outer,'native');
    put(path.join(env.LOCALAPPDATA,'AmericasLauncher','config.json'), '\uFEFF'+JSON.stringify({DarnerFolder:outer}));
    for (const name of ['darner.exe','native/darner.exe','native/darner-native.exe','native/xinput1_4.dll','native/vise_core.dll'])
        put(path.join(outer,name));
    const detected = json('detect','--json');
    assert(detected.includes(native) && !detected.includes(outer));
    for (const input of [outer, native, path.join(outer,'darner.exe')]) {
        const report = json('status',input);
        assert.equal(report.launcher,'Darner');
        assert.equal(report.mods,path.join(native,'plugins'));
        assert(report.needsVise && report.missingBridge);
    }
    put(path.join(native,'ViceHook.dll'));
    assert.equal(json('status',outer).needsVise,false);
    fs.renameSync(path.join(native,'xinput1_4.dll'),path.join(native,'xinput1_4.dll.off'));
    assert(json('status',outer).needsVise);
    put(path.join(outer,'xinput1_4.dll'));
    assert.equal(json('status',outer).root,outer);
    for (const [brand, folder, key] of [['vodka','app.skuza.vodka','larpExe'],['tequila','app.tequila.launcher','larp_exe']]) {
        const root = path.join(temp, brand + ' custom');
        const exe = path.join(root, brand + '-rdna.exe');
        const config = path.join(env.APPDATA, folder, 'launcher-config.json');
        put(config, JSON.stringify({paths:{[key]:exe,game_dir:game}}));
        for (const tag of ['launcher','setup','updater','helper','test','debug','bench','installer']) put(path.join(root, brand+'-'+tag+'.exe'));
        assert.notEqual(run('status',root).status,0);
        assert(!json('detect','--json').includes(root));
        put(exe);
        assert(json('detect','--json').includes(root));
        const info = json('status',exe);
        assert.equal(info.mods,path.join(root,'mods'));
        assert.equal(info.game,game);
        put(config,'{');
        assert.equal(json('status',root).root,root);
    }
    for (const [dir,exe] of [['Jaxe','bin/jaxe-rx6000.exe'],['Larp','larp.exe'],['Nerr','runtime/bin/larp.exe']]) {
        const root = path.join(temp,dir);
        put(path.join(root,exe));
        const info = json('status',root);
        assert.equal(info.root,dir === 'Nerr' ? path.join(root,'runtime') : root);
        if (dir === 'Jaxe') assert.equal(info.mods,path.join(root,'bin','mods'));
    }
    const mixed = path.join(temp,'custom');
    for (const file of ['jaxe.exe','victory.exe']) put(path.join(mixed,file));
    assert.notEqual(run('status',mixed).status,0);
    for (const file of ['jaxe.ps1','jaxe.ini']) put(path.join(mixed,file));
    assert.equal(json('status',mixed).launcher,'Jaxe');
    console.log('Runner detection passed');
} finally {
    fs.rmSync(temp, {recursive:true,force:true});
}
