// A Cassini oval is a single contour around two points. As the points move
// apart its inner contours split into two matching sets of grooves.
function printSleeve(canvas) {
	const ctx = canvas.getContext("2d");
	if (!ctx) return;
	const win = globalThis;
	const reduced = win.matchMedia("(prefers-reduced-motion: reduce)");
	const paper = "#e47e42";
	const ink = "#29221b";
	const steps = 150;
	const rippleDuration = 1100;
	const circle = Array.from({ length: steps + 1 }, (_, i) => {
		const t = (i * 2 * Math.PI) / steps;
		return { x: Math.cos(t), y: Math.sin(t) };
	});
	let width,
		height,
		scale,
		frame = 0,
		visible = false,
		started;
	let touch = null,
		echo = null;

	function displacement(point, x, y, now) {
		if (!point) return 0;
		const ageMs = now - point.time;
		if (ageMs < 0 || ageMs > rippleDuration) return 0;
		const age = ageMs / 1000;
		const distance = Math.hypot(x - point.x, y - point.y);
		const front = (distance - age * 0.49) / 0.07;
		return 0.061 * Math.exp(-front * front - 3.1 * age) * Math.sin(front * 1.6);
	}

	function draw(now) {
		frame = 0;
		if (!visible || win.document.hidden) return;
		started ??= now;
		const elapsed = reduced.matches ? 3 : (now - started) / 1000;
		ctx.setTransform(scale, 0, 0, scale, 0, 0);
		ctx.fillStyle = paper;
		ctx.fillRect(0, 0, width, height);
		ctx.save();
		ctx.translate(width * 0.5, height * 0.51);
		const unit = Math.max(width, height);
		ctx.scale(unit, unit);
		ctx.rotate(-0.43);
		// Fill alternating bands from the outside inward. At the split the two
		// branches meet on the imaginary axis; walking both halves closes the loop.
		for (let band = 40; band >= 1; band--) {
			// The inner grooves separate first, like ink passing through a screen.
			const progress = Math.max(0, Math.min(1, (elapsed - band * 0.01) / 1.34));
			const registration = progress * progress * (3 - 2 * progress);
			const focus = 0.015 + 0.252 * registration;
			const gap = focus * focus;
			const radius = band * 0.024;
			const r2 = radius * radius;
			const joined = r2 > gap;
			const path = new globalThis.Path2D();
			for (const sign of [1, -1]) {
				for (let i = 0; i <= steps; i++) {
					const u = gap + r2 * circle[i].x,
						v = r2 * circle[i].y;
					const magnitude = Math.hypot(u, v);
					const halfTurn = joined && i > steps / 2 ? -1 : 1;
					const x = sign * halfTurn * Math.sqrt(Math.max(0, (magnitude + u) / 2));
					const y = sign * halfTurn * (i > steps / 2 ? -1 : 1) * Math.sqrt(Math.max(0, (magnitude - u) / 2));
					const ripple = displacement(touch, x, y, now) + displacement(echo, x, y, now);
					if (i === 0 && (!joined || sign === 1)) path.moveTo(x, y + ripple);
					else path.lineTo(x, y + ripple);
				}
				if (!joined || sign === -1) path.closePath();
			}
			if (band % 2 === 0 && registration < 1) {
				ctx.save();
				ctx.translate((1 - registration) * 0.018, (1 - registration) * 0.012);
				ctx.fillStyle = "#f4c38a";
				ctx.fill(path);
				ctx.restore();
			}
			ctx.fillStyle = band % 2 === 0 ? ink : paper;
			ctx.fill(path);
		}
		ctx.restore();
		if (touch && now - touch.time > rippleDuration) touch = null;
		if (echo && now - echo.time > rippleDuration) echo = null;
		if (!reduced.matches && (elapsed < 1.78 || touch || echo)) schedule();
	}
	function schedule() {
		if (!frame && visible && !win.document.hidden) frame = win.requestAnimationFrame(draw);
	}
	function resize() {
		width = canvas.clientWidth;
		height = canvas.clientHeight;
		scale = Math.min(win.devicePixelRatio || 1, 2);
		canvas.width = Math.round(width * scale);
		canvas.height = Math.round(height * scale);
		schedule();
	}
	function impress(event) {
		if (reduced.matches || !visible) return;
		const now = win.performance.now();
		if (echo && now - echo.time <= rippleDuration) return;
		// offsetX/Y are in the canvas's own (unrotated) CSS coordinate system.
		const unit = Math.max(width, height);
		const dx = (event.offsetX - width * 0.5) / unit,
			dy = (event.offsetY - height * 0.51) / unit;
		const x = dx * Math.cos(0.43) - dy * Math.sin(0.43);
		const y = dx * Math.sin(0.43) + dy * Math.cos(0.43);
		touch = { x, y, time: now };
		echo = { x: -x, y: -y, time: now + 155 };
		schedule();
	}
	canvas.addEventListener("pointerenter", event => {
		if (event.pointerType !== "touch") impress(event);
	});
	canvas.addEventListener("pointerdown", impress);
	new globalThis.ResizeObserver(resize).observe(canvas);
	new globalThis.IntersectionObserver(([entry]) => {
		visible = entry.isIntersecting;
		schedule();
	}).observe(canvas);
	reduced.addEventListener("change", () => {
		touch = null;
		echo = null;
		schedule();
	});
	win.document.addEventListener("visibilitychange", schedule);
	resize();
}
printSleeve(globalThis.document.querySelector(".engraving"));
