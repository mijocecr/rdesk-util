---

<img width="2050" height="1165" alt="image" src="https://github.com/user-attachments/assets/119510d7-d88f-48d9-8233-88a4168796ea" />

---

# RDESK‑Util

RDESK -> (Remote Desktop)

RDESK‑Util is a remote control utility for Linux/Wayland systems. The
**host** (controlled machine) captures the screen and receives mouse,
keyboard and scroll events; the **client** (controlling machine) displays
the video and sends those events back over the LAN.

It is built with Avalonia and uses a small native bridge (`libwaylan_core.so`)
that talks to the xdg-desktop-portal screen capture session, PipeWire and
libei (EIS) for input injection.

---

## GUI

The application follows the same visual pattern as the other `-Util` projects
(Fluent theme plus `Styles/*Colors.axaml` and `Styles/*Styles.axaml`):

- **Header**: centered *Administración de equipos en red* (the OS window title
  stays `rdesk-util`). The top-right corner shows this machine's hostname and
  LAN IP.
- **Connection bar** (always visible, on every tab): host/IP field spanning the
  full row (enabled only in client mode), shared token, and a single dynamic
  button: blue *Conectar* when idle, red *Desconectar* when active.
- **Conexión / Pantalla** (single tab): mode selector on the left
  (*Host (controlled machine)*, *Cliente (this machine controls)* — the test-only
  *Local* mode is CLI-only) plus **Conexiones rápidas**: each recent destination
  is a compact card that spans the full width of the panel (with a little space
  above) and shows host plus token/status (*Conectado ahora* / last use) with a
  *Quitar* button; connect/disconnect lives only in the top bar. Hovering a card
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
- **Registro**: host/client log (last 200 lines).
- Starting the host or connecting to one shows the same reference-counted
  loading dialog used by the other `-Util` apps (indeterminate progress bar).
  It is kept visible for at least 700 ms so fast LAN connections do not make it
  flash and disappear before it is painted. When connecting as a client it stays
  open after the handshake with *Esperando señal de vídeo...* and only closes on
  the first decoded frame (or on error/disconnect).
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

## CLI

```bash
./RDESK-Util                          # GUI, choose the mode there
./RDESK-Util --host                   # start as host
./RDESK-Util --connect 192.168.1.50   # connect to that host
./RDESK-Util --host --token secreto --fps 30
./RDESK-Util --no-preview --no-mask   # headless / no self-window mask
./RDESK-Util --no-capture             # GUI only, no capture session
./RDESK-Util --self-test              # headless capture + synthetic input check
./RDESK-Util --inject-input           # client sends synthetic input (testing)
```

Host and client must use the same token (default `rdesk`). If they differ, the
client now reports `Token incorrecto en el host ...` and the host logs the
rejection code `0xF1`. Video is JPEG at quality 80; `--fps` accepts 1–60
(default 24). There is no encryption: use a trusted LAN.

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

## License

RDESK‑Util is distributed under the **MIT License**. See [LICENSE.txt](LICENSE.txt).

---

## Project Status

RDESK‑Util is a **newly created tool**. Version 1 is a **proof of concept**: it
demonstrates real LAN remote control on Linux/Wayland (screen capture through
the desktop portal and PipeWire, input injection through libei, and a simple
GUI in the style of the other `-Util` applications). It is intended for
homelabs and trusted local networks — there is no encryption yet.

The goal is to keep improving it; it may become a more professional tool in the
future as the protocol, packaging and user experience mature. Feedback and
issues are welcome at <https://github.com/mijocecr/rdesk-util>.
