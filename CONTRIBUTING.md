# Contributing to RDESK-Util

Thanks for your interest in improving RDESK-Util. Bug reports, feature
suggestions and pull requests are welcome.

## Before you start

- Search existing issues to avoid duplicates.
- For large changes, open an issue first so the approach can be discussed.
- Test on a disposable machine or session. Screen sharing and input injection
  need a real Wayland desktop with a portal.

## Development setup

Requirements:

- .NET 10 SDK
- A Wayland session with `xdg-desktop-portal`, PipeWire and libei
- The usual build tools for the bundled native libraries

Build:

```bash
dotnet build RDESK-Util.slnx -c Release
```

Run from source:

```bash
dotnet run --project RDESK-Util
```

`--self-test` starts a real capture session and requires accepting the desktop
portal dialog, so it is not part of CI.

## Pull requests

- Keep changes focused and explain the motivation in the description.
- The project currently has no automated tests; describe the manual verification
  you performed (host, client, distribution and protocol version).
- Make sure the build has no warnings.
- Follow the existing code style and keep user-facing text in English.
- Update `README.md` and `CHANGELOG.md` when a change is user-visible.

## Commit messages

Use short, imperative English subjects, for example:

```
Keep clipboard transfers bounded by the frame limit
```

## Packaging

Release builds are produced with `scripts/build-release.sh`. The generated
`RDESK-Util.tar.gz` is the source used by the AUR `rdesk-util-bin` package, so it
must keep `rdesk-util.desktop` and `rdesk-util.png` at its root.
