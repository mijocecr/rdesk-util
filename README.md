---

<img width="2050" height="1165" alt="image" src="https://github.com/user-attachments/assets/3834b865-ced6-4ed6-9feb-86e8ddcae1b2" />



---

# RDESK‑Util

[![Release](https://img.shields.io/github/v/release/mijocecr/rdesk-util?label=release)](https://github.com/mijocecr/rdesk-util/releases/latest)
[![AUR](https://img.shields.io/aur/version/rdesk-util-bin?label=AUR)](https://aur.archlinux.org/packages/rdesk-util-bin)
[![CI](https://github.com/mijocecr/rdesk-util/actions/workflows/ci.yml/badge.svg)](https://github.com/mijocecr/rdesk-util/actions/workflows/ci.yml)
[![License](https://img.shields.io/github/license/mijocecr/rdesk-util)](LICENSE.txt)

RDESK -> (Remote Desktop)

RDESK‑Util is a remote desktop utility for Linux Wayland systems. It lets you
view and control another Linux machine over a LAN or Tailscale connection, with
a desktop GUI built for the same workflow as the other `-Util` projects.

The **host** shares its screen through the desktop portal and PipeWire and
accepts remote input through libei/EIS. The **client** displays the remote
screen and sends mouse, keyboard and scroll events back. Clipboard content can
also be shared automatically when both peers support it.

---

## Manuals

- [User manual (English, PDF)](docs/RDESK-Util-Manual-EN.pdf)
- [Manual de uso (Español, PDF)](docs/RDESK-Util-Manual.pdf)

---

## GUI

The application follows the same visual pattern as the other `-Util` projects
(Fluent theme plus `Styles/*Colors.axaml` and `Styles/*Styles.axaml`):

- **Header**: *Network computer administration* in a larger 26 px title, centered
  in the left half of a four-column grid (the OS window title stays `rdesk-util`).
  The two rightmost columns hold one status card each, with a
  green/gray dot: **LAN** shows this machine's hostname and IP plus the gateway
  latency, and **Tailscale** shows its address and service state (or *Not
  installed*). Both are probed off the UI thread and refreshed every 15 seconds.
- **Connection bar** (always visible, on every tab): the host/IP field, shared
  token and single dynamic button form a compact group centered in the window,
  so the text boxes do not stretch across the full width. The host field is only
  enabled in client mode; the button's right edge lines up with the IP field's
  right edge. It is blue *Connect* when idle and red *Disconnect* when active.
- **Connection / Screen** (single tab): mode selector on the left
  (*Host (controlled machine)*, *Client (this machine controls)* — the test-only
  *Local* mode is CLI-only) plus **Quick connections**: each recent destination
  is a compact card that spans the full width of the panel (with a little space
  above) and shows host plus token/status (*Connected now* / last use) with a
  *Remove* button; connect/disconnect lives only in the top bar. Hovering a card
  shows host, token, status and the double-click hint.
  Video preview and mouse/keyboard forwarding are on the right; in client mode a
  subtle hint reminds that **Alt+Enter** toggles fullscreen (*Esc* also exits).
  The shortcut is captured in the tunnel phase, so it works even when a button
  or text field has the focus.
  Key events are only sent while this tab is active (or in fullscreen) and no
  text field has focus. Clicking the video gives it keyboard focus, so typing
  works again after using a text field; focus also follows Alt+Enter. On
  connect the client sends a 1-pixel absolute pointer nudge so input is ready
  immediately.
- **Log**: host/client log (last 200 lines).
- Starting the host or connecting to one shows the same reference-counted
  loading dialog used by the other `-Util` apps (indeterminate progress bar).
  It is kept visible for at least 700 ms so fast LAN connections do not make it
  flash and disappear before it is painted. When connecting as a client it stays
  open after the handshake with *Waiting for video signal...* and only closes on
  the first decoded frame (or on error/disconnect). The dialog runs entirely on
  the UI thread: no dispatcher pumping under locks, no reference leak when a
  window cannot be shown. Portal negotiation (`waylan_core_start`) runs on a
  background thread so the dialog keeps animating while the system permission
  prompt is open; the dialog is not topmost, so it does not cover that prompt.
  When starting a host, a second reference keeps the dialog visible after the
  main window is minimized; it closes when a client authenticates (or on stop),
  so the user always sees that the host is still waiting. Pressing **Escape**
  in that waiting dialog cancels the host, closes the dialog and restores the
  minimized main window.
- When running as host, an authenticated client triggers a desktop notification
  with the client's hostname and IP (via `notify-send`, with a log fallback).
- The centered status bar text shows `Cerratonix  |  https://github.com/mijocecr`
  when clicked, as in the other `-Util` applications.

Recent destinations are stored in `~/.config/RDESK-Util/recent.json` (max 10,
ordered by last use; the token is stored in plain text).

---

## Modes

| Mode | Role | Network |
| --- | --- | --- |
| `Local` | Preview + input test on the same machine | none |
| `--host` | Controlled machine: captures, sends video, receives input. No local preview: the window minimizes so it does not cover the desktop | listens TCP `47890`, sends UDP `47891` |
| `--connect <IP>` | Controlling machine: shows video, sends input | connects TCP `47890`, listens UDP `47891` |

The host requires Wayland, the desktop portal, PipeWire and `libei.so.1` /
`libpipewire-0.3.so.0`. The client does not load the native library.

---

## Clipboard

Clipboard sharing is automatic when both peers support it: the client advertises
the capability in its handshake and the host enables it when the portal grants
clipboard access to the capture session. No option is needed. Text, PNG images
and files are synchronized in both directions over the existing TCP control
channel. The host exposes remote clipboard content through the desktop portal
(using `application/vnd.portal.filetransfer` for files); the client mirrors it
through Avalonia's clipboard. If either side lacks support, RDESK‑Util continues
with screen sharing and input only and logs that clipboard sharing is
unavailable.

---

## Tailscale

The client can connect to the host's Tailscale address (`100.x.y.z`) instead of
its LAN IP: type it into the host field and use the same token. The host listens
on all interfaces, so no extra configuration is needed and the application does
not touch the firewall. The **Tailscale** card in the header shows the local
Tailscale address and service state, or *Not installed* when Tailscale is not
present on the machine.

RDESK‑Util does not encrypt its own traffic. Running it over Tailscale is the
recommended way to use it outside a trusted LAN, because WireGuard carries the
video and input stream between the two machines.

---

## CLI

```bash
./RDESK-Util                          # GUI, choose the mode there
./RDESK-Util --host                   # start as host
./RDESK-Util --connect 192.168.1.50   # connect to that host
./RDESK-Util --host --token secret --fps 30
./RDESK-Util --no-preview --no-mask   # headless / no self-window mask
./RDESK-Util --no-capture             # GUI only, no capture session
./RDESK-Util --self-test              # headless capture + synthetic input check
./RDESK-Util --inject-input           # client sends synthetic input (testing)
```

Host and client must use the same token (default `rdesk`). If they differ, the
client now reports `Incorrect token on host ...` and the host logs the
rejection code `0xF1`. Video is JPEG at quality 80; `--fps` accepts 1–60
(default 24). There is no encryption in the protocol: use a trusted LAN or
connect through Tailscale.

---

## Installation

Pre-built self-contained tarballs are published on the project's GitHub page:

**https://github.com/mijocecr/rdesk-util/releases**

### AUR (Arch Linux / Manjaro / EndeavourOS)

RDESK‑Util is available in the Arch User Repository as `rdesk-util-bin`.

Install with `yay`:

```bash
yay -S rdesk-util-bin
```

Install with `paru`:

```bash
paru -S rdesk-util-bin
```

Manual AUR clone:

```bash
git clone https://aur.archlinux.org/rdesk-util-bin.git
cd rdesk-util-bin
makepkg -si
```

---

## Building

```bash
dotnet build RDESK-Util/RDESK-Util.csproj -c Debug
dotnet publish RDESK-Util/RDESK-Util.csproj -c Release -r linux-x64 \
    --self-contained true -o dist
```

The native source of `libwaylan_core.so` is included in
`RDESK-Util/Native/waylan-core-src.tar.gz`; see
[RDESK-Util/Native/README.md](RDESK-Util/Native/README.md) for extraction and
compilation instructions. The binary is also included in the project as
`Libraries/libwaylan_core.so`.

---

## Building a release

The release artifacts are generated with the same script used by the other
`-Util` projects:

```bash
scripts/build-release.sh
```

It writes `dist/<version>/` with the self-contained single-file binary, the
`RDESK-Util.tar.gz` tarball used by the AUR package, `SHA256SUMS` and, when
`APPIMAGETOOL` is set, the AppImage:

```bash
APPIMAGETOOL=/home/miguel/.local/bin/appimagetool-x86_64.AppImage \
APPIMAGETOOL_FLAGS=--appimage-extract-and-run \
scripts/build-release.sh
```

The tarball is reproducible and always contains `rdesk-util.desktop` and
`rdesk-util.png` in its root, which the AUR `package()` installs. Then create
the Git tag `rdesk-util_v<version>` and upload the files from `dist/<version>/`
to a GitHub release with that tag.

See [CHANGELOG.md](CHANGELOG.md) for the changes in each release.

---

## License

RDESK‑Util is distributed under the **MIT License**. See [LICENSE.txt](LICENSE.txt).

---

## Project Status

RDESK‑Util is a **Linux-only** Wayland remote desktop tool. It uses the desktop
portal, PipeWire and libei on the host, so Windows and macOS backends are out
of scope.

The current release focuses on a practical LAN/Tailscale remote desktop
workflow: live screen sharing, remote mouse and keyboard control, automatic
clipboard sharing for text, PNG images and files, a clear connection UI, and
reproducible Linux packaging.

RDESK‑Util does not implement its own encryption. Use it on trusted local
networks, or over Tailscale when you need an encrypted network path. Feedback
and issues are welcome at <https://github.com/mijocecr/rdesk-util>.
