const scene = globalThis.document.querySelector(".record-art");
const motion = globalThis.matchMedia("(prefers-reduced-motion: no-preference) and (hover: hover)");
function resetTilt() {
	scene.style.removeProperty("--tilt-x");
	scene.style.removeProperty("--tilt-y");
}
scene.addEventListener("pointermove", event => {
	if (!motion.matches || event.pointerType !== "mouse") return;
	const bounds = scene.getBoundingClientRect();
	const x = (event.clientX - bounds.left) / bounds.width - 0.5;
	const y = (event.clientY - bounds.top) / bounds.height - 0.5;
	scene.style.setProperty("--tilt-x", x * 14 + "deg");
	scene.style.setProperty("--tilt-y", -y * 10 + "deg");
});
scene.addEventListener("pointerleave", resetTilt);
motion.addEventListener("change", resetTilt);

const buttons = [...scene.querySelectorAll(".point button")];
function showPoint(selected) {
	for (const button of buttons) {
		const active = button === selected;
		button.setAttribute("aria-expanded", String(active));
		globalThis.document.getElementById(button.getAttribute("aria-controls")).hidden = !active;
	}
}
for (const button of buttons) {
	button.addEventListener("click", () => showPoint(button.getAttribute("aria-expanded") === "true" ? null : button));
}
globalThis.document.addEventListener("pointerdown", event => {
	if (!event.target.closest(".point")) showPoint(null);
});
scene.addEventListener("focusout", event => {
	if (!scene.contains(event.relatedTarget)) showPoint(null);
});
scene.addEventListener("keydown", event => {
	if (event.key === "Escape") showPoint(null);
});
scene.classList.add("is-interactive");
