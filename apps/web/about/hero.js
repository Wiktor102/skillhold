// A Tower of Hanoi that plays itself on top of the headline. Skills travel from the laptop to the
// desktop by way of the server, and the letters give a little under each one.
const { document, requestAnimationFrame, matchMedia, IntersectionObserver, ResizeObserver } = globalThis;

const FLOOR = 270;
const THICK = 28;
const TIP = FLOOR - 5 * THICK - 22;
const DEPTH = 32;
const UNDERSIDE = FLOOR + DEPTH + 30;
const TILT = 0.2;
const ink = "#342f26";
const cream = "#f3ecdb";

// Largest first. Disc 0 is always at the bottom of whichever stack holds it.
const discs = [
	{ name: "release-notes", size: 1, peg: 0, color: "#e47e42", ring: cream, text: ink },
	{ name: "code-review", size: 0.84, peg: 0, color: "#f0e4c8", ring: "#e47e42", text: ink },
	{ name: "write-tests", size: 0.69, peg: 2, color: "#edb34d", ring: ink, text: ink },
	{ name: "deploy", size: 0.55, peg: 1, color: "#a9502a", ring: "#edb34d", text: cream },
	{ name: "sql", size: 0.42, peg: 1, color: "#f0e4c8", ring: "#a9502a", text: ink }
].map(disc => ({ ...disc, lift: 0, landed: -9 }));

const clamp = value => Math.max(0, Math.min(1, value));
const smooth = value => clamp(value) ** 2 * (3 - 2 * clamp(value));
const mix = (a, b, t) => a + (b - a) * t;
const wobble = (t, speed = 17, decay = 7) => (t < 0 ? 0 : Math.exp(-decay * t) * Math.cos(speed * t));

const reduced = matchMedia("(prefers-reduced-motion: reduce)");

function tower(root, headline) {
	const canvas = root.firstElementChild;
	const ctx = canvas.getContext("2d");
	const words = splitWords(headline);
	let stage = 1152;
	let pegs = [192, 576, 960];
	let widest = 150;
	let drop = 0;
	// How far the board has sunk, and how far it leans towards the heavier end.
	const sag = { value: 0, speed: 0 };
	const lean = { value: 0, speed: 0 };
	let clock = 0;
	let goal = 2;
	let move;
	let held;
	let hover;
	let refusal = -9;
	let nextAuto = 0.9;
	let party = -9;
	const shaken = [-9, -9, -9];

	const hatch = (() => {
		const tile = document.createElement("canvas");
		tile.width = tile.height = 6;
		const paint = tile.getContext("2d");
		paint.strokeStyle = "#2b1c0f";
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

	const stack = peg => discs.filter(disc => disc.peg === peg && disc !== held && disc !== move?.disc);
	const top = peg => stack(peg).at(-1);
	const accepts = (peg, disc) => !top(peg) || top(peg).size > disc.size;

	// Works from any position, so the game carries on wherever a visitor leaves it.
	function nextMove() {
		let target = goal;
		let next;
		for (const disc of discs) {
			if (disc.peg === target) continue;
			next = { disc, to: target };
			target = 3 - disc.peg - target;
		}
		return next;
	}
	function start(disc, to, carried) {
		const flips = [0, 0, 0, 1, 2][discs.indexOf(disc)];
		const direction = Math.sign(to - disc.peg);
		move = {
			disc,
			from: disc.peg,
			to,
			start: clock,
			carried,
			flips: flips * direction,
			direction,
			base: stack(to).length
		};
		move.lift = carried ? 0 : 0.3;
		move.fly = disc.peg === to ? 0 : 0.42 + Math.abs(to - disc.peg) * 0.16;
	}

	function step() {
		if (move) {
			const t = clock - move.start;
			if (t >= move.lift + move.fly + 0.2) {
				move.disc.peg = move.to;
				move.disc.landed = clock;
				shaken[move.to] = clock;
				sag.speed += 150 * move.disc.size;
				lean.speed += (move.to - 1) * 0.11 * move.disc.size;
				move = undefined;
				nextAuto = Math.max(nextAuto, clock + 0.42);
			}
		} else if (clock > nextAuto) {
			if (held) {
				const disc = held;
				held = undefined;
				start(disc, disc.peg, true);
				return;
			}
			const next = nextMove();
			if (next) start(next.disc, next.to, false);
			else {
				party = clock;
				goal = 2 - goal;
				nextAuto = clock + 2.6;
			}
		}
	}

	function drawStick(peg, from, to = TIP) {
		if (from <= to) return;
		const x = pegs[peg];
		const sway = wobble(clock - shaken[peg], 21, 5) * 3.5;
		const at = y => x + sway * ((FLOOR - y) / (FLOOR - TIP)) ** 2;
		ctx.lineCap = "round";
		for (const [width, color, offset] of [
			[15, "#1b1813", 0],
			[11, "#a79576", 0],
			[3, "#eadebf", -2.5]
		]) {
			ctx.strokeStyle = color;
			ctx.lineWidth = width;
			ctx.beginPath();
			ctx.moveTo(at(from) + offset, from);
			ctx.quadraticCurveTo(at((from + to) / 2) + offset, (from + to) / 2, at(to) + offset, to);
			ctx.stroke();
		}
		ctx.lineCap = "butt";
	}

	// `pitch` turns the disc head over heels and `yaw` spins it like a plate.
	function drawDisc(disc, x, y, { pitch = 0, yaw = 0, squash = 0, roll = 0 } = {}) {
		const angle = Math.asin(TILT) + pitch;
		const radius = disc.size * widest * (1 + squash * 0.07);
		const half = (THICK / 2) * (1 - squash * 0.28);
		const facing = Math.sin(angle) >= 0 ? 1 : -1;
		const depth = Math.max(0.6, radius * Math.abs(Math.sin(angle)));
		const near = -half * Math.cos(angle) * facing;
		const far = -near;
		ctx.save();
		ctx.translate(x, y);
		ctx.rotate(roll);
		ctx.lineWidth = 2;
		ctx.strokeStyle = ink;
		ctx.lineJoin = "round";
		const body = () => {
			ctx.beginPath();
			ctx.moveTo(-radius, near);
			ctx.lineTo(-radius, far);
			ctx.ellipse(0, far, radius, depth, 0, Math.PI, far > near ? 0 : Math.PI * 2, far > near);
			ctx.lineTo(radius, near);
			ctx.ellipse(0, near, radius, depth, 0, 0, Math.PI, far < near);
			ctx.closePath();
		};
		body();
		ctx.fillStyle = disc.color;
		ctx.fill();
		ctx.save();
		ctx.clip();
		ctx.globalAlpha = 0.4;
		ctx.fillStyle = hatch;
		ctx.fillRect(radius * 0.66, -radius * 2, radius, radius * 4);
		ctx.globalAlpha = 0.5;
		ctx.fillStyle = "#fff4d8";
		ctx.fillRect(-radius * 0.93, -radius * 2, 4, radius * 4);
		ctx.restore();
		body();
		ctx.stroke();

		const upright = Math.cos(angle) * facing;
		if (upright > 0.35) {
			ctx.fillStyle = disc.text;
			ctx.font = `700 ${Math.max(13, 18 * disc.size)}px ui-monospace, "Courier New", monospace`;
			ctx.textAlign = "center";
			ctx.textBaseline = "middle";
			const advance = ctx.measureText("m").width / radius;
			[...disc.name].forEach((letter, i) => {
				let around = (i - (disc.name.length - 1) / 2) * advance + yaw;
				around = Math.atan2(Math.sin(around), Math.cos(around));
				if (Math.abs(around) > 1.42) return;
				ctx.save();
				ctx.translate(Math.sin(around) * radius, Math.cos(around) * depth + 1);
				ctx.transform(Math.cos(around), -Math.sin(around) * TILT, 0, upright, 0, 0);
				ctx.fillText(letter, 0, 0);
				ctx.restore();
			});
		}

		const face = (size, fill) => {
			ctx.beginPath();
			ctx.ellipse(0, near, radius * size, depth * size, 0, 0, Math.PI * 2);
			ctx.fillStyle = fill;
			ctx.fill();
		};
		face(1, disc.color);
		ctx.fillStyle = "#fff4d82e";
		ctx.fill();
		ctx.stroke();
		face(0.76, disc.ring);
		face(0.52, disc.color);
		ctx.fillStyle = "#fff4d82e";
		ctx.fill();
		face(Math.max(0.13, 11 / radius), "#201c16");
		ctx.restore();
		return near;
	}

	function drawBoard() {
		const back = FLOOR - DEPTH;
		const front = FLOOR + DEPTH;
		// The board throws a thin shadow onto the letters underneath it.
		const shade = ctx.createLinearGradient(0, UNDERSIDE, 0, UNDERSIDE + 13);
		shade.addColorStop(0, "#201e19b0");
		shade.addColorStop(1, "#201e1900");
		ctx.fillStyle = shade;
		ctx.fillRect(0, UNDERSIDE, stage - 36, 13);
		const shape = (fill, points) => {
			ctx.beginPath();
			for (const [x, y] of points) ctx.lineTo(x, y);
			ctx.closePath();
			ctx.fillStyle = fill;
			ctx.fill();
			ctx.stroke();
		};
		ctx.lineWidth = 2;
		ctx.strokeStyle = ink;
		ctx.lineJoin = "round";
		shape("#cdbc9b", [
			[1, front],
			[37, back],
			[stage - 1, back],
			[stage - 37, front]
		]);
		shape("#a79576", [
			[stage - 37, front],
			[stage - 1, back],
			[stage - 1, back + 30],
			[stage - 37, UNDERSIDE]
		]);
		ctx.globalAlpha = 0.6;
		ctx.fillStyle = hatch;
		ctx.fill();
		ctx.globalAlpha = 1;
		shape("#514b3d", [
			[1, front],
			[stage - 37, front],
			[stage - 37, UNDERSIDE],
			[1, UNDERSIDE]
		]);
		ctx.strokeStyle = "#8d8369";
		ctx.lineWidth = 1;
		ctx.strokeRect(5.5, front + 4.5, stage - 47, 21);
		["Laptop", "Your server", "Desktop"].forEach((name, i) => {
			const x = pegs[i] - 17;
			ctx.beginPath();
			ctx.roundRect(x - 56, front + 4, 112, 22, 2);
			ctx.fillStyle = "#f3e8cd";
			ctx.strokeStyle = ink;
			ctx.lineWidth = 1.5;
			ctx.fill();
			ctx.stroke();
			ctx.fillStyle = "#30271f";
			ctx.font = "650 15px Bricolage, sans-serif";
			ctx.textAlign = "center";
			ctx.textBaseline = "middle";
			ctx.fillText(name, x, front + 15.5);
		});
	}

	function travelling() {
		const { disc, from, to, lift, fly, carried, flips, direction, base } = move;
		const t = clock - move.start;
		const rest = FLOOR - (stack(from).length + 0.5) * THICK;
		const high = TIP - 24;
		if (t < lift) return { disc, x: pegs[from], y: mix(rest, high, 1 - (1 - t / lift) ** 2), peg: from };
		if (t < lift + fly) {
			const u = (t - lift) / fly;
			const reach = 14 + Math.abs(to - from) * 8;
			return {
				disc,
				x: mix(pegs[from], pegs[to], u),
				y: high - 4 * u * (1 - u) * reach,
				pitch: flips * smooth(u) * Math.PI * 2,
				yaw: smooth(u) * Math.PI * 2 * direction,
				roll: Math.sin(u * Math.PI * 2) * (flips ? 0.12 : 0.3) * direction,
				peg: carried && from === to ? to : undefined
			};
		}
		const u = clamp((t - lift - fly) / 0.2);
		return { disc, x: pegs[to], y: mix(high, FLOOR - (base + 0.5) * THICK, u * u), peg: to };
	}

	// The board rests on the letters like a plank on foam: it sinks, tips and springs back.
	function settle(delta) {
		const load = discs.filter(disc => disc !== move?.disc && disc !== held);
		const torque = load.reduce((sum, disc) => sum + (disc.peg - 1) * disc.size, 0);
		for (const [spring, goal, pull, damping] of [
			[sag, load.length * 0.7, 420, 13],
			[lean, torque * 0.0034, 300, 10]
		]) {
			if (reduced.matches) spring.value = goal;
			spring.speed += ((goal - spring.value) * pull - spring.speed * damping) * delta;
			spring.value += spring.speed * delta;
		}
		for (const word of words) {
			const sunk = sag.value + Math.sin(lean.value) * (word.x - stage / 2);
			const height = 1 - sunk / word.height;
			word.node.style.transform = `scale(${1 + (1 - height) * 0.12}, ${height})`;
		}
	}

	function draw(time) {
		const delta = Math.min(0.05, time - clock);
		clock = time;
		step();
		settle(delta);
		const scale = canvas.width / stage;
		ctx.setTransform(1, 0, 0, 1, 0, 0);
		ctx.clearRect(0, 0, canvas.width, canvas.height);
		ctx.setTransform(scale, 0, 0, scale, 0, (drop + sag.value) * scale);
		ctx.translate(stage / 2, UNDERSIDE);
		ctx.rotate(lean.value);
		ctx.translate(-stage / 2, -UNDERSIDE);
		drawBoard();
		let loose;
		if (move) loose = travelling();
		else if (held) {
			const no = wobble(clock - refusal, 38, 6) * (clock - refusal < 1 ? 11 : 0);
			loose = {
				disc: held,
				x: pegs[held.peg] + no,
				y: TIP - 26 + Math.sin(clock * 5) * 4,
				yaw: Math.sin(clock * 2) * 0.25
			};
		}
		pegs.forEach((x, peg) => {
			const pile = stack(peg);
			let surface = FLOOR;
			ctx.fillStyle = "#3a3123";
			ctx.beginPath();
			ctx.ellipse(x, FLOOR, 14, 5, 0, 0, 7);
			ctx.fill();
			pile.forEach((disc, i) => {
				const since = clock - disc.landed;
				const hit = clock - shaken[peg] - (pile.length - 1 - i) * 0.035;
				const squash = Math.max(-0.5, wobble(since < 1 ? since : hit, 19, 8));
				const cheer = clock - party - i * 0.09;
				const jump =
					cheer > 0 && cheer < 1.5
						? Math.abs(Math.sin(cheer * Math.PI * 2)) * 22 * (1 - cheer / 1.5) * (0.4 + i * 0.3)
						: 0;
				const raised = hover === peg && i === pile.length - 1 && !held && !move ? 1 : 0;
				disc.lift = mix(disc.lift, raised * 9, 0.25);
				const y = FLOOR - (i + 0.5) * THICK - jump - disc.lift + (squash > 0 ? squash * 2.5 : 0);
				surface =
					y +
					drawDisc(disc, x, y, { squash, yaw: cheer > 0 && cheer < 1.5 ? smooth(cheer / 1.4) * Math.PI * 2 : 0 });
			});
			drawStick(peg, surface);
			if (loose?.peg === peg) {
				const near = drawDisc(loose.disc, loose.x, loose.y, loose);
				drawStick(peg, loose.y + near);
			}
		});
		if (loose && loose.peg === undefined) drawDisc(loose.disc, loose.x, loose.y, loose);
	}

	const locate = event => {
		const box = canvas.getBoundingClientRect();
		return Math.max(0, Math.min(2, Math.floor(((event.clientX - box.left) / box.width) * 3)));
	};
	root.addEventListener("pointermove", event => {
		if (event.pointerType !== "touch") hover = locate(event);
	});
	root.addEventListener("pointerleave", () => (hover = undefined));
	root.addEventListener("pointerdown", event => {
		nextAuto = clock + 5;
		if (move) return;
		const peg = locate(event);
		if (!held) {
			held = top(peg);
			if (held) shaken[peg] = clock;
		} else if (accepts(peg, held)) {
			const disc = held;
			held = undefined;
			start(disc, peg, true);
		} else refusal = clock;
	});
	const stacked = matchMedia("(max-width: 700px)");
	function layOut() {
		stage = stacked.matches ? 620 : 1152;
		pegs = stacked.matches ? [116, 304, 492] : [186, 566, 946];
		widest = stacked.matches ? 90 : 148;
		const ratio = Math.min(globalThis.devicePixelRatio || 1, 2);
		canvas.width = Math.round(canvas.clientWidth * ratio);
		canvas.height = Math.round(canvas.clientHeight * ratio);
		const box = canvas.getBoundingClientRect();
		const unit = box.width / stage;
		// The tallest letters hold the board up, so find out how far they reach.
		const type = globalThis.getComputedStyle(headline);
		ctx.font = `${type.fontWeight} ${type.fontSize} ${type.fontFamily}`;
		const tallest = ctx.measureText(headline.textContent).actualBoundingBoxAscent;
		const probe = document.createElement("i");
		probe.style.display = "inline-block";
		words[0].node.style.transform = "";
		words[0].node.append(probe);
		const baseline = probe.getBoundingClientRect().bottom;
		probe.remove();
		drop = (baseline - tallest - box.top) / unit - UNDERSIDE - 1;
		for (const word of words) {
			word.node.style.transform = "";
			const { left, width, top } = word.node.getBoundingClientRect();
			word.x = (left + width / 2 - box.left) / unit;
			word.height = tallest / unit;
			word.node.style.transformOrigin = `50% ${baseline - words[0].node.getBoundingClientRect().top}px`;
			// Only the line right under the board gets squeezed.
			if (top > baseline) word.height = Infinity;
		}
		draw(clock);
	}
	new ResizeObserver(layOut).observe(root);
	document.fonts.load("650 15px Bricolage").then(layOut);
	return draw;
}

/** Wraps whole words, so the headline still reads and wraps as plain text. */
function splitWords(heading) {
	const words = [];
	for (const text of [...heading.childNodes].flatMap(node => (node.nodeType === 3 ? node : [...node.childNodes]))) {
		const parts = text.data.split(/(\s+)/).map(part => {
			if (!part.trim()) return part;
			const node = document.createElement("span");
			node.className = "word";
			node.textContent = part;
			words.push({ node, x: 0, height: Infinity });
			return node;
		});
		text.replaceWith(...parts);
	}
	return words;
}

/** Runs `draw` with a clock that only advances while the art is on screen. */
function run(element, draw) {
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
		draw(time);
		request();
	}
	draw(0);
	new IntersectionObserver(entries => {
		visible = entries.at(-1).isIntersecting;
		request();
	}).observe(element);
	reduced.addEventListener("change", request);
	document.addEventListener("visibilitychange", request);
}

const art = document.querySelector(".hero-art");
run(art, tower(art, document.querySelector("#headline")));
