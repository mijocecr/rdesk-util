# Security Policy

## Supported versions

Security fixes are applied to the latest release. Please make sure you are
running the most recent version before reporting an issue.

## Reporting a vulnerability

**Do not open a public issue for security problems.**

Use GitHub's private vulnerability reporting:
<https://github.com/mijocecr/rdesk-util/security/advisories/new>

Include:

- The affected version and distribution.
- A description of the problem and its impact.
- Steps to reproduce, if possible.
- Any relevant logs, with secrets removed.

You will receive an acknowledgement as soon as possible. Please allow time for
a fix to be prepared and released before disclosing the issue publicly.

## Scope

RDESK-Util streams the screen, forwards input and shares the clipboard between
two machines. Reports about the following are especially relevant:

- Authentication bypass or token handling problems.
- Leakage of clipboard content, screen frames or tokens to third parties.
- Memory-safety issues in the native PipeWire, libei or portal bindings.
- Path or command injection in host/client startup.

## Known limitations

The connection token is stored in plain text in
`~/.config/RDESK-Util/recent.json`, and the protocol does not encrypt traffic.
Use RDESK-Util only on trusted local networks or over an encrypted tunnel such
as Tailscale.
