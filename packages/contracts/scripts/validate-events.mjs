import { readdir, readFile } from 'node:fs/promises';
import Ajv2020 from 'ajv/dist/2020.js';
import addFormats from 'ajv-formats';

const eventDirectory = new URL('../Events/', import.meta.url);
const schemaFiles = (await readdir(eventDirectory)).filter((name) => name.endsWith('.schema.json'));

if (schemaFiles.length === 0) {
  throw new Error('No event schemas were found.');
}

const validator = new Ajv2020({ allErrors: true, strict: true });
addFormats(validator);

for (const fileName of schemaFiles) {
  const schema = JSON.parse(await readFile(new URL(fileName, eventDirectory), 'utf8'));
  validator.compile(schema);
  process.stdout.write(`Validated event schema: ${fileName}\n`);
}
