(() => {
	const { document } = globalThis;
	const key = "skillhold.about.theme";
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
		const refresh = () => {
			choice.value = apply(readTheme());
		};
		refresh();
		choice.hidden = false;
		choice.addEventListener("change", () => {
			apply(choice.value);
			try {
				if (choice.value === "system") globalThis.localStorage.removeItem(key);
				else globalThis.localStorage.setItem(key, choice.value);
			} catch {
				// The selection still applies to this page when storage is disabled.
			}
		});
		globalThis.addEventListener("storage", event => {
			if (event.key === key || event.key === null) refresh();
		});
		globalThis.addEventListener("pageshow", event => {
			if (event.persisted) refresh();
		});
	});
})();
