# Releasing CosmicWin

A release is made by pushing a version tag. [`release.yml`](../.github/workflows/release.yml)
does the rest: it checks the tag, builds and tests on Windows, packages, attests, publishes
the GitHub release and (once set up) offers the installer to winget.

## Steps

1. **Pick the version** ([semantic versioning](https://semver.org/)): `X.Y.Z` for a stable
   release, `X.Y.Z-alpha.N`, `-beta.N` or `-rc.N` for a pre-release.
2. **Set `<Version>` in [`Directory.Build.props`](../Directory.Build.props)** to `X.Y.Z`
   (without any pre-release suffix). It is the only place the version is written.
3. **Update [`CHANGELOG.md`](../CHANGELOG.md)**: rename `## [Unreleased]` to
   `## [X.Y.Z] - YYYY-MM-DD` (for a pre-release, `## [X.Y.Z-beta.N] - YYYY-MM-DD`), start a
   new empty `## [Unreleased]` above it and add the link line at the bottom. This section
   becomes the top of the release notes.
4. Commit (`chore(release): X.Y.Z`), push to `main`, wait for CI to pass.
5. Tag that commit and push the tag:

       git tag -a vX.Y.Z -m "CosmicWin X.Y.Z"
       git push origin vX.Y.Z

## What the workflow checks before building

- the tag is `vX.Y.Z` or `vX.Y.Z-(alpha|beta|rc).N`, and `X.Y.Z` equals `<Version>`;
- the tagged commit is on `main`;
- no release exists for the tag, and the version is newer than every published one;
- `CHANGELOG.md` has a section for the version.

If any check fails, nothing is built or published. Version tags cannot be deleted or moved
(see below), so fix the cause and tag the next number (`-beta.2` after a failed `-beta.1`,
or the next patch version). To reuse the number instead, switch the "Protect version tags"
ruleset off in Settings > Rules, delete the tag (`git push origin :vX.Y.Z`), switch it back
on, and tag again. The dry run below catches most problems before any tag exists.

## What it publishes

| Asset | What it is |
|---|---|
| `CosmicWin-Setup-X.Y.Z.exe` | Per-user installer (Inno Setup, [`installer/cosmicwin.iss`](../installer/cosmicwin.iss)). No administrator rights; installs to `%LOCALAPPDATA%\Programs\CosmicWin`, adds a Start menu entry and an entry under Installed apps. Includes the .NET runtime. |
| `CosmicWin-X.Y.Z-win-x64-self-contained.zip` | Portable folder, nothing to install. |
| `CosmicWin-X.Y.Z-win-x64.zip` | Small portable folder; needs the .NET 11 Desktop Runtime. |
| `CosmicWin-X.Y.Z.spdx.json` | Software bill of materials (SPDX): every component inside the installer and the self-contained zip, with versions. |
| `SHA256SUMS` | Checksums of the files above. |

Every file gets a [build provenance attestation](https://docs.github.com/en/actions/security-for-github-actions/using-artifact-attestations),
so anyone can check it was built by this workflow from this repository:

    gh attestation verify CosmicWin-Setup-X.Y.Z.exe --repo rdYards/CosmicWin

The release is created as a draft with all assets, then published. A pre-release is marked
as such and does not become "Latest". If a step fails, the unfinished draft is removed.
The build job also installs and uninstalls the installer silently on the runner, in both
of its modes: per-user, which fails the build if it wrote anything machine-wide, and the
machine-wide mode for IT deployment (`/ALLUSERS` from an elevated process, see
[MANAGED-MACHINES.md](MANAGED-MACHINES.md)), which fails it if the installing account's
HKCU was touched.

## How the pipeline is protected

- Every action is pinned to a commit, not a movable tag; Dependabot proposes updates.
- The build job, which runs the project's and its dependencies' code, has a read-only token
  and no secrets. Only the `publish` job can write, and it runs nothing from the repository.
- Packages come from nuget.org only ([`nuget.config`](../nuget.config)).
- Every package, transitive ones included, is pinned by content hash in the
  `packages.lock.json` files. CI and the release restore in locked mode and fail if anything
  else would be resolved, or if a package has a known vulnerability. After changing a
  package reference, run `dotnet restore --force-evaluate` and commit the lock files.
- Inno Setup is the copy on the runner image; nothing is downloaded and run at release time
  except komac for winget, which is checked against a fixed SHA-256, and the SBOM scanner
  (syft, fixed version), which runs in its own job with a read-only token and no secrets.
- [`codeql.yml`](../.github/workflows/codeql.yml) analyses the C# source and the workflows
  on every push, pull request and once a week.
- `publish` and `winget` run in the `release` environment, which only accepts tags
  matching `v*`. Add yourself as required reviewer there (Settings > Environments) if every
  release should wait for a click. Keep `WINGET_TOKEN` there as an environment secret, from
  an account used for nothing else.
- Repository settings in force: the "Protect version tags" ruleset (a `v*` tag cannot be
  deleted or moved), immutable releases (a published release's assets and tag cannot be
  changed), the "Protect main" ruleset (no force pushes, no deletion) and Dependabot alerts.

## Dry run

Actions > Release > Run workflow (on `main`) builds, tests and packages everything and keeps
the result as a workflow artifact for 14 days. It publishes nothing and creates no tag.

## Why an exe installer and not an MSI

- An MSI's version field is three numbers only; `2.1.0-beta.1` cannot be expressed, and
  pre-releases of the same version would not upgrade each other.
- A per-user MSI needs extra authoring to stay clear of elevation, and the current WiX
  releases (v6 and later) ask for a maintenance fee and licence acceptance, which needs
  checking before it is used in an automated build.
- Inno Setup has a plain `PrivilegesRequired=lowest` mode, is free, and is recognised by
  winget, which can install it silently.

An MSI mainly helps IT departments that deploy through Intune or Group Policy. If that is
ever needed it can be added as a further asset without changing the rest.

## The installer is not code-signed

Windows SmartScreen will warn on first run ("Windows protected your PC" > More info > Run
anyway) until the file has built up reputation, and a PC with application allow-listing may
refuse it. Signing needs a certificate that identifies a person or organisation; for an
open-source project the usual routes are [SignPath Foundation](https://signpath.org/) (free
for qualifying projects) or Azure Artifact Signing (paid, identity-verified). Neither is
set up.

## winget

winget cannot install straight from a GitHub release link. It installs from a *manifest*
(a small file naming the installer's URL and checksum) held in a source, normally the
community repository [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs).
Installing from a manifest file on disk is possible but an administrator must first enable
it on the PC (`winget settings --enable LocalManifestFiles`), so it is no use for handing
the app to friends.

To get `winget install rdYards.CosmicWin` working:

1. Publish a **stable** release (the community repository is for released versions).
2. Submit the package once by hand, from any PC, with
   [komac](https://github.com/russellbanks/Komac): `komac new rdYards.CosmicWin --urls <link to CosmicWin-Setup-X.Y.Z.exe>`.
   It opens a pull request to microsoft/winget-pkgs, which Microsoft's checks and
   moderators review.
3. Once it is accepted, create a GitHub token for an account that has a fork of
   microsoft/winget-pkgs and save it as the repository secret `WINGET_TOKEN`.

From then on the `winget` job in the release workflow opens the update pull request for
every stable release. Without the secret the job says so and does nothing.

## Updates

CosmicWin does not check for updates and makes no network connections; that is a stated
property in [MANAGED-MACHINES.md](MANAGED-MACHINES.md). Ways to update:

- **Installer**: run the newer `CosmicWin-Setup` over the old one. It asks you to quit a
  running CosmicWin first, keeps your config, and replaces the files.
- **winget** (once the package is accepted): `winget upgrade rdYards.CosmicWin`, or
  `winget upgrade --all`.
- **Watch the repository**: on GitHub, Watch > Custom > Releases sends an e-mail for each
  release.

An updater inside the app (for example [Velopack](https://velopack.io/), which can read
GitHub releases and update a per-user install without administrator rights) is possible but
would make the app download and run code by itself. That changes what the managed-machine
document promises, so it is a decision to take deliberately, not a default.
