---

🌐  [English](../README.md) | Español

---

<img width="2050" height="1165" alt="image" src="https://github.com/user-attachments/assets/3834b865-ced6-4ed6-9feb-86e8ddcae1b2" />

---

# RDESK‑Util

[![Release](https://img.shields.io/github/v/release/mijocecr/rdesk-util?label=release)](https://github.com/mijocecr/rdesk-util/releases/latest)
[![AUR](https://img.shields.io/aur/version/rdesk-util-bin?label=AUR)](https://aur.archlinux.org/packages/rdesk-util-bin)
[![CI](https://github.com/mijocecr/rdesk-util/actions/workflows/ci.yml/badge.svg)](https://github.com/mijocecr/rdesk-util/actions/workflows/ci.yml)
[![License](https://img.shields.io/github/license/mijocecr/rdesk-util)](../LICENSE.txt)

RDESK -> (Remote Desktop)

RDESK‑Util es una utilidad de escritorio remoto para sistemas Linux con Wayland.
Permite ver y controlar otra máquina Linux a través de una red local (LAN) o de
Tailscale, desde una interfaz gráfica de escritorio.

El **host** comparte su pantalla mediante el portal de escritorio y PipeWire, y
acepta entrada remota a través de libei/EIS. El **cliente** muestra la pantalla
remota y envía eventos de ratón, teclado y desplazamiento. El contenido del
portapapeles también puede compartirse automáticamente cuando ambos extremos lo
admiten.

---

## Manuales

- [User manual (English, PDF)](../docs/RDESK-Util-Manual-EN.pdf)
- [Manual de uso (Español, PDF)](../docs/RDESK-Util-Manual.pdf)

---

## Interfaz gráfica

La ventana muestra las tarjetas de estado de LAN/Tailscale, una barra con el
host/IP compartido y el token, una única pestaña Connection/Screen con tarjetas
de conexión rápida y una pestaña de registros. Al iniciar un host o conectarse se
muestra un diálogo de carga mientras se prepara la sesión; **Alt+Enter** alterna
la pantalla completa y **Esc** la abandona.

La especificación completa de diseño e interacción está en
[docs/DESIGN.md](../docs/DESIGN.md). Los destinos recientes se guardan en
`~/.config/RDESK-Util/recent.json` (máximo 10, ordenados por último uso; el
token se almacena en texto plano).

---

## Modos

| Modo | Rol | Red |
| --- | --- | --- |
| `Local` | Vista previa + prueba de entrada en la misma máquina | ninguna |
| `--host` | Máquina controlada: captura, envía vídeo, recibe entrada. Sin vista previa local: la ventana se minimiza para no cubrir el escritorio | escucha TCP `47890`, envía UDP `47891` |
| `--connect <IP>` | Máquina que controla: muestra vídeo, envía entrada | conecta TCP `47890`, escucha UDP `47891` |

El host requiere Wayland, el portal de escritorio, PipeWire y `libei.so.1` /
`libpipewire-0.3.so.0`. El cliente no carga la biblioteca nativa.

---

## Portapapeles

El compartir portapapeles es automático cuando ambos extremos lo admiten: el
cliente anuncia la capacidad en el handshake y el host la activa cuando el
portal concede acceso al portapapeles en la sesión de captura. No hace falta
ninguna opción. Texto, imágenes PNG y archivos se sincronizan en ambas
direcciones por el canal de control TCP existente. El host expone el contenido
remoto del portapapeles mediante el portal de escritorio (usando
`application/vnd.portal.filetransfer` para archivos); el cliente lo refleja a
través del portapapeles de Avalonia. Si alguno de los dos extremos no lo admite,
RDESK‑Util continúa solo con compartir pantalla y entrada, y registra que el
portapapeles no está disponible.

---

## Tailscale

El cliente puede conectarse a la dirección Tailscale del host (`100.x.y.z`) en
lugar de su IP de LAN: escríbela en el campo de host y usa el mismo token. El
host escucha en todas las interfaces, así que no hace falta configuración
adicional y la aplicación no toca el firewall. La tarjeta **Tailscale** de la
cabecera muestra la dirección local de Tailscale y el estado del servicio, o
*Not installed* si Tailscale no está presente en la máquina.

RDESK‑Util no cifra su propio tráfico. Ejecutarlo sobre Tailscale es la forma
recomendada de usarlo fuera de una LAN de confianza, porque WireGuard transporta
el flujo de vídeo y entrada entre ambas máquinas.

---

## CLI

```bash
./RDESK-Util                          # GUI, elige el modo allí
./RDESK-Util --host                   # iniciar como host
./RDESK-Util --connect 192.168.1.50   # conectar a ese host
./RDESK-Util --host --token secret --fps 30
./RDESK-Util --no-preview --no-mask   # sin ventana propia / sin máscara
./RDESK-Util --no-capture             # solo GUI, sin sesión de captura
./RDESK-Util --self-test              # captura sin ventana + prueba de entrada sintética
./RDESK-Util --inject-input           # el cliente envía entrada sintética (pruebas)
```

Host y cliente deben usar el mismo token (por defecto `rdesk`). Si difieren, el
cliente informa de `Incorrect token on host ...` y el host registra el código de
rechazo `0xF1`. El vídeo es JPEG con calidad 80; `--fps` admite de 1 a 60
(por defecto 24). El protocolo no incluye cifrado: usa una LAN de confianza o
conecta a través de Tailscale.

---

## Instalación

Los tarballs autocontenidos precompilados se publican en la página de GitHub del
proyecto:

**https://github.com/mijocecr/rdesk-util/releases**

### AUR (Arch Linux / Manjaro / EndeavourOS)

RDESK‑Util está disponible en el Arch User Repository como `rdesk-util-bin`.

Instalar con `yay`:

```bash
yay -S rdesk-util-bin
```

Instalar con `paru`:

```bash
paru -S rdesk-util-bin
```

Clonado manual de AUR:

```bash
git clone https://aur.archlinux.org/rdesk-util-bin.git
cd rdesk-util-bin
makepkg -si
```

---

## Compilación

```bash
dotnet build RDESK-Util/RDESK-Util.csproj -c Debug
dotnet publish RDESK-Util/RDESK-Util.csproj -c Release -r linux-x64 \
    --self-contained true -o dist
```

El código fuente nativo de `libwaylan_core.so` está incluido en
`RDESK-Util/Native/waylan-core-src.tar.gz`; consulta
[RDESK-Util/Native/README.md](../RDESK-Util/Native/README.md) para las
instrucciones de extracción y compilación. El binario también está incluido en
el proyecto como `Libraries/libwaylan_core.so`.

---

## Compilar un release

Los artefactos se generan con el script incluido:

```bash
scripts/build-release.sh
```

Escribe `dist/<version>/` con el binario autocontenido de archivo único, el
tarball `RDESK-Util.tar.gz` usado por el paquete AUR, `SHA256SUMS` y, si se
define `APPIMAGETOOL`, el AppImage:

```bash
APPIMAGETOOL=/home/miguel/.local/bin/appimagetool-x86_64.AppImage \
APPIMAGETOOL_FLAGS=--appimage-extract-and-run \
scripts/build-release.sh
```

El tarball es reproducible y siempre contiene `rdesk-util.desktop` y
`rdesk-util.png` en su raíz, que `package()` del AUR instala. Después crea el
tag `rdesk-util_v<version>` y sube los archivos de `dist/<version>/` a un
release de GitHub con ese tag.

Consulta [CHANGELOG.md](../CHANGELOG.md) para ver los cambios de cada versión.

---

## Licencia

RDESK‑Util se distribuye bajo la **Licencia MIT**. Consulta
[LICENSE.txt](../LICENSE.txt).

---

## Estado del proyecto

RDESK‑Util es una herramienta de escritorio remoto **solo para Linux** con
Wayland. Usa el portal de escritorio, PipeWire y libei en el host, por lo que los
backends de Windows y macOS están fuera de alcance.

La versión actual se centra en un flujo práctico de escritorio remoto por
LAN/Tailscale: compartir pantalla en directo, control remoto de ratón y teclado,
compartir portapapeles automáticamente para texto, imágenes PNG y archivos, una
interfaz de conexión clara y empaquetado reproducible para Linux.

RDESK‑Util no implementa cifrado propio. Úsalo en redes locales de confianza o a
través de Tailscale cuando necesites una ruta de red cifrada. Los comentarios e
incidencias son bienvenidos en <https://github.com/mijocecr/rdesk-util>.
