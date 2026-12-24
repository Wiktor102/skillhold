// Sound effects for the racks. They are built from tones and noise, so there is nothing to download.
const { AudioContext } = globalThis;

let audio;
let output;
let noise;
let running = false;
let volume = 1;

function follow() {
	if (running) audio?.resume();
	else audio?.suspend();
}

/** Browsers only allow sound after a click, so call this from one. */
export function setSound(on) {
	audio?.close();
	audio = undefined;
	if (!on) return;
	audio = new AudioContext();
	output = audio.createGain();
	output.gain.value = volume;
	const soften = audio.createBiquadFilter();
	soften.type = "lowpass";
	soften.frequency.value = 5200;
	output.connect(soften).connect(audio.destination);
	noise = audio.createBuffer(1, audio.sampleRate, audio.sampleRate);
	const samples = noise.getChannelData(0);
	for (let i = 0; i < samples.length; i++) samples[i] = Math.random() * 2 - 1;
	follow();
	// Something to hear right away, so it's clear the button worked.
	clack(0, 1, 0.8);
}
/** Holds every sound where it is while the animation stands still. */
export function runSound(next) {
	if (next === running) return;
	running = next;
	follow();
}
export function setVolume(next) {
	volume = next;
	if (audio) output.gain.setTargetAtTime(volume, audio.currentTime, 0.08);
}

function place(pan) {
	const panner = audio.createStereoPanner();
	panner.pan.value = pan;
	panner.connect(output);
	return panner;
}
/** Quick rise, then a fade to nothing. */
function envelope(at, length, level) {
	const gain = audio.createGain();
	gain.gain.setValueAtTime(0, at);
	gain.gain.linearRampToValueAtTime(level, at + 0.002);
	gain.gain.exponentialRampToValueAtTime(0.0001, at + length);
	return gain;
}
function tone(target, at, length, level, from, to = from) {
	const source = audio.createOscillator();
	source.frequency.setValueAtTime(from, at);
	source.frequency.exponentialRampToValueAtTime(to, at + length);
	source.connect(envelope(at, length, level)).connect(target);
	source.start(at);
	source.stop(at + length);
}
function hiss(target, at, length, frequency, q) {
	const source = audio.createBufferSource();
	source.buffer = noise;
	source.loop = true;
	const filter = audio.createBiquadFilter();
	filter.type = "bandpass";
	filter.frequency.value = frequency;
	filter.Q.value = q;
	source.connect(filter).connect(target);
	source.start(at, Math.random());
	source.stop(at + length);
}

/** A disc hits the bottom of a tube, or the disc below it. */
export function clack(pan, row, force, at = audio?.currentTime) {
	if (!audio) return;
	const target = place(pan);
	const level = force ** 1.4;
	const vary = 0.96 + Math.random() * 0.08;
	// The fuller the tube, the less air is left to ring and the higher it sounds.
	tone(target, at, 0.11, 0.11 * level, 390 * (1 + row * 0.17) * vary);
	tone(target, at, 0.045, 0.06 * level, 1730 * vary);
	tone(target, at, 0.025, 0.035 * level, 2890 * vary);
	if (!row) tone(target, at, 0.09, 0.06 * level, 150, 95);
}
/** A nozzle lets go of a disc. */
export function puff(pan) {
	if (!audio) return;
	const at = audio.currentTime;
	const target = place(pan);
	tone(target, at, 0.1, 0.08, 210, 85);
	const air = envelope(at, 0.13, 0.11);
	air.connect(target);
	hiss(air, at, 0.13, 900, 0.8);
}
/** A disc rumbles along the ribs of the hose, from one side to the other. */
export function rumble(from, to, length) {
	if (!audio) return;
	const at = audio.currentTime;
	const target = place(from);
	target.pan.setValueAtTime(from, at);
	target.pan.linearRampToValueAtTime(to, at + length);
	const level = audio.createGain();
	level.gain.setValueAtTime(0, at);
	level.gain.linearRampToValueAtTime(0.13, at + length * 0.2);
	level.gain.setValueAtTime(0.13, at + length * 0.75);
	level.gain.linearRampToValueAtTime(0, at + length);
	const ribs = audio.createOscillator();
	const depth = audio.createGain();
	ribs.type = "triangle";
	ribs.frequency.value = 23;
	depth.gain.value = 0.5;
	const flutter = audio.createGain();
	flutter.gain.value = 0.5;
	ribs.connect(depth).connect(flutter.gain);
	ribs.start(at);
	ribs.stop(at + length);
	flutter.connect(level).connect(target);
	hiss(flutter, at, length, 420, 1.4);
}
/** The tubes open and the discs tumble out. */
export function spill(pan) {
	if (!audio) return;
	for (let i = 0; i < 9; i++) {
		clack(pan, 3 - i * 0.3, 0.55 - i * 0.05, audio.currentTime + i * 0.05 + Math.random() * 0.03);
	}
}
