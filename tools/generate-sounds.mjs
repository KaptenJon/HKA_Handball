import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import crypto from 'node:crypto';

// Original, deterministic physical sound models. No recordings or external packages.
const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const output = path.join(root, 'HKA_Handball', 'Resources', 'Raw', 'Sounds');
const rate = 32000;
const specs = {
    click: { duration: 0.14, peak: 0.25, seed: 17, wrapper: 'Click' },
    pass: { duration: 0.28, peak: 0.34, seed: 29, wrapper: 'Pass' },
    shoot: { duration: 0.34, peak: 0.46, seed: 43, wrapper: 'Shoot' },
    save: { duration: 0.38, peak: 0.46, seed: 53, wrapper: 'Save' },
    interception: { duration: 0.29, peak: 0.36, seed: 61, wrapper: 'Interception' },
    goal: { duration: 1.23, peak: 0.55, seed: 71, wrapper: 'Goal' },
    whistle: { duration: 0.43, peak: 0.57, seed: 101, wrapper: 'Whistle' },
    halftime: { duration: 0.66, peak: 0.56, seed: 107, wrapper: 'HalfTime' },
    fulltime: { duration: 0.96, peak: 0.57, seed: 113, wrapper: 'FullTime' },
    crowd: { duration: 1.64, peak: 0.43, seed: 137, wrapper: 'Crowd' },
};

function random(seed) {
    return () => {
        seed |= 0;
        seed = seed + 0x6D2B79F5 | 0;
        let n = Math.imul(seed ^ seed >>> 15, 1 | seed);
        n = n + Math.imul(n ^ n >>> 7, 61 | n) ^ n;
        return ((n ^ n >>> 14) >>> 0) / 4294967296;
    };
}

function noise(length, rng, cutoff = 6500) {
    const result = new Float64Array(length);
    const alpha = 1 - Math.exp(-2 * Math.PI * cutoff / rate);
    let low = 0;
    let dc = 0;
    for (let i = 0; i < length; i++) {
        low += alpha * ((rng() * 2 - 1) - low);
        dc += 0.004 * (low - dc);
        result[i] = low - dc;
    }
    return result;
}

function add(target, source, seconds, gain = 1) {
    const start = Math.round(seconds * rate);
    for (let i = 0; i < source.length && start + i < target.length; i++)
        target[start + i] += source[i] * gain;
}

function burst(duration, rng, cutoff, decay, attack = 0.0008) {
    const result = noise(Math.ceil(duration * rate), rng, cutoff);
    for (let i = 0; i < result.length; i++) {
        const t = i / rate;
        result[i] *= (1 - Math.exp(-t / attack)) * Math.exp(-t / decay);
    }
    return result;
}

// A contact impulse excites damped shell/panel modes, rather than playing bare tones.
const surfaces = {
    palm: { cutoff: 2100, decay: 0.007, modes: [[245, 0.017, 0.55], [485, 0.011, 0.30], [810, 0.008, 0.16]] },
    throw: { cutoff: 4500, decay: 0.005, modes: [[257, 0.020, 0.77], [519, 0.014, 0.45], [970, 0.008, 0.22]] },
    pad: { cutoff: 1500, decay: 0.014, modes: [[221, 0.025, 0.86], [387, 0.018, 0.39], [675, 0.011, 0.13]] },
    wood: { cutoff: 3800, decay: 0.003, modes: [[465, 0.011, 0.50], [760, 0.008, 0.29], [1380, 0.005, 0.22]] },
};

function contact(rng, { cutoff, decay, modes }) {
    const result = burst(0.15, rng, cutoff, decay);
    const excitation = burst(0.006, rng, 2400, 0.0015);
    for (const [frequency, decay, gain] of modes) {
        const r = Math.exp(-1 / (rate * decay));
        const a = 2 * r * Math.cos(2 * Math.PI * frequency / rate);
        const b = r * r;
        let previous = 0;
        let before = 0;
        for (let i = 0; i < result.length; i++) {
            const next = (excitation[i] ?? 0) * 0.09 + a * previous - b * before;
            result[i] += next * gain;
            before = previous;
            previous = next;
        }
    }
    return result;
}

// Shared small sporthall: discrete wall/floor reflections and damped diffuse returns.
function hall(dry, wet = 0.22) {
    const result = Float64Array.from(dry);
    for (const [delay, gain] of [[0.019, 0.33], [0.037, -0.24], [0.061, 0.19], [0.089, 0.13]]) {
        const offset = Math.round(delay * rate);
        let low = 0;
        for (let i = offset; i < result.length; i++) {
            low += 0.32 * (dry[i - offset] - low);
            result[i] += wet * gain * low;
        }
    }
    for (const delay of [0.0437, 0.0593, 0.0719, 0.0839]) {
        const offset = Math.round(delay * rate);
        const line = new Float64Array(offset);
        const feedback = Math.pow(0.001, delay / 0.52);
        let low = 0;
        for (let i = 0; i < result.length; i++) {
            const index = i % offset;
            low += 0.24 * (line[index] - low);
            line[index] = dry[i] + low * feedback;
            result[i] += low * wet * 0.24;
        }
    }
    return result;
}

// Stagger nearby palm claps and a diffuse, band-limited stand swell. No voices.
function applause(target, rng, start, duration, level) {
    const swell = noise(Math.round(duration * rate), rng, 1500);
    for (let i = 0; i < swell.length; i++) {
        const progress = i / swell.length;
        swell[i] *= Math.sin(Math.PI * progress) ** 2;
    }
    add(target, swell, start, level * 0.29);
    for (let person = 0; person < 11; person++) {
        let time = 0.018 + rng() * 0.18;
        const spacing = 0.15 + rng() * 0.15;
        const distance = 0.30 + rng() * 0.70;
        while (time < duration - 0.02) {
            const gain = level * distance * (0.32 + rng() * 0.38)
                * Math.min(1, time / 0.13, (duration - time) / 0.33);
            add(target, burst(0.048, rng, 1400 + 2200 * distance, 0.005 + rng() * 0.007), start + time, gain);
            add(target, burst(0.035, rng, 900, 0.008), start + time + 0.004, gain * 0.32);
            time += spacing * (0.79 + rng() * 0.42);
        }
    }
}

// Each breath has a pressure sweep, pea flutter with wandering speed and
// changing depth, inharmonic cavity modes, and a little turbulent air.
function whistlePuff(duration, rng) {
    const result = new Float64Array(Math.round(duration * rate));
    const air = noise(result.length, rng, 5700);
    const frequencies = [2460, 3015, 3720];
    const weights = [0.52, 0.29, 0.11];
    const phases = frequencies.map(() => rng() * 2 * Math.PI);
    let peaPhase = rng() * 2 * Math.PI;
    let jitter = 0;
    const breathPitch = 0.975 + 0.04 * rng();
    for (let i = 0; i < result.length; i++) {
        const t = i / rate;
        const attack = Math.sin(Math.PI / 2 * Math.min(1, t / 0.019)) ** 2;
        const release = Math.sin(Math.PI / 2 * Math.min(1, (duration - t) / 0.041)) ** 2;
        jitter += 0.018 * (2 * rng() - 1 - jitter);
        peaPhase += 2 * Math.PI * (35 + 9 * attack * release + 10 * jitter + 3 * Math.sin(22 * t)) / rate;
        const pea = Math.sin(peaPhase);
        const opening = 0.72 + 0.20 * pea + 0.07 * Math.sin(2 * peaPhase + 0.6);
        const pressure = breathPitch + 0.030 * attack * release + 0.003 * pea + 0.008 * jitter;
        let cavity = 0;
        for (let j = 0; j < phases.length; j++) {
            phases[j] += 2 * Math.PI * frequencies[j] * pressure / rate;
            cavity += Math.sin(phases[j]) * weights[j];
        }
        result[i] = attack * release * (cavity * opening + air[i] * (0.11 + 0.05 * (1 - pea)));
    }
    return result;
}

function make(name, spec) {
    const rng = random(spec.seed);
    const dry = new Float64Array(Math.round(spec.duration * rate));
    if (name === 'click') {
        add(dry, contact(rng, surfaces.wood), 0.003);
        add(dry, burst(0.03, rng, 2200, 0.004), 0.011, 0.20);
    } else if (name === 'pass') {
        // A soft leather tack followed by brief grip friction.
        add(dry, contact(rng, surfaces.palm), 0.004);
        add(dry, burst(0.062, rng, 2700, 0.012, 0.003), 0.011, 0.30);
    } else if (name === 'shoot') {
        add(dry, burst(0.08, rng, 1800, 0.022, 0.008), 0.003, 0.37);
        add(dry, contact(rng, surfaces.throw), 0.017);
        add(dry, burst(0.12, rng, 4600, 0.024, 0.005), 0.020, 0.49);
    } else if (name === 'save') {
        // Two uneven points of contact under a muffled palm/body block.
        add(dry, contact(rng, surfaces.pad), 0.005);
        add(dry, contact(rng, surfaces.palm), 0.023, 0.32);
        add(dry, burst(0.09, rng, 2600, 0.021, 0.005), 0.025, 0.25);
    } else if (name === 'interception') {
        // Off-center fingertip slap and immediate grip, not a second whistle.
        add(dry, burst(0.028, rng, 4600, 0.005), 0.004, 0.75);
        add(dry, contact(rng, surfaces.palm), 0.021, 0.72);
        add(dry, burst(0.048, rng, 3000, 0.013, 0.003), 0.026, 0.27);
    } else if (name === 'goal') {
        // Net stretch, decaying cord flutter, a dropped ball and a small stand response.
        add(dry, contact(rng, surfaces.palm), 0.005, 0.52);
        add(dry, burst(0.19, rng, 3600, 0.038, 0.004), 0.007, 0.86);
        for (const [time, gain] of [[0.044, 0.33], [0.073, 0.26], [0.116, 0.16], [0.165, 0.08]])
            add(dry, burst(0.075, rng, 3200, 0.016, 0.002), time, gain);
        add(dry, contact(rng, surfaces.wood), 0.210, 0.24);
        applause(dry, rng, 0.104, 0.89, 0.34);
    } else if (name === 'whistle' || name === 'halftime' || name === 'fulltime') {
        // Single stoppage, two at the interval, two short and one longer to end play.
        const puffs = name === 'whistle' ? [[0.005, 0.22, 1]]
            : name === 'halftime' ? [[0.005, 0.13, 0.93], [0.235, 0.20, 1]]
                : [[0.005, 0.12, 0.87], [0.192, 0.13, 0.94], [0.393, 0.34, 1]];
        for (const [start, duration, gain] of puffs)
            add(dry, whistlePuff(duration, rng), start, gain);
    } else if (name === 'crowd') {
        applause(dry, rng, 0.02, 1.37, 1);
    }
    const result = hall(dry, name === 'click' ? 0.035 : name === 'crowd' || name === 'goal' ? 0.33 : 0.19);
    let dc = 0;
    for (let i = 0; i < result.length; i++) {
        dc += 0.0015 * (result[i] - dc);
        const fadeIn = Math.min(1, i / (rate * 0.001));
        const fadeOut = Math.min(1, (result.length - 1 - i) / (rate * 0.045));
        result[i] = (result[i] - dc) * fadeIn * fadeOut;
    }
    const peak = result.reduce((max, sample) => {
        if (!Number.isFinite(sample)) throw new Error(`${name}: non-finite render sample`);
        return Math.max(max, Math.abs(sample));
    }, 0);
    if (peak === 0) throw new Error(`${name}: silent render`);
    for (let i = 0; i < result.length; i++) result[i] *= spec.peak / peak;
    return result;
}

function encode(samples) {
    const buffer = Buffer.alloc(44 + samples.length * 2);
    buffer.write('RIFF', 0);
    buffer.writeUInt32LE(buffer.length - 8, 4);
    buffer.write('WAVEfmt ', 8);
    buffer.writeUInt32LE(16, 16);
    buffer.writeUInt16LE(1, 20);
    buffer.writeUInt16LE(1, 22);
    buffer.writeUInt32LE(rate, 24);
    buffer.writeUInt32LE(rate * 2, 28);
    buffer.writeUInt16LE(2, 32);
    buffer.writeUInt16LE(16, 34);
    buffer.write('data', 36);
    buffer.writeUInt32LE(samples.length * 2, 40);
    for (let i = 0; i < samples.length; i++)
        buffer.writeInt16LE(Math.round(samples[i] * 32767), 44 + i * 2);
    return buffer;
}

function db(value) { return 20 * Math.log10(Math.max(value, 1 / 32768)); }

function runtimeGains() {
    const service = fs.readFileSync(path.join(root, 'HKA_Handball', 'Services', 'SoundManager.cs'), 'utf8');
    const preloadList = service.match(/SoundNames\s*=\s*\[([^\]]+)\]/);
    if (!preloadList) throw new Error('Cannot find SoundManager preload inventory');
    const preloadNames = [...preloadList[1].matchAll(/"([^"]+)"/g)].map(match => match[1]).sort();
    if (JSON.stringify(Object.keys(specs).sort()) !== JSON.stringify(preloadNames))
        throw new Error(`Preload coverage mismatch: ${preloadNames}`);
    return Object.fromEntries(Object.entries(specs).map(([name, { wrapper }]) => {
        const method = service.match(new RegExp(`Play${wrapper}\\(\\)\\s*=>\\s*PlayCue\\("([^"]+)",\\s*([\\d.]+),`));
        if (!method || method[1] !== name || !(+method[2] > 0 && +method[2] <= 1))
            throw new Error(`Play${wrapper} must play ${name} at a valid gain`);
        return [name, +method[2]];
    }));
}

function rmsBetween(bytes, start, end) {
    const from = Math.round(start * rate);
    const to = Math.round(end * rate);
    let squares = 0;
    for (let i = from; i < to; i++) squares += (bytes.readInt16LE(44 + i * 2) / 32768) ** 2;
    return Math.sqrt(squares / (to - from));
}

function check() {
    const impulse = new Float64Array(rate);
    impulse[0] = 1;
    const room = hall(impulse, 0.27);
    for (const delay of [0.019, 0.037, 0.061, 0.089])
        if (Math.abs(room[Math.round(delay * rate)]) < 0.001)
            throw new Error(`Missing sporthall early reflection at ${delay}s`);
    const lateEnergy = room.slice(Math.round(rate * 0.10), Math.round(rate * 0.30))
        .reduce((sum, sample) => sum + sample * sample, 0);
    if (lateEnergy < 0.00001) throw new Error('Missing diffuse sporthall return');
    const expected = Object.keys(specs).sort();
    const actual = fs.readdirSync(output).filter(name => name.endsWith('.wav')).map(name => name.slice(0, -4)).sort();
    if (JSON.stringify(expected) !== JSON.stringify(actual)) throw new Error(`Audio inventory mismatch: ${actual}`);
    const gains = runtimeGains();
    // Measure real PCM windows inside each blast and in the gaps, not just filenames.
    const cadence = {
        whistle: { blasts: [[0.04, 0.18]], gaps: [[0.29, 0.38]] },
        halftime: { blasts: [[0.03, 0.10], [0.27, 0.38]], gaps: [[0.19, 0.23]] },
        fulltime: { blasts: [[0.025, 0.09], [0.22, 0.28], [0.43, 0.67]], gaps: [[0.15, 0.18], [0.35, 0.38]] },
    };
    const reports = [];
    for (const name of expected) {
        const bytes = fs.readFileSync(path.join(output, `${name}.wav`));
        const spec = specs[name];
        if (bytes.toString('ascii', 0, 4) !== 'RIFF' || bytes.toString('ascii', 8, 16) !== 'WAVEfmt '
            || bytes.readUInt32LE(4) !== bytes.length - 8 || bytes.readUInt32LE(16) !== 16
            || bytes.readUInt16LE(20) !== 1
            || bytes.readUInt16LE(22) !== 1 || bytes.readUInt32LE(24) !== rate
            || bytes.readUInt32LE(28) !== rate * 2 || bytes.readUInt16LE(32) !== 2
            || bytes.readUInt16LE(34) !== 16 || bytes.toString('ascii', 36, 40) !== 'data'
            || bytes.readUInt32LE(40) !== bytes.length - 44)
            throw new Error(`${name}: invalid PCM WAV format/header`);
        const count = (bytes.length - 44) / 2;
        if (count !== Math.round(spec.duration * rate)) throw new Error(`${name}: incorrect sample count (${count})`);
        let peak = 0, sum = 0, mean = 0, clipped = 0;
        let windowSum = 0, windowPeak = 0;
        const windowLength = Math.round(rate * 0.050);
        for (let i = 0; i < count; i++) {
            const sample = bytes.readInt16LE(44 + i * 2) / 32768;
            peak = Math.max(peak, Math.abs(sample));
            sum += sample * sample;
            mean += sample;
            if (Math.abs(sample) >= 0.999) clipped++;
            windowSum += sample * sample;
            if (i >= windowLength) {
                const previous = bytes.readInt16LE(44 + (i - windowLength) * 2) / 32768;
                windowSum -= previous * previous;
            }
            windowPeak = Math.max(windowPeak, windowSum / windowLength);
        }
        const duration = count / rate;
        const startDb = db(rmsBetween(bytes, 0, 0.003));
        const tailDb = db(rmsBetween(bytes, duration - 0.020, duration));
        const rmsDb = db(Math.sqrt(sum / count));
        const dc = mean / count;
        if (clipped || Math.abs(peak - spec.peak) > 0.0001 || rmsDb < -42
            || startDb > -75 || tailDb > -58 || Math.abs(dc) > 0.001
            || bytes.readInt16LE(44) !== 0 || bytes.readInt16LE(bytes.length - 2) !== 0)
            throw new Error(`${name}: signal contract failed (peak=${peak}, RMS=${rmsDb}, start=${startDb}, tail=${tailDb}, DC=${dc})`);
        if (cadence[name]) {
            const { blasts, gaps } = cadence[name];
            const quietestBlast = Math.min(...blasts.map(([start, end]) => db(rmsBetween(bytes, start, end))));
            const loudestGap = Math.max(...gaps.map(([start, end]) => db(rmsBetween(bytes, start, end))));
            if (quietestBlast < -24 || quietestBlast - loudestGap < 14)
                throw new Error(`${name}: unclear whistle cadence (blast ${quietestBlast}, gap ${loudestGap} dBFS)`);
        }
        // Byte-for-byte equality tests physical render + reflection/fade properties, not just headers.
        if (!bytes.equals(encode(make(name, spec)))) throw new Error(`${name}: differs from reproducible physical model`);
        reports.push({ name, duration, samples: count, bytes: bytes.length, rate, channels: 1, bits: 16,
            peakDb: +db(peak).toFixed(2), rmsDb: +rmsDb.toFixed(2), dc: +dc.toFixed(8),
            startDb: +startDb.toFixed(2), tailDb: +tailDb.toFixed(2), gain: gains[name],
            mixedLoudest50msDb: +db(Math.sqrt(windowPeak) * gains[name]).toFixed(2),
            clipped, sha256: crypto.createHash('sha256').update(bytes).digest('hex') });
    }
    const loudness = Object.fromEntries(reports.map(report => [report.name, report.mixedLoudest50msDb]));
    if (loudness.click > loudness.pass || loudness.pass + 2 > loudness.shoot
        || loudness.crowd > loudness.goal || ['whistle', 'halftime', 'fulltime'].some(name => loudness[name] > loudness.shoot + 3))
        throw new Error(`Frequent-effect/whistle loudness balance failed: ${JSON.stringify(loudness)}`);
    console.log(JSON.stringify({ totalBytes: reports.reduce((sum, clip) => sum + clip.bytes, 0), clips: reports }, null, 2));
}

if (process.argv.includes('--check')) {
    check();
} else {
    fs.mkdirSync(output, { recursive: true });
    for (const [name, spec] of Object.entries(specs))
        fs.writeFileSync(path.join(output, `${name}.wav`), encode(make(name, spec)));
    console.log(`Generated ${Object.keys(specs).length} original sporthall effects in ${output}`);
    check();
}

const auditionIndex = process.argv.indexOf('--audition');
if (auditionIndex >= 0) {
    const destination = process.argv[auditionIndex + 1];
    if (!destination) throw new Error('--audition requires an output WAV path');
    const sequence = ['click', 'pass', 'pass', 'shoot', 'save', 'interception', 'goal', 'whistle', 'halftime', 'fulltime', 'crowd'];
    const gains = runtimeGains();
    const parts = sequence.map(name => Float64Array.from(make(name, specs[name]), sample => sample * gains[name]));
    const gap = Math.round(rate * 0.60);
    const sampler = new Float64Array(parts.reduce((sum, part) => sum + part.length + gap, gap));
    let offset = gap;
    for (const part of parts) {
        sampler.set(part, offset);
        offset += part.length + gap;
    }
    fs.mkdirSync(path.dirname(destination), { recursive: true });
    fs.writeFileSync(destination, encode(sampler));
    console.log(`Audition sequence ${sequence.join(', ')}: ${destination}`);
}
