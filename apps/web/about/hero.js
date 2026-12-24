// A flip-dot wall. Every dot is a two-sided disc that turns over to show its color.
const { document, requestAnimationFrame, matchMedia, IntersectionObserver, ResizeObserver } = globalThis;

const OFF = "#2e2b24";
const ORANGE = "#e47e42";
const GOLD = "#edb34d";
const CREAM = "#f3ecdb";
const FLIP = 0.3;
const STEPS = 16;

const inside = (x, y, left, top, width, height) => x >= left && x < left + width && y >= top && y < top + height;
const clamp = value => Math.max(0, Math.min(1, value));

function skill(x, y, size = 1) {
	const distance = Math.hypot(x, y) / size;
	if (distance < 2.3) return GOLD;
	return distance > 5.4 && distance < 8.7 ? CREAM : OFF;
}

// Rings travel out across the whole wall and leave the Skillhold mark behind.
function mark(x, y, t) {
	const distance = Math.hypot(x, y);
	const front = t * 17;
	if (Math.abs(distance - front) < 1.5 || Math.abs(distance - front + 6) < 0.9) return ORANGE;
	return distance < front ? skill(x, y) : OFF;
}

// A skill hops out of its folder and drops back in.
function folder(x, y, t) {
	if (inside(x, y, -9, 1, 19, 8)) return y === 1 ? CREAM : GOLD;
	const jump = clamp((t - 0.7) / 1.9);
	const lift = 4 * jump * (1 - jump) * 12;
	const disc = Math.hypot(x, y - 4 + lift);
	if (y < 1 && disc < 4.6) return disc < 1.2 ? OFF : disc > 2.5 ? CREAM : ORANGE;
	if (inside(x, y, -9, -1, 19, 2) || inside(x, y, -8, -3, 7, 2)) return ORANGE;
	return OFF;
}

// The laptop hands its skill to the desktop, whose screen lights up on arrival.
function computers(x, y, t) {
	const flight = clamp((t - 0.9) / 1.3);
	const sent = flight > 0;
	const landed = flight === 1;
	const hop = { x: -7 + 14 * flight, y: 1 - 4 * flight * (1 - flight) * 9 };
	if (sent && !landed && Math.hypot(x - hop.x, y - hop.y) < 2.4)
		return x === Math.round(hop.x) && y === Math.round(hop.y) ? OFF : GOLD;
	const screen = (dx, dy, has) => {
		if (!has) return OFF;
		const distance = Math.hypot(dx, dy);
		return distance < 0.8 ? OFF : distance < 2.4 ? GOLD : has === "new" ? ORANGE : OFF;
	};
	if (inside(x, y, -11, -2, 9, 7)) return screen(x + 7, y - 1, !sent || t > 2.8 ? "old" : false);
	if (inside(x, y, -12, -3, 11, 9)) return CREAM;
	if (inside(x, y, -13, 7, 13, 1)) return CREAM;
	if (inside(x, y, 3, -3, 9, 7)) return screen(x - 7, y, landed && (t < 2.8 ? "new" : "old"));
	if (inside(x, y, 2, -4, 11, 9)) return CREAM;
	if (inside(x, y, 6, 5, 3, 1)) return CREAM;
	if (inside(x, y, 2, 6, 11, 2)) return x === 10 && y === 6 ? ORANGE : CREAM;
	return OFF;
}

// A very pleased skill. Its eyes follow the pointer, and it winks.
function face(x, y, t, gaze) {
	const distance = Math.hypot(x, y);
	if (distance >= 9.4) return OFF;
	if (distance >= 8.3) return ORANGE;
	const wink = t > 1.7 && t < 2.15;
	const ex = x - gaze.x;
	const ey = y - gaze.y;
	if (inside(ex, ey, -4, -4, 2, 4)) return OFF;
	if (inside(ex, ey, 3, -4, 2, 4) && (!wink || ey === -1)) return OFF;
	if (wink && inside(ex, ey, 2, -1, 4, 1)) return OFF;
	if (y >= 2 && distance > 4.6 && distance < 6.5 && Math.abs(x) < 6) return OFF;
	return GOLD;
}

const program = [
	[mark, 3.4],
	[folder, 3.3],
	[computers, 4],
	[face, 3.4]
];
const programLength = program.reduce((sum, [, length]) => sum + length, 0);

function pictureAt(x, y, time, gaze) {
	let t = time < 0 ? -1 : time % programLength;
	if (t < 0) return OFF;
	for (const [scene, length] of program) {
		if (t < length) return scene(x, y, t, gaze);
		t -= length;
	}
	return OFF;
}

function flipDots(canvas) {
	const ctx = canvas.getContext("2d");
	let dots = [];
	let pitch = 0;
	let ratio = 1;
	const stamps = new Map();
	let columns = 0;
	let rows = 0;
	let shift = 0;
	const gaze = { x: 0, y: 0 };
	let now = 0;
	let shock;

	// Each position of a turning disc is drawn once, then stamped wherever it is needed.
	function stamp(color, step) {
		const key = color + step;
		if (stamps.has(key)) return stamps.get(key);
		const sprite = document.createElement("canvas");
		sprite.width = sprite.height = Math.round(pitch * ratio);
		const pen = sprite.getContext("2d");
		const lit = color !== OFF;
		const radius = pitch * 0.42;
		const circle = (size, from = 0, to = 7) => {
			pen.beginPath();
			pen.arc(0, 0, size, from, to);
		};
		pen.scale(ratio, ratio);
		pen.fillStyle = "#201e19";
		pen.fillRect(0, 0, pitch, pitch);
		pen.translate(pitch / 2, pitch / 2);
		pen.fillStyle = "#161410";
		circle(pitch * 0.46);
		pen.fill();
		// Discs turn on a diagonal pin, as they do on real boards.
		pen.rotate(-Math.PI / 4);
		pen.scale(1, Math.max(0.09, Math.abs(Math.cos((step / STEPS) * Math.PI))));
		pen.fillStyle = color;
		circle(radius);
		pen.fill();
		pen.lineWidth = pitch * 0.055;
		pen.strokeStyle = lit ? "#fff6" : "#fff1";
		circle(radius * 0.9, -2.2, -0.2);
		pen.stroke();
		pen.strokeStyle = lit ? "#5a270f66" : "#0004";
		circle(radius * 0.93, 0.7, 2.6);
		pen.stroke();
		if (step < STEPS) {
			pen.fillStyle = step < STEPS / 2 ? "#0006" : "#fff3";
			circle(radius);
			pen.fill();
		}
		stamps.set(key, sprite);
		return sprite;
	}
	function paint({ left, top, face: color, back, turn }) {
		const step = Math.ceil(turn * STEPS);
		ctx.drawImage(stamp(step < STEPS / 2 ? back : color, step), left, top);
	}

	function resize() {
		const width = canvas.clientWidth;
		const height = canvas.clientHeight;
		ratio = Math.min(globalThis.devicePixelRatio || 1, 2);
		canvas.width = Math.round(width * ratio);
		canvas.height = Math.round(height * ratio);
		// Whole device pixels keep the stamps sharp.
		pitch = Math.ceil(Math.max(width / 33, height / 27, 11) * ratio) / ratio;
		stamps.clear();
		// Odd counts give the pictures a true middle dot.
		columns = Math.ceil(width / pitch) | 1;
		rows = Math.ceil(height / pitch) | 1;
		// Beside the copy, pictures sit right of center to stay clear of the headline.
		shift = width < globalThis.innerWidth * 0.9 ? 2 : 0;
		const offsetX = (width - columns * pitch) / 2;
		const offsetY = (height - rows * pitch) / 2;
		dots = [];
		for (let row = 0; row < rows; row++) {
			for (let column = 0; column < columns; column++) {
				const x = column - (columns >> 1) - shift;
				const y = row - (rows >> 1);
				const dot = {
					x,
					y,
					left: Math.round((offsetX + column * pitch) * ratio),
					top: Math.round((offsetY + row * pitch) * ratio)
				};
				// The picture sweeps in from the left with a little mechanical slop.
				dot.delay = (x + (columns >> 1)) * 0.013 + Math.random() * 0.07;
				dot.face = dot.back = pictureAt(x, y, now - dot.delay, gaze);
				dot.turn = 1;
				dot.pressedUntil = 0;
				dots.push(dot);
				paint(dot);
			}
		}
	}

	function draw(time, delta) {
		now = time;
		for (const dot of dots) {
			let target = pictureAt(dot.x, dot.y, time - dot.delay, gaze);
			let pressed = time < dot.pressedUntil;
			if (shock) {
				const front = (time - shock.time) * 26;
				pressed ||= Math.abs(Math.hypot(dot.x - shock.x, dot.y - shock.y) - front) < 1.6;
				if (front > 60) shock = undefined;
			}
			if (pressed) target = target === OFF ? ORANGE : OFF;
			if (dot.turn < 1) {
				dot.turn = Math.min(1, dot.turn + delta / FLIP);
				paint(dot);
			} else if (target !== dot.face) {
				dot.back = dot.face;
				dot.face = target;
				dot.turn = 0.001;
			}
		}
	}

	const cell = event => {
		const box = canvas.getBoundingClientRect();
		return {
			x: (event.clientX - box.left - box.width / 2) / pitch - shift,
			y: (event.clientY - box.top - box.height / 2) / pitch
		};
	};
	// The copy sits above the wall, so listen on the whole hero.
	const hero = canvas.closest(".studio");
	hero.addEventListener("pointermove", event => {
		const at = cell(event);
		gaze.x = Math.sign(Math.trunc(at.x / 7));
		gaze.y = Math.sign(Math.trunc(at.y / 7));
		for (const dot of dots) {
			if (Math.hypot(dot.x - at.x, dot.y - at.y) < 1.8) dot.pressedUntil = now + 0.45 + Math.random() * 0.5;
		}
	});
	canvas.addEventListener("pointerdown", event => (shock = { ...cell(event), time: now }));
	new ResizeObserver(resize).observe(canvas);
	return draw;
}

/** Runs `draw` with a clock that only advances while the art is on screen. */
function run(element, draw, still) {
	const reduced = matchMedia("(prefers-reduced-motion: reduce)");
	let frame = 0;
	let visible = false;
	let last;
	let time = 0;
	function request() {
		if (!frame && visible && !document.hidden && !reduced.matches) frame = requestAnimationFrame(tick);
		else if (!frame) last = undefined;
	}
	function tick(now) {
		frame = 0;
		const delta = Math.min((now - (last ?? now)) / 1000, 0.05);
		time += delta;
		last = now;
		draw(time, delta);
		request();
	}
	draw(reduced.matches ? still : 0, 1);
	new IntersectionObserver(entries => {
		visible = entries.at(-1).isIntersecting;
		request();
	}).observe(element);
	reduced.addEventListener("change", request);
	document.addEventListener("visibilitychange", request);
}

const art = document.querySelector(".hero-art");
run(art, flipDots(art), 2.6);
