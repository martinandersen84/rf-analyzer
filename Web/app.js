// RF Analyzer web app: Web Serial or WebHID connection, receive with the repeat
// filter, send with TX acknowledgement, and saved remotes. Received and sent
// codes are shown side by side as bubbles (buttons and address pins) and as
// the bit frame on air. Protocol: protocol.js; codes: remote.js; saved
// remotes: saved.js.
import * as rf from './protocol.js';
import * as remote from './remote.js';
import * as saved from './saved.js';
import { hidSerial } from './hid-serial.js';

// Two ways in, same page: Web Serial for the CH340 board and the native-USB
// analyzer in CDC mode, WebHID for the native-USB analyzer in HID mode
// (hid-serial.js looks like navigator.serial). Either is null when the browser lacks it.
const serialApi = navigator.serial ?? null;
const apis = [serialApi, hidSerial].filter(Boolean);

const $ = (id) => document.getElementById(id);
const ui = {
  statusBox: $('status'), status: $('statusText'),
  connect: $('connectBtn'), connectHid: $('connectHidBtn'), disconnect: $('disconnectBtn'),
  rxCard: $('rxCard'), rxType: $('rxType'), rxFamily: $('rxFamily'), txFamily: $('txFamily'), rxWhen: $('rxWhen'), rxCode: $('rxCode'),
  rxUse: $('rxUseBtn'), rxSave: $('rxSaveBtn'), rxGroups: $('rxGroups'), rxWave: $('rxWave'), rxTiming: $('rxTiming'),
  rxInvHL: $('rxInvHL'), rxInvPins: $('rxInvPins'), minRepeats: $('minRepeats'),
  activity: $('activity'), stats: $('stats'), activityClear: $('activityClear'),
  txType: $('txType'), learning: $('learning'), hex: $('hexInput'), txGroups: $('txGroups'), txWave: $('txWave'),
  txInvHL: $('txInvHL'), txInvPins: $('txInvPins'),
  frameMs: $('frameMs'), presets: $('presets'), reps: $('reps'),
  txBit: $('txBit'), txSync: $('txSync'), txTotal: $('txTotal'), txTotalLabel: $('txTotalLabel'),
  send: $('sendBtn'), txSave: $('txSaveBtn'), txResult: $('txResult'),
  savedList: $('savedList'), savedEmpty: $('savedEmpty'), importBtn: $('importBtn'), importFile: $('importFile'), exportBtn: $('exportBtn'),
  saveDlg: $('saveDlg'), saveForm: $('saveForm'), saveTitle: $('saveTitle'), savePreview: $('savePreview'),
  saveName: $('saveName'), saveRemote: $('saveRemote'), remoteNames: $('remoteNames'), saveCancel: $('saveCancel'),
  log: $('log'), clear: $('clearBtn'),
  help: $('helpBtn'), helpDlg: $('helpDlg'), helpClose: $('helpClose'),
};

const INFO_TIMEOUT_MS = 600;
const ACTIVITY_LENGTH = 50;

let port = null;            // open SerialPort
let reader = null;          // active reader of port.readable
let readLoopDone = null;    // promise of the running read loop
let closing = false;        // true while we close the port ourselves
let parser = new rf.FrameParser();
let filter = new rf.RepeatFilter(2);
let frames = 0, shown = 0;
let device = null;          // { protocolVersion, capabilities } once identified
let infoTimer = null, infoRetries = 0;
let keepAliveTimer = null;  // firmware 1.4+ receives only while we keep talking
let pendingTx = null;       // { code24, frameMs, repetitions, timer, entry }

let rx = null;              // last accepted RX report, with .time and .count
let tx = { code24: 0x00aaaa, learning: false, layout: null };
const recentCodes = [];     // codes of recent presses, newest first, for Auto
let remotes = saved.load(localStorage);
let lastRxEntry = null;     // the Activity line of the press in progress

// ---- log and status ------------------------------------------------------

function time(withMs = true) {
  const d = new Date();
  const p = (n, w = 2) => String(n).padStart(w, '0');
  const t = `${p(d.getHours())}:${p(d.getMinutes())}:${p(d.getSeconds())}`;
  return withMs ? `${t}.${p(d.getMilliseconds(), 3)}` : t;
}

function log(text) {
  const atBottom = ui.log.scrollTop + ui.log.clientHeight >= ui.log.scrollHeight - 4;
  ui.log.textContent += `${time()}  ${text}\n`;
  if (atBottom) ui.log.scrollTop = ui.log.scrollHeight;
}

function setStatus(text, kind) {
  ui.status.textContent = text;
  ui.statusBox.className = kind || '';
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
  ui.send.disabled = !open || pendingTx !== null;
  for (const b of document.querySelectorAll('[data-send]')) b.disabled = ui.send.disabled;
  ui.rxUse.disabled = ui.rxSave.disabled = rx === null;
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

// ---- receive -------------------------------------------------------------

function handleRf(report) {
  frames++;
  if (filter.accept(report)) {
    shown++;
    // A press starts when the filter has just confirmed a new run of a code;
    // a held button keeps adding frames to the same press.
    const newPress = rx === null || filter.run === filter.required;
    // The press keeps its shortest frame: a frame lost on air makes the next
    // one measure two frames, which would also mislead Use and Save.
    rx = {
      ...report,
      ...remote.pressTiming(newPress ? null : rx, report),
      time: newPress ? time(false) : rx.time,
      count: newPress ? 1 : rx.count + 1,
    };
    if (newPress) rememberCode(report.code24);
    // A learning code is always a 4-channel remote: a 6 or 8 chosen by hand gives way.
    if (mode() !== 'auto' && remote.isLearningCode(report.code24) && manualLayout().channels !== 4) setMode('4');
    else renderRx();
    if (newPress) {
      lastRxEntry = addActivity({ dir: 'rx', code24: report.code24, frameMs: report.frameUs / 1000 });
      log(`RX ${rf.formatCode24(report.code24)}   frame ${(report.frameUs / 1000).toFixed(2)} ms   [${rf.formatBytes(report.raw)}]`);
    } else if (lastRxEntry) {
      lastRxEntry.signal.frameMs = rx.frameUs / 1000;
      setActivityMeta(lastRxEntry, `${(rx.frameUs / 1000).toFixed(1)} ms · ×${rx.count}`);
    }
    refreshControls();
  }
  updateStats();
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

function showTxResult(text, kind = '') {
  ui.txResult.textContent = text;
  ui.txResult.className = kind;
}

function sendFromEditor() {
  const config = readSendConfig();
  if (config.error) { showTxResult(config.error, 'bad'); return; }
  send(tx.code24, config.frameMs, config.repetitions);
}

async function send(code24, frameMs, repetitions) {
  if (!port || pendingTx) return;
  const frame = rf.buildTransmitFrame(code24, frameMs, repetitions);
  const timeout = rf.estimateTransmitMs(frameMs, repetitions) + 1000;
  const entry = addActivity({ dir: 'tx', code24, frameMs, repetitions, meta: `${frameMs} ms × ${repetitions} · sending…` });
  pendingTx = { code24, frameMs, repetitions, entry, sent: performance.now(), timer: setTimeout(() => endPendingTx('timeout'), timeout) };
  showTxResult(`Sending ${rf.formatCode24(code24)}…`);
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
  const { code24, frameMs, repetitions, entry } = pendingTx;
  clearTimeout(pendingTx.timer);
  pendingTx = null;
  const words = { done: 'done ✓', rejected: 'rejected', timeout: 'no acknowledgement' }[outcome] ?? 'not sent';
  setActivityMeta(entry, `${frameMs} ms × ${repetitions} · ${words}`);
  showTxResult(outcome === 'done' ? `Sent ✓ ${rf.formatCode24(code24)}` : `${rf.formatCode24(code24)}: ${words}`,
    outcome === 'done' ? 'ok' : 'bad');
  if (outcome === 'timeout') log('No TX acknowledgement: the firmware may be older than 1.3.');
  refreshControls();
}

// Loads any received, sent or saved code into the Send panel.
function loadIntoSend(code24, frameMs, repetitions) {
  setTxCode(code24);
  ui.frameMs.value = String(Math.min(rf.MAX_FRAME_MS, Math.max(rf.MIN_FRAME_MS, Math.round(frameMs))));
  if (repetitions) ui.reps.value = String(repetitions);
  syncPresets();
  renderTx();
  showTxResult(`Loaded ${rf.formatCode24(code24)}`);
}

function syncPresets() {
  for (const b of ui.presets.querySelectorAll('button')) {
    b.classList.toggle('on', Number(b.dataset.ms) === Number(ui.frameMs.value));
  }
}

// ---- the code drawn as bubbles and as a bit frame ------------------------

const mode = () => document.querySelector('input[name=mode]:checked').value;
const manualLayout = () => ({
  channels: mode() === '6' ? 6 : mode().startsWith('8') ? 8 : 4, inverted8: mode() === '8i', auto: null,
});

function rememberCode(code24) {
  const i = recentCodes.indexOf(code24);
  if (i >= 0) recentCodes.splice(i, 1);
  recentCodes.unshift(code24);
  recentCodes.length = Math.min(recentCodes.length, 40);
}

// How to split a code into buttons and address: the remote chosen by hand,
// or in Auto what this code and the other buttons received say.
function layoutOf(code24) {
  if (mode() !== 'auto') return manualLayout();
  const auto = remote.detectRemote(code24, recentCodes);
  return { channels: auto.channels, inverted8: false, auto };
}

// The Send panel keeps the layout its code was loaded with, so clicking the
// bubbles does not reshape them.
function txLayout() {
  if (mode() !== 'auto') return manualLayout();
  if (!tx.layout) tx.layout = layoutOf(tx.code24);
  return tx.layout;
}

function setTxCode(code24) {
  tx = { code24, learning: false, layout: null };
  const layout = txLayout();
  tx.learning = layout.auto ? layout.auto.learning : remote.isLearningCode(code24);
  if (!layout.auto && tx.learning && layout.channels !== 4) setMode('4');
}
const LETTERS = { 3: 'H', 2: 'F', 0: 'L', 1: '●' };
const STATE_WORDS = { high: 'pressed', float: 'floating', low: 'not pressed' };
const PAIR_WORDS = { 3: 'high', 2: 'float', 0: 'low', 1: 'learning float' };

function el(tag, className, text) {
  const e = document.createElement(tag);
  if (className) e.className = className;
  if (text !== undefined) e.textContent = text;
  return e;
}

function typeLabel(d, layout) {
  const kind = d.learning ? 'Learning · 4 ch' : `Fixed · ${d.mode} ch${d.mode === 8 && layout.inverted8 ? ' inv' : ''}`;
  if (!layout.auto) return kind;
  const seen = layout.auto.buttonsSeen;
  return `${kind} · auto, ${seen} button${seen === 1 ? '' : 's'}`;
}

function typeTitle(layout) {
  if (!layout.auto) return 'Chosen in Remote. Auto finds it from the codes received.';
  const a = layout.auto;
  const how = { sure: 'Detected', likely: 'Most likely', guess: 'A guess from one button; press other buttons of the remote to confirm it' }[a.confidence];
  return `${how}: ${a.buttonsSeen} button${a.buttonsSeen === 1 ? '' : 's'} of this remote received.` +
    (a.channels === 8 ? ' The signal cannot tell 8 ch from 8 ch inv: choose 8 ch inv if the buttons come out in reverse order.' : '');
}

function showFamily(chip, d, visible) {
  const family = remote.FAMILIES[d.learning ? 'learning' : 'fixed'];
  chip.hidden = !visible;
  chip.textContent = `${family.name} encoder`;
  chip.title = `${family.detail} The exact chip cannot be told from the signal: compatible encoders send the same frame.`;
}

// Buttons and address pins. With handlers the bubbles are buttons that edit the code.
function renderGroups(container, d, { invPins, invHL, onButton, onPin }) {
  container.textContent = '';
  const buttons = el('div', 'group buttons');
  const title = d.mode === 8 && !d.learning
    ? `Buttons · data 0x${d.dataByte.toString(16).toUpperCase().padStart(2, '0')}`
    : `Buttons D0–D${d.buttonCount - 1}`;
  buttons.append(el('div', 'title', title));
  const row = el('div', 'bubbles');
  for (let i = 0; i < d.buttonCount; i++) {
    const state = d.buttons[i];
    const b = el(onButton ? 'button' : 'div', 'bubble');
    b.title = `D${i}: ${STATE_WORDS[state]}`;
    if (onButton) { b.type = 'button'; b.setAttribute('aria-label', b.title); b.addEventListener('click', () => onButton(i, state)); }
    b.append(el('span', `pill ${state}`, `D${i}`), el('span', 'bits', d.buttonPairs[i] || ' '));
    row.append(b);
  }
  buttons.append(row);

  const address = el('div', 'group address');
  const drawn = remote.pinsForDrawing(d.pins, invPins, invHL);
  address.append(el('div', 'title', `Address · pins ${drawn[0].number}–${drawn[drawn.length - 1].number}`));
  const pins = el('div', 'bubbles');
  for (const pin of drawn) {
    const b = el(onPin ? 'button' : 'div', 'bubble');
    b.title = `Pin ${pin.number}: ${PAIR_WORDS[pin.pair]}`;
    if (onPin) { b.type = 'button'; b.setAttribute('aria-label', b.title); b.addEventListener('click', () => onPin(pin.number, pin.pair)); }
    const track = el('span', 'track');
    track.append(el('span', `bridge p${pin.pair}`));
    const bits = d.pins[pin.number - 1].toString(2).padStart(2, '0');
    b.append(el('span', 'pinNo', String(pin.number)), track, el('span', 'letter', LETTERS[pin.pair]), el('span', 'bits', bits));
    pins.append(b);
  }
  address.append(pins);
  container.append(buttons, address);
}

const SVG = 'http://www.w3.org/2000/svg';

function renderWave(container, code24, d, caption) {
  if (!container.firstChild) {
    const head = el('div', 'waveHead');
    head.append(el('b', '', 'Bit frame · as sent on air, bit 0 first →'), el('span', 'caption'));
    const box = el('div', 'waveBox');
    const svg = document.createElementNS(SVG, 'svg');
    svg.setAttribute('viewBox', `0 0 ${remote.WAVE_WIDTH} 56`);
    svg.setAttribute('preserveAspectRatio', 'none');
    svg.setAttribute('aria-hidden', 'true');
    svg.append(document.createElementNS(SVG, 'path'));
    box.append(el('div', 'regionBands'), svg);
    container.append(head, el('div', 'regionLabels'), box, el('div', 'waveBits'));
  }
  const { path, bits } = remote.waveform(code24);
  const regions = remote.frameRegions(d);
  container.querySelector('.caption').textContent = caption;
  container.querySelector('path').setAttribute('d', path);
  for (const [selector, withText] of [['.regionLabels', true], ['.regionBands', false]]) {
    const holder = container.querySelector(selector);
    holder.textContent = '';
    for (const r of regions) {
      const span = el('span', `r-${r.kind}`, withText ? r.label : undefined);
      span.style.flex = `0 0 ${r.width}%`;
      holder.append(span);
    }
  }
  const bitRow = container.querySelector('.waveBits');
  bitRow.textContent = '';
  for (const b of bits) bitRow.append(el('span', '', String(b)));
  bitRow.append(el('span', 'sync', 'sync'));
}

function renderRx() {
  const code24 = rx ? rx.code24 : 0;
  const layout = layoutOf(code24);
  const d = remote.decodeCode(code24, layout.channels, layout.inverted8);
  ui.rxCard.classList.toggle('waiting', rx === null);
  ui.rxType.textContent = rx || !layout.auto ? typeLabel(d, layout) : 'Auto';
  ui.rxType.title = rx ? typeTitle(layout) : '';
  showFamily(ui.rxFamily, d, rx !== null);
  ui.rxCode.textContent = rx ? rf.formatCode24(code24) : '-- -- --';
  ui.rxWhen.textContent = rx ? `${rx.time} · ×${rx.count}` : 'waiting for a remote…';
  renderGroups(ui.rxGroups, d, { invPins: ui.rxInvPins.checked, invHL: ui.rxInvHL.checked });
  const frameUs = rx ? rx.frameUs : 0;
  renderWave(ui.rxWave, code24, d, rx ? `one frame = ${(frameUs / 1000).toFixed(2)} ms (24 bits + its sync)` : '');
  const t = remote.describeTiming(frameUs, rx ? rx.gapUs : 0, d.learning);
  ui.rxTiming.textContent = '';
  for (const [k, v] of [['Frame', t.total], ['Bit', t.bit], ['Sync', t.sync], ['Gap', t.gap], ['Osc clk', t.osc.replace(' or ', ' / ')]]) {
    const s = el('div', 'stat');
    s.append(el('div', 'k', k), el('div', 'v', rx ? v : '—'));
    ui.rxTiming.append(s);
  }
}

function renderTx({ fromHexInput = false } = {}) {
  const layout = txLayout();
  ui.learning.disabled = layout.channels !== 4;
  if (ui.learning.disabled) tx.learning = false;
  ui.learning.checked = tx.learning;
  const d = remote.decodeCode(tx.code24, layout.channels, layout.inverted8, tx.learning);
  const opts = { channels: layout.channels, inverted8: layout.inverted8, learning: tx.learning };
  ui.txType.textContent = typeLabel(d, layout);
  ui.txType.title = typeTitle(layout);
  showFamily(ui.txFamily, d, true);
  if (!fromHexInput) ui.hex.value = rf.formatCode24(tx.code24);
  ui.send.textContent = `Send ${rf.formatCode24(tx.code24)}`;
  renderGroups(ui.txGroups, d, {
    invPins: ui.txInvPins.checked,
    invHL: ui.txInvHL.checked,
    onButton: (index, state) => {
      tx.code24 = remote.setButtonState(tx.code24, index, remote.nextButtonState(state, opts), opts);
      renderTx();
    },
    onPin: (pin, shownPair) => {
      // The bubble cycles in the order it is drawn, even with H/L inverted.
      const next = remote.nextPinPair(shownPair, tx.learning);
      tx.code24 = remote.setPinPair(tx.code24, pin, ui.txInvHL.checked ? remote.invertPair(next) : next);
      renderTx();
    },
  });
  renderTxTiming(d);
}

function renderTxTiming(d = remote.decodeCode(tx.code24, txLayout().channels, txLayout().inverted8, tx.learning)) {
  const config = readSendConfig();
  if (config.error) {
    ui.txBit.textContent = ui.txSync.textContent = ui.txTotal.textContent = '—';
    renderWave(ui.txWave, tx.code24, d, config.error);
    return;
  }
  const t = remote.describeTxTiming(config.frameMs, config.repetitions);
  ui.txBit.textContent = t.bit;
  ui.txSync.textContent = t.sync;
  ui.txTotal.textContent = t.total;
  ui.txTotalLabel.textContent = `Total · ${t.totalLabel}`;
  renderWave(ui.txWave, tx.code24, d, `one frame = ${config.frameMs} ms (24 bits + its sync), sent ${config.repetitions} times`);
}

function setMode(value) {
  document.querySelector(`input[name=mode][value="${value}"]`).checked = true;
  // Back in Auto the Send code is looked at again: a 6 or 8 chosen by hand
  // may have cleared its learning mark.
  tx.layout = null;
  if (value === 'auto') tx.learning = txLayout().auto.learning || tx.learning;
  renderRx();
  renderTx();
}

// Keeps the hex digits (a pasted "0xAB:CD:EF" works); six of them make a code.
function hexDigits(text) {
  let t = text.trim();
  if (/^0x/i.test(t)) t = t.slice(2);
  return t.replace(/[^0-9a-f]/gi, '').toUpperCase();
}

// ---- Activity: every press received and every send ------------------------

function addActivity({ dir, code24, frameMs, repetitions, meta }) {
  const li = el('li', 'row');
  li.dataset.dir = dir;
  const learning = remote.isLearningCode(code24);
  const code = el('span', 'code');
  code.append(el('span', 'mono', rf.formatCode24(code24)), el('span', 'kind', learning ? 'Learning' : 'Fixed'));
  const metaEl = el('span', 'meta', meta ?? `${frameMs.toFixed(1)} ms · ×1`);
  const acts = el('span', 'acts');
  // A received press can still get a shorter frame time: Use and Save read it when clicked.
  li.signal = { code24, frameMs, repetitions };
  const use = el('button', 'small primary', 'Use');
  use.title = 'Load into Send';
  use.addEventListener('click', () => loadIntoSend(code24, li.signal.frameMs, repetitions));
  const keep = el('button', 'small', 'Save');
  keep.addEventListener('click', () => openSaveDialog({ code24, frameMs: Math.round(li.signal.frameMs), repetitions: repetitions ?? (Number(ui.reps.value) || 10) }));
  acts.append(use, keep);
  li.append(el('span', `dir ${dir}`, dir.toUpperCase()), el('span', 'time', time(false)), code, metaEl, acts);
  ui.activity.prepend(li);
  while (ui.activity.children.length > ACTIVITY_LENGTH) ui.activity.lastElementChild.remove();
  return li;
}

function setActivityMeta(li, text) {
  if (li) li.querySelector('.meta').textContent = text;
}

// ---- Saved remotes ---------------------------------------------------------

let editing = null;   // { code24, frameMs, repetitions, signalId? } while the dialog is open
let lastRemoteName = '';

function persist() {
  try {
    saved.store(localStorage, remotes);
  } catch (e) {
    log(`Could not keep the saved remotes in this browser: ${e.message}`);
  }
  renderSaved();
}

function suggestedName(code24) {
  const layout = layoutOf(code24);
  const d = remote.decodeCode(code24, layout.channels, layout.inverted8);
  const pressed = d.buttons.slice(0, d.buttonCount).map((s, i) => (s === 'high' ? `D${i}` : null)).filter(Boolean);
  return pressed.length ? `Button ${pressed.join(' + ')}` : rf.formatCode24(code24);
}

function openSaveDialog(signal, existing = null) {
  editing = { ...signal, signalId: existing?.id ?? null };
  ui.saveTitle.textContent = existing ? 'Edit signal' : 'Save signal';
  ui.savePreview.textContent = `${rf.formatCode24(signal.code24)} · ${signal.frameMs} ms × ${signal.repetitions}`;
  ui.saveName.value = existing ? existing.name : suggestedName(signal.code24);
  ui.saveRemote.value = existing ? existing.remoteName : lastRemoteName;
  ui.remoteNames.textContent = '';
  for (const g of remotes) ui.remoteNames.append(Object.assign(document.createElement('option'), { value: g.name }));
  ui.saveDlg.showModal();
  ui.saveName.select();
}

function saveFromDialog(e) {
  e.preventDefault();
  if (!editing) return;
  const name = ui.saveName.value.trim() || rf.formatCode24(editing.code24);
  lastRemoteName = ui.saveRemote.value.trim();
  remotes = editing.signalId
    ? saved.updateSignal(remotes, editing.signalId, { name, remoteName: lastRemoteName })
    : saved.addSignal(remotes, lastRemoteName, { name, code24: editing.code24, frameMs: editing.frameMs, repetitions: editing.repetitions });
  editing = null;
  ui.saveDlg.close();
  persist();
}

function renderSaved() {
  ui.savedEmpty.hidden = remotes.length > 0;
  ui.exportBtn.disabled = remotes.length === 0;
  ui.savedList.textContent = '';
  for (const g of remotes) {
    const box = el('div', 'remote');
    const head = el('div', 'remoteHead');
    const acts = el('span', 'acts');
    const rename = el('button', '', 'Rename');
    rename.addEventListener('click', () => {
      const name = prompt('Remote name', g.name);
      if (name !== null) { remotes = saved.renameRemote(remotes, g.id, name); persist(); }
    });
    const del = el('button', '', 'Delete');
    del.addEventListener('click', () => {
      if (confirm(`Delete the remote "${g.name}" and its ${g.items.length} signal(s) from this browser? This cannot be undone.`)) {
        remotes = saved.removeRemote(remotes, g.id); persist();
      }
    });
    acts.append(rename, del);
    head.append(el('span', 'name', g.name), el('span', 'muted', `· ${g.items.length}`), acts);
    const list = el('div', 'signals');
    for (const s of g.items) {
      const card = el('div', 'signal');
      const info = el('div', 'info');
      info.append(el('div', 'name', s.name), el('div', 'sub', `${rf.formatCode24(s.code24)} · ${s.frameMs} ms × ${s.repetitions}`));
      info.title = s.name;
      const sActs = el('span', 'acts');
      const edit = el('button', 'icon', '✎');
      edit.setAttribute('aria-label', `Edit ${s.name}`);
      edit.addEventListener('click', () => openSaveDialog(s, { id: s.id, name: s.name, remoteName: g.name }));
      const remove = el('button', 'icon', '✕');
      remove.setAttribute('aria-label', `Delete ${s.name}`);
      remove.addEventListener('click', () => {
        if (confirm(`Delete "${s.name}" from this browser? This cannot be undone.`)) { remotes = saved.removeSignal(remotes, s.id); persist(); }
      });
      const use = el('button', 'small', 'Use');
      use.title = 'Load into Send';
      use.addEventListener('click', () => loadIntoSend(s.code24, s.frameMs, s.repetitions));
      sActs.append(edit, remove, use);
      const sendBtn = el('button', 'small primary', 'Send');
      sendBtn.dataset.send = '';
      sendBtn.addEventListener('click', () => send(s.code24, s.frameMs, s.repetitions));
      card.append(info, sActs, sendBtn);
      list.append(card);
    }
    box.append(head, list);
    ui.savedList.append(box);
  }
  refreshControls();
}

function exportSaved() {
  const blob = new Blob([saved.toJson(remotes)], { type: 'application/json' });
  const a = Object.assign(document.createElement('a'), { href: URL.createObjectURL(blob), download: 'rf-analyzer-remotes.json' });
  a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 1000);
}

async function importSaved(file) {
  try {
    const before = saved.countSignals(remotes);
    remotes = saved.merge(remotes, JSON.parse(await file.text()));
    persist();
    log(`Imported ${saved.countSignals(remotes) - before} signal(s) from ${file.name}.`);
    alert(`Imported ${saved.countSignals(remotes) - before} new signal(s).`);
  } catch (e) {
    alert(`Could not import ${file.name}: ${e.message}`);
  }
}

// ---- wiring --------------------------------------------------------------

function init() {
  // The code panels work without a port too.
  for (const r of document.querySelectorAll('input[name=mode]')) r.addEventListener('change', () => setMode(r.value));
  ui.rxInvHL.addEventListener('change', renderRx);
  ui.rxInvPins.addEventListener('change', renderRx);
  ui.txInvHL.addEventListener('change', () => renderTx());
  ui.txInvPins.addEventListener('change', () => renderTx());
  ui.learning.addEventListener('change', () => {
    tx.learning = ui.learning.checked;
    // Without learning, a learning float (01) becomes a plain float (10).
    if (!tx.learning) for (let pin = 1; pin <= 8; pin++) {
      const shift = 2 * (pin - 1);
      if (((tx.code24 >> shift) & 3) === remote.PAIR_LEARNING_FLOAT) tx.code24 = remote.setPinPair(tx.code24, pin, remote.PAIR_FLOAT);
    }
    renderTx();
  });
  ui.hex.addEventListener('input', () => {
    const digits = hexDigits(ui.hex.value);
    if (digits.length !== 6) return;
    setTxCode(parseInt(digits, 16));
    renderTx({ fromHexInput: true });
  });
  ui.hex.addEventListener('blur', () => { ui.hex.value = rf.formatCode24(tx.code24); });
  ui.hex.addEventListener('keydown', (e) => { if (e.key === 'Enter' && !ui.send.disabled) sendFromEditor(); });
  ui.send.addEventListener('click', sendFromEditor);
  ui.frameMs.addEventListener('input', () => { syncPresets(); renderTxTiming(); });
  ui.reps.addEventListener('input', () => renderTxTiming());
  ui.presets.addEventListener('click', (e) => {
    const ms = e.target.dataset?.ms;
    if (ms) { ui.frameMs.value = ms; syncPresets(); renderTxTiming(); }
  });
  ui.rxUse.addEventListener('click', () => rx && loadIntoSend(rx.code24, rx.frameUs / 1000));
  ui.rxSave.addEventListener('click', () => rx && openSaveDialog({ code24: rx.code24, frameMs: Math.round(rx.frameUs / 1000), repetitions: 10 }));
  ui.txSave.addEventListener('click', () => {
    const config = readSendConfig();
    if (config.error) { showTxResult(config.error, 'bad'); return; }
    openSaveDialog({ code24: tx.code24, frameMs: config.frameMs, repetitions: config.repetitions });
  });
  ui.saveForm.addEventListener('submit', saveFromDialog);
  ui.saveCancel.addEventListener('click', () => { editing = null; ui.saveDlg.close(); });
  ui.exportBtn.addEventListener('click', exportSaved);
  ui.importBtn.addEventListener('click', () => ui.importFile.click());
  ui.importFile.addEventListener('change', () => {
    if (ui.importFile.files[0]) importSaved(ui.importFile.files[0]);
    ui.importFile.value = '';
  });
  ui.minRepeats.addEventListener('change', () => {
    const n = Math.min(20, Math.max(1, Number(ui.minRepeats.value) || 1));
    ui.minRepeats.value = String(n);
    filter = new rf.RepeatFilter(n);
    frames = 0; shown = 0; updateStats();
  });
  ui.activityClear.addEventListener('click', () => { ui.activity.textContent = ''; lastRxEntry = null; frames = 0; shown = 0; updateStats(); });
  ui.clear.addEventListener('click', () => { ui.log.textContent = ''; });
  ui.help.addEventListener('click', () => ui.helpDlg.showModal());
  ui.helpClose.addEventListener('click', () => ui.helpDlg.close());
  window.addEventListener('storage', (e) => {
    // Another tab of this page changed the saved remotes.
    if (e.key === saved.STORAGE_KEY) { remotes = saved.load(localStorage); renderSaved(); }
  });

  syncPresets();
  renderRx();
  renderTx();
  renderSaved();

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

  // Hot-plug: reopen a port this site was already allowed to use.
  for (const api of apis) {
    api.addEventListener('connect', (e) => {
      if (!port) openPort(e.target, 'plugged in');
    });
    api.addEventListener('disconnect', (e) => {
      if (port && e.target === port) closePort('The analyzer was disconnected.');
    });
  }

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
