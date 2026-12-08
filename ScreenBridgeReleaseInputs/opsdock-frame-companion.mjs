import { createInterface } from 'node:readline';
import { pathToFileURL } from 'node:url';

const allowed = /^http:\/\/127\.0\.0\.1:([1-9][0-9]{0,4})\/view-[a-f0-9]{48}\/$/;
const maxBytes = 8 * 1024 * 1024;
const maxPixels = 3_900_000;
const magic = Buffer.from('89504e470d0a1a0a', 'hex');

export function getFrameEndpoint(base) {
    if (typeof base !== 'string') throw new Error('Invalid capture grant');
    const parts = allowed.exec(base);
    if (!parts || Number(parts[1]) > 65535) throw new Error('Invalid capture grant');
    const url = new URL(base);
    if (url.href !== base) throw new Error('Noncanonical capture grant');
    return url;
}

function readPositive(value) {
    if (typeof value !== 'string' || !/^[1-9][0-9]{0,18}$/.test(value)) throw new Error('Bad version');
    const version = BigInt(value);
    if (version >= 9223372036854775807n) throw new Error('Bad version');
    return version;
}

function readRegion(value) {
    if (typeof value !== 'string' || !/^\d{1,7}(,\d{1,7}){5}$/.test(value)) throw new Error('Bad region');
    const [x, y, width, height, sourceWidth, sourceHeight] = value.split(',').map(Number);
    if (!width || !height || !sourceWidth || !sourceHeight || x + width > sourceWidth ||
        y + height > sourceHeight || width * height > maxPixels) throw new Error('Bad region');
    return { x, y, width, height, sourceWidth, sourceHeight };
}

async function boundedBody(response) {
    const n = Number(response.headers.get('content-length'));
    if (!Number.isSafeInteger(n) || n < 33 || n > maxBytes || !response.body)
        throw new Error('Bad frame length');
    const stream = response.body.getReader();
    const result = Buffer.alloc(n);
    let offset = 0, success = false;
    try {
        for (;;) {
            const { value, done } = await stream.read();
            if (done) break;
            try {
                if (offset + value.length > n) throw new Error('Frame exceeded declared size');
                result.set(value, offset);
                offset += value.length;
            } finally { value.fill(0); }
        }
        if (offset !== n || !result.subarray(0, 8).equals(magic) ||
            result.readUInt32BE(8) !== 13 || result.subarray(12, 16).toString('ascii') !== 'IHDR')
            throw new Error('Bad PNG header');
        success = true;
        return result;
    } finally {
        if (!success) {
            result.fill(0);
            try { await stream.cancel(); } catch { }
        }
        stream.releaseLock();
    }
}

export class FrameCompanion {
    #base;
    #version = 0n;
    #closed = false;
    #busy = false;
    constructor(base) { this.#base = getFrameEndpoint(base); }
    close() { this.#closed = true; }
    async read(consumer, signal, overview = false, withoutDuplicates = false) {
        if (this.#closed) return { state: 'closed' };
        if (this.#busy) return { state: 'busy' };
        this.#busy = true;
        const requested = overview ? 0n : this.#version;
        let pixels, response;
        const timeout = AbortSignal.timeout(2500);
        const requestSignal = signal ? AbortSignal.any([signal, timeout]) : timeout;
        try {
            response = await fetch(new URL(requested.toString() + '.png', this.#base), {
                redirect: 'error', signal: requestSignal, cache: 'no-store'
            });
            if (response.status === 204) return { state: 'unchanged' };
            if (response.status === 410) { this.close(); return { state: 'closed' }; }
            if (response.status !== 200 || response.headers.get('content-type') !== 'image/png')
                throw new Error('Bad frame response');
            const version = readPositive(response.headers.get('x-opsdock-frame'));
            if (version < this.#version || (!overview && version === this.#version)) throw new Error('Non-increasing version');
            if (withoutDuplicates && version === this.#version) return { state: 'unchanged' };
            const region = readRegion(response.headers.get('x-opsdock-region'));
            const crop = Boolean(region.x || region.y || region.width !== region.sourceWidth || region.height !== region.sourceHeight);
            if (requested === 0n && crop) throw new Error('Overview must be a complete image');
            pixels = await boundedBody(response);
            if (pixels.readUInt32BE(16) !== region.width || pixels.readUInt32BE(20) !== region.height)
                throw new Error('PNG and region dimensions disagree');
            if (this.#closed || requestSignal.aborted) { this.close(); return { state: 'closed' }; }
            const result = { state: 'frame', version: version.toString(), baseVersion: crop ? requested.toString() : null, ...region };
            await consumer(pixels, result);
            this.#version = version;
            return result;
        } catch {
            this.close();
            return { state: 'closed' };
        } finally {
            if (pixels) pixels.fill(0);
            if (response?.body && !response.body.locked && !response.bodyUsed)
                try { await response.body.cancel(); } catch { }
            this.#busy = false;
        }
    }
}

export async function makeToolResponse(bridge, { overview = false, withoutDuplicates = false, signal } = {}) {
    let output;
    const metadata = await bridge.read((data, result) => {
        output = {
            structuredContent: result,
            content: [
                { type: 'text', text: JSON.stringify(result) },
                { type: 'image', mimeType: 'image/png', data: data.toString('base64') }
            ]
        };
    }, signal, overview, withoutDuplicates);
    return output ?? { structuredContent: metadata, content: [{ type: 'text', text: JSON.stringify(metadata) }] };
}


async function checkProtocol() {
    // Diagnostic child only. Stdout can contain status/metadata, never a capability or PNG.
    const input = createInterface({ input: process.stdin, crlfDelay: Infinity, terminal: false });
    const output = value => process.stdout.write(JSON.stringify(value) + '\n');
    let bridge;
    for await (const line of input) {
        if (line.length > 200) break;
        if (!bridge) {
            bridge = new FrameCompanion(line);
            output({ state: 'ready' });
        } else if (line === 'READ') {
            output(await bridge.read(() => {}));
        } else break;
    }
    bridge?.close();
    input.close();
}
if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
    if (process.argv.length !== 3 || process.argv[2] !== '--verify-inherited-grant') process.exitCode = 2;
    else await checkProtocol().catch(() => { process.exitCode = 3; });
}
