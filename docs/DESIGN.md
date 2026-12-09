# RDESK-Util GUI design

This document describes the current window layout and interaction model. It is
aimed at contributors; user-facing instructions live in the manual and the
README.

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
