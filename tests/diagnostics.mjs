import assert from 'node:assert/strict';
import { diagnosticReport } from '../installer/src/audio-setup.mjs';

const report = (startup, viceHook = '') => diagnosticReport({
    startup, viceHook, snapshot: '', spatial: '', metadata: '', loader: '',
}).bridge;
const attach = '[12 535] 1.9.7 attach: resident sibling ViceHook.dll\n';
const ok = attach + 'trial entered\n[RadioTrial] Replaced WKTT at runtime\nsource processes started';
assert.equal(report(ok).stationRegistered, true);
assert.equal(report(ok).sourceStarted, true);
assert.equal(report(ok + '\n' + attach).stationRegistered, false);
assert.equal(report(attach + 'CreateProcess SpotifySpatialAudio.exe failed, Win32=2').audioHelperFailed, true);
const wait = '[RadioTrial] Registration waiting: registry=1 total=139 expected=141';
for (const suffix of ['.', ' unlocked=22 index=20.']) {
    assert.equal(report('', wait + suffix).registrationWaiting.stations, 139);
}

const lastQueue = spatial => diagnosticReport({
    spatial, snapshot: '', metadata: '', viceHook: '', loader: '',
}).audio.lastQueueInterval;
assert.equal(lastQueue(''), null);
const interval = '[diag 03:43:49.224 +5025 ms] packets=470 queueEmpty=87 maxQueued=3 queueFull=13 oversized=0 droppedFrames=5733 intentionalQuiet=0 maxLoopUs=89104';
assert.deepEqual(lastQueue(interval + '\n' + interval.replace('Empty=87', 'Empty=0')),
    {empty: 0, full: 13, droppedFrames: 5733, maxLoopUs: 89104});

const direct = 'Direct Spotify playback: fallback';
const resumed = 'Spatial Spotify playback: isolated session detected again.';
const isDirect = spatial => diagnosticReport({snapshot:'', loader:'', spatial, metadata:'', viceHook:'', startup:''}).audio.runtimeDirect;
assert.equal(isDirect(direct + '\n' + resumed), false);
assert.equal(isDirect(resumed + '\n' + direct), true);
