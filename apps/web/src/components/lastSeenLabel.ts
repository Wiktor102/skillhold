const relativeTime = new Intl.RelativeTimeFormat(undefined, { numeric: "auto" });

export function lastSeenLabel(timestamp: string | null | undefined): string {
	if (!timestamp || !Number.isFinite(Date.parse(timestamp))) return "Status unknown";
	const seconds = Math.max(0, (Date.now() - Date.parse(timestamp)) / 1000);
	if (seconds < 60) return "Last seen just now";
	if (seconds < 3600) return `Last seen ${relativeTime.format(-Math.floor(seconds / 60), "minute")}`;
	if (seconds < 86400) return `Last seen ${relativeTime.format(-Math.floor(seconds / 3600), "hour")}`;
	return `Last seen ${relativeTime.format(-Math.floor(seconds / 86400), "day")}`;
}
