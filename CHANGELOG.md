# Changelog

## 1.2.1 (2026-12-09)

- Maintenance release; no changes to the remote desktop protocol or the UI.
- Added CI, security and contribution documentation, issue templates and a pull
  request template.
- Moved the GUI design specification to `docs/DESIGN.md`.
- Updated the desktop entry categories and keywords.

## 1.2.0 (2026-12-02)

- Bidirectional clipboard synchronization over the TCP control channel: text,
  PNG images and files. Enabled automatically when the portal grants clipboard
  access to the host session and the client advertises support.
- Clipboard capability bit added to the v2 Hello without changing the wire
  version, so older peers keep working with screen sharing and input only.
- Clipboard snapshot limit set to 64 MiB, with TCP frame limit adjusted to 80 MiB.

## 1.1.0 (2026-11-29)

- Full English UI and logs.
- LAN and Tailscale status cards in the header, refreshed off the UI thread.
- Loading dialog no longer freezes during the portal permission prompt; it stays
  visible while a host waits for a client and accepts Escape to cancel.
- Desktop notification when an authenticated client connects to a host.
- Descriptive host/IP placeholder and centered connection controls.
- Packaging template shared with the other `-Util` projects: reproducible AUR
  tarball, desktop file, icon, AppStream metadata and optional AppImage.

## 1.0 (2026-11-29)

- First proof of concept: Wayland portal/PipeWire capture, libei input injection,
  TCP control channel and UDP video over the LAN, Avalonia GUI and AUR package.
