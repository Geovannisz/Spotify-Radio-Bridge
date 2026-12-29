import {spawnSync} from 'node:child_process';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import os from 'node:os';
import {fileURLToPath} from 'node:url';

const script = path.resolve(process.argv[2] ?? fileURLToPath(new URL('../Install.mjs', import.meta.url)));
const home = fs.mkdtempSync(path.join(os.tmpdir(), 'radio-vise-'));
function put(file, data='control') {
    fs.mkdirSync(path.dirname(file), {recursive:true});
    fs.writeFileSync(file, data);
}
function run(args, ok=true) {
    const result = spawnSync(process.execPath, [script, ...args], {encoding:'utf8',cwd:home});
    assert.equal(result.status === 0, ok, args.join(' ') + ' ' + result.stderr);
    return result.stdout;
}
try {
    const game = path.join(home,'game');
    put(path.join(game,'data.rpf'));
    const masks = fs.readFileSync(path.join(path.dirname(script),'RunnerPatterns.txt'),'utf8')
        .split(/\r?\n/).filter(p=>p && !/^[#!]/.test(p));
    assert.equal(masks.length,74);
    assert(masks.every(m => /^[a-z0-9 *-]+\.exe$/.test(m)));
    for (const name of ['tequila-native.exe','larp-baker.exe','darner-native.exe','VIctory-Bogdy-Launcher.exe','larp-convert.exe']) {
        const selected = path.join(home,'excluded',name);
        put(selected);
        run(['status',selected],false);
    }
    for (const mask of masks) {
        const name = mask.replace('*','-sample');
        const dir = path.join(home,'names');
        const exe = path.join(dir,name);
        put(exe);
        const status = JSON.parse(run(['status',exe]));
        assert.equal(status.root,dir);
        if (!/^(jaxe|vodka|tequila)/i.test(name)) assert.equal(status.needsVise,true,name);
        fs.unlinkSync(exe);
    }
    console.log(masks.length,'patterns accepted');
    for (const dll of ['darner_native.dll','suspect_native.dll']) {
        const outer = path.join(home,'Suspect3-'+dll), native = path.join(outer,'native');
        put(path.join(outer,'suspect-native.exe'));
        put(path.join(native,dll));
        for (const selected of [outer,native,path.join(outer,'suspect-native.exe')]) {
            const result = JSON.parse(run(['status',selected]));
            assert.equal(result.mods,path.join(native,'plugins'));
            assert.equal(result.launcher,'Suspect 3');
        }
    }
    const continued = path.join(home,'continued');
    const runtime = 'vodka-continued.exe';
    put(path.join(continued,runtime));
    run(['install',continued,game]);
    fs.appendFileSync(path.join(continued,'mods','SpotifyRadio.ini'),'\n; preserved\n');
    fs.mkdirSync(path.join(continued,'bin'));
    fs.renameSync(path.join(continued,runtime),path.join(continued,'bin',runtime));
    run(['update',continued]);
    const moved = JSON.parse(run(['status',continued]));
    assert.equal(moved.launcher,'VODKA Continued');
    assert.equal(moved.mods,path.join(continued,'bin','mods'));
    assert(moved.filesPresent);
    assert(fs.existsSync(path.join(moved.mods,'zSpotifyRadioTrial.dll')));
    assert(fs.readFileSync(path.join(moved.mods,'SpotifyRadio.ini'),'utf8').includes('; preserved'));
    assert(!fs.existsSync(path.join(continued,'mods','zSpotifyRadioTrial.dll')));
    run(['uninstall',continued]);
    for (const [name,sub,marker] of [['Anachronic.exe','bin','hustler.exe'],['kelvaroq.exe','VISE-Hook','vise_kelvaroq_hook.dll'],['game_scarlett_master.exe','','larp_native.dll']]) {
        const dir = path.join(home,'case-'+name);
        put(path.join(dir,name));
        for (const file of [marker,'ViceHook.dll','vise_core.dll']) put(path.join(dir,sub,file));
        assert.equal(JSON.parse(run(['status',path.join(dir,name)])).mods,path.join(dir,sub,'plugins'));
        run(['install',dir,game]);
        run(['uninstall',dir]);
    }
    const root = path.join(home,'custom runner'), bin = path.join(root,'bin');
    const exe = path.join(bin,'darner-amd.exe');
    const plugins = path.join(bin,'plugins');
    const asi = path.join(plugins,'zSpotifyRadioTrial.asi');
    put(exe);
    assert.equal(JSON.parse(run(['status',root])).dependency,'bundle');
    put(path.join(bin,'xinput1_4.dll.off'));
    assert.equal(JSON.parse(run(['status',root])).dependency,'manual');
    run(['install',root,game],false);
    fs.unlinkSync(path.join(bin,'xinput1_4.dll.off'));
    assert(!fs.existsSync(asi));
    for (const name of ['ViceHook.dll','vise_core.dll','plugins/control.asi']) put(path.join(bin,name));
    run(['install',exe,game]);
    assert(fs.existsSync(asi));
    assert(!fs.existsSync(path.join(plugins,'ViceHook.dll')));
    assert(!fs.existsSync(path.join(root,'mods')));
    const ini = path.join(plugins,'SpotifyRadio.ini');
    fs.appendFileSync(ini,'\n; keep me\n');
    run(['update',plugins]);
    assert(fs.readFileSync(ini,'utf8').includes('; keep me'));
    assert(JSON.parse(run(['status',bin])).filesPresent);
    run(['uninstall',bin]);
    assert(!fs.existsSync(asi));
    for (const name of ['ViceHook.dll','vise_core.dll','plugins/control.asi']) assert.equal(fs.readFileSync(path.join(bin,name),'utf8'),'control');
    assert.deepEqual(fs.readdirSync(game),['data.rpf']);
    assert.equal(fs.readFileSync(path.join(game,'data.rpf'),'utf8'),'control');
    fs.renameSync(exe,path.join(bin,'custom.exe'));
    assert.equal(JSON.parse(run(['status',bin])).mods,plugins);
    put(path.join(bin,'second.exe'));
    run(['status',bin],false);
    console.log('VISE install/update/uninstall, provider, game files and ambiguity passed');
} finally {
    fs.rmSync(home,{recursive:true,force:true});
}
