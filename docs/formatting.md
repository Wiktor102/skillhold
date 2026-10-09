# Formatting

`pnpm restore` installs the required pre-commit hook, along with the pinned
workspace dependencies. `pnpm install` installs the hook too. An ordinary
`git commit` formats staged files and stages the formatter's changes. A formatter
failure blocks the commit and restores the previous index and working files.
lint-staged hides unstaged changes while formatting partially staged files, then
restores them. Unstaged edits stay out of the commit.

Use the pinned Node, pnpm and .NET SDK versions listed in [AGENTS.md](../AGENTS.md).
A commit that includes C# requires the .NET SDK. Install dependencies before
committing, keep the hook enabled and use these commands to format or check the
whole repository:

```sh
pnpm format
pnpm format:check
pnpm test:format-hook
```

CI checks the same formatting rules, including C# files in the Windows tray
project. C# formatting runs in folder mode without restoring or building Windows
projects on Linux. Build output, dependencies and local state are excluded.
The C# helper formats temporary workspaces containing only selected source files
and their EditorConfig files. Ignored C# files are never loaded into the formatter.

## Source conventions

The rules follow `Wiktor102/oko-szefa` at commit
`ce53c0280999b5bbe540998e3553de59f9d702c1`:

- [React Prettier configuration](https://github.com/Wiktor102/oko-szefa/blob/ce53c0280999b5bbe540998e3553de59f9d702c1/apps/admin-panel/.prettierrc)
  uses tabs with width 4, a 125-character print width, no trailing commas and
  omitted parentheses for single arrow-function parameters. Double quotes and
  semicolons follow Prettier's defaults and are explicit here.
- [C# EditorConfig](https://github.com/Wiktor102/oko-szefa/blob/ce53c0280999b5bbe540998e3553de59f9d702c1/apps/worker/service/.editorconfig)
  uses tabs with width 4, CRLF, no final newline and same-line opening braces,
  `else`, `catch` and `finally`. The complete C# EditorConfig preferences are
  preserved here.

The root `.prettierrc.json` applies to JavaScript, TypeScript, JSX, TSX, CSS,
JSON, YAML, Markdown and HTML. Prettier uses its supported options. The source's
`enableDebugLogs` and `braceStyle` keys are unsupported by stock Prettier, so they
are omitted. Prettier already uses the source's same-line JavaScript brace style.
The Vue-specific option is unnecessary in this React workspace.

The C# commit hook and check enforce whitespace formatting. The additional C#
code-style and naming preferences remain available to editors and analyzers;
the hook does not rewrite namespaces, declarations or expressions.
`.gitattributes` gives C# working files CRLF while Git stores normalized text.
Existing Windows script line-ending rules remain in place.

## Generated files

The API-client generator formats its output with the shared Prettier rules.
`pnpm api:generate` and `pnpm api:check` therefore agree with repository formatting.
Change transport contracts and regenerate API types through the documented
commands; do not edit the generated schema by hand.

The server's generated OpenAPI JSON, package-manager and NuGet lockfiles and
generated CSS declarations retain their generators' formatting and are excluded
from Prettier.
