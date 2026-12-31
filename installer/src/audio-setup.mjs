import fs from 'node:fs';
import path from 'node:path';
import { spawnSync } from 'node:child_process';

export function runAudioCheck(packageRoot, mods, option) {
    return spawnSync(path.join(packageRoot, 'audio-check.exe'), [option, path.join(mods, 'SpotifyRadio.ini')], {
        windowsHide: true, encoding: 'utf8', timeout: 20000, maxBuffer: 64 * 1024,
    });
}

function readLog(file, fromStart = false) {
    let descriptor;
    try {
        descriptor = fs.openSync(file, 'r');
        const size = fs.fstatSync(descriptor).size;
        const buffer = Buffer.alloc(Math.min(size, 96 * 1024));
        const read = fs.readSync(descriptor, buffer, 0, buffer.length, fromStart ? 0 : size - buffer.length);
        return buffer.subarray(0, read).toString('utf8');
    } catch {
        return '';
    } finally {
        if (descriptor !== undefined) fs.closeSync(descriptor);
    }
}

export function diagnosticReport({snapshot, spatial, metadata, viceHook, startup = '', loader, installed, viceHookPresent}) {
    // The startup log appends across sessions. Ignore earlier successes.
    const lastAttach = startup.lastIndexOf(' attach: ');
    const current = lastAttach < 0 ? '' : startup.slice(lastAttach);
    if (current) viceHook = current + '\n' + viceHook;
    const matches = (text, pattern) => [...text.matchAll(pattern)].length;
    const queue = [...spatial.matchAll(/^\[diag [^\r\n]*?queueEmpty=(\d+) maxQueued=\d+ queueFull=(\d+) oversized=\d+ droppedFrames=(\d+)[^\r\n]*?maxLoopUs=(\d+)\b/gm)].at(-1);
    const route = /^Route spotify=([01]) devices=([0-9]{1,4}) alternatives=([0-9]{1,4}) spotifyOnSink=([01]) otherSpotify=([01])$/m.exec(snapshot);
    const check = /^AudioCheck status=([0-9]{1,3}) hr=([0-9a-f]{8}) played=([0-9]{1,16})$/mi.exec(snapshot);
    const playback = [...spatial.matchAll(/^Spotify WASAPI -> XAudio2: hr=([0-9a-f]{8}) capture=([0-9]{1,12}) output=([0-9]{1,12})(?= |\r?$)/gmi)].at(-1);
    const input = [...spatial.matchAll(/^\[diag\] input_rms_dbfs=(-?[0-9]+\.[0-9]+) input_peak_dbfs=(-?[0-9]+\.[0-9]+) signal=(silent|low|normal)\r?$/gm)].at(-1);
    const loaderErrors = [...loader.matchAll(/SpotifyRadioTrial[^\r\n]{0,100}(?:Windows error|code[=: ]+)\s*([0-9]{1,5})(?![0-9])/gi)]
        .slice(-12).map(result => Number(result[1]));
    const build = /\[RadioTrial\] Game build observed=(\d+) expected=(\d+)\./.exec(viceHook);
    const waiting = /\[RadioTrial\] Registration waiting: registry=([01]) total=(\d+) expected=(\d+)(?: unlocked=\d+ index=\d+)?\./.exec(viceHook);
    return {
        format: 'spotify-radio-setup-diagnostics/2',
        managedInstallation: installed,
        viceHookPresent,
        audio: {
            scanStatus: check ? Number(check[1]) : null,
            scanHresult: check ? check[2] : null,
            spotifyRunning: route ? route[1] === '1' : null,
            outputDevices: route ? Number(route[2]) : null,
            alternativeDevices: route ? Number(route[3]) : null,
            spotifyOnConfirmedOutput: route ? route[4] === '1' : null,
            spotifyOnOtherOutput: route ? route[5] === '1' : null,
            runtimeActive: spatial.includes('Spatial Spotify active: verified alternate source'),
            runtimeDirect: spatial.lastIndexOf('Direct Spotify playback:') > spatial.lastIndexOf('Spatial Spotify playback:'),
            runtimeUnverifiedOutput: spatial.includes('no verified silent output'),
            runtimeWaitingForSpotify: spatial.includes('Waiting for an exclusive Spotify session'),
            routeAbortCount: matches(spatial, /\[diag\] route_abort /g),
            captureFailures: matches(spatial, /WASAPI GetBuffer failed/g),
            lastQueueInterval: queue ? {
                empty: Number(queue[1]), full: Number(queue[2]),
                droppedFrames: Number(queue[3]), maxLoopUs: Number(queue[4]),
            } : null,
            lastInputRmsDbfs: input ? Number(input[1]) : null,
            lastInputPeakDbfs: input ? Number(input[2]) : null,
            lastInputSignal: input ? input[3] : null,
            lastCaptureHresult: playback ? playback[1] : null,
            lastCapturedPackets: playback ? Number(playback[2]) : null,
            lastSubmittedPackets: playback ? Number(playback[3]) : null,
        },
        bridge: {
            scriptEntered: current.includes('trial entered'),
            sourceStarted: current.includes('source processes started'),
            pluginLoaded: !!current || /mod loaded mod_name=z?SpotifyRadioTrial\b|Mod z?SpotifyRadioTrial loaded\b/i.test(loader),
            stationRegistered: viceHook.includes('[RadioTrial] Replaced WKTT at runtime'),
            signatureRejected: viceHook.includes('[RadioTrial] Build/signature check failed'),
            vehicleOrReceiverRejected: viceHook.includes('Camera, vehicle or receiver check failed'),
            registrationRefused: viceHook.includes('[RadioTrial] Registration refused'),
            registrationWaiting: waiting ? {registryReady: waiting[1] === '1', stations: Number(waiting[2]),
                expectedStations: Number(waiting[3])} : null,
            observedGameBuild: build ? Number(build[1]) : null,
            expectedGameBuild: build ? Number(build[2]) : null,
            audioHelperFailed: /Could not launch spatial audio helper|CreateProcess SpotifySpatialAudio\.exe failed/.test(viceHook),
            personalReceiverObserved: viceHook.includes('Personal radio receiver active.'),
            carriedReceiverObserved: viceHook.includes('Carried radio receiver active.'),
            placedReceiverObserved: viceHook.includes('Placed radio receiver in range.'),
            localRadioReady: spatial.includes('Local Radio ready:'),
            localRadioEmpty: spatial.includes('Local Radio: put MP3'),
            localDecoderUnavailable: spatial.includes('Windows Media Foundation could not start'),
            connected: metadata.includes('Connected to Jaxe/LARP native radio station.') ||
                       metadata.includes('Connected to LARP native radio station.'),
            spotifyStarted: metadata.includes('Started Spotify Desktop for the selected station.'),
            autoplayAccepted: metadata.includes('Spotify station autoplay accepted.'),
            autoplayTimedOut: metadata.includes('Spotify station autoplay timed out;'),
            layoutRejected: metadata.includes('Bridge rejected:'),
            publishedChanges: matches(metadata, /GSMTC published seq=[0-9]+/g),
            nativeTitleAccepted: viceHook.includes('Native title accepted GSMTC text'),
            nativeArtistAccepted: viceHook.includes('Native artist accepted GSMTC text'),
            spotifyLoaderErrors: loaderErrors,
        },
    };
}

export function collectDiagnostics(packageRoot, root, mods, journal) {
    const snapshot = runAudioCheck(packageRoot, mods, '--inventory');
    const playLog = path.join(root, 'logs', 'play.log');
    const jaxeLog = path.join(root, 'logs', 'jaxe.log');
    const logFolder = path.join(root, 'logs');
    const recent = fs.existsSync(logFolder) ? fs.readdirSync(logFolder)
        .filter(name => /^run-\d{8}-\d{6}\.log\.err$/.test(name)).sort().at(-1) : null;
    const loaderPath = recent ? path.join(logFolder, recent) : fs.existsSync(playLog) ? playLog : jaxeLog;
    const stamp = recent?.match(/^run-(\d{4})(\d{2})(\d{2})-(\d{2})(\d{2})(\d{2})/);
    const launchTime = stamp ? new Date(+stamp[1], +stamp[2] - 1, +stamp[3], +stamp[4], +stamp[5], +stamp[6]).getTime() : 0;
    const modified = file => fs.statSync(file, {throwIfNoEntry: false})?.mtimeMs ?? 0;
    const fromCurrentRun = file => modified(file) >= launchTime ? readLog(file) : '';
    // Jaxe may load the root ViceHook first when Kerosene is enabled.
    const viceLogs = [...new Set([mods, path.join(root, 'mods'), path.join(root, 'bin', 'mods')])]
        .map(dir => path.join(dir, 'ViceHook.log'))
        .map(file => ({file, modified: modified(file)}))
        .sort((a, b) => b.modified - a.modified);
    return diagnosticReport({
        snapshot: snapshot.stdout ?? '',
        startup: fromCurrentRun(path.join(mods, 'SpotifyRadioStartup.log')),
        spatial: fromCurrentRun(path.join(mods, 'SpotifySpatialAudio.log')),
        metadata: fromCurrentRun(path.join(mods, 'SpotifyRadioDesktop.log')),
        viceHook: viceLogs[0].modified >= launchTime ? readLog(viceLogs[0].file, true) : '',
        loader: readLog(loaderPath, true),
        installed: fs.existsSync(journal),
        viceHookPresent: fs.existsSync(path.join(path.basename(mods) === 'plugins' ? path.dirname(mods) : mods, 'ViceHook.dll')),
    });
}
