// RF Analyzer web app: Web Serial or WebHID connection, receive with the repeat filter
// and the code breakdown of the Windows application, visual and hexadecimal
// send with TX acknowledgement. Protocol: protocol.js; codes: remote.js.
import * as rf from './protocol.js';
import * as remote from './remote.js';
import { hidSerial } from './hid-serial.js';

// Two ways in, same page: Web Serial for the CH340 board and the native-USB
// analyzer in CDC mode, WebHID for the native-USB analyzer in HID mode
// (hid-serial.js looks like navigator.serial). Either is null when the browser lacks it.
const serialApi = navigator.serial ?? null;
const apis = [serialApi, hidSerial].filter(Boolean);

const $ = (id) => document.getElementById(id);
const ui = {
  dot: $('statusDot'), status: $('statusText'),
  connect: $('connectBtn'), connectHid: $('connectHidBtn'), disconnect: $('disconnectBtn'),
  inv8: $('inv8'),
  lastCode: $('lastCode'), codeType: $('codeType'), codeDesc: $('codeDesc'),
  rxBits: $('rxBits'), rxOrder: $('rxOrder'), rxPattern: $('rxPattern'),
  rxButtonBits: $('rxButtonBits'), rxAddressBits: $('rxAddressBits'),
  tTotal: $('tTotal'), tSync: $('tSync'), tBit: $('tBit'), tOsc: $('tOsc'), tGap: $('tGap'), tAt: $('tAt'),
  rxButtons: $('rxButtons'), addrSvg: $('addrSvg'), invHL: $('invHL'), invPins: $('invPins'),
  history: $('history'), minRepeats: $('minRepeats'), stats: $('stats'),
  hex: $('hexInput'), hexClear: $('hexClearBtn'), hexSend: $('hexSendBtn'),
  useRx: $('useRxBtn'), frameMs: $('frameMs'), presets: $('presets'), reps: $('reps'), txResult: $('txResult'),
  learning: $('learning'), vgrid: $('vgrid'), sendButtons: $('sendButtons'),
  visualHex: $('visualHex'), visualSend: $('visualSendBtn'),
  log: $('log'), clear: $('clearBtn'),
  help: $('helpBtn'), helpDlg: $('helpDlg'), helpClose: $('helpClose'),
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
let shownCode = { code24: 0, frameUs: 0, gapUs: 0 };   // what the Received panels show

// Visual send: bit pair per address pin A1..A10 and the state of D0..D7.
const visual = {
  address: Array(10).fill(remote.PAIR_FLOAT),
  buttons: Array(8).fill('low'),
};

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
  ui.connect.hidden = open || !serialApi;
  ui.connectHid.hidden = open || !hidSerial;
  ui.disconnect.hidden = !open;
  ui.hexSend.disabled = ui.visualSend.disabled = !open || pendingTx !== null;
  ui.useRx.disabled = lastRx === null;
}

// ---- connection ----------------------------------------------------------

async function openPort(candidate, how) {
  if (port) return;
  setStatus('Opening the port...', 'busy');
  try {
    await candidate.open({ baudRate: rf.BAUD_RATE });
  } catch (e) {
    setStatus('Port already open elsewhere', 'bad');
    log(`The port is already open in another program or tab (${e.name}). To use it here, close it there and press Connect.`);
    return;
  }

  try {
    await candidate.setSignals({ dataTerminalReady: false, requestToSend: false });
  } catch { /* not supported by this port: harmless */ }

  port = candidate;
  parser = new rf.FrameParser();
  device = null;
  log(`Opened ${portName(port)} ${port.isHid ? 'over USB HID' : `at ${rf.BAUD_RATE} baud`} (${how}).`);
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
  shownCode = r;
  // A learning code is always a 4-channel remote, as in the Windows app.
  if (remote.isLearningCode(r.code24) && channels() !== 4) setChannels(4);
  else renderReceived();
  ui.tAt.textContent = time();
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

function readSendConfig() {
  const frameMs = Number(ui.frameMs.value);
  const repetitions = Number(ui.reps.value);
  if (!rf.isValidFrameMs(frameMs)) return { error: 'Frame time must be 10 to 100 ms.' };
  if (!Number.isInteger(repetitions) || repetitions < 1 || repetitions > rf.MAX_REPETITIONS) {
    return { error: 'Repetitions must be 1 to 255.' };
  }
  return { frameMs, repetitions };
}

function sendHex() {
  normalizeHex();
  const code24 = rf.parseCode24(ui.hex.value);
  if (code24 === null) { showTxResult('The code needs exactly six hex digits, e.g. 00 CB EE.', 'bad'); return; }
  send(code24);
}

function showTxResult(text, kind = '') {
  ui.txResult.textContent = text;
  ui.txResult.className = kind;
}

async function send(code24) {
  const config = readSendConfig();
  if (config.error) { showTxResult(config.error, 'bad'); return; }
  const { frameMs, repetitions } = config;
  const frame = rf.buildTransmitFrame(code24, frameMs, repetitions);

  const timeout = rf.estimateTransmitMs(frameMs, repetitions) + 1000;
  pendingTx = { code24, frameMs, repetitions, sent: performance.now(), timer: setTimeout(() => endPendingTx('timeout'), timeout) };
  showTxResult('Sending...');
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
  showTxResult({ done: 'Sent ✓', rejected: 'Rejected by the device', timeout: 'No TX acknowledgement' }[outcome] ?? '',
    outcome === 'done' ? 'ok' : outcome ? 'bad' : '');
  if (outcome === 'timeout') log('No TX acknowledgement: the firmware may be older than 1.3.');
  refreshControls();
}

function syncPresets() {
  for (const b of ui.presets.querySelectorAll('button')) {
    b.classList.toggle('on', Number(b.dataset.ms) === Number(ui.frameMs.value));
  }
}

// ---- Received panels (Data, Timing, Buttons, Address) ----------------------

function channels() {
  return Number(document.querySelector('input[name=channels]:checked').value);
}

function renderReceived() {
  const d = remote.decodeCode(shownCode.code24, channels(), ui.inv8.checked);
  ui.lastCode.textContent = rf.formatCode24(shownCode.code24);
  ui.codeType.textContent = d.codeType;
  ui.codeDesc.textContent = d.description;
  ui.rxBits.textContent = d.bits;
  ui.rxOrder.textContent = d.order;
  ui.rxPattern.textContent = d.pattern;
  ui.rxButtonBits.textContent = d.buttonBits;
  ui.rxAddressBits.textContent = d.addressBits;

  const t = remote.describeTiming(shownCode.frameUs, shownCode.gapUs, d.learning);
  ui.tTotal.textContent = t.total;
  ui.tSync.textContent = t.sync;
  ui.tBit.textContent = t.bit;
  ui.tOsc.textContent = t.osc;
  ui.tGap.textContent = t.gap;

  ui.rxButtons.textContent = '';
  for (let i = 0; i < channels(); i++) {
    const b = document.createElement('span');
    b.className = 'dbtn ' + d.buttons[i];
    b.textContent = `D${i}`;
    b.title = { high: 'Pressed', float: 'Floating', low: 'Not pressed' }[d.buttons[i]];
    ui.rxButtons.append(b);
  }
  drawAddress(d.pins);
}

// Each pin is a column of three squares: H, centre, L. The centre joined to
// H is HIGH, joined to L is LOW, gray alone is FLOAT, red a learning float.
function drawAddress(pins) {
  const sq = 14, gap = 6, left = 22, top = 18;
  const drawn = remote.pinsForDrawing(pins, ui.invPins.checked, ui.invHL.checked);
  const parts = [];
  const rowY = (row) => top + row * (sq + gap);
  parts.push(`<text x="4" y="${rowY(0) + 11}">${ui.invHL.checked ? 'L' : 'H'}</text>`);
  parts.push(`<text x="4" y="${rowY(2) + 11}">${ui.invHL.checked ? 'H' : 'L'}</text>`);
  drawn.forEach((pin, col) => {
    const x = left + col * (sq + gap);
    parts.push(`<text x="${x + sq / 2}" y="12" text-anchor="middle">${pin.number}</text>`);
    for (let row = 0; row < 3; row++) {
      parts.push(`<rect x="${x + .5}" y="${rowY(row) + .5}" width="${sq - 1}" height="${sq - 1}" fill="none" stroke="#9aa0a6"/>`);
    }
    const fill = (fromRow, toRow, color) =>
      parts.push(`<rect x="${x}" y="${rowY(fromRow)}" width="${sq}" height="${rowY(toRow) + sq - rowY(fromRow)}" fill="${color}"/>`);
    if (pin.pair === remote.PAIR_HIGH) fill(0, 1, '#6b7280');
    else if (pin.pair === remote.PAIR_LOW) fill(1, 2, '#6b7280');
    else if (pin.pair === remote.PAIR_FLOAT) fill(1, 1, '#6b7280');
    else fill(1, 1, '#d93025');
  });
  const width = left + drawn.length * (sq + gap);
  ui.addrSvg.setAttribute('width', String(width));
  ui.addrSvg.setAttribute('viewBox', `0 0 ${width} 84`);
  ui.addrSvg.innerHTML = parts.join('');
}

// ---- Visual send ---------------------------------------------------------

const PAIR_ROWS = [
  { pair: remote.PAIR_HIGH, label: 'H', title: 'High' },
  { pair: remote.PAIR_FLOAT, label: 'F', title: 'Float' },
  { pair: remote.PAIR_LEARNING_FLOAT, label: '●', title: 'Learning float (learning code only)' },
  { pair: remote.PAIR_LOW, label: 'L', title: 'Low' },
];

function buildVisualGrid() {
  const head = ['<tr><th class="rowh"></th>'];
  for (let pin = 1; pin <= 10; pin++) head.push(`<th data-pin="${pin}">${pin}</th>`);
  head.push('</tr>');
  const rows = PAIR_ROWS.map((row) => {
    const cells = [`<tr><th class="rowh${row.pair === remote.PAIR_LEARNING_FLOAT ? ' lf' : ''}" title="${row.title}">${row.label}</th>`];
    for (let pin = 1; pin <= 10; pin++) {
      cells.push(`<td><input type="radio" name="pin${pin}" value="${row.pair}" title="A${pin - 1}: ${row.title}"` +
        `${row.pair === remote.PAIR_LEARNING_FLOAT ? ' class="lf"' : ''}></td>`);
    }
    return cells.join('') + '</tr>';
  });
  ui.vgrid.innerHTML = head.join('') + rows.join('');
  ui.vgrid.addEventListener('change', (e) => {
    const pin = Number(e.target.name.slice(3));
    visual.address[pin - 1] = Number(e.target.value);
    updateVisual();
  });

  for (let i = 0; i < 8; i++) {
    const b = document.createElement('button');
    b.className = 'sbtn';
    b.textContent = `D${i}`;
    b.dataset.index = String(i);
    ui.sendButtons.append(b);
  }
  ui.sendButtons.addEventListener('click', (e) => {
    const index = Number(e.target.dataset?.index);
    if (Number.isNaN(index)) return;
    const state = visual.buttons[index];
    if (channels() === 8) {
      // 8 channels: one button at a time.
      const next = state === 'high' ? 'low' : 'high';
      visual.buttons.fill('low');
      visual.buttons[index] = next;
    } else if (tristate()) {
      // Not pressed -> pressed -> floating, as the three-state check boxes.
      visual.buttons[index] = { low: 'high', high: 'float', float: 'low' }[state];
    } else {
      visual.buttons[index] = state === 'high' ? 'low' : 'high';
    }
    updateVisual();
  });
}

const tristate = () => channels() !== 8 && !ui.learning.checked;

// Applies the limits of the remote type, as the Windows app does on each change.
function updateVisual() {
  const mode = channels();
  const learning = ui.learning.checked;
  ui.learning.disabled = mode !== 4;
  if (!learning) {
    visual.address = visual.address.map((p) => (p === remote.PAIR_LEARNING_FLOAT ? remote.PAIR_FLOAT : p));
  }
  if (!tristate()) visual.buttons = visual.buttons.map((s) => (s === 'float' ? 'low' : s));
  if (mode === 8) {
    const first = visual.buttons.indexOf('high');
    visual.buttons = visual.buttons.map((s, i) => (i === first ? 'high' : 'low'));
  }

  for (let pin = 1; pin <= 10; pin++) {
    const enabled = pin <= 6 || (pin <= 8 ? mode !== 6 : learning);
    ui.vgrid.querySelector(`th[data-pin="${pin}"]`).classList.toggle('off', !enabled);
    for (const input of ui.vgrid.querySelectorAll(`input[name=pin${pin}]`)) {
      const pair = Number(input.value);
      input.disabled = !enabled || (pair === remote.PAIR_LEARNING_FLOAT && !learning);
      input.checked = pair === visual.address[pin - 1];
    }
  }
  const visible = learning ? 4 : mode;
  for (const b of ui.sendButtons.children) {
    const i = Number(b.dataset.index);
    b.hidden = i >= visible;
    b.className = 'sbtn ' + visual.buttons[i];
    b.title = { high: 'Pressed', float: 'Floating', low: 'Not pressed' }[visual.buttons[i]];
  }
  ui.visualHex.textContent = '0x ' + rf.formatCode24(visualCode());
}

function visualCode() {
  return remote.buildVisualCode({
    channels: channels(), inverted8: ui.inv8.checked, learning: ui.learning.checked,
    address: visual.address, buttons: visual.buttons,
  });
}

function setChannels(mode) {
  document.querySelector(`input[name=channels][value="${mode}"]`).checked = true;
  onChannelsChanged();
}

function onChannelsChanged() {
  const mode = channels();
  ui.inv8.disabled = mode !== 8;
  if (mode !== 4) ui.learning.checked = false;
  renderReceived();
  updateVisual();
}

// Keeps the hex digits (a pasted "0xAB:CD:EF" works), the last six, padded on the left.
function normalizeHex() {
  let text = ui.hex.value.trim();
  if (/^0x/i.test(text)) text = text.slice(2);
  const digits = text.replace(/[^0-9a-f]/gi, '').toUpperCase();
  if (!digits) return;
  const six = digits.slice(-6).padStart(6, '0');
  ui.hex.value = `${six.slice(0, 2)} ${six.slice(2, 4)} ${six.slice(4)}`;
}

// ---- wiring --------------------------------------------------------------

function init() {
  // The code panels work without a port too.
  buildVisualGrid();
  for (const r of document.querySelectorAll('input[name=channels]')) r.addEventListener('change', onChannelsChanged);
  ui.inv8.addEventListener('change', () => { renderReceived(); updateVisual(); });
  ui.learning.addEventListener('change', updateVisual);
  ui.invHL.addEventListener('change', renderReceived);
  ui.invPins.addEventListener('change', renderReceived);
  ui.help.addEventListener('click', () => ui.helpDlg.showModal());
  ui.helpClose.addEventListener('click', () => ui.helpDlg.close());
  onChannelsChanged();

  if (apis.length === 0) {
    $('unsupported').style.display = 'block';
    ui.connect.disabled = true;
    setStatus('Web Serial and WebHID not available', 'bad');
    return;
  }

  const choose = (api, options) => async () => {
    try {
      const chosen = await api.requestPort(options);
      await openPort(chosen, 'chosen by you');
    } catch (e) {
      if (e.name !== 'NotFoundError') log(`Could not select a port: ${e.message}`);
    }
  };
  if (serialApi) ui.connect.addEventListener('click', choose(serialApi, { filters: rf.CH340_FILTERS }));
  if (hidSerial) ui.connectHid.addEventListener('click', choose(hidSerial));
  ui.disconnect.addEventListener('click', () => closePort('Port closed.'));
  ui.hexSend.addEventListener('click', sendHex);
  ui.hex.addEventListener('keydown', (e) => { if (e.key === 'Enter' && !ui.hexSend.disabled) sendHex(); });
  ui.hex.addEventListener('blur', normalizeHex);
  ui.hexClear.addEventListener('click', () => { ui.hex.value = ''; ui.hex.focus(); });
  ui.visualSend.addEventListener('click', () => send(visualCode()));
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
  for (const api of apis) {
    api.addEventListener('connect', (e) => {
      if (!port) openPort(e.target, 'plugged in');
    });
    api.addEventListener('disconnect', (e) => {
      if (port && e.target === port) closePort('The analyzer was disconnected.');
    });
  }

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
  const serialPorts = serialApi ? (await serialApi.getPorts()).filter((p) =>
    rf.CH340_FILTERS.some((f) => p.getInfo().usbVendorId === f.usbVendorId && p.getInfo().usbProductId === f.usbProductId)) : [];
  const granted = serialPorts.concat(hidSerial ? await hidSerial.getPorts() : []);
  if (granted.length === 1) {
    await openPort(granted[0], 'remembered');
  } else if (granted.length > 1) {
    log(`${granted.length} allowed analyzers are plugged in: press Connect to choose one.`);
  } else {
    log('Press Connect COM for the CH340 board or the USB analyzer as a COM port (CDC), or Connect HID for the USB analyzer in HID mode.');
  }
}

init();
