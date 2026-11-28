# Origen de `libwaylan_core.so`

`waylan-core-src.tar.gz` contiene el código fuente de la librería nativa usada
por RDESK-Util para capturar la pantalla (PipeWire/portal) e inyectar eventos
(libei/EIS):

```text
waylan_core.c
waylan_core.h
test_core.c
```

## Extraer

```bash
mkdir -p waylan-core && tar -xzf waylan-core-src.tar.gz -C waylan-core
```

## Compilar

Dependencias (Debian/Arch, nombres equivalentes):

- `libei-1.0-dev`, `libeis-1.0-dev`, `libpipewire-0.3-dev`, `libspa-0.2-dev`
- `libglib2.0-dev` (pkg-config `gio-2.0`)
- `gcc`, `make`, `pkg-config`

```bash
cd waylan-core
gcc -shared -fPIC -Wall -Wextra -O2 -o libwaylan_core.so waylan_core.c \
    $(pkg-config --cflags --libs gio-2.0 libei-1.0 libpipewire-0.3 libspa-0.2)
```

Copia el resultado a `RDESK-Util/Libraries/libwaylan_core.so`. El proyecto lo
incluye como `Link="libwaylan_core.so"` y lo copia al directorio de salida.
Trazas opcionales: `WAYLAN_CORE_DEBUG=1`.
