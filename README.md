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

The window shows the LAN/Tailscale status cards, a shared host/IP and token bar,
a single Connection/Screen tab with quick-connection cards, and a log tab.
Starting a host or connecting shows the same loading dialog as the rest of the
`-Util` suite; **Alt+Enter** toggles fullscreen and **Esc** exits it.

The full layout and interaction specification lives in
[docs/DESIGN.md](docs/DESIGN.md). Recent destinations are stored in
`~/.config/RDESK-Util/recent.json` (max 10, ordered by last use; the token is
stored in plain text).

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
