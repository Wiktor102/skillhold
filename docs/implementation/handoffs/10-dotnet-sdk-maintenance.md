# .NET 10 SDK maintenance

Branch `chore/dotnet-10.0.404` starts directly from `origin/main` at
`9d4cd992f041a513334f4a0cb77dcfca815ade63`, with no pending parent PR.
The original checkout was left in place.

The repository now pins SDK 10.0.404, which Microsoft published November 10,
2026 with .NET and ASP.NET Core runtime 10.0.15. The SDK moved from the 100
feature band to the 400 band. The `latestPatch` roll-forward policy still
permits newer patches within the selected band. The project target frameworks
remain on .NET 10 LTS. CI, local setup instructions and the Windows acceptance
tools use the updated SDK pin. See [Microsoft's .NET 10 downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).

## Validation

Linux x64 validation used the official SDK archive verified against Microsoft's
SHA-512 checksum, Node 26.12.1 and pnpm 11.9.0.

- Frozen pnpm install and locked NuGet restore passed.
- The web and portable .NET builds passed. Generated OpenAPI and TypeScript
  match the committed files. API and event contract checks passed.
- All 552 runtime tests and 111 portable tray tests passed.
- All 186 web tests and 10 pre-commit hook tests passed. Lint and formatting
  passed.
- The self-contained Linux x64 agent published successfully and its dependency
  manifest lists .NET runtime 10.0.15.
- All nine CI setup steps match the SDK pin. Native Windows WinUI builds and
  MSIX packaging still need Windows verification.
