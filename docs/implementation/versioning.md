# Product versioning convention

This is the convention for stages 09 onward. Stage 09 implements the authoritative
version source and build identification. Examples below do not assign the next
release number or claim that a release already exists.

## Product versions

- Use Semantic Versioning: `MAJOR.MINOR.PATCH`.
- Before 1.0, minor releases may introduce breaking changes. Patches are compatible fixes.
- From 1.0 onward, incompatible changes require a major release, compatible features a minor release, and compatible fixes a patch.
- Public release tags have a `v` prefix, such as `v0.8.0`. Embedded product versions omit the prefix.
- Release candidates use `0.8.0-rc.1`, with tag `v0.8.0-rc.1`, and are GitHub prereleases. Stable channels must not select them automatically.
- Local builds use `0.8.0-dev.<short-sha>`. Append `.dirty` when the checkout has uncommitted source changes. Record the full source commit separately.
- Development versions are identification, not an ordered public update channel. Production installation and updates must reject development artifacts and development trust keys.

Choose one authoritative product-version source in Stage 09. Derive server and
companion versions, package metadata, manifests, GitHub tags and container tags
from it. Existing tooling/package versions must be reconciled deliberately;
do not change historical fixture versions or already distributed bytes just to
make numbers match. A release workflow must reject a conflicting version, tag or
existing asset rather than overwrite it.

## Compatibility and platform mapping

The sync protocol version remains independent. A product patch does not require
a protocol increment. Document supported protocol ranges and local-state schema
compatibility separately, including rollback constraints.

Stage 10 defines and tests the mapping to the chosen Windows installer's numeric
version rules. Preserve the full product version in display/build metadata,
avoid collisions between development, release-candidate and stable packages,
and demonstrate upgrade ordering. Do not assume that a SemVer string can be
used directly as an MSIX or MSI package version.

Stage 10 uses MSIX and `WindowsPackageVersion.ToNumeric` as the sole mapping.
The four numeric components are `MAJOR+1.MINOR.PATCH.REVISION`. The offset keeps
pre-1.0 product versions valid because MSIX requires a nonzero first component.
Product major is bounded at 65534; minor and patch are bounded at 65535.
Development revisions use an explicit increasing build sequence from 1 to 9999,
RC `N` maps to `10000+N` for `1..49999`, and stable maps to 65535. Thus dev,
RC and stable sort in order within one core version, and the next patch sorts
after all builds of the previous patch. Unsupported prerelease forms fail.
The full SemVer/source identity remains in assembly display and `version.json`.
Development packages have the separate `Skillhold.Development` identity and a
Development certificate; production packages use `Skillhold`. Sequences must
increase even when successive dirty builds have the same display version. Do not
reuse a numeric identity for changed package bytes. The development launcher
reserves each fresh build number in an ignored publisher/core-version ledger
under the package lock, including failed builds; it rejects repeated/lower
reservations. Preserve that ledger and coordinate sequences across build hosts. Automatic updates reject dev
source versions; local dev replacement is an explicit MSIX installation.

Stage 09 also records a source/input fingerprint for package freshness. A short
SHA plus `.dirty` cannot distinguish successive edits to the same dirty checkout.
Display version identity and stale-download status separately.

## Release enforcement

Stage 12 accepts a clean tagged source commit, validates every platform artifact
against the same product version and protocol metadata, and publishes immutable
release assets and versioned container images. Signing keys and certificates
stay outside Git. Test keys and development packages never become public release
trust. Validate a prerelease before a stable release, and retain the unresolved
native acceptance gates from Stage 08 until evidence closes them.
