// RF Analyzer web prototype: Web Serial connection, receive with the repeat
// filter, and transmit with TX acknowledgement. Protocol: protocol.js.
import * as rf from './protocol.js';

const $ = (id) => document.getElementById(id);
const ui = {
  dot: $('statusDot'), status: $('statusText'),
  connect: $('connectBtn'), disconnect: $('disconnectBtn'),
  lastCode: $('lastCode'), lastBits: $('lastBits'), lastFrame: $('lastFrame'),
  lastGap: $('lastGap'), lastTime: $('lastTime'), history: $('history'),
  minRepeats: $('minRepeats'), stats: $('stats'),
  hex: $('hexInput'), useRx: $('useRxBtn'), frameMs: $('frameMs'), presets: $('presets'),
  reps: $('reps'), send: $('sendBtn'), txResult: $('txResult'),
  log: $('log'), clear: $('clearBtn'),
};

const INFO_TIMEOUT_MS = 600;
const HISTORY_LENGTH = 30;

let port = null;            // open SerialPort
let reader = null;          // active reader of port.readable
let readLoopDone = null;    // promise of the running read loop
let closing = false;        // true while we close the port ourselves
let parser = new rf.FrameParser();
let filter = new rf.RepeatFilter(2);
let frames = 0, shown = 0;
let lastRx = null;
let device = null;          // { protocolVersion, capabilities } once identified
let infoTimer = null, infoRetries = 0;
let keepAliveTimer = null;  // firmware 1.4+ receives only while we keep talking
let pendingTx = null;       // { code24, frameMs, repetitions, timer }

// ---- log and status ------------------------------------------------------

function time() {
  const d = new Date();
  const p = (n, w = 2) => String(n).padStart(w, '0');
  return `${p(d.getHours())}:${p(d.getMinutes())}:${p(d.getSeconds())}.${p(d.getMilliseconds(), 3)}`;
}

function log(text) {
  const atBottom = ui.log.scrollTop + ui.log.clientHeight >= ui.log.scrollHeight - 4;
  ui.log.textContent += `${time()}  ${text}\n`;
  if (atBottom) ui.log.scrollTop = ui.log.scrollHeight;
}

function setStatus(text, kind) {
  ui.status.textContent = text;
  ui.dot.className = 'dot' + (kind ? ' ' + kind : '');
}

function portName(p) {
  const info = p.getInfo();
  if (info.usbVendorId === undefined) return 'serial port';
  const hex = (n) => n.toString(16).toUpperCase().padStart(4, '0');
  return `USB ${hex(info.usbVendorId)}:${hex(info.usbProductId)}`;
}

function refreshControls() {
  const open = port !== null;
  ui.connect.hidden = open;
  ui.disconnect.hidden = !open;
  ui.send.disabled = !open || pendingTx !== null;
  ui.useRx.disabled = lastRx === null;
}

// ---- connection ----------------------------------------------------------

async function openPort(candidate, how) {
  if (port) return;
  setStatus('Opening the port...', 'busy');
  try {
    await candidate.open({ baudRate: rf.BAUD_RATE });
  } catch (e) {
    setStatus('Not connected', '');
    if (e.name === 'InvalidStateError') {
      log('The port is already open in this page or another tab.');
    } else {
      setStatus('Port busy: close the RF Analyzer Windows app', 'bad');
      log(`Could not open the port (${e.name}: ${e.message}). Only one program can use it: close the RF Analyzer Windows app, the CLI or any other serial program, then press Connect.`);
    }
    return;
  }

  try {
    await candidate.setSignals({ dataTerminalReady: false, requestToSend: false });
  } catch { /* not supported by this port: harmless */ }

  port = candidate;
  parser = new rf.FrameParser();
  device = null;
  log(`Opened ${portName(port)} at ${rf.BAUD_RATE} baud (${how}).`);
  readLoopDone = readLoop();
  refreshControls();
  infoRetries = 1;
  queryDevice();
}

async function closePort(reason) {
  if (!port || closing) return;   // the read error and the disconnect event both land here
  closing = true;
  clearTimeout(infoTimer);
  clearInterval(keepAliveTimer);
  keepAliveTimer = null;
  endPendingTx(null);
  try { if (reader) await reader.cancel(); } catch { /* already gone */ }
  try { await readLoopDone; } catch { /* reported by the loop */ }
  try { await port.close(); } catch { /* unplugged: nothing to close */ }
  port = null;
  closing = false;
  setStatus('Not connected', '');
  log(reason);
  refreshControls();
}

async function readLoop() {
  while (port && port.readable && !closing) {
    reader = port.readable.getReader();
    try {
      for (;;) {
        const { value, done } = await reader.read();
        if (done) break;
        for (const report of parser.push(value)) handleReport(report);
      }
    } catch (e) {
      // BreakError/FramingError are recoverable; NetworkError means the device went away.
      if (!closing && e.name !== 'BreakError' && e.name !== 'FramingError' && e.name !== 'ParityError' && e.name !== 'BufferOverrunError') {
        reader.releaseLock();
        reader = null;
        if (!closing) queueMicrotask(() => closePort('The analyzer was disconnected.'));
        return;
      }
    } finally {
      if (reader) { reader.releaseLock(); reader = null; }
    }
  }
}

async function write(bytes) {
  const writer = port.writable.getWriter();
  try {
    await writer.write(bytes);
  } finally {
    writer.releaseLock();
  }
}

function queryDevice() {
  setStatus('Checking the device...', 'busy');
  write(rf.IDENTITY_QUERY).catch((e) => log(`Write failed: ${e.message}`));
  clearTimeout(infoTimer);
  infoTimer = setTimeout(() => {
    if (device || !port) return;
    if (infoRetries-- > 0) {
      queryDevice();
    } else {
      setStatus(`Connected · ${portName(port)} · no answer to the identity query`, 'bad');
      log('No RF Analyzer answer to the identity query: old firmware, or a different device on this port.');
    }
  }, INFO_TIMEOUT_MS);
}

// Repeats the identity query so firmware 1.4+ keeps receiving. Skipped while
// a send is pending: the TX command itself keeps the session open.
function startKeepAlive() {
  clearInterval(keepAliveTimer);
  keepAliveTimer = setInterval(() => {
    if (port && !pendingTx) write(rf.IDENTITY_QUERY).catch(() => { /* reported by the read loop */ });
  }, rf.KEEP_ALIVE_MS);
}

// ---- receive -------------------------------------------------------------

function handleReport(report) {
  switch (report.kind) {
    case 'info': handleInfo(report); break;
    case 'ack': handleAck(report); break;
    default: handleRf(report);
  }
}

function handleInfo(info) {
  clearTimeout(infoTimer);
  const first = device === null;
  device = info;
  setStatus(`Connected · ${portName(port)} · firmware protocol v${info.protocolVersion}`, 'ok');
  if (first) {
    log(`Device: RF Analyzer, protocol v${info.protocolVersion}, ${rf.describeCapabilities(info.capabilities)}.`);
    if (info.capabilities & rf.CAP_RX_SESSION) startKeepAlive();
  }
}

function handleRf(report) {
  frames++;
  if (filter.accept(report)) {
    shown++;
    lastRx = report;
    showCode(report);
  }
  updateStats();
}

function showCode(r) {
  const ms = (r.frameUs / 1000).toFixed(2);
  ui.lastCode.textContent = rf.formatCode24(r.code24);
  ui.lastBits.textContent = '0b ' + rf.formatBits24(r.code24);
  ui.lastFrame.textContent = `${ms} ms`;
  ui.lastGap.textContent = `${(r.gapUs / 1000).toFixed(2)} ms`;
  ui.lastTime.textContent = time();
  refreshControls();

  // History: one line per press; a held button updates its line. A press
  // starts when the filter has just confirmed a new run of the same code.
  const first = ui.history.firstElementChild;
  const newPress = filter.run === filter.required;
  if (first && !newPress) {
    first.dataset.count = String(Number(first.dataset.count) + 1);
    first.lastElementChild.textContent = `${ms} ms ×${first.dataset.count}`;
    return;
  }
  const li = document.createElement('li');
  li.dataset.code = String(r.code24);
  li.dataset.count = '1';
  li.innerHTML = '<span></span><span></span>';
  li.firstElementChild.textContent = `${time()}  ${rf.formatCode24(r.code24)}`;
  li.lastElementChild.textContent = `${ms} ms`;
  ui.history.prepend(li);
  while (ui.history.children.length > HISTORY_LENGTH) ui.history.lastElementChild.remove();
  log(`RX ${rf.formatCode24(r.code24)}   frame ${ms} ms   [${rf.formatBytes(r.raw)}]`);
}

function updateStats() {
  ui.stats.textContent = frames ? `RF frames ${frames} · shown ${shown} · noise ${frames - shown}` : '';
}

// ---- send ----------------------------------------------------------------

function readSendFields() {
  const code24 = rf.parseCode24(ui.hex.value);
  const frameMs = Number(ui.frameMs.value);
  const repetitions = Number(ui.reps.value);
  if (code24 === null) return { error: 'The code needs exactly six hex digits, e.g. 00 CB EE.' };
  if (!rf.isValidFrameMs(frameMs)) return { error: 'Frame time must be 10 to 100 ms.' };
  if (!Number.isInteger(repetitions) || repetitions < 1 || repetitions > rf.MAX_REPETITIONS) {
    return { error: 'Repetitions must be 1 to 255.' };
  }
  return { code24, frameMs, repetitions };
}

async function send() {
  const fields = readSendFields();
  if (fields.error) { ui.txResult.textContent = fields.error; return; }
  const { code24, frameMs, repetitions } = fields;
  const frame = rf.buildTransmitFrame(code24, frameMs, repetitions);
  ui.hex.value = rf.formatCode24(code24);

  const timeout = rf.estimateTransmitMs(frameMs, repetitions) + 1000;
  pendingTx = { code24, frameMs, repetitions, sent: performance.now(), timer: setTimeout(() => endPendingTx('timeout'), timeout) };
  ui.txResult.textContent = 'Sending...';
  refreshControls();
  log(`TX ${rf.formatCode24(code24)}, ${frameMs} ms x ${repetitions}   [${rf.formatBytes(frame)}]`);
  try {
    await write(frame);
  } catch (e) {
    log(`Write failed: ${e.message}`);
    endPendingTx(null);
  }
}

function handleAck(ack) {
  if (!pendingTx) {
    log(`TX ack ${rf.formatCode24(ack.code24)} without a pending send.`);
    return;
  }
  const elapsed = Math.round(performance.now() - pendingTx.sent);
  if (ack.status === rf.TX_STATUS_OK) {
    log(`TX done: ${rf.formatCode24(ack.code24)}, ${ack.frameMs} ms x ${ack.repetitions} (${elapsed} ms).`);
    endPendingTx('done');
  } else {
    log(`TX rejected by the device: ${ack.frameMs} ms x ${ack.repetitions}.`);
    endPendingTx('rejected');
  }
}

function endPendingTx(outcome) {
  if (!pendingTx) return;
  clearTimeout(pendingTx.timer);
  pendingTx = null;
  ui.txResult.textContent = { done: 'Sent ✓', rejected: 'Rejected by the device', timeout: 'No TX acknowledgement' }[outcome] ?? '';
  if (outcome === 'timeout') log('No TX acknowledgement: the firmware may be older than 1.3.');
  refreshControls();
}

function syncPresets() {
  for (const b of ui.presets.querySelectorAll('button')) {
    b.classList.toggle('on', Number(b.dataset.ms) === Number(ui.frameMs.value));
  }
}

// ---- wiring --------------------------------------------------------------

function init() {
  if (!('serial' in navigator)) {
    $('unsupported').style.display = 'block';
    ui.connect.disabled = true;
    setStatus('Web Serial not available', 'bad');
    return;
  }

  ui.connect.addEventListener('click', async () => {
    try {
      const chosen = await navigator.serial.requestPort({ filters: rf.CH340_FILTERS });
      await openPort(chosen, 'chosen by you');
    } catch (e) {
      if (e.name !== 'NotFoundError') log(`Could not select a port: ${e.message}`);
    }
  });
  ui.disconnect.addEventListener('click', () => closePort('Port closed.'));
  ui.send.addEventListener('click', send);
  ui.hex.addEventListener('keydown', (e) => { if (e.key === 'Enter' && !ui.send.disabled) send(); });
  ui.hex.addEventListener('blur', () => {
    const code = rf.parseCode24(ui.hex.value);
    if (code !== null) ui.hex.value = rf.formatCode24(code);
  });
  ui.useRx.addEventListener('click', () => {
    if (!lastRx) return;
    ui.hex.value = rf.formatCode24(lastRx.code24);
    const ms = rf.frameMsFromMicroseconds(lastRx.frameUs);
    ui.frameMs.value = String(Math.min(rf.MAX_FRAME_MS, Math.max(rf.MIN_FRAME_MS, ms)));
    syncPresets();
  });
  ui.presets.addEventListener('click', (e) => {
    const ms = e.target.dataset?.ms;
    if (ms) { ui.frameMs.value = ms; syncPresets(); }
  });
  ui.frameMs.addEventListener('input', syncPresets);
  ui.minRepeats.addEventListener('change', () => {
    const n = Math.min(20, Math.max(1, Number(ui.minRepeats.value) || 1));
    ui.minRepeats.value = String(n);
    filter = new rf.RepeatFilter(n);
    frames = 0; shown = 0; updateStats();
  });
  ui.clear.addEventListener('click', () => { ui.log.textContent = ''; ui.history.textContent = ''; frames = 0; shown = 0; updateStats(); });

  // Hot-plug: reopen a port this site was already allowed to use.
  navigator.serial.addEventListener('connect', (e) => {
    if (!port) openPort(e.target, 'plugged in');
  });
  navigator.serial.addEventListener('disconnect', (e) => {
    if (port && e.target === port) closePort('The analyzer was disconnected.');
  });

  syncPresets();
  refreshControls();
  if (new URLSearchParams(location.search).has('mock')) {
    import('./mock-serial.js').then(({ MockPort }) => openPort(new MockPort(), 'simulated analyzer'));
  } else {
    autoOpen();
  }
}

// Ports granted on an earlier visit open without asking again.
async function autoOpen() {
  const granted = (await navigator.serial.getPorts()).filter((p) =>
    rf.CH340_FILTERS.some((f) => p.getInfo().usbVendorId === f.usbVendorId && p.getInfo().usbProductId === f.usbProductId));
  if (granted.length === 1) {
    await openPort(granted[0], 'remembered');
  } else if (granted.length > 1) {
    log(`${granted.length} allowed analyzers are plugged in: press Connect to choose one.`);
  } else {
    log('Press Connect and choose the RF Analyzer (USB-SERIAL CH340) port.');
  }
}

init();
