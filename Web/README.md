# RF Analyzer web app

Receives and sends RF codes from a web page through the browser's Web Serial
API, or WebHID for the native-USB analyzer in HID mode. Same serial protocol as the Windows application (`Software/RfProtocol.vb`)
and the same panels: remote channels (4, 6, 8, 8 inverted), data breakdown,
timing, buttons, address with Invert H/L and Invert pins, visual send with
learning code, hexadecimal send, and the communications log. The decoding
follows `Software/frmMain.vb` (`DecodeData`, `GetVisualValue`).

Published at **https://rf-analyzer.martinandersen.es** from the `master`
branch by `.github/workflows/pages.yml`, after the protocol tests pass.

Works in Chrome or Edge on a computer, served over https or from
`http://localhost`. Firefox and Safari have neither Web Serial nor WebHID.

## Try it

```powershell
python -m http.server 8765 --bind 127.0.0.1 --directory Web
```

Open http://localhost:8765 in Chrome or Edge and press:

- **Connect COM** for the CH340 board (`USB-SERIAL CH340` port) or the
  native-USB analyzer in CDC mode (a `USB serial device` port, 04D8:000A);
- **Connect HID** for the native-USB analyzer in HID mode (04D8:003F,
  `Firmware/RF Analyzer USB.X`).

Only one program or tab can have a COM port open:
if it is open elsewhere, close it there first. Once allowed, the page reopens the analyzer
by itself on later visits and when it is plugged in again.

Without hardware, http://localhost:8765/?mock uses a simulated analyzer with
receiver noise and a remote press every 4 seconds, alternating a fixed-code
and a learning-code remote.

## Files

- `protocol.js`: frames, parser, repeat filter and helpers;
- `remote.js`: code breakdown, address drawing order, timing and visual send;
- `app.js`: connection, panels, receive and send;
- `hid-serial.js`: WebHID transport that looks like `navigator.serial` to
  `app.js` (64-byte reports: byte 0 is the number of protocol bytes that follow);
- `mock-serial.js`: simulated analyzer for `?mock`;
- `protocol.test.mjs`, `remote.test.mjs`: tests, run with
  `node --test Web/protocol.test.mjs Web/remote.test.mjs`.
