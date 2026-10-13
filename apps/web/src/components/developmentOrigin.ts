export function developmentOrigin(value: string): string | null {
	try {
		const url = new URL(value);
		if (
			Array.from(value).some(character => character.charCodeAt(0) <= 32 || character.charCodeAt(0) === 127) ||
			!/^https?:\/\/[a-zA-Z0-9.:[\]-]+\/?$/.test(value) ||
			!["http:", "https:"].includes(url.protocol) ||
			url.username ||
			url.password ||
			url.search ||
			url.hash
		)
			return null;
		return url.origin;
	} catch {
		return null;
	}
}

export function isLoopback(value: string): boolean {
	try {
		const host = new URL(value).hostname.toLowerCase();
		return host === "localhost" || host.endsWith(".localhost") || host === "[::1]" || /^127\./.test(host);
	} catch {
		return false;
	}
}
