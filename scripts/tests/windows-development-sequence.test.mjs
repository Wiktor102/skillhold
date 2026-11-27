import assert from "node:assert/strict";
import { mkdtemp, readFile, readdir, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import { reserveWindowsDevelopmentSequence } from "../windows-development-sequence.mjs";

async function fixture(action) {
	const directory = await mkdtemp(join(tmpdir(), "skillhold-sequences-"));
	const reserve = overrides =>
		reserveWindowsDevelopmentSequence({
			directory,
			publisher: "CN=Synthetic Development",
			version: "0.8.0-dev.abcdefabcdef.dirty",
			...overrides
		});
	try {
		await action({ directory, reserve });
	} finally {
		await rm(directory, { recursive: true, force: true });
	}
}

test("fresh reservations persist across calls, higher sequences advance and temporary writes disappear", () =>
	fixture(async ({ directory, reserve }) => {
		assert.equal(await reserve(), 1);
		assert.equal(await reserve(), 2);
		const files = await readdir(directory);
		assert.deepEqual(files, ["windows-development-sequences.json"]);
		const ledger = JSON.parse(await readFile(join(directory, files[0]), "utf8"));
		assert.deepEqual(ledger, {
			schemaVersion: 1,
			entries: [{ publisher: "cn=synthetic development", coreVersion: "0.8.0", sequence: 2 }]
		});
	}));

test("same and lower values stay consumed after failure and source or certificate changes", () =>
	fixture(async ({ reserve }) => {
		await reserve({ sequence: 10 });
		for (const sequence of [1, 9, 10]) {
			await assert.rejects(
				reserve({ sequence, version: "0.8.0-dev.111111111111", certificateThumbprint: "synthetic-new-certificate" }),
				/must exceed/
			);
		}
		await assert.rejects(reserve({ sequence: 10, publisher: " CN=SYNTHETIC DEVELOPMENT " }), /must exceed/);
		assert.equal(await reserve({ sequence: 11 }), 11);
	}));

test("core versions and publishers reserve independently", () =>
	fixture(async ({ reserve }) => {
		await reserve({ sequence: 9999 });
		assert.equal(await reserve({ sequence: 1, version: "0.8.1-dev.abcdefabcdef" }), 1);
		assert.equal(await reserve({ sequence: 1, publisher: "CN=Other Synthetic Development" }), 1);
		await assert.rejects(reserve(), /exhausted/);
	}));

test("malformed or oversized stored state fails closed without changing bytes", () =>
	fixture(async ({ directory, reserve }) => {
		const path = join(directory, "windows-development-sequences.json");
		for (const bytes of [
			"{broken",
			"null",
			'{"schemaVersion":2,"entries":[]}',
			'{"schemaVersion":1,"entries":[{"publisher":"cn=synthetic development","coreVersion":"0.8.0","sequence":0}]}',
			'{"schemaVersion":1,"entries":[],"extra":true}',
			" ".repeat(1024 * 1024 + 1)
		]) {
			await writeFile(path, bytes);
			await assert.rejects(reserve(), /malformed/);
			assert.equal(await readFile(path, "utf8"), bytes);
		}
	}));

test("invalid explicit sequences never create or change reservations", () =>
	fixture(async ({ directory, reserve }) => {
		for (const sequence of [null, "", "01", "1.0", "1e1", 0, -1, 10000, 1.5, NaN])
			await assert.rejects(reserve({ sequence }), /explicit integer/);
		assert.deepEqual(await readdir(directory), []);
	}));

test("concurrent reservations cannot select the same revision", () =>
	fixture(async ({ reserve }) => {
		const results = await Promise.allSettled([reserve(), reserve()]);
		const revisions = [];
		for (const result of results) {
			if (result.status === "fulfilled") revisions.push(result.value);
			else {
				assert.match(result.reason.message, /reservation is active/);
				revisions.push(await reserve());
			}
		}
		assert.deepEqual(revisions.sort(), [1, 2]);
		assert.equal(await reserve(), 3);
	}));
