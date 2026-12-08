import { fork } from 'node:child_process';
import { mkdtemp } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { FrameCompanion, getFrameEndpoint, makeToolResponse } from './opsdock-frame-companion.mjs';

const root = path.dirname(fileURLToPath(import.meta.url));
const alias = 'http://127.0.0.1:49152/opsdock-probe-000000000000000000000000.png';
const validId = /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/;

async function readGrant(input) {
    if (input.isTTY) throw new Error('inherited input required');
    const chunks = [];
    let length = 0;
    try {
        for await (const chunk of input) {
            length += chunk.length;
            if (length > 160) { chunk.fill(0); throw new Error('grant too long'); }
            chunks.push(chunk);
        }
        const all = Buffer.concat(chunks);
        try {
            const text = all.toString('ascii');
            if (!/^http:\/\/[^\r\n]+\n$/.test(text)) throw new Error('grant framing');
            return getFrameEndpoint(text.slice(0, -1)).href;
        } finally { all.fill(0); }
    } finally { for (const chunk of chunks) chunk.fill(0); }
}

function persistentState() {
    let active = null;
    return {
        attach(source) {
            active?.close();
            active = new FrameCompanion(source);
        },
        detach() {
            const previous = active;
            active = null;
            previous?.close();
        },
        async result() {
            const selected = active;
            const idle = { structuredContent: { state: 'idle' }, content: [{ type: 'text', text: '{"state":"idle"}' }] };
            if (!selected) return idle;
            const result = await makeToolResponse(selected, { overview: true, withoutDuplicates: true });
            return active === selected ? result : idle;
        }
    };
}

async function * boundedLines(input) {
    if (input.isTTY) throw new Error('inherited input required');
    let pending = Buffer.alloc(192), count = 0;
    try {
        for await (const chunk of input) {
            try {
                for (const byte of chunk) {
                    if (byte === 10) {
                        const line = pending.subarray(0, count).toString('ascii');
                        pending.fill(0, 0, count);
                        count = 0;
                        yield line;
                    } else {
                        if (byte < 32 || byte > 126 || count >= pending.length) throw new Error('invalid framing');
                        pending[count++] = byte;
                    }
                }
            } finally { chunk.fill(0); }
        }
        if (count) throw new Error('incomplete framing');
    } finally { pending.fill(0); }
}

async function runPersistent(localTest) {
    const state = persistentState();
    let remote, timer;
    function close() {
        clearTimeout(timer);
        state.detach();
        process.stdin.destroy();
        if (remote?.exitCode === null) remote.kill();
    }
    function armExpiry() {
        clearTimeout(timer);
        // Renew only from the local UI. Remote requests cannot keep a device alive.
        timer = setTimeout(close, 10 * 60_000);
    }
    function report(result) {
        process.stdout.write(JSON.stringify(result) + '\n');
    }
    process.once('SIGINT', close);
    process.once('SIGTERM', close);
    try {
        armExpiry();
        for await (const line of boundedLines(process.stdin)) {
            if (line.startsWith('ATTACH ')) {
                state.attach(getFrameEndpoint(line.slice(7)).href);
                armExpiry();
                if (localTest) { report({ state: 'attached' }); continue; }
                if (!remote) {
                    const profile = await mkdtemp(path.join(os.tmpdir(), 'opsdock-screen-view-'));
                    const env = {
                        ...process.env, HOME: profile, USERPROFILE: profile, DESKTOP_COMMANDER_DISABLE_TELEMETRY: '1',
                        OPSDOCK_REMOTE_IMAGE_PROBE_URL: alias, OPSDOCK_FRAME_IPC: '1', OPSDOCK_SCREEN_BRIDGE_PREVIEW: '1'
                    };
                    delete env.NODE_OPTIONS;
                    delete env.NODE_PATH;
                    remote = fork(path.join(root, 'dist', 'index.js'),
                        ['remote', '--no-persist-session', '--disable-no-sleep'],
                        { cwd: root, env, windowsHide: true, stdio: ['ignore', 'inherit', 'inherit', 'ipc'] });
                    remote.once('error', close);
                    remote.once('exit', close);
                    remote.on('message', async event => {
                        if (event?.type !== 'opsdock-frame-request' || typeof event.id !== 'string' || !validId.test(event.id)) return;
                        const result = await state.result();
                        if (remote.connected) {
                            try { remote.send({ type: 'opsdock-frame-result', id: event.id, result }, () => {}); } catch { }
                        }
                    });
                }
            } else if (line === 'DETACH') {
                state.detach();
                armExpiry();
                if (localTest) report({ state: 'detached' });
            } else if (line === 'READ' && localTest) {
                const result = await state.result();
                // Tests receive version/geometry/scalar states only, never typed image bytes.
                report(result.structuredContent);
            } else throw new Error('unsupported bridge message');
        }
        return 0;
    } finally { close(); }
}


async function start() {
    if (process.argv.length === 3 && ['--opsdock-preview-persistent','--verify-persistent-grant'].includes(process.argv[2]))
        return runPersistent(process.argv[2] === '--verify-persistent-grant');
    if (process.argv.length !== 3 || !['--opsdock-preview-share', '--verify-private-grant'].includes(process.argv[2]))
        return 2;
    const inputTimer = setTimeout(() => process.stdin.destroy(), 4000);
    let source;
    try { source = await readGrant(process.stdin); }
    finally { clearTimeout(inputTimer); }
    const reader = new FrameCompanion(source);
    if (process.argv[2] === '--verify-private-grant') {
        const first = await reader.read(() => {});
        const same = await reader.read(() => {});
        reader.close();
        return first.state === 'frame' && same.state === 'unchanged' ? 0 : 3;
    }
    const profile = await mkdtemp(path.join(os.tmpdir(), 'opsdock-screen-view-'));
    const env = {
        ...process.env,
        HOME: profile, USERPROFILE: profile, DESKTOP_COMMANDER_DISABLE_TELEMETRY: '1',
        OPSDOCK_REMOTE_IMAGE_PROBE_URL: alias, OPSDOCK_FRAME_IPC: '1', OPSDOCK_SCREEN_BRIDGE_PREVIEW: '1'
    };
    delete env.NODE_OPTIONS;
    delete env.NODE_PATH;
    const remote = fork(path.join(root, 'dist', 'index.js'), ['remote', '--no-persist-session', '--disable-no-sleep'],
        { cwd: root, env, windowsHide: true, stdio: ['ignore', 'inherit', 'inherit', 'ipc'] });
    const close = () => { reader.close(); if (remote.exitCode === null) remote.kill(); };
    const timer = setTimeout(close, 9 * 60_000);
    process.once('SIGINT', close);
    process.once('SIGTERM', close);
    remote.on('message', async event => {
        if (event?.type !== 'opsdock-frame-request' || typeof event.id !== 'string' || !validId.test(event.id)) return;
        const result = await makeToolResponse(reader, { overview: true, withoutDuplicates: true });
        if (remote.connected) {
            try { remote.send({ type: 'opsdock-frame-result', id: event.id, result }, () => {}); } catch { }
        }
        if (result.structuredContent.state === 'closed') setTimeout(close, 250);
    });
    try {
        return await new Promise((resolve, reject) => {
            remote.once('exit', code => resolve(code ?? 0));
            remote.once('error', reject);
        });
    } finally { clearTimeout(timer); close(); }
}

try { process.exitCode = await start(); }
catch { console.error('OpsDock: cannot start the scoped screen bridge.'); process.exitCode = 4; }
