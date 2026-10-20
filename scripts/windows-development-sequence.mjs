import { randomUUID } from "node:crypto";
import { open, rename, rm } from "node:fs/promises";
import { join } from "node:path";

const maximumBytes = 1024 * 1024;
const maximumEntries = 2048;
const corePattern = /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/;
const ledgerName = "windows-development-sequences.json";
const malformed = () =>
	new Error("Windows development sequence ledger is malformed. Preserve it and repair it before building.");
const validSequence = sequence => Number.isInteger(sequence) && sequence >= 1 && sequence <= 9999;
function publisherKey(publisher) {
	if (typeof publisher !== "string" || !publisher.trim() || publisher.length > 512) throw malformed();
	return publisher.trim().toLowerCase();
}
function validate(ledger) {
	if (!ledger || ledger.schemaVersion !== 1 || !Array.isArray(ledger.entries) || ledger.entries.length > maximumEntries)
		throw malformed();
	if (Object.keys(ledger).sort().join(",") !== "entries,schemaVersion") throw malformed();
	const seen = new Set();
	for (const entry of ledger.entries) {
		if (!entry || Object.keys(entry).sort().join(",") !== "coreVersion,publisher,sequence") throw malformed();
		if (
			publisherKey(entry.publisher) !== entry.publisher ||
			!corePattern.test(entry.coreVersion) ||
			!validSequence(entry.sequence)
		)
			throw malformed();
		const key = JSON.stringify([entry.publisher, entry.coreVersion]);
		if (seen.has(key)) throw malformed();
		seen.add(key);
	}
	return ledger;
}

// The caller must hold .dev/packages.lock. A reservation survives failed builds.
export async function reserveWindowsDevelopmentSequence({ directory, publisher, version, sequence }) {
	const coreVersion = typeof version === "string" ? version.split("-")[0] : "";
	if (!corePattern.test(coreVersion)) throw new Error("Windows development sequence requires a core product version.");
	if (typeof sequence === "string" && /^[1-9]\d{0,3}$/.test(sequence)) sequence = Number(sequence);
	if (!validSequence(sequence)) throw new Error("Windows development sequence must be an explicit integer in 1..9999.");
	publisher = publisherKey(publisher);
	const path = join(directory, ledgerName);
	let ledger = { schemaVersion: 1, entries: [] };
	try {
		const file = await open(path, "r");
		try {
			if ((await file.stat()).size > maximumBytes) throw malformed();
			const buffer = Buffer.alloc(maximumBytes + 1);
			const { bytesRead } = await file.read(buffer, 0, buffer.length, 0);
			if (bytesRead > maximumBytes) throw malformed();
			const bytes = buffer.subarray(0, bytesRead);
			try {
				ledger = validate(JSON.parse(bytes.toString("utf8")));
			} catch {
				throw malformed();
			}
		} finally {
			await file.close();
		}
	} catch (error) {
		if (error.code !== "ENOENT") throw error;
	}
	const previous = ledger.entries.find(entry => entry.publisher === publisher && entry.coreVersion === coreVersion);
	if (previous && sequence <= previous.sequence)
		throw new Error(
			`Windows development sequence must exceed the last reserved sequence ${previous.sequence} for this publisher and core version. Failed builds consume their sequence.`
		);
	if (previous) previous.sequence = sequence;
	else {
		if (ledger.entries.length >= maximumEntries)
			throw new Error(
				"Windows development sequence ledger is full; preserve its reservations before archiving old product versions."
			);
		ledger.entries.push({ publisher, coreVersion, sequence });
	}
	const bytes = JSON.stringify(ledger) + "\n";
	if (Buffer.byteLength(bytes) > maximumBytes) throw malformed();
	const temporary = join(directory, `${ledgerName}.${randomUUID()}.tmp`);
	try {
		const file = await open(temporary, "wx", 0o600);
		try {
			await file.writeFile(bytes);
			await file.sync();
		} finally {
			await file.close();
		}
		await rename(temporary, path);
	} finally {
		await rm(temporary, { force: true });
	}
	return sequence;
}
