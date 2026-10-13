import { execFileSync } from "node:child_process";
import { mkdtemp, readdir, readFile, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import Ajv2020 from "ajv/dist/2020.js";
import addFormats from "ajv-formats";

const eventDirectory = new URL("../Events/", import.meta.url);
const schemaFiles = (await readdir(eventDirectory)).filter(name => name.endsWith(".schema.json"));
if (schemaFiles.length === 0) throw new Error("No event schemas were found.");

const validator = new Ajv2020({ allErrors: true, strict: true });
addFormats(validator);
const schemas = new Map();
for (const fileName of schemaFiles) {
	const schema = JSON.parse(await readFile(new URL(fileName, eventDirectory), "utf8"));
	schemas.set(fileName, validator.compile(schema));
	process.stdout.write(`Compiled event schema: ${fileName}\n`);
}

const project = fileURLToPath(
	new URL("../../../tests/contracts/EventPayloadExporter/EventPayloadExporter.csproj", import.meta.url)
);
const temporary = await mkdtemp(join(tmpdir(), "skillhold-event-contracts-"));
try {
	const output = join(temporary, "payloads.json");
	const run = args => execFileSync("dotnet", args, { encoding: "utf8", stdio: "pipe" });
	run(["restore", project, "--locked-mode"]);
	run(["run", "--project", project, "--configuration", "Release", "--no-restore", "--", output]);
	const fixtures = JSON.parse(await readFile(output, "utf8"));
	const pending = new Set(schemaFiles.filter(schema => schema !== "activity-event.schema.json"));
	for (const { schema, payload } of fixtures) {
		const validate = schemas.get(schema);
		if (!validate) throw new Error(`Producer payload references missing schema ${schema}`);
		if (!validate(payload))
			throw new Error(`${schema} rejects serialized producer payload: ${validator.errorsText(validate.errors)}`);
		pending.delete(schema);
	}
	if (pending.size) throw new Error(`No serialized record fixture covers ${[...pending].join(", ")}`);
	process.stdout.write("Schema-only check: activity-event.schema.json has no current C# producer.\n");
	process.stdout.write(
		`Validated ${fixtures.length} synthetic serialized event records. Server emission is not checked.\n`
	);
} finally {
	await rm(temporary, { recursive: true, force: true });
}
