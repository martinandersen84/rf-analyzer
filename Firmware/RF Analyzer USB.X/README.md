# RF Analyzer USB (PIC16F1455)

Analizador RF con USB nativo, sin conversor CH340. **En pruebas** sobre la placa
del MuRF: receptor RF en RC1 (INT), LED WS2812 en RC5, pulsador SYNC en RA3 y
salida al emisor RF en RC2 (en el MuRF no hay emisor).

Habla el mismo protocolo que el analizador con CH340 (firmware 1.4): identidad,
recepcion solo mientras el PC manda ordenes (sesion de 5 s), emision con
confirmacion. Capacidades `0x1F`: las de siempre mas `0x10`, actualizacion por USB.

## Variantes

La placa final usa **HID**: no crea puerto COM ni necesita drivers, y el
bootloader ya es HID. Con HID funcionan la web (Connect HID, WebHID) y la CLI
(`--port hid`); la aplicacion de Windows no lo soporta y se queda para las
placas con CH340. **CDC** se mantiene como alternativa por si se retoma: sale
del mismo codigo (`RFA_HID=0`) y funciona como un puerto COM mas.

| Compilar | Archivo | USB | Uso |
|---|---|---|---|
| `.\build.ps1` | `build\rf_analyzer_usb_hid.hex` | HID, informes de 64 bytes, 04D8:003F | web (Connect HID) y CLI (`--port hid`) |
| `.\build.ps1 -Cdc` | `build\rf_analyzer_usb_cdc.hex` | CDC, puerto COM, 04D8:000A | aplicacion de Windows, CLI y web como con el CH340 |

Los VID:PID son **provisionales** (demos CDC y HID de Microchip). Antes de
fabricar hace falta un PID propio, distinto del MuRF (04D8:E51A).

En HID cada informe lleva en el byte 0 el numero de bytes utiles (0..63) y
despues los mismos bytes que por el puerto serie (ver `usb_desc_hid.h`).

## Grabar

Corre sobre el bootloader HID del MuRF (`bl_map.h`, app en 0x0500).

    .\flash.ps1          # HID
    .\flash.ps1 -Cdc     # CDC

`flash.ps1` no necesita tocar la placa: manda al analizador la orden
`FF 55 52 46 41 FF 42` (por el puerto COM o en un informe HID), espera al
bootloader, graba con `murf_flash.ps1` del MuRF y comprueba la identidad. Si el
firmware no responde, SYNC pulsado 2 s tambien entra en el bootloader.

## LED de estado (WS2812)

rojo: sin USB; ambar: USB listo, ningun programa conectado; verde: un programa
lo esta usando; cian: codigo RF repetido (un mando); magenta: emitiendo; azul:
bootloader.

## Notas

- `bl_map.h`, `ws2812_min.c` y `fuses.h` son copias del MuRF (commit 31b6b19).
  Si cambia el mapa del bootloader, hay que copiar `bl_map.h` y recompilar.
- La libreria RF es la del analizador (`../RF Analyzer.X/rf_library`).
- El WS580 no saca los pulsos de menos de unos 200 us, asi que en las tramas de
  menos de 26 ms varios bits llegan pegados. Por eso se usa el decodificador V4
  de la libreria (`RF_DECODE_V4`): desde 24 ms lee todas las probadas y de 16 a
  22 ms, la mayoria (22 de 28 rafagas; con V2, ninguna).
- CCS 5.118 no entiende `#if NOMBRE` en archivos con fin de linea LF: los
  fuentes tienen que estar en CRLF.
