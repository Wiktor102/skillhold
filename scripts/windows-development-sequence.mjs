import { randomUUID } from "node:crypto";
import { mkdir, open, rename, rm, rmdir } from "node:fs/promises";
import { join } from "node:path";

const maximumBytes = 1024 * 1024;
const maximumEntries = 2048;
const corePattern = /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/;
const ledgerName = "windows-development-sequences.json";
const malformed = path =>
	new Error(`Windows development sequence ledger "${path}" is malformed. Preserve it and repair it before building.`);
const validSequence = sequence => Number.isInteger(sequence) && sequence >= 1 && sequence <= 9999;
function publisherKey(publisher) {
	if (typeof publisher !== "string" || !publisher.trim() || publisher.length > 512)
		throw new Error("Windows development sequence requires a valid publisher.");
	return publisher.trim().toLowerCase();
}
function validate(ledger, path) {
	if (!ledger || ledger.schemaVersion !== 1 || !Array.isArray(ledger.entries) || ledger.entries.length > maximumEntries)
		throw malformed(path);
	if (Object.keys(ledger).sort().join(",") !== "entries,schemaVersion") throw malformed(path);
	const seen = new Set();
	for (const entry of ledger.entries) {
		if (!entry || Object.keys(entry).sort().join(",") !== "coreVersion,publisher,sequence") throw malformed(path);
		if (
			publisherKey(entry.publisher) !== entry.publisher ||
			!corePattern.test(entry.coreVersion) ||
			!validSequence(entry.sequence)
		)
			throw malformed(path);
		const key = JSON.stringify([entry.publisher, entry.coreVersion]);
		if (seen.has(key)) throw malformed(path);
		seen.add(key);
	}
	return ledger;
}

async function readLedger(path) {
	try {
		const file = await open(path, "r");
		try {
			if ((await file.stat()).size > maximumBytes) throw malformed(path);
			const buffer = Buffer.alloc(maximumBytes + 1);
			const { bytesRead } = await file.read(buffer, 0, buffer.length, 0);
			if (bytesRead > maximumBytes) throw malformed(path);
			try {
				return validate(JSON.parse(buffer.toString("utf8", 0, bytesRead)), path);
			} catch {
				throw malformed(path);
			}
		} finally {
			await file.close();
		}
	} catch (error) {
		if (error.code !== "ENOENT") throw error;
		return { schemaVersion: 1, entries: [] };
	}
}

async function writeLedger(directory, ledger) {
	const bytes = JSON.stringify(ledger) + "\n";
	const path = join(directory, ledgerName);
	if (Buffer.byteLength(bytes) > maximumBytes) throw malformed(path);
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
}

// Linked worktrees share the lock and ledger. A reservation survives failed builds.
export async function reserveWindowsDevelopmentSequence({
	directory,
	legacyDirectories = [],
	publisher,
	version,
	sequence
}) {
	const coreVersion = typeof version === "string" ? version.split("-")[0] : "";
	if (!corePattern.test(coreVersion)) throw new Error("Windows development sequence requires a core product version.");
	if (typeof sequence === "string" && /^[1-9]\d{0,3}$/.test(sequence)) sequence = Number(sequence);
	if (sequence !== undefined && !validSequence(sequence))
		throw new Error("Windows development sequence must be an explicit integer in 1..9999.");
	publisher = publisherKey(publisher);
	const lock = join(directory, "windows-development-sequences.lock");
	await mkdir(lock).catch(error => {
		if (error.code !== "EEXIST") throw error;
		throw new Error(`Another Windows sequence reservation is active. Retry, or remove "${lock}" if it was interrupted.`);
	});
	try {
		const ledger = await readLedger(join(directory, ledgerName));
		const matches = entry => entry.publisher === publisher && entry.coreVersion === coreVersion;
		const previous = ledger.entries.find(matches);
		let highest = previous?.sequence ?? 0;
		for (const legacyDirectory of legacyDirectories) {
			const legacy = await readLedger(join(legacyDirectory, ledgerName));
			highest = Math.max(highest, legacy.entries.find(matches)?.sequence ?? 0);
		}
		if (highest === 9999)
			throw new Error(
				"Windows development sequences are exhausted for this publisher and core version (9999). Use a newer core version."
			);
		sequence ??= highest + 1;
		if (sequence <= highest)
			throw new Error(
				`Windows development sequence must exceed the last reserved sequence ${highest} for this publisher and core version. Failed builds consume their sequence.`
			);
		if (!previous && ledger.entries.length >= maximumEntries)
			throw new Error(
				"Windows development sequence ledger is full. Preserve reservations before archiving old versions."
			);
		if (previous) previous.sequence = sequence;
		else ledger.entries.push({ publisher, coreVersion, sequence });
		await writeLedger(directory, ledger);
		return sequence;
	} finally {
		await rmdir(lock);
	}
}
