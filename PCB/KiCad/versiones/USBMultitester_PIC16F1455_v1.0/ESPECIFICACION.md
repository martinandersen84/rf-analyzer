# USB Multitester (PIC16F1455): especificación de la placa

Placa multifunción con USB nativo: cinco puertos de 3 pines (GND, 5V, señal), un
puerto I2C, LED de estado WS2812B y pulsador SYNC. Sirve, según el firmware, de
analizador y emisor RF, probador de servos, ESC y tiras WS2812, generador PWM,
medidor de pulsos y frecuencia, analizador lógico de un canal, puente USB-I2C, etc.
Se controla desde la web por WebHID, o sin PC con el pulsador y un OLED en el I2C.

Sale del Analizador RF USB (rev. 2.0 de este mismo proyecto, con dos conectores
XH para los módulos RF), rediseñado el 14-12-2026. Datos de partida:

- el firmware USB (`Firmware/RF Analyzer USB.X/project.h` y `fuses.h`);
- la placa en Eagle (`PCB/PCB.sch` y `PCB/PCB.brd`, v1.1, PIC12F1840 + CH340N);
- el MuRF (`../MuRF`), que ya lleva el PIC16F1455 con el mismo bootloader, LED y SYNC.

## Asignación de pines del PIC16F1455 (14 pines)

| Pin | Puerto | Función en la placa | Periféricos útiles |
|---:|---|---|---|
| 1 | VDD | +5V | 100 nF + 10 µF a GND |
| 2 | RA5 | P4 | T1CKI (frecuencímetro), interrupción por cambio |
| 3 | RA4 | P3 | T1G (medir pulsos), AN3, interrupción por cambio: receptor RF |
| 4 | RA3 / MCLR / VPP | pulsador SYNC a GND y VPP del ICSP | pull-up interno; `NOMCLR`, `NOLVP` |
| 5 | RC5 | DIN del LED WS2812B (100 Ω) | |
| 6 | RC4 | P5 | TX de la UART |
| 7 | RC3 | P1 | PWM2, AN7 |
| 8 | RC2 | P2 | SDO (WS2812 por SPI), AN6, DACOUT1 |
| 9 | RC1 | SDA del I2C e ICSPCLK | |
| 10 | RC0 | SCL del I2C e ICSPDAT | |
| 11 | VUSB3V3 | C3 a GND | 1 µF (el datasheet admite de 0,22 a 2,2 µF) |
| 12 | RA1 / D- | USB D- | |
| 13 | RA0 / D+ | USB D+ | |
| 14 | VSS | GND | |

## Puertos

- **P1 a P5:** tira macho recta de 1×3, paso 2,54 mm. Pines: 1 GND, 2 +5V, 3 señal,
  el orden de los servos. Con VCC en el centro, un conector al revés solo
  intercambia GND y señal. Cada señal pasa por 330 Ω (R4 a R8): valen para
  servos, WS2812 y entradas, y protegen si se enchufa algo mal.
- **I2C:** tira hembra recta de 1×4: GND, +5V, SCL, SDA, el orden de los OLED
  SSD1306, que se pinchan directamente. Pull-ups de 4,7 kΩ a 5 V (R9 y R10). El bus
  va a 5 V: los módulos de tipo Arduino funcionan, y los Qwiic/STEMMA de 3,3 V
  necesitan un adaptador de nivel.
- **ICSP:** pads de 2 mm en línea, como la v1.1 (VPP, 5V, GND, DAT, CLK). DAT y CLK
  son SCL y SDA: para grabar el bootloader hay que quitar lo que haya en el I2C.
- **Corriente:** todos los puertos comparten los 500 mA del USB y del fusible.
  Para tiras largas o servos grandes, la carga se alimenta aparte y solo se
  comparten GND y la señal.

Cambios de firmware respecto al Analizador RF: el emisor RF pasa de RC2 a
cualquier puerto, y el receptor de RC1 (INT) a RA4 (P3, interrupción por cambio).

## Puntos que hay que cuidar

- **SYNC en RA3 recibe VPP (unos 9 V) al programar.** El pulsador solo pone el
  pin a GND, así que no hay problema mientras no se pulse.
- El bootloader HID solo se graba una vez por ICSP. Después se actualiza por
  USB (`flash.ps1`).
- USB a 5 V del bus. El PIC usa su regulador interno de 3,3 V para el
  transceptor USB (VUSB3V3). Sin cristal: reloj interno de 48 MHz con
  sincronización por USB (`INTRC_IO`, `PLL3X`, `act=USB`).
- VID:PID provisional (04D8:003F). Hace falta uno propio antes de fabricar en
  serie: no afecta a la placa, pero sí al firmware.
- Memoria: 8K palabras de flash, con el bootloader y la pila USB dentro. Hay que
  medir cuántos modos caben.

## Proyecto KiCad

Los archivos conservan el nombre `AnalizadorRF.*`; el título del esquema, la
serigrafía y los archivos de fabricación ya dicen «USB Multitester v1.0».

- `AnalizadorRF.kicad_sch`: esquema completo (26 piezas). ERC sin errores de
  conexión; solo avisa de que faltan las tablas globales de librerías, que KiCad
  crea al abrirlo por primera vez.
- `AnalizadorRF.pdf`: el esquema impreso.
- `AnalizadorRF.kicad_sym` y `AnalizadorRF.pretty`: símbolo del WS2812B-1615 y
  huellas propias (LED 1615, TS-1224W y pads ICSP de 2 mm).
- `herramientas/generar_esquema.py`: genera todo lo anterior. Si se edita el
  esquema a mano en KiCad, deja de usarse. Se ejecuta así:

      python -I herramientas\generar_esquema.py <carpeta KiCad> "C:\Program Files\KiCad\10.0\share\kicad\symbols"

### Placa (`AnalizadorRF.kicad_pcb`)

- **55 × 21 mm**, dos caras, esquinas redondeadas de 1 mm. Plano de GND en las
  dos caras, cosido con vías cada 2,5 mm.
- Colocación (origen arriba a la izquierda):
  - USB-C en el lado corto izquierdo; PIC en x = 16.
  - Junto al PIC: el LED debajo y los pads ICSP a su derecha (x = 20,5).
  - Pulsador SYNC en el borde de arriba (x = 22,5), con el actuador asomando.
  - Puertos P1 a P5 y el I2C en columnas cada 5,08 mm (una tira y un hueco),
    desde x = 25,5. Filas G, V y S, con la V en el centro de la placa (y = 10,5).
    El I2C tiene una fila más, para SDA.
  - Resistencias de los puertos debajo de cada columna; pull-ups del I2C entre P5
    y el I2C.
- Serigrafía:
  - Arriba: «P1» a «P5» e «I2C» sobre cada columna, letras G, V y S de las filas,
    SCL y SDA junto al I2C, nombre de cada pad ICSP y «USB Multitester».
  - Abajo: «USB Multitester v1.0», «IDEAA Lab» y, bajo cada columna, la pata del
    PIC y su periférico principal (RC3 PWM, RC2 SDO, RA4 T1G, RA5 T1CK, RC4 TX,
    RC0/RC1).
- Taladros de utillaje para el montaje de JLCPCB: TH1 a TH3, de 1,152 mm sin
  metalizar, con 0,148 mm de apertura de máscara, en tres esquinas (dos opuestas).
  Es la medida de la guía de JLCPCB; la guía no pide ningún nombre concreto.
- Reglas, en `AnalizadorRF.kicad_pro` (dentro de lo que fabrica JLCPCB): pista
  0,2 mm y separación 0,15 mm; VBUS a 0,3 mm; vías de 0,6/0,3 mm; 0,3 mm de
  cobre al borde.
- Enrutado:
  - La salida del USB-C está trazada a mano. Las dos patas D+ se unen por la
    cara inferior y las dos D- por la superior.
  - +5V de los puertos: bus de 0,5 mm por la cara inferior a lo largo de la fila
    V, desde la salida del fusible.
  - La fila G está unida por debajo, y el GND del ICSP se une a ella por arriba,
    para que ningún pad de GND quede en una isla del plano.
  - El resto lo hace un enrutador de rejilla propio.
- DRC (`kicad-cli pcb drc --schematic-parity`): sin errores, sin conexiones
  pendientes y sin diferencias con el esquema; solo avisa de las tablas globales
  de librerías.
- `herramientas/generar_pcb.py` rehace la placa entera. Se ejecuta así:

      kicad-cli sch export netlist -o net.net AnalizadorRF.kicad_sch
      "C:\Program Files\KiCad\10.0\bin\python.exe" herramientas\generar_pcb.py net.net

  Si la placa se retoca a mano en KiCad, el script deja de usarse: lo machacaría.
- `render/`: vistas 3D y por capas.

### Fabricación (`fabricacion/`)

`herramientas/fabricacion_jlcpcb.py` genera:
- `USBMultitester_v1.0_gerbers.zip`: gerbers y taladros;
- `USBMultitester_v1.0_bom.csv` y `USBMultitester_v1.0_cpl.csv`: BOM y CPL con las
  columnas de JLCPCB. No van en ellos los taladros ni lo que se suelda a mano
  (`NO_MONTAR`).

Montaje en JLCPCB, tipo Economic, primero 2 placas para probar. Se sueldan a mano:
- las tiras de pines (J3 a J8), que son de inserción;
- en el prototipo, el PIC, el pulsador y el LED de un MuRF de pruebas y un fusible
  de 500 mA del cajón.

Así solo el USB-C paga recargo de pieza Extended.

| Ref. | Pieza | LCSC | Montaje |
|---|---|---|---|
| U1 | PIC16F1455-I/ST | C637213 | a mano |
| J1 | USB-C HCTL HC-TYPE-C-16P-01A | C2894897 | JLCPCB (Extended) |
| D1 | WS2812B-1615 (XL-1615RGBC-2812B) | C5349954 | a mano |
| SW1 | Pulsador lateral BZCN TSA002A3518B | C2846757 | a mano |
| F1 | PTC 1206, 500 mA, Brightking SMD1206B050TF/15 | C170165 | a mano |
| C1, C4 | 100 nF 0402 | C307331 | JLCPCB |
| C2 | 10 µF 0603 X5R 10 V, Samsung CL10A106KP8NNNC | C19702 | JLCPCB (Basic) |
| C3 | 1 µF 0402 X5R 25 V, Samsung CL05A105KA5NQNC | C52923 | JLCPCB (Basic) |
| R1, R2 | 5k1 0402 | C25905 | JLCPCB |
| R3 | 100R 0402 | C25076 | JLCPCB |
| R4 a R8 | 330R 0402 | C25104 | JLCPCB |
| R9, R10 | 4k7 0402 | C25900 | JLCPCB |
| J3 a J7 | Tira macho 1×3 recta, 2,54 mm | | a mano |
| J8 | Tira hembra 1×4 recta, 2,54 mm | | a mano |
| J2 | Pads ICSP | | sin pieza |

- La huella del pulsador lleva las dos patas de sujeción del BZCN TSA002A3518B
  (pads sin red a ±2,3 mm), que la de `0_IDEAALAB.lbr` no tenía.
- El CPL corrige origen y giro donde la huella de EasyEDA que usa JLCPCB no
  coincide con la de KiCad (`JLC_CORR` en `fabricacion_jlcpcb.py`): USB-C
  (1,3 mm), pulsador (180°) y TSSOP (−90°).
- El LED 1615 (C5349954) solo se monta con el tipo Standard, no con Economic. Por
  eso, y por coste, el prototipo lo lleva soldado a mano.

Pendiente:
- La carcasa de `PCB/Carcasa/` es de la placa anterior (46 × 21 mm, conectores
  XH): hay que rehacerla.
- Las huellas propias no tienen modelo 3D. En la vista 3D solo se ven sus pads.
