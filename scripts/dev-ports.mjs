export function developmentPorts(env = process.env) {
	function port(name, fallback) {
		const value = env[name] ?? String(fallback);
		if (!/^[0-9]{1,5}$/.test(value) || Number(value) < 1 || Number(value) > 65535)
			throw new Error(`${name} must be an integer between 1 and 65535.`);
		return Number(value);
	}
	return { api: port("SKILLHOLD_DEV_API_PORT", 5050), web: port("SKILLHOLD_DEV_WEB_PORT", 5173) };
}
