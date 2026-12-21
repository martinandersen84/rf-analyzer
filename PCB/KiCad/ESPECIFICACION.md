# USB Multitool v2.0 (PIC16F1459): especificación de la placa

Placa multifunción con USB nativo:
- seis puertos de 3 pines (GND, VPORT, señal) y un puerto I2C;
- un segundo USB-C, solo de alimentación («EXT PWR»), para servos, tiras de LED
  o cualquier carga;
- tensión de los puertos y del I2C elegible con un jumper: 5 V o 3,3 V;
- LED de estado WS2812B y pulsador BOOT;
- un bloque de pruebas fijo: otro WS2812B, un LED rojo, un potenciómetro y un
  pulsador.

Según el firmware, sirve de:
- analizador y emisor RF;
- probador de servos, ESC y tiras WS2812;
- generador PWM y medidor de pulsos y frecuencia;
- analizador lógico de un canal;
- puente USB-I2C.

Se controla desde la web por WebHID, o sin PC con el pulsador y un OLED en el I2C.

Historia:
- La v1.0 (PIC16F1455, cinco puertos, 55 × 21 mm) está guardada tal cual en
  `versiones/USBMultitester_PIC16F1455_v1.0/`.
- La v2.0 (15-12-2026) pasa al PIC16F1459, de 20 patas. Tiene la misma memoria
  (8K palabras y 1 KB de RAM), pero 11 E/S más. Con ellas se añaden:
  - un puerto más;
  - la medida del USB de alimentación y de la tensión de los puertos;
  - el bloque de pruebas, con un pin propio para cada pieza.

  Cambia también el nombre: de «USB Multitester» a «USB Multitool».

## Asignación de pines del PIC16F1459 (SSOP-20)

| Pin | Puerto | Función en la placa | Periféricos útiles |
|---:|---|---|---|
| 1 | VDD | +5V | 100 nF + 10 µF a GND |
| 2 | RA5 | P4 | T1CKI (frecuencímetro), interrupción por cambio |
| 3 | RA4 | cursor del potenciómetro RV1 | AN3 |
| 4 | RA3 / MCLR / VPP | pulsador BOOT a GND y VPP del ICSP | pull-up interno; `NOMCLR`, `NOLVP` |
| 5 | RC5 | P1 | PWM1, T0CKI |
| 6 | RC4 | DIN del LED de estado D1 (100 Ω) | el del bootloader y el firmware base |
| 7 | RC3 | medida de VBUS2 y VPORT (R14, R19, R15) | AN7 |
| 8 | RC6 | P2 | PWM2, AN8 |
| 9 | RC7 | DIN del WS2812B de pruebas D2 (100 Ω) | SDO (WS2812 por SPI) |
| 10 | RB7 | P6 | TX de la UART |
| 11 | RB6 | SCL del I2C | MSSP |
| 12 | RB5 | P5 | RX de la UART, AN11, interrupción por cambio |
| 13 | RB4 | SDA del I2C | MSSP |
| 14 | RC2 | P3 | AN6, DACOUT1 |
| 15 | RC1 | pulsador BTN (pull-up 10 kΩ) e ICSPCLK | |
| 16 | RC0 | LED rojo D3 (1 kΩ) e ICSPDAT | |
| 17 | VUSB3V3 | C3 a GND | 1 µF |
| 18 | RA1 / D- | USB D- | |
| 19 | RA0 / D+ | USB D+ | |
| 20 | VSS | GND | |

- El puerto C no tiene pull-ups internos. Por eso el pulsador BTN lleva R18.
- El LED de estado y el WS2812 de pruebas van en pines distintos: el de estado
  sigue siendo del bootloader y del firmware base, y el de pruebas se maneja
  aparte.

## Puertos

- **P1 a P6:** tira macho recta de 1×3, paso 2,54 mm.
  - Pines: 1 GND, 2 VPORT, 3 señal, el orden de los servos. Con el positivo en
    el centro, un conector al revés solo intercambia GND y señal.
  - Cada señal pasa por 330 Ω (R4 a R9). Valen para servos, WS2812 y entradas, y
    protegen si se enchufa algo mal.
  - Cada señal lleva además una pull-up de 4,7 kΩ a VPORT (R20 a R25), en el lado
    del conector. Así las salidas pueden dar el nivel del jumper:
    - **Jumper en 5V:** salida normal (push-pull), como siempre.
    - **Jumper en 3V3:** el firmware trabaja en drenador abierto. Para un 0 pone
      LAT = 0 y TRIS = 0; para un 1 deja la pata como entrada (TRIS = 1) y la
      pull-up la sube a 3,3 V. El PIC16F1459 no tiene ODCON: se hace con TRIS.
    - El firmware sabe qué toca porque RC3 mide VPORT.
    - Subida de 1 a 2 µs con cable: vale para RF, servos y UART a 115200, no para
      WS2812 (que van a 5 V de todas formas).
    - De paso, las entradas no quedan al aire sin nada enchufado (leen 1).
  - Entradas de 3,3 V con el PIC a 5 V: el buffer TTL de PORT e IOC las lee bien
    (VIH 2 V). El CCP usa Schmitt (unos 4 V) y no las ve. El 1459 no tiene INLVL
    para cambiarlo.
- **I2C:** tira hembra recta de 1×4: GND, VPORT, SCL, SDA.
  - Es el orden de los OLED SSD1306, que se pinchan directamente.
  - Pull-ups de 4,7 kΩ a VPORT (R10 y R11). Con el jumper en 3V3, el bus queda a
    3,3 V y valen los módulos Qwiic/STEMMA.
  - Usa el MSSP por hardware y no comparte patas con el ICSP.
- **ICSP:** pads de 2 mm en línea vertical, justo a la derecha del PIC: CLK
  arriba, después DAT, GND, 5V y VPP abajo. DAT y CLK comparten pata con el LED
  rojo y con el pulsador BTN. No estorban para grabar mientras no se pulse BTN.

## Alimentación

- **VSRC** es la fuente de los puertos antes del jumper.
  - **Sin el segundo USB:** sale del +5V del PC, tras el fusible de 500 mA, por
    Q1 (AO3401A, MOSFET P). La puerta de Q1 queda a GND por R14 y R15, así que Q1
    conduce con unos 50 mΩ. Todo comparte los 500 mA del puerto USB.
  - **Con un cargador en J10 (USB-C solo de alimentación, «EXT PWR»):** VBUS2
    sube la puerta de Q1 y lo corta. VSRC pasa a salir de J10 por D4 (SS34,
    3 A), a unos 4,6 V. La lógica sigue en el USB del PC, y las cargas no tiran
    de él. R12 y R13 (5k1 en CC) hacen que cualquier cargador USB-C dé tensión.
    J10 no lleva fusible: el límite es el del cargador.
  - C5 (22 µF) en VSRC absorbe los picos de los servos.
- **3V3:** U2, AMS1117-3.3 (SOT-223), saca 3,3 V de VSRC, con C7 (22 µF) a la
  salida. Da hasta 1 A, pero disipa (VSRC − 3,3 V) × I: unos 1,3 W a 1 A, mucho
  para la placa. Para 3,3 V conviene no pasar de unos 300 mA.
- **JP1** (tira macho de 1×3 con puente): pin 1 VSRC («5V»), pin 2 VPORT, pin 3
  3V3 («3V3»). VPORT alimenta la fila central de los seis puertos, el pin 2 del
  I2C y sus pull-ups. Sin puente, los puertos se quedan sin alimentación.
- **Medida en RC3 (AN7):** R14 (20k) desde VBUS2, R19 (10k) desde VPORT y R15
  (10k) a GND. RC3 lee 0,2 · VBUS2 + 0,4 · VPORT. La misma red mantiene la puerta
  de Q1 a GND cuando no hay USB externo.

  | | Jumper en 5V | Jumper en 3V3 | Sin jumper |
  |---|---|---|---|
  | Solo el PC | ≈ 1,96 V | ≈ 1,32 V | 0 V |
  | Con USB externo | ≈ 2,84 V | ≈ 2,32 V | ≈ 1,67 V |

  Con la referencia FVR de 4,096 V del ADC, los cinco casos quedan bien
  separados. El firmware sabe así si hay alimentación externa y qué tensión
  llevan los puertos, para mostrarlo en la web.
- Pistas de VBUS2 y VSRC de 0,8 mm, y bus de VPORT de 1 mm por la fila central de
  los puertos.

## Bloque de pruebas

En una fila bajo los puertos, en este orden:

| Serigrafía | Pieza | Pin | Uso |
|---|---|---|---|
| LED | D3, LED rojo 0603 con 1 kΩ | RC0 | salida digital o PWM por software |
| RGB | D2, SK6812-EC20 | RC7 | LED RGB direccionable propio, sin tocar el de estado |
| POT | RV1, Bourns 3313J 10 kΩ | RA4 (AN3) | entrada analógica de 0 a 5 V (el de PopControl) |
| BTN | SW2, pulsador | RC1 | entrada, activo a nivel bajo |

## Puntos que hay que cuidar

- **Con el jumper en 3V3, las salidas tienen que ir en drenador abierto.** Si el
  firmware las pone push-pull, dan 5 V (a través de 330 Ω) a módulos de 3,3 V.
  Ver «Puertos».
- **C7 es cerámico.** El datasheet del AMS1117 pide 22 µF de tántalo para
  asegurar la estabilidad. Muchos AMS1117 van bien con cerámico, pero hay que
  comprobar en el prototipo que 3V3 no oscila; si oscila, se cambia C7 por uno de
  tántalo.
- **BOOT en RA3 recibe VPP (unos 9 V) al programar.** El pulsador solo pone el
  pin a GND, así que no hay problema mientras no se pulse.
- **Con solo J10 conectado, la lógica se alimenta por el diodo interno de Q1.**
  Recibe unos 4 V, que llegan también al VBUS del USB de datos a través del
  fusible. No daña nada, pero el PIC arranca sin USB. Es mejor conectar siempre
  primero el PC.
- El bootloader HID solo se graba una vez por ICSP. Después se actualiza por USB
  (`flash.ps1`).
- USB a 5 V del bus:
  - El PIC usa su regulador interno de 3,3 V para el transceptor USB
    (VUSB3V3).
  - No hay cristal: reloj interno de 48 MHz con sincronización por USB.
- VID:PID provisional (04D8:003F). Hace falta uno propio antes de fabricar en
  serie.
- **Firmware:** hay que adaptarlo al 1459:
  - bootloader recompilado para el 1459 (`bl_map.h` es del 1455);
  - LED de estado en RC4 (`ws2812_min.c` usa RC5);
  - BOOT sigue en RA3;
  - pines nuevos de puertos, I2C y bloque de pruebas;
  - lectura de RC3 con la FVR de 4,096 V y la tabla de arriba.
- Memoria: el firmware actual del 1455 ocupa unas 3.650 de las 6.780 palabras
  de la aplicación y 440 de 1.024 bytes de RAM. El 1459 tiene lo mismo.

## Proyecto KiCad

Los archivos conservan el nombre `AnalizadorRF.*`. El título del esquema, la
serigrafía y los archivos de fabricación dicen «USB Multitool v2.0».

- `AnalizadorRF.kicad_sch`: esquema completo en A3 (50 piezas).
  - ERC sin errores de conexión.
  - Solo avisa de que faltan las tablas globales de librerías, que KiCad crea
    al abrirlo por primera vez.
- `AnalizadorRF.pdf`: el esquema impreso.
- `AnalizadorRF.kicad_sym` y `AnalizadorRF.pretty`: símbolo del SK6812-EC20 y
  huellas propias.
  - LED SK6812-EC20, TS-1224W y pads ICSP de 2 mm.
  - Potenciómetro Bourns 3313J, sacado de `POT-SMD-3313J` de la librería Eagle
    de PopControl.
- `herramientas/generar_esquema.py`: genera todo lo anterior. Si se edita el
  esquema a mano en KiCad, deja de usarse. Se ejecuta así:

      python -I herramientas\generar_esquema.py <carpeta KiCad> "C:\Program Files\KiCad\10.0\share\kicad\symbols"

### Placa (`AnalizadorRF.kicad_pcb`)

- **74,5 × 26 mm**, dos caras, esquinas redondeadas de 1 mm.
- Plano de GND en las dos caras, cosido con vías cada 2,5 mm.
- Colocación (origen arriba a la izquierda):
  - USB-C de datos en el lado corto izquierdo y fusible arriba.
  - PIC en x = 17, con los pads ICSP en vertical justo a su derecha y el
    pulsador BOOT en el borde de arriba.
  - USB-C de alimentación (EXT PWR) en el borde de abajo, bajo el PIC (x = 20).
  - Bloque de alimentación entre el PIC y los puertos:
    - LED de estado y la red de medida;
    - AMS1117 arriba, con las patas hacia el borde y la aleta abajo;
    - D4, Q1 y C5 en medio;
    - JP1 abajo, en horizontal: 5V a la izquierda y 3V3 a la derecha. Así no
      queda en línea con los puertos.
  - Puertos P1 a P6 y el I2C arriba, en columnas cada 5,08 mm desde x = 40, con
    las filas GND, VPORT y señal desde y = 4,7. Resistencias de los puertos
    debajo de cada columna; pull-ups de las señales en el hueco a la derecha de
    cada tira, entre las filas VPORT y señal, con una vía al bus de VPORT; pull-ups
    del I2C entre P6 y el I2C.
  - Bloque de pruebas en una fila junto al borde de abajo: LED, RGB, POT y BTN.
- Serigrafía:
  - Arriba:
    - «P1» a «P6» e «I2C»;
    - «−», «+» y «D» en vertical junto a P1;
    - «−» y «+», SCL y SDA en el I2C;
    - «BOOT», el nombre de cada pad ICSP, «5V» y «3V3» junto a JP1, «EXT PWR»;
    - LED, RGB, POT y BTN.
  - Abajo:
    - «USB Multitool v2.0» e «IDEAA Lab»;
    - bajo cada columna, la pata del PIC y su periférico principal (RC5 PWM1,
      RC6 PWM2, RC2 AN6, RA5 T1CK, RB5 RX, RB7 TX, RB6/RB4);
    - la pata de cada pieza de pruebas, «BOOT RA3», «EXT PWR» y «5V/3V3».
- Taladros de utillaje para el montaje de JLCPCB: TH1 a TH3, de 1,152 mm sin
  metalizar, en tres esquinas.
- Reglas, en `AnalizadorRF.kicad_pro` (dentro de lo que fabrica JLCPCB):
  - pista de 0,2 mm y separación de 0,15 mm;
  - vías de 0,6/0,3 mm;
  - 0,3 mm de cobre al borde.
- Enrutado:
  - Está trazado a mano:
    - la salida del USB-C de datos;
    - +5V hasta Q1: por debajo, entre el PIC y el ICSP, y bajo el PIC;
    - VBUS2 de J10 a D4;
    - VSRC a Q1, JP1 y el regulador;
    - 3V3 de la aleta a C7 y JP1;
    - VPORT: de JP1 a los puertos por debajo, rodeando el jumper. Así la cara de
      arriba queda libre para las señales que van a los puertos.
    - filas GND y VPORT de los puertos por debajo.
  - El resto lo hace un enrutador de rejilla propio, con reintentos: si una red
    no cabe, se deshace todo, esa red pasa al principio y se repite.
    `ROUTE_ORDER` guarda el orden que funcionó.
- DRC (`kicad-cli pcb drc --schematic-parity`): sin errores, sin conexiones
  pendientes y sin diferencias con el esquema. Solo avisa de las tablas globales
  de librerías.
- Revisión del ruteado (15-12-2026):
  - Sin pistas colgando ni cobre aislado. El plano de GND de abajo es una sola
    pieza; el de arriba queda en 15 trozos, todos unidos por vías (119 de GND).
  - Cada pad SMD de GND tiene una vía a menos de 0,9 mm. Las excepciones son los
    USB-C, que van al plano de arriba y a la carcasa, y R13, unida a R12.
  - Desacoplos: C1 a 1,8 mm del VDD del PIC, C3 a 2,1 mm de VUSB3V3, C4 y C6 a
    1,7 mm de los WS2812, C7 junto a la aleta del AMS1117.
  - USB: D+ 17,8 mm y D− 20,2 mm, 2,4 mm de diferencia (unos 15 ps, nada para
    12 Mbit/s). D+ lleva vías porque el USB-C tiene D+ dos veces.
  - Ninguna señal es lo bastante larga para comportarse como línea de
    transmisión: la más larga es BTN, con 66 mm, y con flancos de unos 4 ns haría
    falta más de 10 cm. Por la placa no pasa RF: la llevan los módulos.
  - Punto débil de dos capas: algunas señales lentas cruzan huecos del plano de
    abajo (P1 hasta 12,8 mm). Con señales de kHz no importa.
  - Anchos: VBUS 0,3 mm, +5V principal 0,5 mm, VSRC 0,8 mm, VPORT 0,8 a 1 mm,
    3V3 0,5 mm. Las pistas de 0,2 mm solo llevan miliamperios (PIC, LED, POT).
- `herramientas/generar_pcb.py` rehace la placa entera (unos 2 minutos). Se
  ejecuta así:

      kicad-cli sch export netlist -o net.net AnalizadorRF.kicad_sch
      "C:\Program Files\KiCad\10.0\bin\python.exe" herramientas\generar_pcb.py net.net

  Con `--sin-rutar` solo coloca las piezas y la serigrafía, para revisar la
  colocación. El script rehace el `.kicad_pcb` desde cero y machaca lo que se
  haya cambiado a mano. Para retocar la colocación en KiCad: mover piezas y
  textos, guardar y pasar las posiciones nuevas a `PLACE` y a la serigrafía del
  script antes de volver a lanzarlo. Si se rutea a mano, el script deja de
  usarse para esa placa.
- `render/`: vistas 3D y por capas.

### Fabricación (`fabricacion/`)

`herramientas/fabricacion_jlcpcb.py` genera:
- `USBMultitool_v2.0_gerbers.zip`: gerbers y taladros;
- `USBMultitool_v2.0_bom.csv` y `USBMultitool_v2.0_cpl.csv`: BOM y CPL con las
  columnas de JLCPCB. No llevan los taladros ni lo que se suelda a mano
  (`NO_MONTAR`).

Montaje en JLCPCB, tipo Economic. Se sueldan a mano:
- las tiras de pines, el jumper y el zócalo (J3 a J9, JP1), que son de
  inserción;
- los dos pulsadores, como en la v1.0;
- el fusible;
- el potenciómetro, que no está en la biblioteca de JLCPCB.

El PIC16F1459-I/SS (SSOP-20, C152208) también se suelda a mano: JLCPCB no tiene
existencias (20-12-2026).

Hay dos piezas Extended (el USB-C de J1 y J10 y el LED de D1 y D2), que llevan
recargo.

| Ref. | Pieza | LCSC | Montaje |
|---|---|---|---|
| U1 | PIC16F1459-I/SS, SSOP-20 | C152208 | a mano |
| U2 | AMS1117-3.3, SOT-223 | C6186 | JLCPCB (Basic) |
| J1, J10 | USB-C HCTL HC-TYPE-C-16P-01A | C2894897 | JLCPCB (Extended) |
| D1, D2 | LED RGB direccionable OPSCO SK6812-EC20, 2 × 2 mm | C2909058 | JLCPCB (Extended) |
| SW1, SW2 | Pulsador lateral BZCN TSA002A3518B | C2846757 | a mano |
| RV1 | Potenciómetro Bourns 3313J-1-103E, 10 kΩ | C124616 | a mano |
| F1 | PTC 1206, 500 mA, Brightking SMD1206B050TF/15 | C170165 | a mano |
| Q1 | AO3401A, MOSFET P SOT-23 | C15127 | JLCPCB (Basic) |
| D4 | SS34, Schottky 3 A SMA | C8678 | JLCPCB (Basic) |
| D3 | LED rojo 0603 KT-0603R | C2286 | JLCPCB (Basic) |
| C1, C4, C6 | 100 nF 0402 | C307331 | JLCPCB |
| C2 | 10 µF 0603 X5R 10 V | C19702 | JLCPCB (Basic) |
| C3 | 1 µF 0402 X5R 25 V | C52923 | JLCPCB (Basic) |
| C5, C7 | 22 µF 0805 | C45783 | JLCPCB (Basic) |
| R1, R2, R12, R13 | 5k1 0402 | C25905 | JLCPCB |
| R3, R16 | 100R 0402 | C25076 | JLCPCB |
| R4 a R9 | 330R 0402 | C25104 | JLCPCB |
| R10, R11, R20–R25 | 4k7 0402 | C25900 | JLCPCB |
| R14 | 20k 0402 | C25765 | JLCPCB (Basic) |
| R15, R18, R19 | 10k 0402 | C25744 | JLCPCB (Basic) |
| R17 | 1k 0402 | C11702 | JLCPCB (Basic) |
| J3 a J8, JP1 | Tira macho 1×3 recta, 2,54 mm (JP1 con puente) | | a mano |
| J9 | Tira hembra 1×4 recta, 2,54 mm | | a mano |
| J2 | Pads ICSP | | sin pieza |

- El CPL corrige el origen y el giro donde la huella de EasyEDA que usa JLCPCB no
  coincide con la de KiCad (`JLC_CORR` en `fabricacion_jlcpcb.py`):
  - USB-C: 1,3 mm;
  - pulsador: 180°;
  - SOT-23: 180°;
  - SOT-223: 180°.

  El SMA, el SK6812-EC20 y el LED 0603 (D3) coinciden. D3 llevó por error un giro de
  180° hasta el 20-12-2026, que lo dejaba invertido; con 0° la vista previa de JLCPCB
  pone el «−» en GND. Conviene repasar los giros en la vista previa al hacer el pedido.
- LED direccionables: el 1615 (C5349954) y los 2020 de Worldsemi y XINGLIGHT solo se
  montan con el tipo Standard. Se cambió al SK6812-EC20 de OPSCO (2 × 2 mm, compatible
  WS2812, 800 kHz, 3,7 a 5,5 V), que JLCPCB monta con Economic y sin recargo por pieza
  especial.
  - La huella sigue a la de EasyEDA: pads de 0,8 mm a ±0,65 mm. Pines según la hoja
    de datos: 1 VDD, 2 DOUT, 3 GND, 4 DIN.
  - En la placa va girado 90°, de modo que GND, DIN y VDD quedan donde estaban en
    el 1615.
  - Temporización de la hoja de datos: bit 0 en alto de 0,2 a 0,4 µs; bit 1 en
    alto de 0,7 µs o más; periodo de 0,9 a 20 µs; reset de 200 µs o más.
    `ws2812_min.c` (bit 0 de 333 ns, bit 1 de 833 ns y periodo de 1,25 µs) la
    cumple.
  - Es la versión de 12 mA: según la hoja de datos, con los tres colores encendidos
    a la vez hay que limitar el brillo al 70 %. Con un solo color se puede llegar
    al 100 %.
- Placa de 2 capas, 1,6 mm, HASL con plomo (con OSP no deja elegir Economic).
- Al subir la BOM hay que volver a elegir el USB-C (C2894897), porque JLCPCB lo carga
  con cantidad 0.

Pendiente:
- La carcasa de `PCB/Carcasa/` es de la placa anterior: hay que rehacerla para
  74,5 × 26 mm, los dos USB-C y el jumper.
- Firmware y web para el 1459: bootloader, pines nuevos, modos por puerto,
  lectura de la tensión de los puertos y salidas en drenador abierto con el
  jumper en 3V3.
- Las huellas propias no tienen modelo 3D. En la vista 3D solo se ven sus pads.
