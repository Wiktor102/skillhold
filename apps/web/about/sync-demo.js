const doc = globalThis.document;
const hero = doc.querySelector(".hero");
const share = doc.querySelector("#sync-action");
const status = doc.querySelector("#status");
const inspect = doc.querySelector("#inspect");
const files = doc.querySelector("#files");

inspect.addEventListener("click", () => {
	files.hidden = !files.hidden;
	inspect.setAttribute("aria-expanded", String(!files.hidden));
	inspect.querySelector("small").textContent = files.hidden ? "View 3 files +" : "Close files −";
});

share.addEventListener("click", () => {
	if (hero.dataset.state === "shared") {
		hero.dataset.state = "local";
		status.textContent = "Sample folder is local";
		share.textContent = "Try a sample sync";
		return;
	}
	hero.dataset.state = "syncing";
	share.disabled = true;
	share.textContent = "Syncing sample…";
	status.textContent = "Sending 3 sample files…";
	globalThis.setTimeout(
		() => {
			hero.dataset.state = "shared";
			status.textContent = "3 files synced to Linux";
			share.textContent = "Reset demo";
			share.disabled = false;
		},
		globalThis.matchMedia("(prefers-reduced-motion: reduce)").matches ? 0 : 1200
	);
});
