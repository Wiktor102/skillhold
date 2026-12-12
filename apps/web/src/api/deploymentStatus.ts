export function deliveryLabel(status: string) {
	if (status === "local") return "Using a computer-specific version";
	if (status === "not-present") return "No existing copy";
	if (status === "offline") return "Pending delivery check";
	return status.replaceAll("-", " ").replace(/^./, first => first.toUpperCase());
}
