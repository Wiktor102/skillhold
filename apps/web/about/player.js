const doc = globalThis.document;
const audio = doc.querySelector("#cut");
const button = doc.querySelector("#listen");
const label = doc.querySelector("#play-label");
const seek = doc.querySelector("#seek");
const elapsed = doc.querySelector("#position");
const duration = doc.querySelector("#duration");
const hero = doc.querySelector(".hero");
const error = doc.querySelector("#player-error");

function clock(seconds) {
	const time = Math.floor(seconds);
	return Math.floor(time / 60) + ":" + String(time % 60).padStart(2, "0");
}

function updatePosition() {
	elapsed.textContent = clock(audio.currentTime);
	seek.value = audio.currentTime;
	seek.setAttribute("aria-valuetext", clock(audio.currentTime));
	seek.style.setProperty("--progress", (100 * audio.currentTime) / Number(seek.max) + "%");
}

function updatePlayback() {
	const playing = !audio.paused && !audio.ended;
	hero.dataset.playing = String(playing);
	label.textContent = playing ? "Pause the record" : "Play the record";
}

audio.addEventListener("durationchange", () => {
	if (!Number.isFinite(audio.duration)) return;
	seek.max = audio.duration;
	duration.textContent = clock(audio.duration);
	updatePosition();
});
for (const event of ["play", "pause", "ended"]) audio.addEventListener(event, updatePlayback);
audio.addEventListener("timeupdate", updatePosition);
seek.addEventListener("input", () => {
	if (Number.isFinite(audio.duration)) audio.currentTime = Number(seek.value);
	updatePosition();
});
button.addEventListener("click", async () => {
	error.textContent = "";
	if (!audio.paused) {
		audio.pause();
		return;
	}
	try {
		if (audio.ended) audio.currentTime = 0;
		await audio.play();
	} catch {
		error.textContent = "The track couldn’t play. Press play to try again.";
	}
});
