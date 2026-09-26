# API client

`src/schema.ts` is generated from the versioned Skillhold OpenAPI document. Do not edit it by hand. `src/index.ts` is the small runtime wrapper used by the web app.

- `pnpm api:generate` regenerates the committed schema types.
- `pnpm api:check` fails when the generated file differs from the OpenAPI document.
- `pnpm api:refresh` first asks the ASP.NET server build to emit OpenAPI, then regenerates TypeScript.
