import assert from 'node:assert/strict';
import { diagnosticReport } from '../installer/src/audio-setup.mjs';

const report = (startup, viceHook = '') => diagnosticReport({
    startup, viceHook, snapshot: '', spatial: '', metadata: '', loader: '',
}).bridge;
const attach = '[12 535] 1.9.4 attach: resident sibling ViceHook.dll\n';
const ok = attach + 'trial entered\n[RadioTrial] Replaced WKTT at runtime\nsource processes started';
assert.equal(report(ok).stationRegistered, true);
assert.equal(report(ok).sourceStarted, true);
assert.equal(report(ok + '\n' + attach).stationRegistered, false);
assert.equal(report(attach + 'CreateProcess SpotifySpatialAudio.exe failed, Win32=2').audioHelperFailed, true);
const wait = '[RadioTrial] Registration waiting: registry=1 total=139 expected=141';
for (const suffix of ['.', ' unlocked=22 index=20.']) {
    assert.equal(report('', wait + suffix).registrationWaiting.stations, 139);
}
