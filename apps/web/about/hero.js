// A phenakistoscope: a paper disc printed with the frames of a loop. Spun at one picture per
// blink of the shutter, the drawings stop turning and start to move.
const { document, requestAnimationFrame, matchMedia, IntersectionObserver, ResizeObserver } = globalThis;

const WIDTH = 620;
const HEIGHT = 570;
const CENTRE = { x: 322, y: 246 };
const RADIUS = 228;
const FRAMES = 14;
const SECTOR = (Math.PI * 2) / FRAMES;
const SHUTTER = 13;
const ink = "#29221b";
const cream = "#f3e9d0";
const orange = "#e47e42";
const gold = "#edb34d";

const clamp = value => Math.max(0, Math.min(1, value));

function circle(ctx, x, y, radius) {
	ctx.beginPath();
	ctx.arc(x, y, radius, 0, Math.PI * 2);
}
function around(ctx, angle, radius, paint) {
	ctx.save();
	ctx.rotate(angle);
	ctx.translate(0, -radius);
	paint(ctx);
	ctx.restore();
}

function printSkill(ctx, turn) {
	ctx.rotate(turn);
	circle(ctx, 0, 0, 16);
	ctx.fillStyle = orange;
	ctx.fill();
	ctx.lineWidth = 2.2;
	ctx.stroke();
	circle(ctx, 0, 0, 9);
	ctx.lineWidth = 3.6;
	ctx.strokeStyle = cream;
	ctx.stroke();
	circle(ctx, 0, 0, 2.8);
	ctx.fillStyle = ink;
	ctx.fill();
	// A notch makes the somersault visible.
	ctx.fillRect(-1.6, -16, 3.2, 7);
}

function printFolder(ctx, squash, front) {
	ctx.scale(1 + squash * 0.16, 1 - squash * 0.3);
	ctx.lineWidth = 2.2;
	ctx.beginPath();
	if (front) {
		ctx.moveTo(-25, 0);
		ctx.lineTo(25, 0);
		ctx.lineTo(28, -23);
		ctx.lineTo(-28, -23);
		ctx.fillStyle = gold;
	} else {
		ctx.moveTo(-25, 0);
		ctx.lineTo(-25, -35);
		ctx.lineTo(-5, -35);
		ctx.lineTo(0, -30);
		ctx.lineTo(25, -30);
		ctx.lineTo(25, 0);
		ctx.fillStyle = "#c2622d";
	}
	ctx.closePath();
	ctx.fill();
	ctx.stroke();
	if (front) {
		ctx.lineWidth = 1.4;
		ctx.beginPath();
		ctx.moveTo(-20, -6);
		ctx.lineTo(20, -6);
		ctx.stroke();
	}
}

// Draws the paper disc once. Everything that seems to move later is only this picture, turning.
function printDisc(ctx) {
	ctx.lineJoin = "round";
	ctx.strokeStyle = ink;
	circle(ctx, 0, 0, RADIUS);
	ctx.fillStyle = cream;
	ctx.fill();
	ctx.save();
	ctx.clip();
	for (let i = 0; i < 900; i++) {
		const angle = i * 2.399963;
		const radius = RADIUS * Math.sqrt(i / 900);
		ctx.strokeStyle = i % 3 ? "#b89f7030" : "#fffdf540";
		ctx.lineWidth = 0.8;
		ctx.beginPath();
		ctx.moveTo(Math.cos(angle) * radius, Math.sin(angle) * radius);
		ctx.lineTo(Math.cos(angle) * radius + Math.sin(i * 7) * 7, Math.sin(angle) * radius + Math.cos(i * 5) * 7);
		ctx.stroke();
	}
	ctx.restore();
	ctx.strokeStyle = ink;

	// Viewing slots, one for every frame.
	ctx.fillStyle = "#201e19";
	for (let i = 0; i < FRAMES; i++) {
		around(ctx, (i + 0.5) * SECTOR, RADIUS, () => {
			ctx.beginPath();
			ctx.roundRect(-3, 5, 6, 19, 3);
			ctx.fill();
		});
	}
	// One more tooth than there are frames, so this ring appears to creep forward.
	const teeth = FRAMES * 3 + 1;
	for (let i = 0; i < teeth; i++) {
		around(ctx, (i * Math.PI * 2) / teeth, 199, () => {
			circle(ctx, 0, 0, 2.6);
			ctx.fillStyle = orange;
			ctx.fill();
		});
	}

	// Thirteen arms against fourteen frames makes the spiral pour outward.
	const arms = FRAMES - 1;
	circle(ctx, 0, 0, 127);
	ctx.fillStyle = orange;
	ctx.fill();
	ctx.save();
	ctx.clip();
	ctx.fillStyle = ink;
	const twist = radius => 0.021 * (radius - 40) + 0.17 * Math.sin((radius - 40) / 11);
	for (let arm = 0; arm < arms; arm++) {
		ctx.beginPath();
		for (const [edge, inward] of [
			[0, false],
			[Math.PI / arms, true]
		]) {
			for (let i = 0; i <= 40; i++) {
				const radius = 40 + (inward ? 40 - i : i) * 2.25;
				const angle = (arm * Math.PI * 2) / arms + edge + twist(radius);
				ctx.lineTo(Math.cos(angle) * radius, Math.sin(angle) * radius);
			}
		}
		ctx.fill();
	}
	ctx.restore();
	circle(ctx, 0, 0, 127);
	ctx.lineWidth = 3;
	ctx.stroke();

	// The loop itself: a skill hops out of one folder and into the next.
	const poses = Array.from({ length: FRAMES }, (_, i) => {
		const phase = i / FRAMES;
		const hop = clamp((phase - 0.18) / 0.82);
		return { hop, squash: phase < 0.21 ? Math.cos(phase * 15) * (1 - phase * 3) : hop > 0.9 ? -0.15 : 0 };
	});
	poses.forEach(({ squash }, i) => around(ctx, i * SECTOR, 135, () => printFolder(ctx, squash, false)));
	poses.forEach(({ hop, squash }, i) => {
		const lift = 24 - Math.max(0, squash) * 9 + 4 * hop * (1 - hop) * 30;
		around(ctx, (i + hop) * SECTOR, 135 + lift, () => printSkill(ctx, hop * Math.PI * 2));
	});
	ctx.strokeStyle = ink;
	poses.forEach(({ squash }, i) => around(ctx, i * SECTOR, 135, () => printFolder(ctx, squash, true)));

	// The Skillhold mark sits under the nut that holds the disc to its handle.
	circle(ctx, 0, 0, 47);
	ctx.fillStyle = "#352719";
	ctx.fill();
	ctx.lineWidth = 3;
	ctx.stroke();
	circle(ctx, 0, 0, 30);
	ctx.lineWidth = 9;
	ctx.strokeStyle = cream;
	ctx.stroke();
	circle(ctx, 0, 0, RADIUS - 1);
	ctx.strokeStyle = ink;
	ctx.lineWidth = 2.5;
	ctx.stroke();
}

function opticalToy(root) {
	const canvas = root.firstElementChild;
	const ctx = canvas.getContext("2d");
	const plate = document.createElement("canvas");
	const full = SHUTTER * SECTOR;
	let angle = 0;
	let speed = 0;
	let clock = 0;
	// The toy rests, gets a flick, locks into motion for a while, then coasts to a stop.
	let mode = "rest";
	let since = 0;
	let frame = 0;
	let grip;

	function enter(next) {
		mode = next;
		since = clock;
	}

	function step(delta) {
		const elapsed = clock - since;
		if (mode === "rest" && elapsed > 0.7) enter("spin-up");
		else if (mode === "spin-up") {
			speed += (full * 1.02 - speed) * (1 - Math.exp(-2.6 * delta)) + full * 0.12 * delta;
			if (speed >= full) {
				enter("lock");
				angle = Math.round(angle / SECTOR) * SECTOR;
				frame = 0;
			}
		} else if (mode === "lock") {
			// The shutter opens once per frame, exactly one drawing later.
			const due = Math.floor(elapsed * SHUTTER);
			angle += (due - frame) * SECTOR;
			frame = due;
			if (elapsed > 11) enter("coast");
			return;
		} else if (mode === "coast") {
			speed *= Math.exp(-1.7 * delta);
			if (Math.abs(speed) < 0.12) {
				speed = 0;
				enter("rest");
			}
		} else if (mode === "held") speed *= Math.exp(-20 * delta);
		if (mode !== "held") angle += speed * delta;
	}

	function drawHandle() {
		ctx.save();
		ctx.translate(CENTRE.x, CENTRE.y);
		ctx.rotate(-0.16);
		ctx.lineWidth = 2;
		ctx.strokeStyle = "#14120e";
		ctx.lineJoin = "round";
		const outline = () => {
			ctx.beginPath();
			ctx.moveTo(-11, 0);
			ctx.lineTo(-11, 236);
			ctx.quadraticCurveTo(-24, 246, -17, 258);
			ctx.quadraticCurveTo(-27, 290, -22, 380);
			ctx.lineTo(22, 380);
			ctx.quadraticCurveTo(27, 290, 17, 258);
			ctx.quadraticCurveTo(24, 246, 11, 236);
			ctx.lineTo(11, 0);
			ctx.closePath();
		};
		outline();
		ctx.fillStyle = "#c38a4e";
		ctx.fill();
		ctx.save();
		ctx.clip();
		ctx.fillStyle = "#8f5c30";
		ctx.fillRect(7, 0, 30, 400);
		ctx.fillStyle = "#e6b778";
		ctx.fillRect(-13, 0, 4, 400);
		ctx.strokeStyle = "#5f3b1f";
		ctx.lineWidth = 1.6;
		for (const y of [239, 254, 259, 276, 281]) {
			ctx.beginPath();
			ctx.moveTo(-30, y);
			ctx.quadraticCurveTo(0, y + 5, 30, y);
			ctx.stroke();
		}
		ctx.restore();
		outline();
		ctx.stroke();
		ctx.restore();
	}

	function draw(time, delta) {
		clock = time;
		step(delta);
		const scale = canvas.width / WIDTH;
		ctx.setTransform(scale, 0, 0, scale, 0, 0);
		ctx.clearRect(0, 0, WIDTH, HEIGHT);
		ctx.fillStyle = "#12110d";
		circle(ctx, CENTRE.x - 8, CENTRE.y + 14, RADIUS);
		ctx.fill();
		drawHandle();
		ctx.fillStyle = "#b39b6d";
		circle(ctx, CENTRE.x - 2, CENTRE.y + 4, RADIUS);
		ctx.fill();

		const stamp = (turn, alpha) => {
			ctx.save();
			ctx.globalAlpha = alpha;
			ctx.translate(CENTRE.x, CENTRE.y);
			ctx.rotate(-turn);
			ctx.drawImage(plate, -RADIUS - 2, -RADIUS - 2, RADIUS * 2 + 4, RADIUS * 2 + 4);
			ctx.restore();
		};
		// Between the flick and the lock, the print smears the way it does for the naked eye.
		const smear = mode === "lock" ? 0 : speed / 60;
		const copies = Math.abs(smear) > 0.008 ? 6 : 1;
		for (let i = 0; i < copies; i++) stamp(angle - (smear * i) / copies, 1 / (i + 1));

		ctx.save();
		circle(ctx, CENTRE.x, CENTRE.y, RADIUS);
		ctx.clip();
		const sheen = ctx.createLinearGradient(CENTRE.x - 170, CENTRE.y - 170, CENTRE.x + 170, CENTRE.y + 170);
		sheen.addColorStop(0, "#fff6");
		sheen.addColorStop(0.35, "#fff0");
		sheen.addColorStop(0.7, "#5a3a1a00");
		sheen.addColorStop(1, "#5a3a1a3d");
		ctx.fillStyle = sheen;
		ctx.fillRect(0, 0, WIDTH, HEIGHT);
		ctx.restore();

		ctx.lineWidth = 2;
		ctx.strokeStyle = "#14120e";
		const nut = ctx.createLinearGradient(CENTRE.x - 9, CENTRE.y - 9, CENTRE.x + 9, CENTRE.y + 9);
		nut.addColorStop(0, "#ffdc93");
		nut.addColorStop(1, "#c27a2c");
		ctx.fillStyle = nut;
		circle(ctx, CENTRE.x, CENTRE.y, 10.5);
		ctx.fill();
		ctx.stroke();
		ctx.beginPath();
		ctx.moveTo(CENTRE.x - 6, CENTRE.y + 3);
		ctx.lineTo(CENTRE.x + 6, CENTRE.y - 3);
		ctx.stroke();
	}

	const bearing = event => {
		const box = canvas.getBoundingClientRect();
		const x = ((event.clientX - box.left) / box.width) * WIDTH - CENTRE.x;
		const y = ((event.clientY - box.top) / box.height) * HEIGHT - CENTRE.y;
		return Math.atan2(y, x);
	};
	root.addEventListener("pointerdown", event => {
		grip = { bearing: bearing(event), time: event.timeStamp };
		root.setPointerCapture(event.pointerId);
		enter("held");
	});
	root.addEventListener("pointermove", event => {
		if (!grip) return;
		const next = bearing(event);
		const turn = Math.atan2(Math.sin(next - grip.bearing), Math.cos(next - grip.bearing));
		const seconds = Math.max(0.004, (event.timeStamp - grip.time) / 1000);
		grip = { bearing: next, time: event.timeStamp };
		angle -= turn;
		speed = speed * 0.6 - (turn / seconds) * 0.4;
	});
	for (const type of ["pointerup", "pointercancel"]) {
		root.addEventListener(type, () => {
			if (!grip) return;
			grip = undefined;
			// A decent flick starts the show. A gentle one just lets the disc coast.
			speed = Math.max(-full, Math.min(full * 0.9, speed));
			enter(speed > 1.5 ? "spin-up" : "coast");
		});
	}
	new ResizeObserver(() => {
		const ratio = Math.min(globalThis.devicePixelRatio || 1, 2);
		canvas.width = Math.round(root.clientWidth * ratio);
		canvas.height = Math.round(root.clientHeight * ratio);
		const scale = canvas.width / WIDTH;
		plate.width = plate.height = Math.ceil((RADIUS * 2 + 4) * scale);
		const press = plate.getContext("2d");
		press.setTransform(scale, 0, 0, scale, plate.width / 2, plate.height / 2);
		printDisc(press);
		draw(clock, 0);
	}).observe(root);
	return draw;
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
run(art, opticalToy(art));
