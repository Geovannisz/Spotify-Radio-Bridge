import { spawn } from 'node:child_process';
import fs from 'node:fs/promises';
import { createWriteStream } from 'node:fs';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { Readable, Transform } from 'node:stream';
import { pipeline } from 'node:stream/promises';

const playable = new Set(['.mp3', '.wav', '.flac', '.m4a', '.mp4']);
const maxTracks = 100;
const maxBytes = 100 * 1024 * 1024;

function run(program, args, cwd) {
    return new Promise((resolve, reject) => {
        const child = spawn(program, args, {cwd, windowsHide: true, stdio: 'ignore', timeout: 15 * 60 * 1000});
        child.once('error', () => reject(new Error('Could not run ' + path.basename(program) + '. Check that it is installed.')));
        child.once('exit', code => code === 0 ? resolve()
            : reject(new Error(path.basename(program) + ' failed (exit ' + code + '). Check the source and tool installation.')));
    });
}

async function youtube(address, staging) {
    const url = new URL(address);
    if (url.protocol !== 'https:' || url.username || url.password || url.port ||
        !['youtube.com', 'www.youtube.com', 'music.youtube.com', 'm.youtube.com', 'youtu.be'].includes(url.hostname)) {
        throw new Error('Enter a public HTTPS YouTube video or playlist URL.');
    }
    const ffmpeg = process.env.SPOTIFY_RADIO_FFMPEG;
    await run(process.env.SPOTIFY_RADIO_YTDLP || 'yt-dlp.exe', [
        '--ignore-config', '--no-progress', '--no-overwrites', '--restrict-filenames', '--playlist-end', String(maxTracks),
        ...(ffmpeg ? ['--ffmpeg-location', ffmpeg] : []),
        '--concurrent-fragments', '4', '--max-filesize', '100M', '--extract-audio', '--audio-format', 'm4a',
        '--embed-metadata', '--output', '%(playlist_index)03d-%(title).70B-[%(id)s].%(ext)s', '--', url.href,
    ], staging);
    return (await fs.readdir(staging, {withFileTypes: true}))
        .filter(entry => entry.isFile() && playable.has(path.extname(entry.name).toLowerCase()))
        .map(entry => entry.name).sort();
}

function safeName(text) {
    return String(text).replace(/[<>:"/\\|?*\u0000-\u001f]/g, '_').slice(0, 62).trim().replace(/[. ]+$/, '');
}

async function plex(playlistId, staging) {
    if (!/^\d{1,15}$/.test(playlistId)) throw new Error('Enter the numeric ID of a Plex music playlist.');
    const rawServer = process.env.SPOTIFY_RADIO_PLEX_URL;
    const token = process.env.SPOTIFY_RADIO_PLEX_TOKEN;
    if (!rawServer || !token) throw new Error('Set SPOTIFY_RADIO_PLEX_URL and SPOTIFY_RADIO_PLEX_TOKEN before importing.');
    const server = new URL(rawServer);
    if (!['https:', 'http:'].includes(server.protocol) || server.username || server.password ||
        server.pathname !== '/' || server.search || server.hash)
        throw new Error('Use the Plex server origin, including its port, without a path or credentials.');
    const get = async (route, accept, timeout) => {
        const url = new URL(route, server);
        if (url.origin !== server.origin) throw new Error('Plex returned a media path outside the configured server.');
        let response;
        try {
            response = await fetch(url, {
                redirect: 'error', signal: AbortSignal.timeout(timeout),
                headers: {'X-Plex-Token': token, 'X-Plex-Client-Identifier': 'jaxe-radio-desktop', Accept: accept},
            });
        } catch {
            throw new Error('Could not connect to the configured Plex server.');
        }
        if (!response.ok) throw new Error('Plex returned HTTP ' + response.status + '.');
        return response;
    };
    const response = await get('/playlists/' + playlistId + '/items?X-Plex-Container-Size=' + maxTracks,
        'application/json', 20000);
    const chunks = [];
    let bytes = 0;
    for await (const chunk of response.body) {
        bytes += chunk.length;
        if (bytes > 4 * 1024 * 1024) throw new Error('The Plex playlist response is too large.');
        chunks.push(chunk);
    }
    const document = JSON.parse(Buffer.concat(chunks).toString('utf8'));
    const entries = document.MediaContainer?.Metadata;
    if (!Array.isArray(entries)) throw new Error('Plex did not return a music playlist.');
    const names = [];
    for (const entry of entries.slice(0, maxTracks)) {
        if (entry.type !== 'track') continue;
        const part = entry.Media?.[0]?.Part?.[0];
        if (!part || !/^\/library\/parts\/\d+\/[\w./%-]+$/.test(part.key) || Number(part.size) > maxBytes) continue;
        const index = String(names.length + 1).padStart(3, '0');
        const label = index + ' - ' + (safeName(entry.title || 'Track') || 'Track');
        const extension = path.extname(part.file || part.key).toLowerCase();
        const supported = playable.has(extension);
        const name = label + (supported ? extension : '.m4a');
        const input = path.join(staging, supported ? name : index + '.media');
        const audio = await get(part.key, 'application/octet-stream', 120000);
        let length = 0;
        const limit = new Transform({
            transform(chunk, encoding, callback) {
                length += chunk.length;
                callback(length > maxBytes ? new Error('A Plex track exceeded the 100 MB limit.') : null, chunk);
            },
        });
        await pipeline(Readable.fromWeb(audio.body), limit, createWriteStream(input, {flags: 'wx'}));
        if (!supported) {
            await run(process.env.SPOTIFY_RADIO_FFMPEG || 'ffmpeg.exe', [
                '-nostdin', '-v', 'error', '-i', input, '-map', '0:a:0', '-vn', '-c:a', 'aac', '-b:a', '192k',
                '-metadata', 'title=' + String(entry.title ?? ''), '-metadata', 'artist=' + String(entry.grandparentTitle ?? ''),
                path.join(staging, name),
            ], staging);
        }
        names.push(name);
    }
    return names;
}

export async function importMusic(source, mods, argument) {
    const destination = path.join(mods, 'Music Sources', source);
    await fs.mkdir(destination, {recursive: true});
    const lock = path.join(destination, '.import-lock');
    await fs.mkdir(lock).catch(error => {
        if (error.code === 'EEXIST') throw new Error('This source already has an import running.');
        throw error;
    });
    try {
        const names = source === 'YouTube' ? await youtube(argument, lock) : await plex(argument, lock);
        if (!names.length) throw new Error('No playable tracks were found.');
        const generation = randomUUID().slice(0, 8);
        const playlist = [];
        for (const name of names) {
            const published = generation + '-' + name;
            await fs.rename(path.join(lock, name), path.join(destination, published));
            playlist.push(published);
        }
        const temporary = path.join(lock, 'playlist.m3u8');
        await fs.writeFile(temporary, '#EXTM3U\n' + playlist.join('\n') + '\n');
        await fs.rename(temporary, path.join(destination, 'playlist.m3u8'));
        for (const item of await fs.readdir(destination, {withFileTypes: true})) {
            if (item.isFile() && /^[0-9a-f]{8}-/.test(item.name) && !playlist.includes(item.name)) {
                await fs.unlink(path.join(destination, item.name)).catch(() => {});
            }
        }
        return names.length;
    } finally {
        await fs.rm(lock, {recursive: true, force: true});
    }
}
