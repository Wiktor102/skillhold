// Two racks joined by a hose, with the headline standing on it. Whatever drops into one rack is
// swallowed, piped along under the letters and dropped into the other.
import { clack, puff, rumble, runSound, setSound, setVolume, spill } from "./hero-sound.js";

const { document, requestAnimationFrame, matchMedia, IntersectionObserver, ResizeObserver, Path2D } = globalThis;

const MARGIN = 48;
const SIZE = 5;
const ROWS = 4;
const CELL = 45;
const TUBE = 19.5;
const DISC = 18.2;
// Heights are measured down from the stretch of hose that carries the headline.
const LOOP = 52;
const NOZZLE = 88;
const TOP = 144;
const PLATE = { width: SIZE * CELL + 26, height: ROWS * CELL + 20 };
const BASE = TOP + PLATE.height;
const ink = "#342f26";
const tan = "#dbccaf";
const cream = "#f3ecdb";
const orange = "#e47e42";
const gold = "#edb34d";
const rust = "#a9502a";

function circle(ctx, x, y, radius) {
	ctx.beginPath();
	ctx.arc(x, y, radius, 0, Math.PI * 2);
}

// Each design is one skill. The same skill looks the same in both racks.
const skills = [
	ctx => {
		fillDisc(ctx, orange);
		ctx.lineWidth = 5;
		ctx.strokeStyle = cream;
		circle(ctx, 0, 0, 12);
		ctx.stroke();
		ctx.fillStyle = ink;
		circle(ctx, 0, 0, 3.6);
		ctx.fill();
	},
	ctx => {
		fillDisc(ctx, gold);
		ctx.fillStyle = ink;
		for (const x of [-15, -5, 5, 15]) ctx.fillRect(x - 2.4, -22, 4.8, 44);
	},
	ctx => {
		fillDisc(ctx, cream);
		ctx.fillStyle = orange;
		for (let i = 0; i < 4; i++) {
			ctx.beginPath();
			ctx.moveTo(0, 0);
			ctx.arc(0, 0, 22, (i * Math.PI) / 2, (i * Math.PI) / 2 + Math.PI / 4);
			ctx.fill();
		}
	},
	ctx => {
		fillDisc(ctx, "#3c372d");
		ctx.fillStyle = gold;
		ctx.beginPath();
		for (let i = 0; i < 16; i++) {
			const radius = i % 2 ? 6.5 : 14.5;
			ctx.lineTo(Math.sin((i * Math.PI) / 8) * radius, Math.cos((i * Math.PI) / 8) * radius);
		}
		ctx.fill();
		ctx.lineWidth = 2.2;
		ctx.strokeStyle = gold;
		circle(ctx, 0, 0, 18.4);
		ctx.stroke();
	},
	ctx => {
		fillDisc(ctx, rust);
		ctx.fillStyle = cream;
		for (let i = 0; i < 6; i++) {
			circle(ctx, Math.sin((i * Math.PI) / 3) * 11, Math.cos((i * Math.PI) / 3) * 11, 3.3);
			ctx.fill();
		}
		circle(ctx, 0, 0, 3.3);
		ctx.fill();
	}
];
function fillDisc(ctx, color) {
	ctx.fillStyle = color;
	ctx.fillRect(-23, -23, 46, 46);
}

function dropRack(root, headline) {
	const canvas = root.firstElementChild;
	const ctx = canvas.getContext("2d");
	const letters = splitLetters(headline);
	let stage = 1152;
	let trip = 1.9;
	let drop = 0;
	const racks = [
		{ name: "Laptop", x: 12, pan: -0.5 },
		{ name: "Desktop", x: 868, pan: 0.5 }
	].map(rack => ({ ...rack, discs: [], heights: Array(SIZE).fill(0), jolt: 0, nozzle: 2, sway: 0, swayV: 0, puff: 0 }));

	const holes = new Path2D();
	holes.rect(0, 0, PLATE.width, PLATE.height);
	const hatch = (() => {
		const tile = document.createElement("canvas");
		tile.width = tile.height = 6;
		const paint = tile.getContext("2d");
		paint.fillStyle = "#a79576";
		paint.fillRect(0, 0, 6, 6);
		paint.strokeStyle = "#675e4e";
		paint.lineWidth = 1.1;
		paint.beginPath();
		for (const [a, b, c, d] of [
			[-1, 1, 1, -1],
			[-1, 7, 7, -1],
			[5, 7, 7, 5]
		]) {
			paint.moveTo(a, b);
			paint.lineTo(c, d);
		}
		paint.stroke();
		return ctx.createPattern(tile, "repeat");
	})();
	// Every other tube ends higher, so the discs never line up in rows.
	const tubeEnd = column => PLATE.height - (column % 2 ? 27 : 8);
	const slot = (column, row) => ({
		x: 13 + CELL * (column + 0.5),
		y: tubeEnd(column) - DISC - 1 - row * (DISC * 2 + 0.6)
	});
	const tubes = Array.from({ length: SIZE }, (_, column) => ({ x: slot(column, 0).x, end: tubeEnd(column) }));
	for (const { x, end } of tubes) holes.roundRect(x - TUBE, 8, TUBE * 2, end - 8, TUBE);

	const jobs = [];
	let job;
	let lastSkill = 0;
	let nextAuto = 0.5;
	let emptying = 0;
	let clock = 0;

	function choose() {
		const open = [0, 1, 2, 3, 4].filter(column => racks[0].heights[column] < ROWS);
		// Never repeat a skill back to back, so each trip through the hose is easy to follow.
		lastSkill = (lastSkill + 1 + Math.floor(Math.random() * (skills.length - 1))) % skills.length;
		return {
			from: Math.random() < 0.62 ? 0 : 1,
			column: open[Math.floor(Math.random() * open.length)],
			skill: lastSkill
		};
	}
	function release(rack, { column, skill }) {
		rack.puff = 1;
		puff(rack.pan);
		rack.discs.push({
			column,
			skill,
			row: rack.heights[column]++,
			y: NOZZLE + 22 - TOP,
			speed: 60,
			spin: (Math.random() - 0.5) * 2
		});
	}
	// Fill both racks ahead of time so the hero never opens on an empty toy.
	for (const [column, skill] of [
		[0, 0],
		[0, 2],
		[0, 1],
		[1, 3],
		[2, 4],
		[2, 0],
		[3, 2],
		[3, 1],
		[3, 4],
		[4, 0]
	]) {
		for (const rack of racks) {
			const row = rack.heights[column]++;
			rack.discs.push({
				column,
				skill,
				row,
				y: slot(column, row).y,
				speed: 0,
				spin: 0,
				angle: column + row,
				still: true
			});
		}
	}

	function step(time, delta) {
		clock = time;
		if (emptying) {
			if (time > emptying + 1.1) {
				emptying = 0;
				nextAuto = time + 0.3;
				for (const rack of racks) {
					rack.discs = [];
					rack.heights.fill(0);
				}
			}
		} else if (!job) {
			if (racks[0].heights.every(height => height === ROWS) || racks[0].discs.length >= 17) {
				if (time > nextAuto) {
					emptying = time;
					for (const rack of racks) {
						spill(rack.pan);
						for (const disc of rack.discs) Object.assign(disc, { still: false, speed: 0 });
					}
				}
			} else {
				if (!jobs.length && time > nextAuto) jobs.push(choose());
				job = jobs.shift();
				if (job && racks[0].heights[job.column] === ROWS) job = undefined;
			}
		}
		if (job) {
			const settled = racks.every(rack => Math.abs(rack.nozzle - job.column) < 0.02);
			if (job.sent === undefined && settled) {
				job.sent = time;
				release(racks[job.from], job);
				rumble(racks[job.from].pan, racks[1 - job.from].pan, trip);
			}
			if (job.sent !== undefined && time > job.sent + trip) {
				release(racks[1 - job.from], job);
				job = undefined;
				nextAuto = time + 0.6;
			}
		}
		for (const rack of racks) {
			const goal = job?.column ?? rack.hover ?? rack.nozzle;
			const before = rack.nozzle;
			rack.nozzle += (goal - rack.nozzle) * (1 - Math.exp(-13 * delta));
			// The hose lags behind its nozzle and swings back.
			rack.swayV += (-rack.sway * 120 - rack.swayV * 7) * delta - (rack.nozzle - before) * CELL * 9;
			rack.sway += rack.swayV * delta;
			rack.puff *= Math.exp(-9 * delta);
			rack.jolt *= Math.exp(-14 * delta);
			for (const disc of rack.discs) {
				if (disc.still) continue;
				disc.speed += 2100 * delta;
				disc.y += disc.speed * delta;
				disc.angle = (disc.angle ?? disc.spin * 2) + disc.spin * delta * 5;
				const floor = emptying ? 900 : slot(disc.column, disc.row).y;
				if (disc.y >= floor) {
					disc.y = floor;
					if (disc.speed > 260) rack.jolt = 1;
					if (disc.speed > 60 && !emptying) clack(rack.pan, disc.row, disc.speed / 950);
					disc.speed *= -0.3;
					disc.spin *= 0.4;
					if (Math.abs(disc.speed) < 55) disc.still = true;
				}
			}
		}
	}

	const nozzleX = rack => rack.x + slot(rack.nozzle, 0).x;

	function drawRack(rack) {
		ctx.save();
		ctx.translate(rack.x, TOP + rack.jolt * 2.5);
		ctx.lineWidth = 2;
		ctx.strokeStyle = ink;
		ctx.lineJoin = "round";
		const { width, height } = PLATE;
		const shape = (fill, ...points) => {
			ctx.beginPath();
			points.forEach(([x, y]) => ctx.lineTo(x, y));
			ctx.closePath();
			ctx.fillStyle = fill;
			ctx.fill();
			ctx.stroke();
		};
		shape("#eadebf", [0, 0], [20, -13], [width + 20, -13], [width, 0]);
		shape(hatch, [width, 0], [width + 20, -13], [width + 20, height - 13], [width, height]);
		ctx.fillStyle = "#625946";
		ctx.fillRect(1, 1, width - 2, height - 1);
		// The back of each tube is in shade near the top.
		const shade = ctx.createLinearGradient(0, 0, 0, height * 0.75);
		shade.addColorStop(0, "#24211bf0");
		shade.addColorStop(1, "#24211b00");
		ctx.fillStyle = shade;
		ctx.fillRect(1, 1, width - 2, height - 1);
		// Discs disappear into this slot.
		ctx.lineWidth = 5;
		ctx.beginPath();
		ctx.moveTo(18, -7);
		ctx.lineTo(width + 2, -7);
		ctx.stroke();
		ctx.restore();
	}

	function drawDiscs(rack) {
		ctx.save();
		ctx.beginPath();
		ctx.rect(rack.x, 0, PLATE.width, BASE + 1);
		ctx.clip();
		ctx.translate(rack.x, TOP);
		for (const disc of rack.discs) {
			ctx.save();
			ctx.translate(slot(disc.column, 0).x, disc.y);
			ctx.rotate(disc.angle ?? 0);
			circle(ctx, 0, 0, DISC);
			ctx.save();
			ctx.clip();
			ctx.scale(DISC / 21.4, DISC / 21.4);
			skills[disc.skill](ctx);
			ctx.restore();
			circle(ctx, 0, 0, DISC);
			ctx.lineWidth = 2;
			ctx.strokeStyle = ink;
			ctx.stroke();
			ctx.restore();
		}
		ctx.restore();
	}

	function drawFront(rack) {
		ctx.save();
		ctx.translate(rack.x, TOP + rack.jolt * 2.5);
		const { width } = PLATE;
		ctx.fillStyle = "#eadebf";
		ctx.beginPath();
		ctx.moveTo(1, 0);
		ctx.lineTo(9, -5);
		ctx.lineTo(width + 7, -5);
		ctx.lineTo(width, 0);
		ctx.fill();
		ctx.fillStyle = tan;
		ctx.fill(holes, "evenodd");
		ctx.lineWidth = 2;
		ctx.strokeStyle = ink;
		ctx.stroke(holes);
		// Light catches the lower lip of every tube.
		ctx.strokeStyle = "#f3e8cd";
		ctx.lineWidth = 1.4;
		ctx.beginPath();
		for (const { x, end } of tubes) {
			ctx.moveTo(x + TUBE + 1.7, 8 + TUBE);
			ctx.arc(x, end - TUBE, TUBE + 1.7, 0, 2.3);
		}
		ctx.stroke();
		// A reflection down the glass.
		ctx.lineCap = "round";
		ctx.strokeStyle = "#fff6df38";
		ctx.lineWidth = 4;
		ctx.beginPath();
		for (const { x, end } of tubes) {
			ctx.moveTo(x - 11, 28);
			ctx.lineTo(x - 11, end - 30);
		}
		ctx.stroke();
		ctx.restore();

		ctx.save();
		ctx.translate(rack.x - 9, BASE);
		ctx.lineWidth = 2;
		ctx.strokeStyle = ink;
		ctx.lineJoin = "round";
		const base = width + 18;
		ctx.fillStyle = hatch;
		ctx.beginPath();
		ctx.moveTo(base, 0);
		ctx.lineTo(base + 20, -13);
		ctx.lineTo(base + 20, 21);
		ctx.lineTo(base, 34);
		ctx.closePath();
		ctx.fill();
		ctx.stroke();
		ctx.fillStyle = "#514b3d";
		ctx.fillRect(0, 0, base, 34);
		ctx.strokeRect(0, 0, base, 34);
		ctx.strokeStyle = "#8d8369";
		ctx.lineWidth = 1;
		ctx.strokeRect(4.5, 4.5, base - 9, 25);
		ctx.fillStyle = "#f3e8cd";
		ctx.strokeStyle = ink;
		ctx.lineWidth = 1.5;
		ctx.beginPath();
		ctx.roundRect(base / 2 - 47, 6, 94, 22, 2);
		ctx.fill();
		ctx.stroke();
		ctx.fillStyle = "#30271f";
		ctx.font = "650 15px Bricolage, sans-serif";
		ctx.textAlign = "center";
		ctx.textBaseline = "middle";
		ctx.fillText(rack.name, base / 2, 17.5);
		ctx.restore();
	}

	// Out of the nozzle, away from the middle, round a bend, and along under the headline.
	function branch(rack, edge, outward) {
		const x = nozzleX(rack);
		const points = [{ x, y: NOZZLE }];
		const turn = 22;
		for (let i = 0; i <= 8; i++) {
			const angle = (i / 8) * (Math.PI / 2);
			points.push({ x: x + outward * turn * (1 - Math.cos(angle)), y: LOOP + turn - turn * Math.sin(angle) });
		}
		const reach = edge + outward * Math.max(-6, Math.min(8, rack.sway * -0.2 * outward));
		for (let i = 0; i <= 16; i++) {
			const angle = (i / 16) * Math.PI;
			points.push({
				x: reach + outward * (LOOP / 2) * Math.sin(angle),
				y: LOOP / 2 + (LOOP / 2) * Math.cos(angle)
			});
		}
		return points;
	}
	const ripple = x => Math.sin(x * 0.011 + clock * 1.6) * 1.8;

	function drawHose() {
		const ends = [8, stage - 8];
		const corners = [...branch(racks[0], ends[0], -1), ...branch(racks[1], ends[1], 1).reverse()];
		// Even spacing keeps the ribs and the bulge smooth through the bends.
		const points = [];
		let travelled = 0;
		let carry = 0;
		let runStart = 0;
		for (let i = 1; i < corners.length; i++) {
			const from = corners[i - 1];
			const to = corners[i];
			const length = Math.hypot(to.x - from.x, to.y - from.y);
			if (i === corners.length / 2) runStart = travelled;
			for (; carry <= length; carry += 6) {
				const share = carry / length;
				points.push({
					x: from.x + (to.x - from.x) * share,
					y: from.y + (to.y - from.y) * share + (i === corners.length / 2 ? ripple(from.x + carry) : 0),
					nx: -(to.y - from.y) / length,
					ny: (to.x - from.x) / length,
					at: travelled + carry
				});
			}
			carry -= length;
			travelled += length;
		}
		let lump = -400;
		if (job?.sent !== undefined) {
			const share = (clock - job.sent) / trip;
			lump = (job.from ? 1 - share : share) * travelled;
		}
		const swell = at => 17 * Math.exp(-(((at - lump) / 27) ** 2));
		const outline = grow => {
			ctx.beginPath();
			for (const side of [1, -1]) {
				for (let i = 0; i < points.length; i++) {
					const point = points[side > 0 ? i : points.length - 1 - i];
					const half = (9 + swell(point.at) + grow) * side;
					ctx.lineTo(point.x + point.nx * half, point.y + point.ny * half);
				}
			}
			ctx.closePath();
		};
		outline(0);
		ctx.fillStyle = "#7d725a";
		ctx.fill();
		ctx.lineWidth = 1.6;
		ctx.strokeStyle = "#4a4334";
		ctx.beginPath();
		points.forEach((point, i) => {
			if (i % 2) return;
			const half = 9 + swell(point.at);
			ctx.moveTo(point.x + point.nx * half, point.y + point.ny * half);
			ctx.lineTo(point.x - point.nx * half, point.y - point.ny * half);
		});
		ctx.stroke();
		if (lump > 0 && lump < travelled) {
			const at = points.find(point => point.at >= lump) ?? points.at(-1);
			ctx.save();
			outline(-1);
			ctx.clip();
			const glow = ctx.createRadialGradient(at.x, at.y, 5, at.x, at.y, 46);
			glow.addColorStop(0, "#f6b25fe6");
			glow.addColorStop(1, "#e47e4200");
			ctx.fillStyle = glow;
			ctx.fillRect(at.x - 50, at.y - 50, 100, 100);
			ctx.restore();
		}
		outline(0);
		ctx.lineWidth = 2;
		ctx.strokeStyle = "#14120e";
		ctx.stroke();

		// The letters stand on the hose, so they rise and tip as the bulge rolls underneath.
		const height = x => ripple(x) - swell(runStart + x - ends[0]) * 1.5;
		for (const letter of letters) {
			const lift = height(letter.x) * letter.share;
			const slope = (height(letter.x + 9) - height(letter.x - 9)) / 18;
			letter.node.style.transform = `translateY(${lift * letter.unit}px) rotate(${slope * 13 * letter.share}deg)`;
		}
	}

	function drawNozzle(rack) {
		const x = nozzleX(rack);
		const fat = 1 + rack.puff * 0.16;
		ctx.save();
		ctx.translate(x, NOZZLE);
		ctx.scale(fat, 1);
		ctx.lineJoin = "round";
		ctx.strokeStyle = "#1a1712";
		ctx.lineWidth = 2;
		ctx.fillStyle = orange;
		ctx.beginPath();
		ctx.moveTo(-13, 0);
		ctx.lineTo(13, 0);
		ctx.quadraticCurveTo(15, 17, 28, 24);
		ctx.lineTo(28, 40);
		ctx.lineTo(-28, 40);
		ctx.lineTo(-28, 24);
		ctx.quadraticCurveTo(-15, 17, -13, 0);
		ctx.fill();
		ctx.stroke();
		ctx.fillStyle = "#c2622d";
		ctx.beginPath();
		ctx.moveTo(13, 1);
		ctx.quadraticCurveTo(15, 17, 27, 24.5);
		ctx.lineTo(27, 39);
		ctx.lineTo(16, 39);
		ctx.lineTo(16, 27);
		ctx.quadraticCurveTo(8, 18, 6, 1);
		ctx.fill();
		ctx.fillStyle = gold;
		ctx.fillRect(-15.5, -6, 31, 10);
		ctx.strokeRect(-15.5, -6, 31, 10);
		ctx.beginPath();
		ctx.moveTo(-28, 32);
		ctx.lineTo(28, 32);
		ctx.stroke();
		ctx.restore();
	}

	function draw(time, delta) {
		step(time, delta);
		const scale = canvas.width / (stage + MARGIN * 2);
		ctx.setTransform(1, 0, 0, 1, 0, 0);
		ctx.clearRect(0, 0, canvas.width, canvas.height);
		ctx.setTransform(scale, 0, 0, scale, MARGIN * scale, drop * scale);
		ctx.fillStyle = "#12110d";
		for (const rack of racks) {
			ctx.beginPath();
			ctx.ellipse(rack.x + PLATE.width / 2 + 6, BASE + 35, 148, 9, 0, 0, 7);
			ctx.fill();
		}
		for (const rack of racks) {
			drawRack(rack);
			drawDiscs(rack);
			drawFront(rack);
		}
		drawHose();
		for (const rack of racks) drawNozzle(rack);
	}

	function locate(event) {
		const box = canvas.getBoundingClientRect();
		const unit = box.width / (stage + MARGIN * 2);
		const x = (event.clientX - box.left) / unit - MARGIN;
		const y = (event.clientY - box.top) / unit - drop;
		const from = racks.findIndex(rack => x > rack.x - 9 && x < rack.x + PLATE.width + 20);
		if (from < 0 || y < LOOP) return;
		return { from, column: Math.max(0, Math.min(SIZE - 1, Math.floor((x - racks[from].x - 13) / CELL))) };
	}
	root.addEventListener("pointermove", event => {
		if (event.pointerType === "touch") return;
		const at = locate(event);
		root.style.cursor = at ? "pointer" : "";
		for (const rack of racks) rack.hover = at?.column;
		if (at) nextAuto = Math.max(nextAuto, clock + 2.5);
	});
	root.addEventListener("pointerleave", () => racks.forEach(rack => (rack.hover = undefined)));
	root.addEventListener("pointerdown", event => {
		const at = locate(event);
		if (!at || jobs.length > 3 || emptying) return;
		lastSkill = (lastSkill + 1) % skills.length;
		jobs.push({ ...at, skill: lastSkill });
	});

	const stacked = matchMedia("(max-width: 900px)");
	function layOut() {
		stage = stacked.matches ? 620 : 1152;
		trip = stacked.matches ? 1.4 : 1.9;
		racks[1].x = stage - 284;
		const ratio = Math.min(globalThis.devicePixelRatio || 1, 2);
		canvas.width = Math.round(canvas.clientWidth * ratio);
		canvas.height = Math.round(canvas.clientHeight * ratio);
		const box = canvas.getBoundingClientRect();
		const unit = box.width / (stage + MARGIN * 2);
		// An empty inline block sits exactly on the baseline, which is where the hose has to go.
		const probe = document.createElement("i");
		probe.style.display = "inline-block";
		headline.append(probe);
		const baseline = probe.getBoundingClientRect().bottom;
		probe.remove();
		drop = (baseline - box.top) / unit + 11;
		for (const letter of letters) {
			letter.node.style.transform = "";
			const { left, bottom, width } = letter.node.getBoundingClientRect();
			letter.x = (left + width / 2 - box.left) / unit - MARGIN;
			letter.unit = unit;
			// On phones the first line sits on the second, so it only feels part of the bump.
			letter.share = bottom > baseline ? 1 : 0.4;
		}
		draw(clock, 0);
	}
	new ResizeObserver(layOut).observe(root);
	document.fonts.load("650 15px Bricolage").then(layOut);
	return draw;
}
/** Wraps each letter so it can move, while the heading keeps its full text for assistive tech. */
function splitLetters(heading) {
	heading.setAttribute("aria-label", heading.textContent.replace(/\s+/g, " ").trim());
	const letters = [];
	for (const text of [...heading.childNodes].flatMap(node => (node.nodeType === 3 ? node : [...node.childNodes]))) {
		const parts = [...text.data].map(character => {
			if (/\s/.test(character)) return " ";
			const node = document.createElement("span");
			node.className = "letter";
			node.ariaHidden = "true";
			node.textContent = character;
			letters.push({ node, x: 0, unit: 0, share: 0 });
			return node;
		});
		text.replaceWith(...parts);
	}
	return letters;
}

function setButton(button, label, shape) {
	button.innerHTML = `<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor"
		stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="${shape}"/></svg>`;
	button.ariaLabel = label;
}

/** Runs `draw` with a clock that only advances while the art is on screen and nobody paused it. */
function run(element, draw, motion, sound) {
	const reduced = matchMedia("(prefers-reduced-motion: reduce)");
	let frame = 0;
	let visible = false;
	let paused = false;
	let audible = false;
	let last;
	let time = 0;
	function request() {
		const running = visible && !paused && !document.hidden && !reduced.matches;
		runSound(running);
		if (!frame && running) frame = requestAnimationFrame(tick);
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
	function refresh() {
		setButton(motion, ...(paused ? ["Play animation", "M8 5l11 7-11 7Z"] : ["Pause animation", "M8.5 5.5v13m7-13v13"]));
		const speaker = "M3.5 9.5v5H7l5 4v-13l-5 4Z";
		setButton(
			sound,
			...(audible
				? ["Turn sound off", `${speaker}M15.8 9a4.4 4.4 0 0 1 0 6m2.9-8.8a8.4 8.4 0 0 1 0 11.6`]
				: ["Turn sound on", `${speaker}M16.5 9.7l4.6 4.6m0-4.6-4.6 4.6`])
		);
		// Without motion there is nothing to pause or hear, and a click on a rack would have no effect.
		motion.hidden = sound.hidden = reduced.matches;
		element.inert = paused || reduced.matches;
		request();
	}
	draw(0, 0);
	refresh();
	motion.addEventListener("click", () => {
		paused = !paused;
		refresh();
	});
	sound.addEventListener("click", () => {
		audible = !audible;
		setSound(audible);
		refresh();
	});
	// The sound fades as the art scrolls away.
	const steps = { threshold: [0, 0.2, 0.4, 0.6, 0.8, 1] };
	new IntersectionObserver(entries => {
		const { isIntersecting, intersectionRatio } = entries.at(-1);
		visible = isIntersecting;
		setVolume(intersectionRatio);
		request();
	}, steps).observe(element);
	reduced.addEventListener("change", refresh);
	document.addEventListener("visibilitychange", request);
}

const art = document.querySelector(".hero-art");
run(
	art,
	dropRack(art, document.querySelector("#headline")),
	document.querySelector(".motion"),
	document.querySelector(".sound")
);
