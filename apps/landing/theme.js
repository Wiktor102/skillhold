(() => {
	const { document } = globalThis;
	const key = "skillhold.landing.theme";
	const apply = value => {
		const theme = value === "dark" || value === "light" ? value : "system";
		document.documentElement.style.colorScheme = theme === "system" ? "" : theme;
		return theme;
	};

	function readTheme() {
		try {
			return globalThis.localStorage.getItem(key);
		} catch {
			return null;
		}
	}

	apply(readTheme());
	document.addEventListener("DOMContentLoaded", () => {
		const choice = document.querySelector(".theme-choice");
		const sun =
			'<circle cx="12" cy="12" r="4"/><path d="M12 2v2m0 16v2M2 12h2m16 0h2M4.93 4.93l1.42 1.42m11.3 11.3 1.42 1.42m0-14.14-1.42 1.42m-11.3 11.3-1.42 1.42"/>';
		const icon = shape => `<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor"
			stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${shape}</svg>`;
		choice.innerHTML = icon(sun);
		const options = document.createElement("div");
		options.id = "theme-options";
		options.setAttribute("popover", "auto");
		options.setAttribute("role", "group");
		options.setAttribute("aria-label", "Color theme");
		const themes = [
			["system", "Auto theme", '<rect x="3" y="4" width="18" height="13" rx="2"/><path d="M12 17v4m-4 0h8"/>'],
			["light", "Light theme", sun],
			["dark", "Dark theme", '<path d="M20.9 13.35A9 9 0 0 1 10.65 3.1 9 9 0 1 0 20.9 13.35Z"/>']
		];
		for (const [value, label, shape] of themes) {
			const button = document.createElement("button");
			button.type = "button";
			button.value = value;
			button.innerHTML = icon(shape);
			button.append(label);
			button.addEventListener("click", () => {
				update(value);
				try {
					if (value === "system") globalThis.localStorage.removeItem(key);
					else globalThis.localStorage.setItem(key, value);
				} catch {
					// The selection still applies to this page when storage is disabled.
				}
				options.hidePopover();
				choice.focus();
			});
			options.append(button);
		}
		function update(value) {
			const theme = apply(value);
			for (const button of options.children) {
				const selected = button.value === theme;
				button.setAttribute("aria-pressed", String(selected));
				button.autofocus = selected;
				if (selected) choice.title = `Color theme · ${button.textContent}`;
			}
		}
		const refresh = () => update(readTheme());
		choice.after(options);
		refresh();
		choice.hidden = false;
		globalThis.addEventListener("storage", event => {
			if (event.key === key || event.key === null) refresh();
		});
		globalThis.addEventListener("pageshow", event => {
			if (event.persisted) refresh();
		});
	});
})();
