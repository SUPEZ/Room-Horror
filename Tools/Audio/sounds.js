// Makes the sounds of the game out of the waves of old sound chips. The rules are in docs-roomhorror/specs/audio.md: SND-1, SND-3, SND-4.
//   node Tools/Audio/sounds.js Assets/Audio     writes every WAV of RECIPES, 22 050 Hz and 8 bit, and measures it
// Exit code 1 when a sound breaks the rules of its group. BaseDoorOpen.wav is older than this script and has no recipe here.
const fs = require('fs'), path = require('path');
const R = 22050, TAU = 2 * Math.PI;

// ===== The chip: pulse waves, a triangle and noise, pitch and volume change in steps =====

let seed;
const rnd = () => { seed = (seed + 0x6D2B79F5) | 0; let t = Math.imul(seed ^ seed >>> 15, 1 | seed); t = t + Math.imul(t ^ t >>> 7, 61 | t) ^ t; return ((t ^ t >>> 14) >>> 0) / 4294967296; };

const SIZE = 2048, HIGHEST = 10000, tables = new Map();
/** One period. It has no harmonics above HIGHEST, so nothing folds back into the sound. */
function period(wave, f) {
  const count = Math.max(1, Math.floor(HIGHEST / f)), key = wave + count, duty = { square: .5, quarter: .25, eighth: .125 }[wave];
  if (tables.has(key)) return tables.get(key);
  const t = new Float64Array(SIZE + 1);
  for (let h = 1; h <= count; h++) {
    const g = duty ? 4 / (Math.PI * h) * Math.sin(Math.PI * h * duty) : h % 2 ? 8 / (Math.PI * h) ** 2 * (h % 4 === 1 ? 1 : -1) : 0;
    if (g) for (let i = 0; i <= SIZE; i++) t[i] += g * (duty ? Math.cos : Math.sin)(TAU * h * i / SIZE);
  }
  tables.set(key, t);
  return t;
}

const sound = (seconds, channels = 2, loop = false) => {
  const n = Math.round(seconds * R), bus = () => Array.from({ length: channels }, () => new Float64Array(n));
  return { n, loop, dry: bus(), send: bus() };
};

/** Adds one voice. `next(i, step)` gives its sample, `level` 0…1 has the sixteen steps of a chip, a step takes `frame` seconds. */
function play(out, { at = 0, length, level, frame = .02, gain = 1, pan = .5, hall = 0 }, next) {
  const start = Math.round(at * R), n = Math.round(length * R), step = Math.max(1, Math.round(frame * R)), release = Math.round(.006 * R);
  const sides = out.dry.length === 1 ? [1] : [Math.cos(pan * Math.PI / 2), Math.sin(pan * Math.PI / 2)];
  let volume = 0, target = 0;
  for (let i = 0; i < n + release; i++) {
    if (i >= n) target = 0;
    else if (i % step === 0) target = Math.round(Math.max(0, Math.min(1, level(i / R))) * 15) / 15;
    volume += (target - volume) * .06; // most of a step in a millisecond: it is heard as a step, not as a click
    const v = next(i, i % step === 0) * volume * gain, place = out.loop ? (start + i) % out.n : start + i;
    if (place < out.n) sides.forEach((side, c) => { out.dry[c][place] += v * side; out.send[c][place] += v * side * hall; });
  }
}
function voice(out, options) {
  let phase = 0, f = 0, wave;
  play(out, options, (i, isStep) => {
    if (isStep) { f = options.pitch(i / R); wave = period(options.wave || 'square', f); }
    phase = (phase + f / R) % 1;
    const p = phase * SIZE, j = Math.floor(p);
    return wave[j] + (wave[j + 1] - wave[j]) * (p - j);
  });
}
/** The shift register of a chip, the slower its clock the lower and rougher the noise. */
function noise(out, options) {
  let bits = 1 + Math.floor(rnd() * 32766), waited = 0, clock = 0;
  play(out, options, (i, isStep) => {
    if (isStep) clock = options.clock(i / R) / R;
    for (waited += clock; waited >= 1; waited--) bits = bits >> 1 | ((bits ^ bits >> 1) & 1) << 14;
    return bits & 1 ? 1 : -1;
  });
}
const fall = t60 => t => Math.exp(-6.9 * t / t60);
const hold = (attack, end, release) => t => Math.min(1, t / attack, (end - t) / release);
const hz = note => 440 * 2 ** (('C D EF G A B'.indexOf(note[0]) - (note[1] === 'b') + 12 * note.at(-1) - 57) / 12);

// ===== The room and the mastering =====

/** Butterworth, 12 dB an octave. A loop is filtered in a circle, it has no seam. */
function filter(x, f, isHigh, loop) {
  const w = TAU * f / R, c = Math.cos(w), s = Math.sin(w) / Math.SQRT2, n = 1 + s, b0 = (isHigh ? 1 + c : 1 - c) / 2 / n, b1 = (isHigh ? -2 : 2) * b0, a1 = -2 * c / n, a2 = (1 - s) / n, y = new Float64Array(x.length);
  let x1 = 0, x2 = 0, y1 = 0, y2 = 0;
  for (let i = loop ? -x.length : 0; i < x.length; i++) {
    const v = x[(i + x.length) % x.length], u = b0 * v + b1 * x1 + b0 * x2 - a1 * y1 - a2 * y2;
    x2 = x1; x1 = v; y2 = y1; y1 = u;
    if (i >= 0) y[i] = u;
  }
  return y;
}
const cut = (out, low, high, times = 1) => { for (let k = 0; k < times; k++) out.dry = out.dry.map(x => filter(filter(x, low, true, out.loop), high, false, out.loop)); return out; };

/** The hall of the base door: sixteen delay lines that feed each other, highs die sooner than lows. */
function hall(out, { wet, low60, damp = .5, size = 1, predelay = .02 }) {
  const before = Math.round(predelay * R), lines = [1031, 1187, 1361, 1523, 1741, 1933, 2179, 2417, 2591, 2797, 2963, 3181, 3373, 3557, 3761, 3989].map(d => Math.round(d * size)), count = lines.length, ring = 4096;
  const [a, b = a] = out.send.map(x => {
    const y = Float64Array.from(x);
    for (const [d, g] of [[79, .7], [105, .7], [205, .6], [281, .6]]) {
      const kept = new Float64Array(d);
      for (let i = 0; i < out.n; i++) { const o = kept[i % d], v = y[i] - g * o; kept[i % d] = v; y[i] = o + g * v; }
    }
    return y;
  });
  const buffers = lines.map(() => new Float64Array(ring)), soft = new Float64Array(count), y = new Float64Array(count), gain = lines.map(d => 10 ** (-3 * d / (low60 * R)));
  const tail = [new Float64Array(out.n), new Float64Array(out.n)];
  for (let i = 0; i < out.n; i++) {
    let sum = 0;
    for (let j = 0; j < count; j++) {
      const at = i - lines[j] - 3 * Math.sin(TAU * (.31 + .04 * j) * i / R + j), whole = Math.floor(at), part = at - whole; // the lines breathe, otherwise the tail rings like a pipe
      soft[j] += (1 - damp) * ((whole < 0 ? 0 : buffers[j][whole & ring - 1] * (1 - part) + buffers[j][whole + 1 & ring - 1] * part) - soft[j]);
      y[j] = soft[j] * gain[j]; sum += y[j];
    }
    const from = i - before;
    for (let j = 0; j < count; j++) {
      buffers[j][i & ring - 1] = y[j] - 2 * sum / count + (from < 0 ? 0 : (j % 2 ? b : a)[from]) * (j % 4 < 2 ? 1 : -1);
      tail[j % 2][i] += y[j] * (j % 4 < 2 ? .7 : -.7);
    }
  }
  // Every moment of the tail is darker than the one before.
  tail.forEach((x, c) => {
    let p = 0, q = 0;
    for (let i = 0; i < out.n; i++) { const k = 1 - Math.exp(-TAU * (420 + 3600 * Math.exp(-i / R / (low60 / 3))) / R); p += k * (x[i] - p); q += k * (p - q); out.dry[c % out.dry.length][i] += wet * q; } // a mono sound takes both sides
  });
  return out;
}

// ===== Recipes =====

/** A blow on cardboard: a click, a dull crunch and a tone that falls. The bigger `v`, the smaller the box: higher and shorter. */
function blow(v) {
  const s = sound(.4, 1);
  noise(s, { length: .02, frame: .004, clock: t => 7000 - 200000 * t, level: fall(.03), gain: .45 });
  noise(s, { length: .12, frame: .01, clock: () => 1100 * v, level: fall(.13 / v), gain: .3 });
  voice(s, { length: .38, wave: 'triangle', frame: .007, pitch: t => v * (98 + 190 * Math.exp(-t * v / .024)), level: fall(.4 / v), gain: 1 });
  return cut(s, 70, 2600);
}

/** The same box is ours: lower, with a torn edge. */
function dirtyBlow(v) {
  const s = sound(.4, 1), pitch = t => v * (92 + 130 * Math.exp(-t * v / .03));
  noise(s, { length: .16, frame: .008, clock: t => v * (2400 - 9000 * t), level: fall(.17 / v), gain: .4 });
  voice(s, { length: .38, wave: 'triangle', frame: .007, pitch, level: fall(.42 / v), gain: 1 });
  voice(s, { length: .12, wave: 'quarter', frame: .007, pitch: t => 1.06 * pitch(t), level: fall(.13 / v), gain: .3 });
  return cut(s, 76, 2200);
}

/** A worker breaks a piece off: a dry wooden knock. */
function knock(v) {
  const s = sound(.3, 1);
  noise(s, { length: .008, frame: .002, clock: () => 4500 * v, level: fall(.012), gain: .25 });
  voice(s, { length: .2, wave: 'triangle', frame: .005, pitch: t => v * (142 + 130 * Math.exp(-t / .01)), level: fall(.2 / v), gain: 1 });
  return cut(s, 70, 2600);
}

/** A wet paper ball leaves the mouth: a puff that darkens and a short "p". */
function spit(v) {
  const s = sound(.2, 1);
  noise(s, { length: .09, frame: .005, clock: t => v * (5200 - 45000 * t), level: fall(.1), gain: .3 });
  voice(s, { length: .19, wave: 'triangle', frame: .005, pitch: t => v * (112 + 190 * Math.exp(-t / .012)), level: fall(.22 / v), gain: 1 });
  return cut(s, 76, 2600);
}

/** Thick cardboard holds: two dry taps and a hollow tone that hardly falls, unlike a box that gives way. */
function thud(v) {
  const s = sound(.3, 1);
  for (const [at, gain] of [[0, .3], [.022, .17]]) noise(s, { at, length: .006, frame: .002, clock: () => 2600 * v, level: fall(.01), gain });
  voice(s, { length: .2, wave: 'triangle', frame: .006, pitch: t => v * (t < .006 ? 300 : 212), level: fall(.24 / v), gain: 1 });
  voice(s, { length: .09, wave: 'quarter', frame: .006, pitch: () => v * 370, level: fall(.08), gain: .06 });
  return cut(s, 76, 1800);
}

/** Concrete: a dull blow without a note, then grains fall. */
function stone(v) {
  const s = sound(.4, 1);
  noise(s, { length: .03, frame: .003, clock: t => v * (3200 - 60000 * t), level: fall(.04), gain: .5 });
  voice(s, { length: .2, wave: 'triangle', frame: .006, pitch: t => v * (92 + 130 * Math.exp(-t / .014)), level: fall(.2 / v), gain: 1 });
  noise(s, { length: .14, frame: .01, clock: () => 700 * v, level: fall(.14 / v), gain: .3 });
  for (let i = 0; i < 5; i++) noise(s, { at: .1 + .045 * (i + rnd()), length: .006, frame: .002, clock: () => 2600 + 1500 * rnd(), level: fall(.01), gain: .16 - .02 * i });
  return cut(s, 80, 2200);
}

/** Two boxes push each other: muffled thumps close together and paper that rubs. It hurts nobody, so it has no edge. */
function scuffle(v) {
  const s = sound(.4, 1);
  for (const [at, high, gain] of [[0, 1, 1], [.085, .86, .7], [.2, 1.12, .85]]) {
    voice(s, { at, length: .12, wave: 'triangle', frame: .006, pitch: t => v * high * (108 + 90 * Math.exp(-t / .014)), level: fall(.13), gain });
    noise(s, { at: at + .01, length: .07, frame: .006, clock: t => v * (1500 + 9000 * t), level: fall(.1), gain: .2 * gain });
  }
  return cut(s, 80, 1600);
}

/** The dungeon master mumbles behind his glass. Syllables [pitch, seconds, harmonic that stands out]: no words, so it fits every line. */
function mumble(syllables) {
  const s = sound(1.2, 1);
  let at = 0;
  for (const [pitch, length, open] of syllables) {
    const bend = t => pitch * (1 + .12 * Math.sin(Math.PI * t / length)), mouth = t => Math.min(1, .6 + t / .012, (length - t) / .02);
    voice(s, { at, length, wave: 'eighth', frame: .01, pitch: bend, level: mouth, gain: .5 });
    voice(s, { at, length, wave: 'square', frame: .01, pitch: t => open * bend(t), level: t => .6 * mouth(t), gain: .2 });
    at += length + .015;
  }
  return cut(s, 240, 1100, 2);
}

/** Far noise and nothing else. Two registers with different clocks on each side: their pattern does not come back in a loop. */
function farNoise(low, high, swell) {
  const s = sound(16, 2, true);
  for (const pan of [.08, .92]) for (const clock of [5600, 7300]) noise(s, { length: 16, frame: 1, clock: () => clock, level: () => 1, gain: .3, pan });
  cut(s, low, high, 2); // no edge in the highs: it is far
  s.dry = s.dry.map((x, c) => x.map((v, i) => v * (1 + swell * (.7 * Math.sin(TAU * (i / s.n + .3 * c)) + .3 * Math.sin(TAU * (3 * i / s.n + .4 * c)))))); // whole turns in a loop
  return s;
}

/** Notes [start, name, length] of a program that has one voice: a quieter echo answers on the other side, a triangle goes an octave lower. */
function phrase(seconds, notes, { wave = 'quarter', echo = .15, wet = .35, low60 = 1 } = {}) {
  const s = sound(seconds), all = (late, gain, pan, octave, wave) => {
    for (const [at, note, length] of notes) voice(s, { at: at + late, length, wave, pitch: () => hz(note) * octave, level: fall(length * 1.15), gain, pan, hall: .2 });
  };
  all(0, .5, .42, 1, wave); all(echo, .15, .85, 1, wave); all(2 * echo, .05, .15, 1, wave); all(0, .35, .5, .5, 'triangle');
  return cut(hall(s, { wet, low60, size: .45, predelay: .008 }), 150, 1900, 2);
}

/** The heads of a disk jump to another track. */
function seek(s, at, pan, gain, hall) {
  noise(s, { at, length: .004, frame: .002, clock: () => 5200, level: fall(.006), gain: gain * .8, pan, hall });
  voice(s, { at, length: .014, wave: 'triangle', frame: .003, pitch: t => 260 + 260 * Math.exp(-t / .004), level: fall(.016), gain, pan, hall });
}

const RECIPES = {
  // The power button, the disk spins up, the speaker of the board says that all is well, the picture appears with a chord.
  UiStartup: ['event', () => {
    const s = sound(5.6), chord = 1.62;
    noise(s, { length: .01, frame: .002, clock: () => 9000, level: fall(.012), gain: .35, hall: .3 });
    voice(s, { length: .5, wave: 'triangle', frame: .008, pitch: t => 90 + 150 * Math.exp(-t / .025), level: fall(.5), gain: .95, hall: .3 });
    voice(s, { at: .1, length: 1.62, wave: 'quarter', frame: .045, pitch: t => 96 + 165 * (1 - Math.exp(-t / .55)), level: hold(.5, 1.62, .5), gain: .09, pan: .4, hall: .15 });
    noise(s, { at: .1, length: 1.9, frame: .045, clock: t => 700 + 2600 * (1 - Math.exp(-t / .6)), level: hold(.7, 1.9, .8), gain: .035, pan: .6, hall: .1 });
    voice(s, { at: .5, length: .12, pitch: () => 880, level: () => 1, gain: .13, hall: .2 });
    [.84, .875, .95, .975, 1, 1.16, 1.195, 1.34, 1.365].forEach((at, i) => seek(s, at, .3 + .4 * (i % 3) / 2, .22, .25));
    voice(s, { at: chord, length: .3, wave: 'triangle', frame: .008, pitch: t => 110 + 90 * Math.exp(-t / .02), level: fall(.3), gain: .55, hall: .3 });
    for (const [f, gain, pan] of [[110, .5, .5], [164.81, .34, .3], [220, .3, .7]]) voice(s, { at: chord, length: 2.9, wave: 'triangle', frame: .05, pitch: () => f, level: fall(3.4), gain, pan, hall: .45 });
    [220, 261.63, 329.63, 493.88, 659.26].forEach((f, i) => voice(s, { at: chord + i * .058, length: .3, wave: 'quarter', pitch: () => f, level: fall(.34), gain: .15, pan: .25 + .125 * i, hall: .5 }));
    voice(s, { at: chord + .29, length: 1.6, wave: 'quarter', pitch: t => [440, 523.25, 659.26, 987.77][Math.floor(t / .02 + .001) % 4], level: fall(1.7), gain: .07, hall: .6 });
    return cut(hall(s, { wet: .5, low60: 4.2 }), 62, 4200);
  }],

  // Two short tones: up for a window that opens, down for one that closes.
  UiWindowOpen: ['signal', () => phrase(.6, [[0, 'E4', .06], [.06, 'A4', .2]], { echo: .1, wet: .2, low60: .5 })],
  UiWindowClose: ['signal', () => phrase(.6, [[0, 'A4', .06], [.06, 'E4', .2]], { echo: .1, wet: .2, low60: .5 })],

  // The speaker of the board refuses: two low beeps, the second one lower.
  UiError: ['signal', () => {
    const s = sound(.8);
    for (const [at, note, length] of [[0, 'Eb4', .1], [.14, 'C4', .26]]) voice(s, { at, length, pitch: () => hz(note), level: fall(length * 2.4), gain: .5, hall: .15 });
    return cut(hall(s, { wet: .3, low60: .6, size: .4, predelay: .005 }), 150, 1900, 2);
  }],

  // Three chords of a key generator run up over a blow and stay in the last one.
  RoundBossDead: ['event', () => {
    const s = sound(5), chords = [[0, .3, 'F3', ['F4', 'A4', 'C5', 'F5', 'A5', 'C6']], [.32, .3, 'G3', ['G4', 'B4', 'D5', 'G5', 'B5', 'D6']], [.64, 2.6, 'C3', ['C5', 'E5', 'G5', 'C6', 'E6', 'G6']]];
    noise(s, { length: .03, frame: .004, clock: t => 8000 - 180000 * t, level: fall(.04), gain: .35, hall: .3 });
    voice(s, { length: .3, wave: 'triangle', frame: .007, pitch: t => 98 + 190 * Math.exp(-t / .024), level: fall(.35), gain: .9, hall: .3 });
    for (const [at, length, bass, notes] of chords) {
      voice(s, { at, length, wave: 'triangle', frame: .04, pitch: () => hz(bass), level: fall(length * 1.25), gain: .75, hall: .4 });
      notes.forEach((note, i) => voice(s, { at: at + i * .045, length: Math.min(length, .4), wave: 'quarter', pitch: () => hz(note), level: fall(.4), gain: .16, pan: .2 + .12 * i, hall: .5 }));
    }
    voice(s, { at: .66, length: .3, wave: 'triangle', frame: .007, pitch: t => 98 + 190 * Math.exp(-t / .024), level: fall(.35), gain: .6, hall: .3 });
    voice(s, { at: .91, length: 1.5, wave: 'quarter', pitch: t => hz(['C5', 'E5', 'G5', 'C6'][Math.floor(t / .02 + .001) % 4]), level: fall(1.6), gain: .08, hall: .6 });
    return cut(hall(s, { wet: .5, low60: 3.2 }), 62, 4200);
  }],

  // The tube is switched off: a click, the picture shrinks and its tone falls, the disk stops, the lights are out.
  RoundLost: ['event', () => {
    const s = sound(5.4), slide = (from, to, seconds) => t => from * 2 ** (-Math.round(12 * Math.log2(from / to) * Math.min(1, t / seconds)) / 12);
    noise(s, { length: .012, frame: .002, clock: () => 9000, level: fall(.014), gain: .4, hall: .3 });
    for (const [note, end, gain, pan] of [['A3', 'E2', .6, .5], ['C4', 'G2', .3, .3], ['E4', 'B2', .3, .7]]) voice(s, { length: 1.7, wave: 'triangle', frame: .03, pitch: slide(hz(note), hz(end), 1.5), level: fall(2.6), gain, pan, hall: .35 });
    voice(s, { length: 1.1, wave: 'eighth', frame: .03, pitch: slide(1320, 165, 1), level: fall(1.1), gain: .14, pan: .6, hall: .4 });
    noise(s, { length: .9, frame: .03, clock: t => 5200 * Math.exp(-t / .35) + 300, level: fall(1), gain: .06, pan: .4, hall: .3 });
    voice(s, { at: 1.62, length: .5, wave: 'triangle', frame: .008, pitch: t => 84 + 110 * Math.exp(-t / .03), level: fall(.55), gain: .8, hall: .5 });
    return cut(hall(s, { wet: .55, low60: 4 }), 66, 3000);
  }],

  // A modem dials, is answered and takes the line, the disk writes down what comes.
  RoundBuilding: ['loop', () => {
    const s = sound(12, 2, true), rows = [697, 770, 852, 941], columns = [1209, 1336, 1477];
    for (const f of [350, 440]) voice(s, { at: .1, length: .5, wave: 'square', pitch: () => f, level: () => 1, gain: .12, pan: .45 });
    [[0, 1], [2, 0], [1, 2], [3, 1], [0, 2], [2, 2], [1, 0]].forEach(([row, column], i) => {
      for (const f of [rows[row], columns[column]]) voice(s, { at: .75 + i * .13, length: .075, wave: 'square', pitch: () => f, level: () => 1, gain: .14, pan: .45 });
    });
    voice(s, { at: 2, length: 1.1, wave: 'square', frame: .55, pitch: () => 1650, level: () => 1, gain: .1, pan: .5 });
    voice(s, { at: 3.2, length: 1.5, wave: 'square', frame: .025, pitch: () => rnd() < .5 ? 980 : 1180, level: () => 1, gain: .14, pan: .4 });
    voice(s, { at: 3.9, length: 1.6, wave: 'square', frame: .025, pitch: () => rnd() < .5 ? 1650 : 1850, level: () => .7, gain: .1, pan: .65 });
    for (const pan of [.2, .8]) noise(s, { at: 5.3, length: 6.4, frame: .1, clock: () => 4400, level: t => Math.min(1, .3 + t) * (t < 6 ? .8 + .2 * rnd() : .4), gain: .16, pan });
    cut(s, 300, 1500);
    for (let at = 1.9; at < 11.6; at += .05 + (rnd() < .3 ? .5 * rnd() : .04 * rnd())) seek(s, at, .4 + .2 * rnd(), .1 + .1 * rnd(), 0);
    return cut(s, 110, 1900);
  }],

  // The installation is complete: up to a chord.
  RoundClosed: ['signal', () => phrase(1.5, [[0, 'C4', .12], [.12, 'G4', .12], [.24, 'C5', .12], [.36, 'E5', .6], [.36, 'G4', .6]], { echo: .18, low60: 1.2 })],
  RoundCallHome: ['signal', () => phrase(1.3, [[0, 'A4', .13], [.2, 'A4', .13], [.4, 'A4', .4]], { wave: 'square', echo: .1 })],

  EnemyHurt1: ['hit', () => blow(1)],
  EnemyHurt2: ['hit', () => blow(.88)],
  EnemyHurt3: ['hit', () => blow(1.13)],
  TribeHurt1: ['hit', () => dirtyBlow(1)],
  TribeHurt2: ['hit', () => dirtyBlow(.9)],
  TribeHurt3: ['hit', () => dirtyBlow(1.12)],

  // The box is crushed and its soul flies up.
  EnemyDeath: ['hit', () => {
    const s = sound(.4, 1);
    [0, .028, .062].forEach((at, i) => noise(s, { at, length: .05, frame: .006, clock: t => 3600 - 900 * i - 30000 * t, level: fall(.06), gain: .3 }));
    voice(s, { length: .3, wave: 'triangle', frame: .007, pitch: t => 92 + 170 * Math.exp(-t / .03), level: fall(.34), gain: 1 });
    voice(s, { at: .11, length: .27, wave: 'quarter', frame: .03, pitch: t => hz(['E5', 'A5', 'B5', 'E6'][Math.min(3, Math.floor(t / .03 + .001))]), level: fall(.5), gain: .16 });
    return cut(s, 70, 3000);
  }],

  // A small machine loses its power: the tone goes down the steps and stops.
  TribeDeath: ['signal', () => {
    const s = sound(1.4), steps = ['E5', 'D5', 'B4', 'A4', 'G4', 'E4', 'D4', 'C4'];
    for (const [late, gain, pan] of [[0, .5, .45], [.14, .13, .85]]) voice(s, { at: late, length: .72, wave: 'square', frame: .03, pitch: t => hz(steps[Math.min(7, Math.floor(t / .06 + .001))]), level: fall(.95), gain, pan, hall: .25 });
    voice(s, { at: .5, length: .3, wave: 'triangle', frame: .01, pitch: t => 262 * Math.exp(-t / .5), level: fall(.35), gain: .3, hall: .3 });
    return cut(hall(s, { wet: .35, low60: 1.1, size: .5, predelay: .01 }), 150, 1900, 2);
  }],

  // One short note: understood.
  OrderAccepted: ['click', () => {
    const s = sound(.2);
    noise(s, { length: .003, frame: .001, clock: () => 9000, level: fall(.005), gain: .2 });
    voice(s, { length: .07, wave: 'quarter', frame: .01, pitch: () => hz('E5'), level: fall(.08), gain: .5, pan: .45 });
    voice(s, { at: .06, length: .07, wave: 'quarter', frame: .01, pitch: () => hz('E5'), level: fall(.08), gain: .12, pan: .75 });
    return cut(s, 250, 4000);
  }],

  // Quieter and higher than the button of the mouse.
  UnitSelect: ['click', () => {
    const s = sound(.08);
    noise(s, { length: .002, frame: .001, clock: () => 11000, level: fall(.004), gain: .3 });
    voice(s, { length: .022, wave: 'eighth', frame: .003, pitch: () => hz('A6'), level: fall(.025), gain: .6 });
    return cut(s, 500, 8000);
  }],

  // Two low notes that tremble.
  EnemyWake: ['signal', () => {
    const s = sound(1.2);
    for (const [at, note, length] of [[0, 'F4', .17], [.21, 'E4', .4]]) {
      voice(s, { at, length, wave: 'square', pitch: t => hz(note) * (Math.floor(t / .02 + .001) % 2 ? 1.06 : 1), level: fall(length * 1.8), gain: .5, hall: .3 });
      voice(s, { at, length, wave: 'triangle', pitch: () => hz(note) / 2, level: fall(length * 1.8), gain: .35, hall: .3 });
    }
    return cut(hall(s, { wet: .45, low60: 1.1, size: .6, predelay: .01 }), 150, 1900, 2);
  }],

  GatherCycle1: ['hit', () => knock(1)],
  GatherCycle2: ['hit', () => knock(.89)],
  GatherCycle3: ['hit', () => knock(1.12)],

  // The dungeon master bites, a counter counts what was brought.
  CargoDelivered: ['hit', () => {
    const s = sound(.4, 1);
    voice(s, { length: .13, wave: 'triangle', frame: .01, pitch: t => 105 + 90 * Math.sin(Math.PI * t / .13), level: t => Math.min(1, (.13 - t) / .05), gain: 1 });
    voice(s, { length: .13, wave: 'quarter', frame: .01, pitch: t => 105 + 90 * Math.sin(Math.PI * t / .13), level: t => Math.min(1, (.13 - t) / .05), gain: .25 });
    voice(s, { at: .15, length: .2, wave: 'triangle', frame: .01, pitch: t => 96 + 70 * Math.exp(-t / .04), level: fall(.22), gain: .8 });
    for (let i = 0; i < 9; i++) voice(s, { at: .05 + i * .034, length: .008, wave: 'eighth', frame: .002, pitch: () => 1050 + 45 * i, level: fall(.012), gain: .5 });
    return cut(s, 70, 3000);
  }],

  // A matrix printer: three lines of dots, the carriage comes back and clicks.
  TribesmanMade: ['signal', () => {
    const s = sound(1.45);
    [[0, .2, 'E4', .3], [.25, .2, 'G4', .5], [.5, .26, 'A4', .7]].forEach(([at, length, note, pan]) => {
      voice(s, { at, length, wave: 'square', frame: .0125, pitch: () => hz(note), level: t => Math.floor(t / .0125 + .001) % 2 ? .25 : 1, gain: .3, pan, hall: .15 });
      noise(s, { at, length, frame: .0125, clock: () => 3000, level: t => Math.floor(t / .0125 + .001) % 2 ? .1 : 1, gain: .08, pan, hall: .1 });
    });
    seek(s, .84, .4, .5, .3); seek(s, .87, .6, .35, .3);
    voice(s, { at: .84, length: .3, wave: 'triangle', pitch: () => hz('A4'), level: fall(.35), gain: .5, hall: .3 });
    return cut(hall(s, { wet: .3, low60: .7, size: .4, predelay: .006 }), 150, 1900, 2);
  }],

  // A relay clicks and the thing stands on the floor.
  BuildPlaced: ['hit', () => {
    const s = sound(.4, 1);
    for (const [at, gain] of [[0, .5], [.05, .25]]) voice(s, { at, length: .008, wave: 'eighth', frame: .002, pitch: t => 2100 - 120000 * t, level: fall(.01), gain });
    voice(s, { at: .055, length: .32, wave: 'triangle', frame: .007, pitch: t => 90 + 150 * Math.exp(-t / .03), level: fall(.32), gain: 1 });
    noise(s, { at: .055, length: .06, frame: .008, clock: () => 900, level: fall(.07), gain: .3 });
    return cut(s, 70, 3000);
  }],

  MachineUpgraded: ['signal', () => phrase(1, [[0, 'A4', .07], [.05, 'C5', .07], [.1, 'E5', .07], [.15, 'A5', .35]], { echo: .12 })],

  // Four tables come together: a blow and a note from each.
  TablesMerged: ['signal', () => {
    const s = sound(1.45);
    voice(s, { length: .25, wave: 'triangle', frame: .007, pitch: t => 110 + 190 * Math.exp(-t / .025), level: fall(.28), gain: .5, hall: .3 });
    ['C4', 'E4', 'G4', 'B4'].forEach((note, i) => voice(s, { at: .04 + i * .045, length: .8, wave: 'quarter', pitch: () => hz(note), level: fall(.85), gain: .28, pan: .2 + .2 * i, hall: .35 }));
    return cut(hall(s, { wet: .4, low60: 1.2, size: .6, predelay: .01 }), 90, 1900, 2);
  }],

  // Cardboard is crumpled and thrown away.
  Recycled: ['click', () => {
    const s = sound(.3);
    [0, .03, .055, .1, .14, .165].forEach((at, i) => noise(s, { at, length: .04, frame: .004, clock: t => 5000 - 500 * i - 50000 * t, level: fall(.05), gain: .5 - .05 * i, pan: .3 + .4 * rnd() }));
    voice(s, { at: .14, length: .1, wave: 'triangle', frame: .006, pitch: t => 190 + 160 * Math.exp(-t / .02), level: fall(.11), gain: .4 });
    return cut(s, 180, 5000);
  }],

  FindTaken: ['signal', () => phrase(1.45, [[0, 'G4', .08], [.08, 'C5', .08], [.16, 'E5', .6]], { echo: .16 })],
  UpgradePoint: ['signal', () => phrase(1.3, [[0, 'C5', .1], [.1, 'G5', .06], [.16, 'C6', .06], [.22, 'G5', .4]], { echo: .13 })],
  // Longer and lower than the arpeggio of a machine.
  UpgradeLearnt: ['signal', () => phrase(1.5, [[0, 'A3', .1], [.07, 'E4', .1], [.14, 'A4', .1], [.21, 'C5', .1], [.28, 'E4', .1], [.35, 'A4', .1], [.42, 'C5', .1], [.49, 'E5', .6]], { wave: 'square', echo: .14, low60: 1.2 })],

  // Data came: a modem says a few bits.
  RoomOpened: ['signal', () => {
    const s = sound(1), bits = '1011010010110';
    for (const [late, gain, pan] of [[0, .5, .4], [.11, .12, .85]]) voice(s, { at: late, length: bits.length * .025, wave: 'square', frame: .025, pitch: t => +bits[Math.min(bits.length - 1, Math.floor(t / .025 + .001))] ? 1180 : 980, level: fall(.6), gain, pan, hall: .25 });
    return cut(hall(s, { wet: .4, low60: .9, size: .5, predelay: .01 }), 150, 1900, 2);
  }],

  // Two notes up and their echo on the other side, as the programs with one free voice did it.
  UiMessage: ['signal', () => {
    const s = sound(1.45);
    for (const [late, gain, pan] of [[0, 1, .42], [.15, .3, .85], [.3, .1, .15]]) {
      voice(s, { at: late, length: .095, wave: 'quarter', pitch: () => 440, level: fall(.5), gain: gain * .5, pan, hall: .2 });
      voice(s, { at: late + .1, length: .55, wave: 'quarter', pitch: t => t < .03 ? 1318.51 : 659.26, level: fall(.6), gain: gain * .5, pan, hall: .2 });
    }
    voice(s, { length: .095, wave: 'triangle', pitch: () => 220, level: fall(.5), gain: .35, hall: .2 });
    voice(s, { at: .1, length: .5, wave: 'triangle', pitch: () => 329.63, level: fall(.55), gain: .35, hall: .2 });
    return cut(hall(s, { wet: .35, low60: 1, size: .45, predelay: .008 }), 150, 1900, 2);
  }],

  // The button of a mouse: it goes down, the case answers, it comes back.
  UiClick: ['click', () => {
    const s = sound(.12);
    for (const [at, gain, pan] of [[0, 1, .45], [.034, .3, .6]]) {
      noise(s, { at, length: .0035, frame: .001, clock: () => 11000, level: fall(.006), gain: gain * .6, pan });
      voice(s, { at, length: .007, wave: 'eighth', frame: .0015, pitch: t => 2300 - 180000 * t, level: fall(.009), gain: gain * .8, pan });
      voice(s, { at, length: .02, wave: 'triangle', frame: .002, pitch: t => 380 + 420 * Math.exp(-t / .004), level: fall(.022), gain: gain * .7, pan });
    }
    return cut(s, 300, 7000);
  }],

  // Air in long pipes somewhere far away, deeper and darker in the dungeon.
  AmbientBase: ['loop', () => farNoise(210, 640, .16)],
  AmbientDungeon: ['loop', () => farNoise(190, 480, .26)],

  EnemyShot1: ['hit', () => spit(1)],
  EnemyShot2: ['hit', () => spit(.88)],

  // A fuse hisses for exactly as long as the bomber waits, its ticks come closer.
  BombFuse: ['fuse', () => {
    const s = sound(.9, 1);
    noise(s, { length: .894, frame: .03, clock: t => 2400 + 900 * t + 900 * rnd(), level: t => .45 + .45 * t, gain: .16 });
    cut(s, 350, 1700);
    for (const at of [0, .3, .54, .72, .84]) {
      noise(s, { at, length: .004, frame: .002, clock: () => 5200, level: fall(.006), gain: .35 });
      voice(s, { at, length: .02, wave: 'triangle', frame: .003, pitch: t => 420 + 300 * Math.exp(-t / .004), level: fall(.025), gain: .5 });
    }
    return cut(s, 200, 2600);
  }],

  // A big box bursts: a dull clap, the flaps fall, a short rumble.
  BombBlast: ['blast', () => {
    const s = sound(1.6, 1);
    noise(s, { length: .05, frame: .004, clock: t => 6000 - 90000 * t, level: fall(.07), gain: .5 });
    voice(s, { length: 1.1, wave: 'triangle', frame: .009, pitch: t => 86 + 150 * Math.exp(-t / .045), level: fall(1.1), gain: 1, hall: .5 });
    noise(s, { length: .7, frame: .02, clock: t => 1500 * Math.exp(-t / .3) + 250, level: fall(.7), gain: .35, hall: .4 });
    [.13, .19, .28].forEach((at, i) => noise(s, { at, length: .05, frame: .006, clock: () => 2200 - 400 * i, level: fall(.06), gain: .16 - .03 * i, hall: .2 }));
    return cut(hall(s, { wet: .4, low60: 1.3, size: .6, predelay: .01 }), 76, 2000);
  }],

  ShieldHit1: ['hit', () => thud(1)],
  ShieldHit2: ['hit', () => thud(.9)],

  // The shield cracks, then the tape and the cardboard tear apart.
  ShieldBroken: ['hit', () => {
    const s = sound(.4, 1);
    noise(s, { length: .014, frame: .002, clock: () => 7000, level: fall(.018), gain: .5 });
    voice(s, { length: .2, wave: 'triangle', frame: .006, pitch: t => 120 + 200 * Math.exp(-t / .016), level: fall(.22), gain: 1 });
    for (let i = 0; i < 9; i++) noise(s, { at: .05 + .024 * i, length: .018, frame: .003, clock: () => 3400 - 220 * i + 900 * rnd(), level: fall(.03), gain: .3 - .022 * i });
    voice(s, { at: .09, length: .24, wave: 'triangle', frame: .012, pitch: t => 150 - 220 * t, level: fall(.3), gain: .6 });
    return cut(s, 76, 2600);
  }],

  // The big box roars: two low voices out of tune that shake, breath through the cardboard, a blow at the start.
  BossRage: ['event', () => {
    const s = sound(3.6), shake = (from, to) => t => (from + (to - from) * Math.min(1, t / .5)) * (Math.floor(t / .03 + .001) % 2 ? 1.09 : 1) * (t > 1.1 ? Math.max(.7, 1 - .25 * (t - 1.1)) : 1);
    const swell = t => Math.min(1, .35 + t / .25) * (t < 1.1 ? 1 : Math.exp(-4 * (t - 1.1)));
    voice(s, { length: .4, wave: 'triangle', frame: .007, pitch: t => 90 + 170 * Math.exp(-t / .03), level: fall(.45), gain: .7, hall: .3 });
    voice(s, { length: 1.9, wave: 'square', frame: .015, pitch: shake(82, 116), level: swell, gain: .3, pan: .35, hall: .35 });
    voice(s, { length: 1.9, wave: 'quarter', frame: .015, pitch: shake(87, 123), level: swell, gain: .24, pan: .65, hall: .35 });
    voice(s, { length: 1.9, wave: 'triangle', frame: .015, pitch: shake(82, 116), level: swell, gain: .6, hall: .3 });
    for (const pan of [.25, .75]) noise(s, { length: 1.9, frame: .03, clock: () => 700 + 500 * rnd(), level: swell, gain: .1, pan, hall: .3 });
    return cut(hall(s, { wet: .45, low60: 2.4 }), 76, 1500);
  }],

  // A relative of the base door: a low blow and a chord that rises out of it and stays in the hall.
  AltarGift: ['event', () => {
    const s = sound(4.6);
    voice(s, { length: .5, wave: 'triangle', frame: .008, pitch: t => 98 + 150 * Math.exp(-t / .025), level: fall(.55), gain: .8, hall: .4 });
    for (const [note, gain, pan] of [['A2', .5, .5], ['E3', .35, .3], ['A3', .28, .7]]) voice(s, { at: .05, length: 2.2, wave: 'triangle', frame: .05, pitch: () => hz(note), level: fall(2.6), gain, pan, hall: .5 });
    ['A3', 'C4', 'E4', 'B4'].forEach((note, i) => voice(s, { at: .12 + .09 * i, length: .5, wave: 'quarter', pitch: () => hz(note), level: fall(.55), gain: .11, pan: .2 + .2 * i, hall: .7 }));
    voice(s, { at: .5, length: 1.4, wave: 'quarter', pitch: t => hz(['A3', 'C4', 'E4', 'B4'][Math.floor(t / .02 + .001) % 4]), level: fall(1.5), gain: .05, hall: .7 });
    return cut(hall(s, { wet: .55, low60: 3.4 }), 76, 1900);
  }],

  // Sheets of paper change hands and a coin rings on the counter.
  ShopDeal: ['signal', () => {
    const s = sound(1);
    [0, .035, .065, .11].forEach((at, i) => noise(s, { at, length: .03, frame: .004, clock: t => 3800 - 350 * i - 30000 * t, level: fall(.04), gain: .16, pan: .3 + .13 * i }));
    for (const [at, note, length, pan] of [[.17, 'B5', .05, .45], [.22, 'E6', .4, .55], [.34, 'E6', .2, .85]]) voice(s, { at, length, wave: 'quarter', pitch: () => hz(note), level: fall(length * 1.1), gain: at > .3 ? .12 : .45, pan, hall: .2 });
    voice(s, { at: .17, length: .25, wave: 'triangle', pitch: () => hz('E5'), level: fall(.28), gain: .3, hall: .2 });
    return cut(hall(s, { wet: .25, low60: .6, size: .4, predelay: .006 }), 200, 1900, 2);
  }],

  MasterTalk1: ['talk', () => mumble([[112, .1, 4], [128, .07, 5], [104, .12, 3], [120, .07, 5], [92, .17, 3]])],
  MasterTalk2: ['talk', () => mumble([[98, .15, 3], [116, .08, 5], [122, .08, 4], [100, .2, 3]])],
  MasterTalk3: ['talk', () => mumble([[120, .07, 5], [120, .07, 4], [108, .1, 4], [130, .09, 5], [114, .08, 3], [96, .19, 4]])],

  // Tape is pulled off the roll and torn, the box is whole again.
  TapeSaved: ['signal', () => {
    const s = sound(1.3), teeth = (low, high) => t => Math.floor(t / .012 + .001) % 2 ? low : high;
    noise(s, { length: .3, frame: .012, clock: t => 1800 + 5200 * t, level: teeth(.35, .9), gain: .16, pan: .4, hall: .1 });
    voice(s, { length: .3, wave: 'eighth', frame: .012, pitch: t => 300 + 900 * t, level: teeth(.2, .7), gain: .16, pan: .6, hall: .1 });
    noise(s, { at: .3, length: .012, frame: .002, clock: () => 7000, level: fall(.016), gain: .3, hall: .2 });
    for (const [at, note, length] of [[.36, 'C5', .08], [.44, 'G5', .5]]) for (const [late, gain, pan] of [[0, .45, .45], [.14, .12, .85]])
      voice(s, { at: at + late, length, wave: 'quarter', pitch: () => hz(note), level: fall(length * 1.1), gain, pan, hall: .2 });
    voice(s, { at: .36, length: .3, wave: 'triangle', pitch: () => hz('C4'), level: fall(.35), gain: .4, hall: .2 });
    return cut(hall(s, { wet: .3, low60: .9, size: .45, predelay: .008 }), 150, 1900, 2);
  }],

  // Grains run down a wall, two notes ask what is behind it.
  WallFound: ['signal', () => {
    const s = sound(1.45);
    for (let i = 0; i < 7; i++) noise(s, { at: .012 * i + .02 * rnd(), length: .008, frame: .002, clock: () => 2400 + 1800 * rnd(), level: fall(.012), gain: .22 - .02 * i, pan: .3 + .4 * rnd(), hall: .2 });
    for (const [late, gain, pan] of [[0, .5, .42], [.16, .14, .85], [.32, .05, .15]]) {
      voice(s, { at: late, length: .12, wave: 'quarter', pitch: () => hz('E4'), level: fall(.2), gain, pan, hall: .25 });
      voice(s, { at: .14 + late, length: .5, wave: 'quarter', pitch: () => hz('Bb4'), level: fall(.55), gain, pan, hall: .25 });
    }
    voice(s, { at: .14, length: .5, wave: 'triangle', pitch: () => hz('Bb4') / 2, level: fall(.55), gain: .35, hall: .25 });
    return cut(hall(s, { wet: .4, low60: 1.2, size: .55, predelay: .01 }), 150, 1900, 2);
  }],

  WallHit1: ['hit', () => stone(1)],
  WallHit2: ['hit', () => stone(.9)],
  WallHit3: ['hit', () => stone(1.12)],

  // The wall gives way: a crack, slabs fall one after another, grains run down.
  WallBroken: ['blast', () => {
    const s = sound(1.9, 1);
    noise(s, { length: .04, frame: .003, clock: t => 5000 - 70000 * t, level: fall(.05), gain: .5 });
    for (const [at, v, gain] of [[0, 1, 1], [.16, .86, .7], [.29, 1.1, .55], [.47, .8, .6]]) {
      voice(s, { at, length: .4, wave: 'triangle', frame: .008, pitch: t => v * (94 + 140 * Math.exp(-t / .03)), level: fall(.4), gain, hall: .4 });
      noise(s, { at, length: .2, frame: .01, clock: () => 900 * v, level: fall(.2), gain: gain * .3, hall: .3 });
    }
    for (let i = 0; i < 16; i++) noise(s, { at: .25 + .9 * rnd(), length: .006, frame: .002, clock: () => 2200 + 2200 * rnd(), level: fall(.012), gain: .14 - .006 * i, hall: .2 });
    return cut(hall(s, { wet: .35, low60: 1.1, size: .6, predelay: .01 }), 78, 2200);
  }],

  Scuffle1: ['hit', () => scuffle(1)],
  Scuffle2: ['hit', () => scuffle(.9)],
  Scuffle3: ['hit', () => scuffle(1.13)]
};

// ===== Files =====

const PEAK = 10 ** (-3 / 20);
function toBytes(out) {
  let top = 0;
  for (const x of out.dry) for (const v of x) top = Math.max(top, Math.abs(v));
  const bytes = out.dry.map(x => Uint8Array.from(x, (v, i) => {
    const edge = out.loop ? 1 : Math.min(1, i / (.0005 * R), (out.n - 1 - i) / (.05 * R)); // a sound that is played once starts and ends in silence
    return 128 + Math.round(v / top * PEAK * edge * 128);
  }));
  if (out.loop) return bytes;
  let end = out.n;
  while (end > 1 && bytes.every(x => x[end - 1] === 128)) end--;
  return bytes.map(x => x.subarray(0, Math.min(out.n, end + Math.round(.01 * R))));
}
function wav(tracks) {
  const channels = tracks.length, n = tracks[0].length, data = Buffer.alloc(n * channels), h = Buffer.alloc(44);
  for (let i = 0; i < n; i++) for (let c = 0; c < channels; c++) data[i * channels + c] = tracks[c][i];
  h.write('RIFF', 0); h.writeUInt32LE(36 + data.length, 4); h.write('WAVEfmt ', 8); h.writeUInt32LE(16, 16); h.writeUInt16LE(1, 20); h.writeUInt16LE(channels, 22); h.writeUInt32LE(R, 24);
  h.writeUInt32LE(R * channels, 28); h.writeUInt16LE(channels, 32); h.writeUInt16LE(8, 34); h.write('data', 36); h.writeUInt32LE(data.length, 40);
  return Buffer.concat([h, data]);
}

// ===== Measures =====

function fft(re, im) {
  const n = re.length;
  for (let i = 1, j = 0; i < n; i++) { let bit = n >> 1; for (; j & bit; bit >>= 1) j ^= bit; j ^= bit; if (i < j) { [re[i], re[j]] = [re[j], re[i]]; [im[i], im[j]] = [im[j], im[i]]; } }
  for (let len = 2; len <= n; len <<= 1) for (let k = 0; k < len / 2; k++) {
    const c = Math.cos(-TAU * k / len), s = Math.sin(-TAU * k / len);
    for (let i = k; i < n; i += len) { const j = i + len / 2, vr = re[j] * c - im[j] * s, vi = re[j] * s + im[j] * c; re[j] = re[i] - vr; im[j] = im[i] - vi; re[i] += vr; im[i] += vi; }
  }
}
function measure(bytes) {
  const x = bytes.map(track => Float64Array.from(track, v => (v - 128) / 128)), n = x[0].length, size = 2 ** Math.ceil(Math.log2(n)), power = new Float64Array(size / 2);
  let sum = 0, peak = 0, mean = 0;
  for (const track of x) {
    const re = new Float64Array(size), im = new Float64Array(size); re.set(track); fft(re, im);
    for (let k = 1; k < size / 2; k++) power[k] += re[k] ** 2 + im[k] ** 2;
    for (const v of track) { sum += v * v; peak = Math.max(peak, Math.abs(v)); mean += v; }
  }
  const all = power.reduce((a, b) => a + b), share = (low, high) => { let e = 0; for (let k = Math.max(1, Math.ceil(low * size / R)); k < Math.min(size / 2, high * size / R); k++) e += power[k]; return 100 * e / all; };
  let k = 0; for (let e = 0; e < .95 * all; k++) e += power[k];
  const first = Math.min(...x.map(track => { const i = track.findIndex(v => Math.abs(v) > .1 * peak); return i < 0 ? n : i; }));
  const jump = Math.max(...x.map(t => { let most = 0; for (let i = 1; i < n; i++) most = Math.max(most, Math.abs(t[i] - t[i - 1])); return Math.abs(t[0] - t[n - 1]) / most; }));
  return { seconds: n / R, channels: x.length, peak: 20 * Math.log10(peak), crest: 20 * Math.log10(peak / Math.sqrt(sum / n / x.length)), mean: Math.abs(mean / n / x.length),
    sub: share(0, 80), low: share(80, 250), middle: share(250, 2000), high: share(2000, R), p95: k * R / size, start: 1000 * first / R, jump, ends: x.every(t => !t[0] && !t[n - 1]) };
}
const GROUPS = {
  event: { length: [2, 6], channels: 2, own: m => m.low >= 50 || 'less than half in 80-250 Hz' },
  hit: { length: [.1, .4], channels: 1, own: m => m.low >= 50 || 'less than half in 80-250 Hz' },
  signal: { length: [.2, 1.5], channels: 2, own: m => m.p95 <= 2000 && m.middle >= 60 || '95 % must lie below 2 kHz, its base in 250-2000 Hz' },
  click: { length: [.02, .3], channels: 2, own: () => true },
  loop: { length: [10, 20], channels: 2, own: m => m.middle >= 60 || 'less than 60 % in 250-2000 Hz' },
  // Sounds of the level that are longer than a hit: mono, their row has a range.
  fuse: { length: [.88, .91], channels: 1, own: m => m.middle >= 60 || 'less than 60 % in 250-2000 Hz' },
  talk: { length: [.4, 1.2], channels: 1, own: m => m.middle >= 60 || 'less than 60 % in 250-2000 Hz' },
  blast: { length: [.8, 2], channels: 1, own: m => m.low >= 50 || 'less than half in 80-250 Hz' }
};
function mistakes(group, m) {
  const rule = GROUPS[group], own = rule.own(m);
  return [
    m.seconds < rule.length[0] || m.seconds > rule.length[1] ? 'length' : '', m.channels !== rule.channels ? 'channels' : '', Math.abs(m.peak + 3) > .1 ? 'peak' : '',
    m.crest < 10 ? 'crest below 10 dB' : '', m.mean > .002 ? 'constant shift' : '', m.sub > 10 ? 'more than 10 % below 80 Hz' : '', m.seconds > .3 && m.high > 10 ? 'more than 10 % above 2 kHz' : '',
    group === 'loop' ? (m.jump > 1.5 ? 'seam' : '') : (m.start > 5 ? 'late start' : m.ends ? '' : 'edges are not silent'), own === true ? '' : own
  ].filter(Boolean);
}

// ===== All sounds =====

const folder = process.argv[2]; let broken = 0;
fs.mkdirSync(folder, { recursive: true });
console.log('sound              s     peak  crest  <80  80-250  250-2k  >2k %   95 % below');
for (const [name, [group, make]] of Object.entries(RECIPES)) {
  seed = [...name].reduce((sum, letter) => Math.imul(sum, 31) + letter.charCodeAt(0) | 0, 0); // by name: a new sound changes no other
  const bytes = toBytes(make()), m = measure(bytes), wrong = mistakes(group, m);
  fs.writeFileSync(path.join(folder, name + '.wav'), wav(bytes));
  broken += wrong.length;
  console.log(name.padEnd(16), m.seconds.toFixed(2).padStart(5), m.peak.toFixed(1).padStart(6), m.crest.toFixed(1).padStart(6), ...[m.sub, m.low, m.middle, m.high].map(v => v.toFixed(1).padStart(6)), `${Math.round(m.p95)} Hz`.padStart(10), wrong.join('; '));
}
process.exit(broken ? 1 : 0);
