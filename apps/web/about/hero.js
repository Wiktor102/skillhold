// The two computers from the sync diagram play catch with a skill, right across the headline.
const { document, requestAnimationFrame, matchMedia, IntersectionObserver, ResizeObserver } = globalThis;

const HOLD = 0.85;
const WIND_UP = 0.4;
const FLING = 0.13;
const RELEASE = HOLD + WIND_UP + FLING;
const DISC = 50;
const skills = [
	["release-notes", "#e47e42"],
	["code-review", "#edb34d"],
	["sql-queries", "#c9683a"],
	["write-tests", "#e8a069"]
];

const clamp = value => Math.max(0, Math.min(1, value));
const smooth = value => clamp(value) ** 2 * (3 - 2 * clamp(value));
const mix = (a, b, t) => a + (b - a) * t;
const blend = (a, b, t) => ({ x: mix(a.x, b.x, t), y: mix(a.y, b.y, t), tilt: mix(a.tilt, b.tilt, t) });
// 1 at the moment of impact, then a wobble that dies away.
const wobble = (t, speed = 9, decay = 5) => (t < 0 ? 0 : Math.exp(-decay * t) * Math.cos(speed * t));

// Poses are written for the laptop. The desktop mirrors them.
const poses = {
	ready: { x: 82, y: 232, tilt: -2 },
	windUp: { x: 66, y: 272, tilt: -30 },
	release: { x: 122, y: 206, tilt: 38 },
	wait: { x: 52, y: 262, tilt: -8 },
	reach: { x: 88, y: 196, tilt: 14 }
};

function player({ art, mirrored, x, y, screen, eyes, mouth, outer, inner }) {
	const part = name => `<path class="catch__${name}"/><path class="catch__${name}"/>`;
	return {
		mirrored,
		x,
		y,
		eyes,
		outer,
		inner,
		arms: `<g class="arm-outer">${part("sleeve")}</g><g class="arm-inner">${part("sleeve")}${part("fingers")}</g>`,
		body: `<g class="body"><use href="#${art}"/>${screen}
			${eyes.map(() => '<g class="eye"><ellipse class="catch__eye" rx="19" ry="25"/><path class="catch__pupil" d="M0 0 9-10A13 14 0 1 0 13-3Z"/></g>').join("")}
			<path class="catch__mouth" transform="translate(${mouth})"/></g>`,
		hand: `<g class="hand">${part("fingers")}</g>`
	};
}

function playCatch(root, headline) {
	const stacked = matchMedia("(max-width: 900px)");
	let stage = 620;
	const players = [
		player({
			art: "laptop-art",
			x: 0,
			y: 268,
			screen: '<rect class="catch__screen" x="42" y="30" width="254" height="118" rx="1"/>',
			eyes: [
				[126, 80],
				[212, 80]
			],
			mouth: [169, 119],
			outer: [48, 88],
			inner: [292, 92]
		}),
		player({
			art: "desktop-art",
			mirrored: true,
			x: 346,
			y: 267,
			screen: '<rect class="catch__screen" x="37" y="35" width="225" height="122" rx="3"/>',
			eyes: [
				[108, 86],
				[191, 86]
			],
			mouth: [150, 127],
			outer: [290, 82],
			inner: [36, 96]
		})
	];
	root.innerHTML = `<svg class="catch catch--behind" focusable="false"></svg><svg class="catch" focusable="false">
		${players.map(p => `<g class="player"><ellipse class="catch__shadow" cy="458" rx="142" ry="11"/>${p.arms}${p.body}${p.hand}</g>`).join("")}
		<path class="catch__trail"/>
		<g class="catch__disc">
			<circle class="catch__rim" r="${DISC}"/>
			<g class="disc-face"><circle class="catch__face" r="${DISC}"/><circle class="catch__band" r="39.5"/>
				<circle class="catch__face" r="24"/><circle r="6.5" fill="#29221b" stroke="none"/>
				<path id="disc-name" d="M0 28.5A28.5 28.5 0 1 1 .01 28.5" fill="none" stroke="none"/>
				<text><textPath href="#disc-name" textLength="176"></textPath></text></g>
		</g>
		${players.map(() => `<g class="thumb"><path class="catch__fingers"/><path class="catch__fingers"/></g>`).join("")}
	</svg>`;
	const all = (selector, from = root) => [...from.querySelectorAll(selector)];
	const [behind, front] = all("svg");
	const [trail] = all(".catch__trail");
	const [disc] = all(".catch__disc");
	const [rim, face] = [all(".catch__rim")[0], all(".disc-face")[0]];
	const [label] = all("textPath");
	const thumbs = all(".thumb");
	const letters = splitLetters(headline);
	all(".player").forEach((group, i) => {
		Object.assign(players[i], {
			outerArm: all(".arm-outer path", group),
			innerSleeve: all(".arm-inner .catch__sleeve", group),
			innerHand: all(".arm-inner .catch__fingers", group),
			bodyNode: all(".body", group)[0],
			eyeNodes: all(".eye", group),
			mouthNode: all(".catch__mouth", group)[0],
			handNodes: all(".hand path", group),
			thumb: thumbs[i]
		});
	});

	let turn = { from: 0, start: 0, flight: 1.4, trick: false, hidden: false, count: 0 };
	let encore = false;
	let last = 0;

	const mirror = (p, pose) => (p.mirrored ? { x: stage - pose.x, y: pose.y - 14, tilt: -pose.tilt } : pose);
	const discAt = pose => {
		const angle = (pose.tilt * Math.PI) / 180;
		return { x: pose.x + Math.sin(angle) * 40, y: pose.y - Math.cos(angle) * 40 };
	};
	const set = (nodes, value) => nodes.forEach(node => node.setAttribute("d", value));
	const scale = 0.88;
	function place(p, [x, y], lean) {
		// Computers lean around the middle of their base.
		const pivot = [150, 214];
		const angle = (lean * Math.PI) / 180;
		const dx = (x - pivot[0]) * scale;
		const dy = (y - pivot[1]) * scale;
		return {
			x: p.x + pivot[0] * scale + dx * Math.cos(angle) - dy * Math.sin(angle),
			y: p.y + pivot[1] * scale + dx * Math.sin(angle) + dy * Math.cos(angle)
		};
	}
	function hose(from, to, side, length) {
		const dx = to.x - from.x;
		const dy = to.y - from.y;
		const distance = Math.hypot(dx, dy) || 1;
		const slack = Math.sqrt(Math.max(0, length ** 2 - distance ** 2)) * 0.8 * side;
		return `M${from.x} ${from.y}Q${from.x + dx / 2 + (dy / distance) * slack} ${from.y + dy / 2 - (dx / distance) * slack} ${to.x} ${to.y}`;
	}
	function fingers({ x, y, tilt }, spread) {
		return [-1, 0, 1]
			.map(i => {
				const angle = ((tilt + i * spread) * Math.PI) / 180;
				return `M${x} ${y}L${x + Math.sin(angle) * 19} ${y - Math.cos(angle) * 19}`;
			})
			.join("");
	}
	function flightPath(u) {
		const from = discAt(mirror(players[turn.from], poses.release));
		const to = discAt(mirror(players[1 - turn.from], poses.reach));
		const direction = turn.from ? -1 : 1;
		// Out over the top of the headline, and back behind its letters.
		const height = stacked.matches ? 0 : turn.hidden ? 32 : -14;
		const reach = stacked.matches ? 100 : 230;
		const lift = [from.x + direction * reach, height];
		const drop = [to.x - direction * reach, height];
		const v = 1 - u;
		const point = { x: 0, y: 0 };
		point.x = v ** 3 * from.x + 3 * v * v * u * lift[0] + 3 * v * u * u * drop[0] + u ** 3 * to.x;
		point.y = v ** 3 * from.y + 3 * v * v * u * lift[1] + 3 * v * u * u * drop[1] + u ** 3 * to.y;
		if (turn.trick && u > 0.24 && u < 0.76) {
			const loop = ((u - 0.24) / 0.52) * 2 * Math.PI;
			point.x += Math.sin(loop) * 62 * direction;
			point.y += (1 - Math.cos(loop)) * 62;
		}
		return point;
	}

	// Letters duck under a passing disc, or get bumped up when it sneaks behind them.
	function nudgeLetters(disc, flying, delta) {
		for (const letter of letters) {
			const near = flying ? Math.max(0, 1 - Math.hypot((letter.x - disc.x) / 74, (letter.y - disc.y) / 90)) : 0;
			const goal = near * (turn.hidden ? -34 : 30);
			letter.speed += ((goal - letter.shift) * 240 - letter.speed * 11) * delta;
			letter.shift += letter.speed * delta;
			const moving = Math.abs(letter.shift) + Math.abs(letter.speed) > 0.05;
			const lean = near * Math.sign(letter.x - disc.x) * 7;
			letter.node.style.transform = moving ? `translateY(${letter.shift / 1.16}%) rotate(${lean}deg)` : "";
		}
	}
	function layOut() {
		stage = stacked.matches ? 620 : 1040;
		for (const svg of [behind, front]) svg.setAttribute("viewBox", stacked.matches ? "0 120 620 354" : "0 0 1040 474");
		players[1].x = stage - 274;
		all(".catch__shadow").forEach((shadow, i) => shadow.setAttribute("cx", i ? stage - 150 : 146));
		const box = front.getBoundingClientRect();
		const unit = box.width / stage;
		for (const letter of letters) {
			letter.node.style.transform = "";
			const { left, top, width, height } = letter.node.getBoundingClientRect();
			letter.x = (left + width / 2 - box.left) / unit;
			letter.y = (top + height / 2 - box.top) / unit + (stacked.matches ? 120 : 0);
		}
		draw(last);
	}

	function draw(time) {
		if (time - turn.start >= RELEASE + turn.flight) {
			const count = turn.count + 1;
			const trick = encore || count % 5 === 4;
			encore = false;
			turn = {
				from: 1 - turn.from,
				start: turn.start + RELEASE + turn.flight,
				trick,
				hidden: !trick && !turn.from && !stacked.matches,
				flight: (stacked.matches ? 1.05 : 1.4) + (trick ? 0.5 : 0),
				count
			};
		}
		const t = time - turn.start;
		const u = clamp((t - RELEASE) / turn.flight);
		const flying = t >= RELEASE;
		const poseOf = i => {
			const at = name => mirror(players[i], poses[name]);
			if (i !== turn.from) {
				const idle = at("wait");
				const reach = smooth((u - 0.45) / 0.5);
				return blend({ ...idle, y: idle.y + Math.sin(time * 5) * 4 * (1 - reach) }, at("reach"), reach);
			}
			if (t < HOLD) return blend(at("ready"), at("reach"), turn.count ? wobble(t, 11, 6) : 0);
			if (t < HOLD + WIND_UP) return blend(at("ready"), at("windUp"), smooth((t - HOLD) / WIND_UP));
			if (!flying) return blend(at("windUp"), at("release"), ((t - HOLD - WIND_UP) / FLING) ** 2);
			return blend(at("release"), at("wait"), smooth((t - RELEASE - 0.12) / 0.7));
		};
		const hands = [poseOf(0), poseOf(1)];
		const held = discAt(hands[turn.from]);
		const centre = flying ? flightPath(u) : held;
		const layer = flying && turn.hidden ? behind : front;
		if (disc.parentNode !== layer) layer.insertBefore(trail, layer === front ? thumbs[0] : null).after(disc);
		nudgeLetters(centre, flying, Math.min(0.05, time - last));
		last = time;

		players.forEach((p, i) => {
			const throwing = i === turn.from;
			const away = p.mirrored ? 1 : -1;
			let lean = Math.sin(time * 1.7 + i * 2) * 0.5;
			if (throwing) {
				if (t < HOLD) lean += turn.count ? away * 5 * wobble(t) : 0;
				else if (t < RELEASE)
					lean += away * 6 * smooth((t - HOLD) / WIND_UP) - away * 12 * clamp((t - HOLD - WIND_UP) / FLING);
				else lean -= away * 6 * wobble(t - RELEASE, 7, 4);
			}
			p.bodyNode.setAttribute("transform", `translate(${p.x} ${p.y}) scale(${scale}) rotate(${lean} 150 214)`);
			const hand = hands[i];
			const outer = place(p, p.outer, lean);
			set(p.outerArm, hose(outer, hand, p.mirrored ? -1 : 1, 170));
			set(p.handNodes, fingers(hand, throwing && !flying ? 30 : 38));

			const cheer = throwing ? smooth((u - 0.1) / 0.3) * (1 - smooth((u - 0.8) / 0.2)) : 0;
			const shoulder = place(p, p.inner, lean);
			const wave = Math.sin(time * 16) * 5 * cheer;
			const free = {
				x: shoulder.x - away * mix(20, 22, cheer) + wave,
				y: shoulder.y + mix(62, -58, cheer),
				tilt: -away * mix(172, 12, cheer) + wave
			};
			set(p.innerSleeve, hose(shoulder, free, p.mirrored ? 1 : -1, 86));
			set(p.innerHand, fingers(free, mix(16, 34, cheer)));

			const blinking = (time + i * 1.3) % (3.4 + i) < 0.13;
			p.eyeNodes.forEach((node, j) => {
				const eye = place(p, p.eyes[j], lean);
				const angle = Math.atan2(centre.y - eye.y, centre.x - eye.x);
				node.setAttribute("transform", `translate(${p.eyes[j]}) scale(1 ${blinking ? 0.12 : 1})`);
				node.lastElementChild.setAttribute("transform", `translate(${Math.cos(angle) * 6} ${Math.sin(angle) * 10})`);
			});
			const caught = throwing && turn.count ? 1 - smooth((t - 0.25) / 0.4) : 0;
			const gasp = throwing ? 0 : smooth((u - 0.15) / 0.4);
			const width = mix(17, 10, gasp) + caught * 4;
			const open = Math.max(caught * 26, gasp * 17);
			const top = mix(11, -9, Math.max(gasp, caught * 0.4));
			set([p.mouthNode], `M${-width} 0Q0 ${top} ${width} 0Q0 ${Math.max(top, open)} ${-width} 0Z`);
			p.thumb.style.display = throwing && !flying ? "" : "none";
			if (throwing) {
				const grip = ((hand.tilt + (p.mirrored ? -34 : 34)) * Math.PI) / 180;
				set([...p.thumb.children], `M${hand.x} ${hand.y}l${Math.sin(grip) * 20} ${-Math.cos(grip) * 20}`);
			}
		});

		const flat = flying ? Math.min(smooth(u / 0.13), smooth((1 - u) / 0.13)) : 0;
		const squash = mix(1, 0.42, flat);
		const ahead = flying ? flightPath(Math.min(1, u + 0.02)) : centre;
		const before = flying ? flightPath(Math.max(0, u - 0.02)) : centre;
		const slope = (Math.atan2(ahead.y - before.y, Math.abs(ahead.x - before.x) + 0.01) * 180) / Math.PI;
		const bank = turn.trick ? 0 : slope * 0.55 * (turn.from ? -1 : 1) * flat;
		disc.setAttribute("transform", `translate(${centre.x} ${centre.y}) rotate(${bank})`);
		rim.setAttribute("transform", `translate(0 ${mix(4, 10, flat)}) scale(1 ${squash})`);
		const settle = turn.count && !flying ? wobble(t, 8, 5) * 24 : 0;
		const spin = (turn.from ? -1 : 1) * (flying ? u * 1080 : -settle) + hands[turn.from].tilt * (1 - flat);
		face.setAttribute("transform", `scale(1 ${squash}) rotate(${spin})`);
		const [name, color] = skills[(turn.count >> 1) % skills.length];
		if (label.textContent !== `${name} ${name} `) {
			label.textContent = `${name} ${name} `;
			disc.style.setProperty("--disc", color);
		}
		let dots = "";
		if (flying) {
			for (let i = 0; i <= 24; i++) {
				const past = u - 0.13 - (i / 24) * 0.34;
				if (past < 0) break;
				const point = flightPath(past);
				dots += `${dots ? "L" : "M"}${point.x} ${point.y}`;
			}
		}
		trail.setAttribute("d", dots);
		trail.style.opacity = clamp((1 - u) * 5);
	}
	root.addEventListener("pointerdown", () => (encore = true));
	new ResizeObserver(layOut).observe(root);
	document.fonts.ready.then(layOut);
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
			letters.push({ node, x: 0, y: 0, shift: 0, speed: 0 });
			return node;
		});
		text.replaceWith(...parts);
	}
	return letters;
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
		time += Math.min((now - (last ?? now)) / 1000, 0.05);
		last = now;
		draw(time);
		request();
	}
	draw(reduced.matches ? still : 0);
	new IntersectionObserver(entries => {
		visible = entries.at(-1).isIntersecting;
		request();
	}).observe(element);
	reduced.addEventListener("change", request);
	document.addEventListener("visibilitychange", request);
}

const art = document.querySelector(".hero-art");
run(art, playCatch(art, document.querySelector("#headline")), RELEASE + 0.62);
