# Source of `libwaylan_core.so`

`waylan-core-src.tar.gz` contains the source code of the native library used by
RDESK-Util to capture the screen (PipeWire/portal) and inject events
(libei/EIS):

```text
waylan_core.c
waylan_core.h
test_core.c
```

## Extract

```bash
mkdir -p waylan-core && tar -xzf waylan-core-src.tar.gz -C waylan-core
```

## Build

Dependencies (Debian/Arch, equivalent names):

- `libei-1.0-dev`, `libeis-1.0-dev`, `libpipewire-0.3-dev`, `libspa-0.2-dev`
- `libglib2.0-dev` (pkg-config `gio-2.0`)
- `gcc`, `make`, `pkg-config`

```bash
cd waylan-core
gcc -shared -fPIC -Wall -Wextra -O2 -o libwaylan_core.so waylan_core.c \
    $(pkg-config --cflags --libs gio-2.0 libei-1.0 libpipewire-0.3 libspa-0.2)
```

Copy the result to `RDESK-Util/Libraries/libwaylan_core.so`. The project includes
it as `Link="libwaylan_core.so"` and copies it to the output directory.
Optional traces: `WAYLAN_CORE_DEBUG=1`.
