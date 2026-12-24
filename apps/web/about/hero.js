// Skills as merit badges, embroidered one stitch at a time onto a sash.
const { document, requestAnimationFrame, matchMedia, IntersectionObserver, ResizeObserver, Path2D } = globalThis;

const RADIUS = 92;
const GROUND = 80;
const SPACE = 600;
const PACE = 380;
const ink = "#2b261f";
const cream = "#f3e9d0";
const orange = "#e47e42";
const gold = "#edb34d";
const rust = "#a9502a";
const tan = "#d9c39a";

const clamp = value => Math.max(0, Math.min(1, value));
const mix = (a, b, t) => a + (b - a) * t;
const wobble = (t, speed, decay) => (t < 0 ? 0 : Math.exp(-decay * t) * Math.cos(speed * t));
const noise = seed => {
	const value = Math.sin(seed * 127.1) * 43758.5453;
	return value - Math.floor(value);
};
const shade = (hex, amount) => {
	const channels = [1, 3, 5].map(i => parseInt(hex.slice(i, i + 2), 16));
	return `rgb(${channels.map(channel => Math.round(Math.max(0, Math.min(255, channel * amount)))).join(" ")})`;
};

// Each icon is a list of [path, color, stitch angle in degrees]. Colors a, b and c come from the badge.
const badges = [
	{
		name: "release-notes",
		at: [-101, -185, -7],
		colors: { ground: orange, rim: cream, text: ink, a: cream, b: ink, c: gold },
		icon: [
			["M-13 12h13l5 24h-13z", "b", 0],
			["M-34-14 14-38V22L-34 4z", "a", 82],
			["M-44-15h12V6h-12z", "b", 90],
			["M13-42h9v68h-9z", "c", 0],
			["M30-28 43-37l3 5-13 8zM32-11h15v6H32zM30 8l3-5 13 8-3 5z", "b", 20]
		]
	},
	{
		name: "code-review",
		at: [101, -89, 6],
		colors: { ground: ink, rim: gold, text: cream, a: cream, b: gold, c: orange },
		icon: [
			["M14 8 22 0 46 25l-9 9z", "c", 45],
			["M-6-44a31 31 0 1 0 .1 0z", "b", 10],
			["M-6-36a23 23 0 1 0 .1 0z", "a", 75],
			["M-13-24l4 4-7 7 7 7-4 4-11-11zM1-24l-4 4 7 7-7 7 4 4 11-11z", "ground", 0]
		]
	},
	{
		name: "sql",
		at: [-101, 7, 5],
		colors: { ground: gold, rim: ink, text: ink, a: cream, b: ink, c: orange },
		icon: [
			["M-32-29V21a32 12 0 0 0 64 0V-29z", "b", 90],
			["M-32-13a32 12 0 0 0 64 0v6a32 12 0 0 1-64 0zM-32 5a32 12 0 0 0 64 0v6a32 12 0 0 1-64 0z", "c", 0],
			["M-32-29a32 12 0 1 0 64 0 32 12 0 1 0-64 0z", "a", 0]
		]
	},
	{
		name: "deploy",
		at: [101, 103, -8],
		colors: { ground: cream, rim: rust, text: ink, a: orange, b: ink, c: gold },
		icon: [
			["M-9 16 0 40 9 16z", "c", 90],
			["M-14-2-28 20l14-3zM14-2 28 20l-14-3z", "b", 60],
			["M0-48c19 17 20 42 13 65h-26c-7-23-6-48 13-65z", "a", 0],
			["M0-23a9 9 0 1 0 .1 0z", "b", 90],
			["M0-19a5 5 0 1 0 .1 0z", "ground", 0]
		]
	},
	{
		name: "debug",
		at: [-101, 199, -4],
		colors: { ground: rust, rim: gold, text: cream, a: ink, b: gold, c: cream },
		icon: [
			[
				"M-42-20l3-5 20 11-3 5zM-45 1h24v6h-24zM-40 28l19-13 3 5-19 13zM42-20l-3-5-20 11 3 5zM45 1H21v6h24zM40 28 21 15l-3 5 19 13z",
				"a",
				0
			],
			["M-13-26a13 13 0 0 1 26 0z", "c", 90],
			["M-24 0a24 28 0 1 0 48 0 24 28 0 1 0-48 0z", "a", 20],
			[
				"M-2-27h4v54h-4zM-15-9a5 5 0 1 0 10 0 5 5 0 1 0-10 0zM5-9a5 5 0 1 0 10 0 5 5 0 1 0-10 0zM-14 9a5 5 0 1 0 10 0 5 5 0 1 0-10 0zM4 9a5 5 0 1 0 10 0 5 5 0 1 0-10 0z",
				"b",
				0
			]
		]
	},
	{
		name: "write-docs",
		at: [101, 295, 7],
		colors: { ground: tan, rim: orange, text: ink, a: gold, b: ink, c: rust },
		icon: [
			["M-24 13 14-34 30-21-9 27z", "a", -51],
			["M14-34l8-10 16 13-8 10z", "c", 39],
			["M-24 13-9 27-32 34z", "b", 60]
		]
	}
];

// Turns filled shapes into rows of thread, the way an embroidery machine would.
const scratch = document.createElement("canvas");
scratch.width = scratch.height = 400;
const mask = scratch.getContext("2d", { willReadFrequently: true });

function fill(paint, color, degrees, { length = 26, gap = 2.3 } = {}) {
	mask.setTransform(1, 0, 0, 1, 0, 0);
	mask.clearRect(0, 0, 400, 400);
	mask.setTransform(2, 0, 0, 2, 200, 200);
	mask.fillStyle = "#000";
	paint(mask);
	const pixels = mask.getImageData(0, 0, 400, 400).data;
	const angle = (degrees * Math.PI) / 180;
	const [dx, dy] = [Math.cos(angle), Math.sin(angle)];
	const covered = (along, across) => {
		const x = Math.round((along * dx - across * dy) * 2 + 200);
		const y = Math.round((along * dy + across * dx) * 2 + 200);
		return x >= 0 && y >= 0 && x < 400 && y < 400 && pixels[(y * 400 + x) * 4 + 3] > 120;
	};
	// Thread catches the light differently depending on which way it runs.
	const sheen = 0.93 + 0.14 * Math.abs(Math.sin(angle + 0.5));
	const stitches = [];
	let row = 0;
	for (let across = -96; across <= 96; across += gap, row++) {
		let start;
		const line = [];
		for (let along = -96; along <= 96; along += 0.5) {
			const on = covered(along, across);
			if (on && start === undefined) start = along;
			if (start === undefined) continue;
			const seam = (along + (row % 3) * (length / 3) + 960) % length < 0.5;
			if (!on || (seam && along - start > length * 0.3)) {
				if (along - start > 0.8) line.push([start, along]);
				start = on ? along : undefined;
			}
		}
		if (row % 2) line.reverse();
		for (const [from, to] of line) {
			stitches.push({
				x1: from * dx - across * dy,
				y1: from * dy + across * dx,
				x2: to * dx - across * dy,
				y2: to * dy + across * dx,
				width: gap,
				color,
				light: sheen * (0.95 + noise(stitches.length + across) * 0.1)
			});
		}
	}
	return stitches;
}

function digitize({ name, icon, colors }) {
	const stitches = fill(
		ctx => {
			ctx.beginPath();
			ctx.arc(0, 0, GROUND + 2, 0, 7);
			ctx.fill();
		},
		colors.ground,
		24,
		{ length: 13 }
	);
	for (const [path, color, angle] of icon) {
		stitches.push(
			...fill(
				ctx => {
					ctx.translate(0, -11);
					ctx.fill(new Path2D(path));
				},
				colors[color],
				angle,
				{ gap: 2 }
			)
		);
	}
	stitches.push(
		...fill(
			ctx => {
				ctx.font = "800 17px Bricolage, sans-serif";
				ctx.textAlign = "center";
				ctx.textBaseline = "middle";
				const widths = [...name].map(letter => ctx.measureText(letter).width + 0.9);
				let along = -widths.reduce((sum, width) => sum + width, 0) / 2;
				[...name].forEach((letter, i) => {
					const angle = -(along + widths[i] / 2) / 62;
					along += widths[i];
					ctx.save();
					ctx.rotate(angle);
					ctx.fillText(letter, 0, 63);
					ctx.restore();
				});
			},
			colors.text,
			0,
			{ gap: 1.05 }
		)
	);
	const rim = 218;
	for (let i = 0; i <= rim; i++) {
		const angle = (i / rim) * Math.PI * 2 - Math.PI / 2;
		const lit = 0.86 + 0.2 * Math.max(0, Math.cos(angle + 2.3));
		stitches.push({
			x1: Math.cos(angle) * (GROUND - 2),
			y1: Math.sin(angle) * (GROUND - 2),
			x2: Math.cos(angle + 0.055) * (RADIUS - 1),
			y2: Math.sin(angle + 0.055) * (RADIUS - 1),
			width: 3.1,
			color: colors.rim,
			light: lit + noise(i) * 0.07
		});
	}
	return stitches;
}

function sew(ctx, { x1, y1, x2, y2, width, color, light }) {
	const line = (from, to, thickness, amount) => {
		ctx.strokeStyle = shade(color, amount);
		ctx.lineWidth = thickness;
		ctx.beginPath();
		ctx.moveTo(mix(x1, x2, from), mix(y1, y2, from));
		ctx.lineTo(mix(x1, x2, to), mix(y1, y2, to));
		ctx.stroke();
	};
	line(0, 1, width * 1.25, light * 0.74);
	line(0.04, 0.96, width * 0.72, light);
	if (width > 1.5) line(0.25, 0.7, width * 0.32, light * 1.17);
}

function sash(canvas) {
	const ctx = canvas.getContext("2d");
	const cloth = document.createElement("canvas");
	let ratio = 1;
	let unit = 1;
	let clock = 0;
	let pointer;
	let nextUpdate = 0;
	const still = matchMedia("(prefers-reduced-motion: reduce)").matches;
	const needle = { x: 0, y: 0, shown: 0 };
	const patches = badges.map((badge, i) => ({
		...badge,
		canvas: document.createElement("canvas"),
		progress: 0,
		sewn: 0,
		hover: 0,
		done: -9,
		pulled: 0,
		original: badge.colors,
		start: still ? 1 : [1, 1, 1, 0.42, 1, 0][i]
	}));
	const queue = still ? [] : [patches[3], patches[5]];

	function press(patch, count) {
		const pen = patch.canvas.getContext("2d");
		const scale = unit * ratio;
		if (count < patch.sewn) {
			pen.setTransform(1, 0, 0, 1, 0, 0);
			pen.clearRect(0, 0, patch.canvas.width, patch.canvas.height);
			patch.sewn = 0;
		}
		pen.setTransform(scale, 0, 0, scale, patch.canvas.width / 2, patch.canvas.height / 2);
		pen.lineCap = "round";
		for (; patch.sewn < count; patch.sewn++) sew(pen, patch.stitches[patch.sewn]);
	}

	function weave() {
		cloth.width = canvas.width;
		cloth.height = canvas.height;
		const pen = cloth.getContext("2d");
		const scale = unit * ratio;
		pen.setTransform(scale, 0, 0, scale, cloth.width / 2, cloth.height / 2);
		pen.rotate(0.13);
		pen.shadowColor = "#000a";
		pen.shadowBlur = 26 * scale;
		pen.shadowOffsetX = -7 * scale;
		pen.shadowOffsetY = 8 * scale;
		pen.fillStyle = "#666046";
		pen.fillRect(-226, -480, 452, 960);
		pen.shadowColor = "transparent";
		pen.save();
		pen.beginPath();
		pen.rect(-226, -480, 452, 960);
		pen.clip();
		pen.lineWidth = 0.8;
		for (let i = 0; i < 5200; i++) {
			const x = noise(i) * 460 - 230;
			const y = noise(i + 0.37) * 820 - 410;
			const angle = noise(i + 0.71) * 7;
			pen.strokeStyle = i % 2 ? "#8a83632e" : "#2e2b1d33";
			pen.beginPath();
			pen.moveTo(x, y);
			pen.lineTo(x + Math.cos(angle) * 8, y + Math.sin(angle) * 8);
			pen.stroke();
		}
		pen.restore();
		for (const side of [-1, 1]) {
			pen.fillStyle = "#c0863a";
			pen.fillRect(side * 226 - 5, -480, 10, 960);
			pen.fillStyle = side < 0 ? "#e9b257" : "#8f5f26";
			pen.fillRect(side * 226 - 5, -480, 3, 960);
			pen.strokeStyle = "#e8d9b0";
			pen.lineWidth = 2.4;
			pen.lineCap = "round";
			pen.setLineDash([9, 8]);
			pen.beginPath();
			pen.moveTo(side * 211, -480);
			pen.lineTo(side * 211, 480);
			pen.stroke();
			pen.setLineDash([]);
		}
		// Chalk marks show where every badge belongs.
		pen.strokeStyle = "#ece3c899";
		pen.lineWidth = 1.6;
		pen.setLineDash([5, 6]);
		for (const { at } of badges) {
			pen.beginPath();
			pen.arc(at[0], at[1], RADIUS - 3, 0, 7);
			pen.stroke();
		}
	}

	function resize() {
		ratio = Math.min(globalThis.devicePixelRatio || 1, 2);
		canvas.width = Math.round(canvas.clientWidth * ratio);
		canvas.height = Math.round(canvas.clientHeight * ratio);
		unit = Math.min(canvas.clientHeight / SPACE, canvas.clientWidth / 520);
		weave();
		for (const patch of patches) {
			patch.canvas.width = patch.canvas.height = Math.ceil((RADIUS * 2 + 8) * unit * ratio);
			patch.sewn = 0;
			press(patch, Math.round(patch.progress));
		}
		draw(clock, 0);
	}

	function step(delta) {
		const [patch] = queue;
		if (!patch) {
			if (clock > nextUpdate) {
				// Someone improved a skill, so its badge gets unpicked and sewn again.
				const candidates = patches.slice(0, 5).filter(({ done }) => clock - done > 6);
				const next = candidates[Math.floor(Math.random() * candidates.length)];
				if (next) unpick(next);
			}
			return;
		}
		if (patch.pulled) {
			patch.progress = Math.max(0, patch.progress - patch.stitches.length * delta * 1.25);
			if (!patch.progress) {
				patch.pulled = 0;
				const { colors, original } = patch;
				// The second version swaps the ground and rim threads.
				const { ground, rim, text } = original;
				const dark = [ink, rust].includes(rim);
				patch.colors =
					colors === original
						? { ...original, ground: rim, rim: ground, text: dark ? cream : text === cream ? ink : text }
						: original;
				for (const key of ["a", "b", "c"]) if (patch.colors[key] === patch.colors.ground) patch.colors[key] = ground;
				patch.stitches = digitize(patch);
			}
		} else {
			patch.progress = Math.min(patch.stitches.length, patch.progress + PACE * delta);
			if (patch.progress === patch.stitches.length) {
				patch.done = clock;
				queue.shift();
				nextUpdate = clock + 2.2;
			}
		}
		press(patch, Math.round(patch.progress));
	}
	function unpick(patch) {
		if (queue.includes(patch)) return;
		patch.pulled = 1;
		queue.push(patch);
	}

	function draw(time, delta) {
		clock = time;
		step(delta);
		const scale = unit * ratio;
		ctx.setTransform(1, 0, 0, 1, 0, 0);
		ctx.clearRect(0, 0, canvas.width, canvas.height);
		ctx.drawImage(cloth, 0, 0);
		ctx.setTransform(scale, 0, 0, scale, canvas.width / 2, canvas.height / 2);
		ctx.rotate(0.13);
		const [active] = queue;
		for (const patch of patches) {
			if (patch.sewn === 0) continue;
			const [x, y, tilt] = patch.at;
			const over = pointer && Math.hypot(pointer.x - x, pointer.y - y) < RADIUS;
			patch.hover = mix(patch.hover, over ? 1 : 0, 0.18);
			const pop = clock - patch.done;
			const size = 1 + patch.hover * 0.06 + (pop < 1.2 ? wobble(pop, 15, 5) * 0.07 : 0);
			ctx.save();
			ctx.translate(x, y - patch.hover * 5);
			ctx.rotate((tilt * Math.PI) / 180 + Math.sin(clock * 7) * 0.03 * patch.hover);
			ctx.scale(size, size);
			const half = RADIUS + 4;
			if (patch !== active) {
				ctx.shadowColor = "#0009";
				ctx.shadowBlur = (7 + patch.hover * 16) * scale;
				ctx.shadowOffsetX = -2 * scale;
				ctx.shadowOffsetY = (4 + patch.hover * 9) * scale;
			}
			ctx.drawImage(patch.canvas, -half, -half, half * 2, half * 2);
			ctx.restore();
		}

		needle.shown = mix(needle.shown, active ? 1 : 0, 0.12);
		if (active && active.stitches.length) {
			const stitch =
				active.stitches[Math.min(active.stitches.length - 1, Math.max(0, Math.round(active.progress) - 1))];
			const angle = (active.at[2] * Math.PI) / 180;
			const x = active.at[0] + stitch.x2 * Math.cos(angle) - stitch.y2 * Math.sin(angle);
			const y = active.at[1] + stitch.x2 * Math.sin(angle) + stitch.y2 * Math.cos(angle);
			const ease = needle.shown < 0.05 ? 1 : 0.3;
			needle.x = mix(needle.x, x, ease);
			needle.y = mix(needle.y, y, ease);
			needle.color = stitch.color;
			needle.pulling = active.pulled;
		}
		if (needle.shown > 0.02) drawNeedle();
	}

	function drawNeedle() {
		const { x, y, color, pulling, shown } = needle;
		ctx.save();
		ctx.globalAlpha = clamp(shown * 1.5);
		ctx.translate(x, y);
		ctx.lineCap = "round";
		const plunge = pulling ? 0 : Math.abs(Math.sin(clock * 19)) * 12;
		const eye = pulling ? { x: 0, y: 0 } : { x: 50 + plunge * 0.6, y: -74 - plunge };
		// The working thread trails away from the eye of the needle, or whips loose while unpicking.
		const wave = pulling ? 34 : 9;
		for (const [width, amount] of [
			[4, 0.55],
			[2.6, 1.05]
		]) {
			ctx.strokeStyle = shade(color, amount);
			ctx.lineWidth = width;
			ctx.beginPath();
			ctx.moveTo(eye.x, eye.y);
			ctx.bezierCurveTo(
				eye.x + 40,
				eye.y - 60 + Math.sin(clock * 9) * wave,
				eye.x + 100,
				eye.y + 50 - Math.sin(clock * 11) * wave,
				eye.x + 330,
				eye.y - 150
			);
			ctx.stroke();
		}
		if (!pulling) {
			ctx.translate(plunge * 0.6, -plunge);
			for (const [width, tone] of [
				[7.5, "#1a1712"],
				[5, "#d8d2c2"],
				[1.6, "#fffdf4"]
			]) {
				ctx.strokeStyle = tone;
				ctx.lineWidth = width;
				ctx.beginPath();
				ctx.moveTo(6, -9);
				ctx.lineTo(54, -80);
				ctx.stroke();
			}
			ctx.strokeStyle = "#1a1712";
			ctx.lineWidth = 2.2;
			ctx.beginPath();
			ctx.moveTo(48, -71);
			ctx.lineTo(52, -77);
			ctx.stroke();
		}
		ctx.restore();
	}

	const locate = event => {
		const box = canvas.getBoundingClientRect();
		const x = (event.clientX - box.left - box.width / 2) / unit;
		const y = (event.clientY - box.top - box.height / 2) / unit;
		return { x: x * Math.cos(0.13) + y * Math.sin(0.13), y: y * Math.cos(0.13) - x * Math.sin(0.13) };
	};
	canvas.addEventListener("pointermove", event => {
		if (event.pointerType !== "touch") pointer = locate(event);
	});
	canvas.addEventListener("pointerleave", () => (pointer = undefined));
	canvas.addEventListener("pointerdown", event => {
		const at = locate(event);
		const patch = patches.find(({ at: [x, y] }) => Math.hypot(at.x - x, at.y - y) < RADIUS);
		if (patch?.stitches) unpick(patch);
		// A badge someone picks goes ahead of the ones already waiting.
		queue.sort((a, b) => (b === patch) - (a === patch));
	});
	// The names are sewn in the page's own typeface, so wait for it before digitizing.
	document.fonts.load("800 17px Bricolage").finally(() => {
		for (const patch of patches) {
			patch.stitches = digitize(patch);
			patch.progress = Math.round(patch.stitches.length * patch.start);
		}
		new ResizeObserver(resize).observe(canvas);
	});
	return (time, delta) => {
		if (patches[0].stitches) draw(time, delta);
	};
}

/** Runs `draw` with a clock that only advances while the art is on screen. */
function run(element, draw) {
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
	draw(0, 0);
	new IntersectionObserver(entries => {
		visible = entries.at(-1).isIntersecting;
		request();
	}).observe(element);
	reduced.addEventListener("change", request);
	document.addEventListener("visibilitychange", request);
}

const art = document.querySelector(".hero-art");
run(art, sash(art));
