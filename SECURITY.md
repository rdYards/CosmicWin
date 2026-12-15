# Security policy

## Reporting a vulnerability

Please report security problems privately, not in a public issue:
**Security > Report a vulnerability** on the
[GitHub repository](https://github.com/rdYards/CosmicWin/security/advisories/new).
You will get an answer there, and a fix and advisory are published together once ready.

Useful to include: the CosmicWin version (tray icon tooltip or `cosmicwinctl version`), the
Windows version, and the steps that show the problem.

## Supported versions

Fixes go into the newest release only. Pre-releases (`-alpha`, `-beta`, `-rc`) are
superseded by the next build.

## What counts

CosmicWin runs as the signed-in user, without elevation, and has no networking code. Things
that would be a vulnerability here:

- another user account, or a lower-integrity process, controlling CosmicWin or reading what
  it handles (for example through the command pipe);
- CosmicWin starting a program, or loading code, that the signed-in user did not configure;
- an administrator policy (`Software\Policies\CosmicWin`) that can be bypassed by the user it
  restricts;
- personal data ending up in the log or the diagnostics export beyond what
  [docs/MANAGED-MACHINES.md](docs/MANAGED-MACHINES.md) describes;
- a way to tamper with a release between the tagged commit and the published files.

A process already running as the same user at the same integrity level can do everything
that user can; that it can also edit the user's own config file is by design.

## Checking a download

Every release file has a build provenance attestation, and the release lists SHA-256
checksums and a software bill of materials (SBOM):

    gh attestation verify CosmicWin-Setup-X.Y.Z.exe --repo rdYards/CosmicWin
