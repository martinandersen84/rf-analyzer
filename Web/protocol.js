// RF Analyzer serial protocol v1, the same as Software/RfProtocol.vb.
// Plain ES module: used by the web page and by protocol.test.mjs under Node.

export const BAUD_RATE = 250000;
export const HEADER1 = 0xff;
export const HEADER2 = 0x55;
export const TX_FRAME_LENGTH = 7;
export const RX_FRAME_LENGTH = 13;
export const MIN_FRAME_MS = 10;
export const MAX_FRAME_MS = 100;
export const MAX_REPETITIONS = 255;

// USB IDs used to filter the browser's port list: the CH340 bridge of the
// current board and the native-USB (CDC) prototype on the PIC16F1455
// (04D8:000A is Microchip's CDC demo ID, provisional).
export const CH340_FILTERS = [
  { usbVendorId: 0x1a86, usbProductId: 0x7523 },
  { usbVendorId: 0x1a86, usbProductId: 0x7522 },
  { usbVendorId: 0x04d8, usbProductId: 0x000a },
];

const DEVICE_ID = [0x52, 0x46, 0x41]; // "RFA"
const TX_ACK_MARKER = [0x54, 0x58];   // "TX"

export const CAP_RF_RX_TX = 0x01;
export const CAP_TX_ACK = 0x02;
export const CAP_FREE_TIMING = 0x04;
// Firmware 1.4+: receives only while the host keeps sending commands and
// stops SESSION_TIMEOUT_MS after the last one.
export const CAP_RX_SESSION = 0x08;
export const SESSION_TIMEOUT_MS = 5000;
// Native-USB firmware: can be sent to its bootloader to update it.
export const CAP_USB_UPDATE = 0x10;
// The host repeats the identity query this often to keep the session open.
export const KEEP_ALIVE_MS = 2000;
export const TX_STATUS_OK = 0x00;
export const TX_STATUS_REJECTED = 0x01;

// Side-effect-free discovery request: FF 55 52 46 41 00 00.
export const IDENTITY_QUERY = Uint8Array.of(HEADER1, HEADER2, ...DEVICE_ID, 0, 0);

export function isValidFrameMs(ms) {
  return Number.isInteger(ms) && ms >= MIN_FRAME_MS && ms <= MAX_FRAME_MS;
}

export function buildTransmitFrame(code24, frameMs, repetitions) {
  if (!Number.isInteger(code24) || code24 < 0 || code24 > 0xffffff) {
    throw new RangeError('Code must fit in 24 bits.');
  }
  if (!isValidFrameMs(frameMs)) {
    throw new RangeError(`Frame time must be between ${MIN_FRAME_MS} and ${MAX_FRAME_MS} ms.`);
  }
  if (!Number.isInteger(repetitions) || repetitions < 1 || repetitions > MAX_REPETITIONS) {
    throw new RangeError(`Repetitions must be between 1 and ${MAX_REPETITIONS}.`);
  }
  return Uint8Array.of(HEADER1, HEADER2,
    (code24 >> 16) & 0xff, (code24 >> 8) & 0xff, code24 & 0xff,
    frameMs, repetitions);
}

// Accepts "ABCDEF", "AB CD EF", "0xABCDEF", "AB-CD-EF". Returns null if invalid.
export function parseCode24(text) {
  if (typeof text !== 'string') return null;
  let s = text.trim();
  if (/^0x/i.test(s)) s = s.slice(2);
  s = s.replace(/[\s\-:_]/g, '');
  if (!/^[0-9a-fA-F]{6}$/.test(s)) return null;
  return parseInt(s, 16);
}

export function formatCode24(code24, separator = ' ') {
  const hex = code24.toString(16).toUpperCase().padStart(6, '0');
  return [hex.slice(0, 2), hex.slice(2, 4), hex.slice(4, 6)].join(separator);
}

export function formatBits24(code24) {
  const bits = code24.toString(2).padStart(24, '0');
  return `${bits.slice(0, 8)} ${bits.slice(8, 16)} ${bits.slice(16, 24)}`;
}

export function formatBytes(bytes) {
  return Array.from(bytes, (b) => b.toString(16).toUpperCase().padStart(2, '0')).join(' ');
}

export function frameMsFromMicroseconds(us) {
  return Math.floor((us + 500) / 1000);
}

// A quarter-frame leading sync plus the repeated frames.
export function estimateTransmitMs(frameMs, repetitions) {
  return frameMs * repetitions + Math.floor((frameMs + 3) / 4);
}

export function describeCapabilities(caps) {
  const names = [];
  if (caps & CAP_RF_RX_TX) names.push('RF receive/transmit');
  if (caps & CAP_TX_ACK) names.push('TX acknowledgement');
  if (caps & CAP_FREE_TIMING) names.push('frame time 10-100 ms');
  if (caps & CAP_RX_SESSION) names.push('RX only while connected');
  if (caps & CAP_USB_UPDATE) names.push('firmware update over USB');
  const unknown = caps & ~(CAP_RF_RX_TX | CAP_TX_ACK | CAP_FREE_TIMING | CAP_RX_SESSION | CAP_USB_UPDATE) & 0xff;
  if (unknown) names.push('unknown 0x' + unknown.toString(16).toUpperCase().padStart(2, '0'));
  return names.length ? names.join(', ') : 'none';
}

function readUInt32BE(b, offset) {
  return ((b[offset] << 24) >>> 0) + (b[offset + 1] << 16) + (b[offset + 2] << 8) + b[offset + 3];
}

// Decodes one 13-byte frame from the device into
// { kind: 'rf' | 'info' | 'ack', ... }.
export function parseReceiveFrame(frame) {
  if (!frame || frame.length !== RX_FRAME_LENGTH) {
    throw new RangeError('A version 1 receive frame must contain exactly 13 bytes.');
  }
  if (frame[0] !== HEADER1 || frame[1] !== HEADER2) {
    throw new RangeError('Receive frame header must be FF 55.');
  }
  const raw = Uint8Array.from(frame);
  const hasId = raw[2] === DEVICE_ID[0] && raw[3] === DEVICE_ID[1] && raw[4] === DEVICE_ID[2];

  if (hasId && raw[5] === DEVICE_ID[0] && raw[6] === DEVICE_ID[1] && raw[7] === DEVICE_ID[2]) {
    // FF 55 52 46 41 52 46 41 version 00 00 00 capabilities
    return { kind: 'info', protocolVersion: raw[8], capabilities: raw[12], raw };
  }
  if (hasId && raw[5] === TX_ACK_MARKER[0] && raw[6] === TX_ACK_MARKER[1]) {
    // FF 55 52 46 41 54 58 frame_ms reps Hi Mi Lo status
    return {
      kind: 'ack', frameMs: raw[7], repetitions: raw[8],
      code24: (raw[9] << 16) | (raw[10] << 8) | raw[11], status: raw[12], raw,
    };
  }
  return {
    kind: 'rf',
    code24: (raw[2] << 16) | (raw[3] << 8) | raw[4],
    frameUs: readUInt32BE(raw, 5),
    gapUs: readUInt32BE(raw, 9),
    raw,
  };
}

// Aligns the byte stream on FF 55 and then takes exactly 13 bytes.
export class FrameParser {
  constructor() {
    this.buffer = new Uint8Array(RX_FRAME_LENGTH);
    this.position = 0;
    this.discarded = 0;
  }

  push(bytes) {
    const reports = [];
    for (const value of bytes) {
      if (this.position === 0) {
        if (value === HEADER1) { this.buffer[0] = value; this.position = 1; } else { this.discarded++; }
        continue;
      }
      if (this.position === 1) {
        if (value === HEADER2) {
          this.buffer[1] = value; this.position = 2;
        } else if (value === HEADER1) {
          this.discarded++; // keep this FF as a new header start
        } else {
          this.discarded += 2; this.position = 0;
        }
        continue;
      }
      this.buffer[this.position++] = value;
      if (this.position === RX_FRAME_LENGTH) {
        this.position = 0;
        reports.push(parseReceiveFrame(this.buffer));
      }
    }
    return reports;
  }

  reset() {
    this.position = 0;
  }
}

// Passes an RF code only after it arrived `required` times in a row, each
// within two frame durations of the previous one. Noise decodes as one-off
// random codes; a real remote repeats its frame back to back.
export class RepeatFilter {
  constructor(required = 2) {
    this.required = required;
    this.lastCode = 0;
    this.run = 0;
    this.filtered = 0;
  }

  accept(report) {
    const continues = this.run > 0 && report.code24 === this.lastCode && report.gapUs <= 2 * report.frameUs;
    if (continues) {
      this.run++;
    } else {
      this.lastCode = report.code24;
      this.run = 1;
    }
    if (this.run >= this.required) return true;
    this.filtered++;
    return false;
  }

  reset() {
    this.run = 0;
    this.lastCode = 0;
    this.filtered = 0;
  }
}
