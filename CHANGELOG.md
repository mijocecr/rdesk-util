# Changelog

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
