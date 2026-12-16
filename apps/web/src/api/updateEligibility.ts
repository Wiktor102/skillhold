import type { DeviceSummary } from "./devices";
import type { ReleaseSummary, UpdateJob } from "./updates";
export const terminalStates = new Set(["healthy", "failed", "rolled-back", "cancelled"]);
export function newer(target: string, current: string): boolean {
	const parse = (value: string) =>
		/^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?$/.exec(value);
	const next = parse(target),
		previous = parse(current);
	if (!next || !previous) return false;
	for (let i = 1; i <= 3; i++) {
		const left = BigInt(next[i]),
			right = BigInt(previous[i]);
		if (left !== right) return left > right;
	}
	if (next[4] === previous[4]) return false;
	if (!next[4]) return true;
	if (!previous[4]) return false;
	const left = next[4].split("."),
		right = previous[4].split(".");
	if ([...left, ...right].some(value => /^0\d+$/.test(value))) return false;
	for (let i = 0; i < Math.max(left.length, right.length); i++) {
		if (left[i] === undefined) return false;
		if (right[i] === undefined) return true;
		if (left[i] === right[i]) continue;
		const ln = /^\d+$/.test(left[i]),
			rn = /^\d+$/.test(right[i]);
		if (ln && rn) return BigInt(left[i]) > BigInt(right[i]);
		if (ln !== rn) return !ln;
		return left[i] > right[i];
	}
	return false;
}
export function updateEligibility(
	device: DeviceSummary,
	release: ReleaseSummary | undefined,
	jobs: UpdateJob[]
): string | null {
	if (device.revokedAt || device.state.toLowerCase() === "revoked") return "Device revoked";
	if (!device.capabilities.includes("remote-updates-v1")) return "Reinstall to enable updates";
	if (!release) return "Choose a trusted release";
	const platform = device.platform.toLowerCase().replace(/-x64$/, "").replace(/^win$/, "windows");
	if (
		!["linux-x64", "win-x64", "windows-x64"].includes(device.platform.toLowerCase()) ||
		!release.artifacts.some(a => a.component === "client" && a.platform === platform && a.architecture === "x64")
	)
		return "No download for this device";
	if (platform === "windows") {
		const artifact = release.artifacts.find(
			a => a.component === "client" && a.platform === "windows" && a.architecture === "x64"
		);
		if (artifact?.fileName.endsWith(".msix") !== device.capabilities.includes("native-msix-updates-v1"))
			return "Requires a different Windows installer";
	}
	if (device.negotiatedProtocol < release.protocolMinimum || device.negotiatedProtocol > release.protocolMaximum)
		return "This version cannot communicate with this device";
	if (!newer(release.version, device.agentVersion)) return "Already on this version or newer";
	if (jobs.some(job => job.deviceId === device.deviceId && !terminalStates.has(job.state)))
		return "Update already in progress";
	return null;
}
