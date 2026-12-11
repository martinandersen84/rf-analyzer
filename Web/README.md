# RF Analyzer web prototype

Receives and sends RF codes from a web page through the browser's Web Serial
API. Same serial protocol as the Windows application (`Software/RfProtocol.vb`).

Published at **https://rf-analyzer.martinandersen.es** from the `master`
branch by `.github/workflows/pages.yml`, after the protocol tests pass.

Works in Chrome or Edge on a computer, served over https or from
`http://localhost`. Firefox and Safari have no Web Serial.

## Try it

```powershell
python -m http.server 8765 --bind 127.0.0.1 --directory Web
```

Open http://localhost:8765 in Chrome or Edge, press **Connect** and choose
the `USB-SERIAL CH340` port. Close the Windows application first: only one
program can have the port open. Once allowed, the page reopens the analyzer
by itself on later visits and when it is plugged in again.

Without hardware, http://localhost:8765/?mock uses a simulated analyzer with
receiver noise and a remote press every 4 seconds.

## Files

- `protocol.js`: frames, parser, repeat filter and helpers;
- `app.js`: connection, receive and send;
- `mock-serial.js`: simulated analyzer for `?mock`;
- `protocol.test.mjs`: tests, run with `node --test Web/protocol.test.mjs`.
