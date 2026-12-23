# RF Analyzer

RF Analyzer is a hardware and software tool for receiving, inspecting, and
transmitting 24-bit OOK remote-control frames from a Windows computer. The
repository contains the Eagle PCB design, PIC firmware, a Windows Forms user
interface, a command-line interface, and protocol tests.

> [!IMPORTANT]
> This project handles the 24-bit pulse-width protocol implemented in the
> bundled RF library. It is not a general-purpose spectrum or arbitrary RF
> protocol analyzer. The carrier frequency depends on the external transmitter
> and receiver modules and is not specified by this repository.

## Architecture

```text
Windows PC
  |-- RF Analyzer UI
  `-- RfAnalyzer.Cli
          |
          | USB serial, 250000 baud, 8N1
          v
        CH340N
          |
          | UART
          v
      PIC12F1840
        |-- RF_RX  <-- external OOK receiver
        `-- RF_TX  --> external OOK transmitter
```

The desktop applications share the same protocol encoder, decoder, incremental
stream parser, and serial-device discovery implementation.

## Quick start

Ready-built files are on the
[Releases page](https://github.com/martinandersen84/rf-analyzer/releases):
a zip with the Windows application and the CLI (unzip anywhere and run
`RF Analyzer.exe`; Windows SmartScreen may warn the first time because the
program is not signed) and the PIC12F1840 firmware HEX.

1. Flash the `12F1840` firmware configuration from
   `Firmware/RF Analyzer.X`.
2. Connect compatible 5 V OOK modules to the TX and RX connectors.
3. Connect the board by USB.
4. Start the Windows application. It looks for the CH340 USB bridge,
   verifies the device with a protocol signature, and opens it automatically
   only when exactly one board responds.
5. If discovery cannot make a unique selection, choose a COM port manually.

Automatic discovery requires the firmware in the current source tree. Older
HEX releases do not implement the identity request and therefore need manual
port selection.

## Hardware

The current Eagle board is marked **Rev 1.2** and uses:

- PIC12F1840 in DFN-8;
- CH340N USB-to-UART bridge;
- USB 5 V supply with a 500 mA resettable fuse;
- separate three-pin connectors for the RF transmitter and receiver;
- five-pad ICSP programming footprint;
- RX, TX, and signal LEDs;
- normally open reset link `SJ2` (marked `J1`) and a `SYNC` push button.

### RF connector pinout

| Connector | Pin 1 | Pin 2 | Pin 3 |
| --- | --- | --- | --- |
| `CON1`, transmitter | +5 V | `RF_TX / SYNC` | GND |
| `CON2`, receiver | +5 V | `RF_RX` | GND |

Check the voltage and pin order of a module before connecting it. The PCB
supplies 5 V; a 3.3 V-only module needs suitable regulation and level handling.

### PIC12F1840 connections

| Physical pin | Signal | Function |
| ---: | --- | --- |
| 1 | VDD | +5 V |
| 2 | RA5 | signal LED |
| 3 | RA4 | `RF_TX / SYNC`, `CON1.2`, and `SYNC` switch |
| 4 | RA3/MCLR/VPP | reset and ICSP programming voltage |
| 5 | RA2/INT | `RF_RX`, `CON2.2` |
| 6 | RA1/RX/ICSPCLK | UART RX and ICSP clock |
| 7 | RA0/TX/ICSPDAT | UART TX and ICSP data |
| 8 | VSS | GND |

### Hardware precautions

- The `SYNC` switch is wired directly between `RF_TX` and ground. RA4 is an
  output in the current firmware, so do not press `SYNC` while transmitting.
- ICSP clock/data share the UART pins, and ICSP VDD shares USB power. Avoid
  powering the circuit simultaneously from USB and a programmer unless the
  programmer and procedure explicitly support it.
- `SJ2` (marked `J1`) links the active-low CH340N RTS output to PIC MCLR. Leave
  it open unless automatic reset has been validated for the intended workflow.
- The CH340N symbol calls pin 4 `!RST`; the [official WCH product
  table](https://www.wch-ic.com/products/productsCenter/mcuInterface?categoryId=1)
  identifies RTS as the CH340N's modem signal. The physical reset-via-RTS
  intention is plausible, but the schematic label should be corrected in the
  next PCB revision.

The PCB files contain approved DRC waivers. Re-run ERC/DRC and document each
waiver before manufacturing a new revision. The generated top-side BOM also
needs regeneration: its current `500mA` row incorrectly groups `CON2` with fuse
`F1`.

## Firmware

The main project is `Firmware/RF Analyzer.X`. Rev 1.2 uses the `12F1840`
configuration; `16F1825` is retained as an alternative build target.

The firmware currently provides:

- a 32 MHz effective system clock from the internal oscillator and PLL;
- hardware UART at 250000 baud;
- RF edge capture with an external interrupt and a 1 us Timer1 time base
  (shared `rf_library`);
- 24-bit RF receive and transmit; reception uses the library's V4 decoder
  (`RF_DECODE_V4`), which also reads fast frames whose short pulses the
  receiver merges;
- any RF frame time from 10 to 100 ms, sent with the library's
  `RF_TX_Send()` and measured within 0.4% of nominal;
- 1 to 255 transmitted repetitions;
- a TX acknowledgement after every transmit command (accepted or rejected);
- RF reception only while a program is connected: it starts with the first
  command from the PC and stops 5 s after the last one, so an analyzer left
  plugged in with no program open sends nothing and its LEDs stay off (the
  Windows application and `listen` repeat the identity query every 2 s while
  they are open); transmission works at any time;
- signal LED only for a repeated code (the same code again within 250 ms of
  the previous frame, as a real remote does; one-off noise codes do not light
  it), kept on while frames keep arriving and off 200 ms after the last one
  (measured with Timer2);
- a side-effect-free identity response for serial-port discovery;
- UART framing recovery, a ~20 ms inter-byte timeout that discards partial
  commands, and hardware-overrun recovery.

The transmitter emits one leading sync preamble and a trailing sync after every
24-bit repetition. The trailing sync supplies the edge that closes bit 24 and
also becomes the next repetition's preamble. This makes a single requested
repetition decodable. Both come from the library's `RF_TX_Send()`, which
`TTL2RF` (`funciones.c`) calls for every frame time.

`RF_TX_Send()` splits the frame into 128 short units, rounds each duration to
the nearest microsecond and subtracts a fixed 6 us per delay (measured overhead
5.7 us at 32 MHz). Measured through a 315 MHz receiver with a logic analyzer
(2 MHz sampling, rising edge to rising edge):

| Frame | Measured | Error |
| ---: | ---: | ---: |
| 16 ms | 15.94 ms | -0.37% |
| 20 ms | 19.94 ms | -0.30% |
| 32 ms | 31.92 ms | -0.24% |
| 33 ms | 32.91 ms | -0.27% |
| 48 ms | 47.90 ms | -0.21% |
| 59 ms | 58.88 ms | -0.21% |
| 63 ms | 62.88 ms | -0.20% |
| 64 ms | 63.87 ms | -0.20% |
| 100 ms | 99.80 ms | -0.20% |

The remaining error is mostly the internal oscillator. The old library
presets (`TX_16mS`...`TX_64mS`) measured 1.7-1.9% short; they are deprecated
and no longer used here. 10 ms frames (78 us units) are sent but were not
decoded by the test receiver, whose bandwidth is the likely limit; check them
directly on `CON1.2`.

The directory `Firmware/v0.1` is historical and is not the recommended
firmware for the current UI, CLI, or automatic discovery.

## RF format

On air, a frame contains one sync pulse followed by 24 data bits sent least
significant bit first. A logical zero uses approximately 25% high time, a
logical one approximately 75%, and sync approximately 3.125%. The frame-time
setting (10-100 ms) is the nominal
duration of the complete frame, not the width of one individual pulse. To
replay a captured remote, use the `frame_us` reported by `listen`, rounded to
whole milliseconds.

The decoder is deliberately specific to this pulse family. The firmware accepts
frames from about 12 ms upwards (`RF_TRAMA_MINIMA 12` in `project.h`, pulses
of 94 us or more), so 16 ms remotes decode even when they run a little fast or
the receiver shortens their pulses. The price is receiver noise, which can
form one-off random codes. How many depends on the receiver module and on the
decoder: with no remote nearby, the noisy receiver of a Rev 1.2 board gave 130
codes in 16 s with the library's V2 decoder and 1 with V4. `listen` shows a
code only after two identical consecutive frames (see below), which removes
them.

The receiver on the serial boards is a plug-in module and could be any model.
Some, such as the WS580, do not output pulses under about 200 us, so in frames
under 26 ms several bits arrive merged into one pulse. V4 reads the frame
normally first and, if that fails, recovers the merged bits from the time they
take. With a WS580 it reads most codes from 16 ms and all the tested ones from
24 ms.

## Serial protocol v1

The serial link uses 250000 baud, 8 data bits, no parity, one stop bit, no flow
control, and inactive DTR/RTS. Multibyte integers are big-endian.

### Host to device: transmit RF

A transmit command has seven bytes:

| Offset | Size | Field |
| ---: | ---: | --- |
| 0 | 1 | `FF` |
| 1 | 1 | `55` |
| 2-4 | 3 | 24-bit RF code, high/middle/low byte |
| 5 | 1 | nominal frame duration: 10-100 ms |
| 6 | 1 | repetitions: 1-255 |

Example:

```text
FF 55 12 34 56 20 0A
```

This requests code `0x123456`, 32 ms frames, repeated ten times.

### Device to host: received RF report

A receive report has thirteen bytes:

| Offset | Size | Field |
| ---: | ---: | --- |
| 0-1 | 2 | header `FF 55` |
| 2-4 | 3 | received 24-bit RF code |
| 5-8 | 4 | measured complete frame duration in microseconds |
| 9-12 | 4 | approximate quiet interval before the frame in microseconds |

The first quiet interval after boot or after a local RF transmission is reported
as zero. Both timing fields are unsigned 32-bit values.

### Device to host: TX acknowledgement

After every transmit command the device sends a 13-byte acknowledgement. It is
sent once the RF burst has finished, or straight away if the command was
rejected:

```text
FF 55 52 46 41 54 58 <frame_ms> <reps> <Hi> <Mi> <Lo> <status>
```

`52 46 41 54 58` is `RFA` + `TX`. Frame time, repetitions and code echo the
command. Status `00` means transmitted, and `01` means rejected (frame time out
of range or zero repetitions, so nothing was sent). A real receive report cannot
carry these bytes, because they would mean a frame of about 1400 seconds.
Parsers tell the three frame types apart (`RxReportKind` in `RfProtocol.vb`).

### Device discovery extension

The host sends the otherwise invalid, non-transmitting command:

```text
FF 55 52 46 41 00 00
```

Compatible firmware replies:

```text
FF 55 52 46 41 52 46 41 01 00 00 00 0F
```

The response contains the `RFA` identity twice, discovery protocol version 1,
three reserved zero bytes, and a capability bit mask:

| Bit | Meaning |
| ---: | --- |
| 0 | RF receive/transmit |
| 1 | TX acknowledgement |
| 2 | free frame timing (10-100 ms) |
| 3 | RX session: receives only while the host keeps sending commands |

Firmware 1.3 answers with `07` and earlier firmware with `01`. Discovery
requires only bit 0.

With bit 3 the device stays silent until it receives a command and stops
receiving 5 s after the last one. A host that wants RF reports repeats the
identity query every 2 s (one lost query is tolerated); its replies can be
ignored. Transmit commands also keep the session open. Software 1.2.1 and
earlier do not repeat the query, so with firmware 1.4 they receive only for
5 s after opening the port or after each transmission.

VID/PID is only used to decide which ports are eligible for the automatic
probe. A CH340 is a generic bridge and is never accepted as proof by itself. A
board is selected only after its complete protocol response is verified. If
zero or more than one boards respond, the UI keeps manual selection available
and the CLI asks for an explicit `--port COMx`.

Discovery is active: it writes the seven-byte identity request to eligible WCH
ports. Disconnect unrelated CH340 serial equipment if those bytes could
affect it. In the CLI, `--port COMx` bypasses probing. For manual-only use of
the UI, launch `RF Analyzer.exe --no-auto-detect`.

### Protocol v1 limitations

Protocol v1 has no CRC, payload length or sequence number. The TX
acknowledgement confirms that the firmware ran the burst. It does not prove
that a receiver decoded it. The stream parser can resynchronize after noise,
but v1 cannot measure end-to-end lost frames unambiguously.

A future reliability protocol should add version/type/length, a sequence
number, CRC, and firmware counters for UART overrun,
invalid RF, dropped reports, and uptime. Keep v1 as an explicit compatibility
mode when that protocol is introduced.

## Windows application

The Windows Forms project is `Software/Analyzer.vbproj` and targets .NET
Framework 4.7.2, x86, which Windows 10 and 11 already include. The window uses
Segoe UI, Consolas for bit strings, hex codes and the log, flat buttons with
the send actions in the icon's blue, and a status bar with the connection
state and the received, shown and filtered frame counts. It declares itself
DPI-aware so it stays sharp on scaled displays. Colours and button style are
in `Software/Theme.vb`; the version shown in the title bar comes from
`Software/SharedVersion.vb`, shared with the CLI.

At startup the application asks GitHub, in the background, for the published
releases (`Software/UpdateCheck.vb`). If a newer software release
(`SOFT_vX.Y` tag, not a prerelease) exists, the status bar shows
"Version X.Y.Z available · Download", which opens the release page; download
the zip and unzip it over the program folder. The check only reads public
release data and sends nothing about the user or the computer. Without
internet nothing is shown. Start with `--no-update-check` to skip it.

At startup, and again whenever a USB serial device is plugged in, the
application performs discovery on a background thread so the UI does not
freeze. A uniquely verified device is opened automatically; just after
plug-in the PIC may still be in its bootloader window, so discovery is retried
twice. Unplugging the open analyzer closes the port. **Auto** repeats the
search. After **Close** the port is reopened only by Auto or by plugging the
analyzer in again. Manual selection remains available when the firmware is old, a port
is busy, no board responds, or several boards respond.

On opening, the UI asks the device for its identity and capabilities (asked
twice if the first query gets no answer) and logs them. Firmware without free
timing is limited to the 16/32/48/64 ms presets. With firmware that receives
only during a session (bit 3) the UI repeats the query every 2 s while the
port is open, without logging the replies.

The UI can:

- find, open and close the serial connection;
- show received codes, sent commands and TX acknowledgements with timestamps,
  plus the raw frames;
- hide receiver noise with the same repeat filter as the CLI (**Min. repeats**,
  default 2; 1 shows every frame) and count received, shown and filtered
  frames in the Communications title;
- display RF code, interpreted buttons, address, frame timing, and quiet time;
- visualize fixed-code and learning-code layouts;
- select 4-, 6-, or 8-channel interpretations;
- invert the 8-channel button order and visual address polarity;
- build a code visually or send an exact three-byte hexadecimal code (pasting
  `0xAB CD EF`, `AB:CD:EF` and similar is accepted);
- send any frame time from 10 to 100 ms (16/32/48/64 ms are shortcuts) with
  1-255 repetitions;
- copy the last received code and its frame time to Hex Send (**Use last RX**)
  to repeat a remote;
- wait for each TX acknowledgement before allowing another send, and report a
  missing one.

The 4/6/8-channel controls change interpretation only; they never change the
24 raw received bits. Learning-code auto-classification is heuristic: a valid
learning frame with no `01` dibit anywhere in its 24 bits is indistinguishable
from a fixed code in protocol v1 and may be displayed as fixed.

Receive bytes are parsed incrementally, complete frames are marshalled to the
UI thread, and the communications display is bounded to prevent unbounded
memory growth.

## Command-line interface

The CLI project is `Software/Cli/RfAnalyzer.Cli.vbproj`. Run `help` for a
command summary and `COMMAND --help` for that command's options:

```powershell
./Software/Cli/bin/Release/RfAnalyzer.Cli.exe help
```

### Enumerate ports

```powershell
./Software/Cli/bin/Release/RfAnalyzer.Cli.exe ports
```

Commands that need hardware use protocol-based discovery when `--port` is
omitted or set to `auto`. Supply `--port COM3` to bypass discovery deliberately.

The native-USB analyzer in development (`Firmware/RF Analyzer USB.X`) appears
as a COM port in its CDC build and as `hid` in its HID build: `--port hid`
selects it, and `auto` also finds it when it is the only analyzer connected.
With a COM analyzer and an HID one connected, `auto` asks you to choose.

### Build a command without hardware

```powershell
./Software/Cli/bin/Release/RfAnalyzer.Cli.exe encode --code 123456 --format hex
```

Expected output:

```text
FF 55 12 34 56 20 0A
```

### Send a raw code

```powershell
./Software/Cli/bin/Release/RfAnalyzer.Cli.exe send --code 123456 --frame-ms 32 --reps 10
```

`--frame-ms` is the nominal complete RF frame duration in milliseconds, from 10
to 100; every value uses the same timing routine. The old `--pulse` spelling remains accepted as an alias.

`send` waits for the device's TX acknowledgement. By default the wait is
`frame_ms * (reps + 1) + 1000` ms; `--ack-timeout-ms` changes it, and
`--no-wait` skips the check, which firmware older than TX ack needs.

### Emulate an 8-channel button press

```powershell
./Software/Cli/bin/Release/RfAnalyzer.Cli.exe press --button D0 --address A55A --hold-ms 320
```

`--hold-ms` is converted to `ceil(hold_ms / frame_ms)` repetitions and is
limited to 255. Because the conversion uses whole frames, the effective hold
duration can be up to one frame longer than requested. Structured
`--button/--address` encoding currently models the 8-channel mapping; use
`--code` for arbitrary 4-channel, 6-channel, or learning codes.

### Listen for received RF reports

```powershell
./Software/Cli/bin/Release/RfAnalyzer.Cli.exe listen --format jsonl --count 20
./Software/Cli/bin/Release/RfAnalyzer.Cli.exe listen --duration-ms 60000
```

A code is shown only after `--min-repeats` identical consecutive frames
(default 2), each following the previous one with a gap of at most two frame
durations, so one lost frame is tolerated. A held button keeps producing
reports after the first one. `--min-repeats 1` shows every decoded frame,
noise included; the statistics report how many frames were withheld
(`frames_filtered`). The Windows UI applies the same filter. While it listens,
`listen` repeats the identity query every 2 s so that firmware 1.4 keeps
receiving; older firmware just answers it.

Use Ctrl+C to stop an unlimited capture. `text`, `jsonl`, and `hex` output are
available. JSON Lines is the most convenient format for test automation;
capture statistics are written to stderr so stdout can remain a stream of
decoded reports.

Example report:

```json
{"type":"rx-report","received_at_utc":"2026-08-12T04:00:00.0000000Z","code":"123456","frame_us":32000,"gap_us":250000,"raw":"FF 55 12 34 56 00 00 7D 00 00 03 D0 90"}
```

### Decode captured data offline

```powershell
./Software/Cli/bin/Release/RfAnalyzer.Cli.exe decode "FF 55 12 34 56 00 00 7D 00 00 00 FA 00"
./Software/Cli/bin/Release/RfAnalyzer.Cli.exe decode --code C0A55A
```

CLI exit codes are 0 for success, 1 for an unexpected error, 2 for invalid
usage/data, 3 for serial or discovery errors, 4 when `send` gets no TX
acknowledgement in time, and 5 when the device rejects the transmit command.
`listen` shows only RF codes and skips acknowledgements and device-info frames.
`decode` recognizes all three frame types.

Only one process can own a Windows serial port at a time. Stop the UI or a
listening CLI instance before another process opens the same port.

## Building

Clone with the RF library submodule:

```powershell
git clone --recurse-submodules <repository-url>
git submodule update --init --recursive
```

### Windows software

Requirements:

- Windows;
- Visual Studio/MSBuild with Visual Basic support;
- .NET Framework 4.7.2 targeting pack.

The solution now includes the UI, CLI, and tests:

```powershell
msbuild ./Software/Analyzer.sln /t:Rebuild /p:Configuration=Release /p:Platform=x86
```

Outputs:

```text
Software/bin/Release/RF Analyzer.exe
Software/Cli/bin/Release/RfAnalyzer.Cli.exe
Software/Tests/bin/Release/RfAnalyzer.Protocol.Tests.exe
```

### Firmware

Requirements:

- MPLAB X;
- CCS PIC C compiler;
- the `12F1840` project configuration for Rev 1.2 hardware.

Open `Firmware/RF Analyzer.X` in MPLAB X, select `12F1840`, and build. The
expected production HEX location is:

```text
Firmware/RF Analyzer.X/dist/12F1840/production/RF_Analyzer.X.production.hex
```

The generated MPLAB makefiles are not all tracked, so opening/building from
MPLAB X is currently more reproducible than invoking the root makefile in a
clean clone.

`Firmware/RF Analyzer.X/rf_library` is a Git submodule shared with many other
boards. Put device-specific behaviour in the analyzer firmware (`main.c`,
`funciones.c`, `interrupts.c`, `project.h`). Library changes belong in the
library's own repository, are added without changing existing functions, and
only then is the submodule pointer updated here.

The analyzer needs `RF_TX_Send()` and the V4 decoder with its frame-duration
fix (commit `a72f336`), which are in the library's `develop` branch; the
submodule points there. The old transmit functions stay in the
library with a compile-time deprecation warning; this project defines
`RF_TX_NO_LEGACY`, so any remaining call to them fails to compile.

## Tests and current verification

Run the dependency-free protocol suite after building:

```powershell
./Software/Tests/bin/Release/RfAnalyzer.Protocol.Tests.exe
```

The suite currently covers fourteen groups:

- TX and RX golden vectors;
- exact 24-bit parsing and formatting;
- unsigned 32-bit big-endian boundaries;
- fragmented, noisy, and concatenated serial input;
- incomplete-frame flushing and parser recovery;
- 8-channel encode/decode round trips;
- input validation, including the free-timing range;
- device-info and TX-acknowledgement frames;
- the repeat filter (noise, held buttons, lost frames, interleaved codes);
- frame-time rounding, transmit-duration estimate and capability names;
- update check: software tags, prereleases and the newest release;
- USB VID/PID candidate policy;
- unique, missing, and ambiguous discovery results;
- exact discovery response matching.

Build results:

| Target | Result |
| --- | --- |
| Windows UI, CLI, and tests | 0 errors; 14/14 test groups pass |
| PIC12F1840 | 0 errors; ROM 53%, RAM 54-78% |
| PIC16F1825 alternative | 0 errors; ROM 26%, RAM 13-20% |
| PIC16F1455 native USB (HID) | 0 errors; ROM 62%, RAM 45-51% |

The PIC12F1840 and PIC16F1825 builds show three warnings from the library's
`develop` receive code (`#warning` about spurious `0xFFFFFF` codes and the
unused `prevRFmantenido` and `CountedCycles`), not from the analyzer.

Reception with the V4 decoder, 315 MHz, another analyzer transmitting 4 codes
at 19 frame times from 16 to 100 ms, 10 frames per burst:

| Receiver | Bursts read | Frames read | Frames over 2% off in `frame_us` |
| --- | ---: | ---: | ---: |
| Rev 1.2 board, noisy receiver, V2 | 76/76 | 676/760 | 6 |
| Rev 1.2 board, noisy receiver, V4 | 76/76 | 678/760 | 0 |
| v1.0 board, quiet receiver, V2 | 76/76 | 755/760 | 3 |
| v1.0 board, quiet receiver, V4 | 76/76 | 755/760 | 0 |

On the USB board (WS580), V4 read 22 of 28 bursts at 16-22 ms, where V2 read
none.

Not tested with V4: real remotes, weak signals, and a WS580 on a serial board.

Hardware checks on a Rev 1.2 board (12F1840, flashed with Tiny Multi
Bootloader+), done with the V2 decoder:

- discovery answers with capabilities `0F` (firmware 1.4);
- with the port open and no command sent, nothing arrives in 8 s; after one
  identity query RF reports arrive for 5 s and then stop; `listen` and the
  Windows application keep receiving for as long as they run (15 s checked),
  and a transmission with the session closed is acknowledged;
- transmission is acknowledged and decoded by a separate 315 MHz receiver at
  16-100 ms with 10 repetitions (timing table above);
- a 5 ms frame time and zero repetitions are rejected with status `01`;
- a partial command is discarded after the UART inter-byte timeout;
- all six buttons of a 6-channel remote are received (about 59 ms frames,
  consecutive frames while held), and the signal LED follows the button;
- with the 12 ms receive limit, 2 minutes of presses gave 711 frames: all six
  buttons passed the default repeat filter (101 reports) and none of the
  noise codes did; 30 s with no remote gave 199 noise frames and 0 reports.

Still required are a receive test with a 16 ms remote; a direct check of 10 ms
frames on `CON1.2`; 255-repetition bursts; USB disconnect/reconnect; and the
occasional first command after flashing or reconnecting that gets no reply
(twice seen, not reproduced after a 20 s pause; possibly the bootloader's
start-up window).

## Audit summary

The current changes address several concrete defects found during review:

- unsafe selection of the first COM port was replaced by verified discovery;
- receive processing no longer updates Windows controls from the serial worker
  thread;
- serial input now uses a shared incremental parser rather than assuming one
  callback equals one frame;
- 32-bit timing fields are decoded as unsigned big-endian values;
- 6-channel encoding no longer overwrites previously assembled address bits;
- 8-channel encoding and decoding use one round-trip-tested mapping;
- zero repetitions and unsupported frame durations are rejected, and the
  device reports the rejection;
- the PIC UART parser owns complete commands, recovers receiver overrun and
  drops partial commands after an inter-byte timeout;
- the signal LED is driven from Timer2 since the last valid frame and lights
  only for repeated codes;
- an analyzer left plugged in with no program open no longer receives;
- Timer2 interval measurement now has explicit microsecond units;
- every transmission begins with a sync, so a single repetition can be decoded;
- the host knows when a transmission has finished (TX acknowledgement).

Important limitations remain:

- a maximum transmission is blocking for about 16.34 seconds (255 x 64 ms
  frames plus one leading sync preamble);
- RF reception and UART commands are unavailable during that blocking burst;
- the watchdog is disabled;
- protocol v1 cannot prove that a receiver decoded a transmission, nor quantify
  end-to-end loss;
- learning/fixed classification is ambiguous for some 24-bit values;
- automatic discovery intentionally probes only known CH340 VID/PID
  candidates unless a COM port is explicitly supplied;
- there is no continuous integration or hardware-in-the-loop test rig yet.

## Repository layout

```text
Firmware/
  RF Analyzer.X/       current PIC firmware and RF library submodule
  v0.1/                historical firmware archive
PCB/                   Eagle schematic, board, and manufacturing artifacts
Software/
  Analyzer.vbproj      Windows Forms UI
  Cli/                 command-line interface
  Tests/               protocol and discovery test runner
  RfProtocol.vb        shared protocol implementation
  SerialDeviceDiscovery.vb
README.md
```

## Before publishing or manufacturing

- Add an explicit `LICENSE`; none is currently present.
- Review third-party Eagle-library and RF submodule licensing.
- Local Eagle state, historical compiler outputs, and tracked Release binaries
  have been removed from the current tree. Check older commits for embedded
  private paths before publishing the complete history, or publish from a clean
  history.
- Re-run ERC/DRC and document the eleven currently approved DRC exceptions.
- Regenerate Gerbers, BOM, and placement data from one tagged Rev 1.2 source
  revision and verify the `CON2`/`F1` BOM grouping.
- Decide whether generated EXE/HEX files belong in Git or in versioned Releases.
- Add a Rev 1.2 hardware changelog; `PCB/Versiones.txt` currently stops at 1.1.
- Use coordinated hardware, firmware, software, and protocol version numbers so
  compatible releases are unambiguous.

Do not manufacture or depend on the board for critical operation until the
hardware precautions and missing physical tests above have been resolved.
