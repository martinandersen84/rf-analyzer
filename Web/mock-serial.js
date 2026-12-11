// Simulated RF Analyzer for trying the page without hardware: open
// index.html?mock. It answers the identity query and TX commands like
// firmware 1.4, sends receiver noise, and a remote press every few seconds.
import * as rf from './protocol.js';

function rxFrame(code24, frameUs, gapUs) {
  const b = new Uint8Array(13);
  b[0] = 0xff; b[1] = 0x55;
  b[2] = (code24 >> 16) & 0xff; b[3] = (code24 >> 8) & 0xff; b[4] = code24 & 0xff;
  const v = new DataView(b.buffer);
  v.setUint32(5, frameUs);
  v.setUint32(9, gapUs);
  return b;
}

export class MockPort {
  constructor() {
    this.readable = null;
    this.writable = null;
    this.timers = [];
    this.lastFrameAt = performance.now();
    this.transmitting = false;
    this.pressing = false;   // a strong signal hides receiver noise
    this.sessionUntil = 0;   // firmware 1.4: receives only while the host talks
  }

  getInfo() { return { usbVendorId: 0x1a86, usbProductId: 0x7523 }; }

  async open() {
    this.readable = new ReadableStream({
      start: (controller) => { this.controller = controller; },
      cancel: () => { this.controller = null; },
    });
    const parser = { buf: [] };
    this.writable = new WritableStream({ write: (chunk) => this.onHostBytes(chunk, parser) });
    this.every(350, () => this.noise());
    // Alternates a fixed-code and a learning-code remote.
    let learning = false;
    this.every(4000, () => {
      this.press(learning ? 0x1813ee : 0x00cbee, learning ? 41000 : 59000, 8);
      learning = !learning;
    });
  }

  async close() {
    this.timers.forEach(clearInterval);
    this.timers = [];
    this.readable = null;
    this.writable = null;
  }

  every(ms, fn) { this.timers.push(setInterval(fn, ms)); }

  emit(bytes) {
    // Deliver in two pieces, as a real serial port often does.
    if (!this.controller) return;
    const cut = 1 + Math.floor(Math.random() * (bytes.length - 1));
    this.controller.enqueue(bytes.slice(0, cut));
    this.controller.enqueue(bytes.slice(cut));
  }

  rfFrame(code24, frameUs) {
    const now = performance.now();
    if (now > this.sessionUntil) return;
    const gapUs = Math.max(0, Math.round((now - this.lastFrameAt) * 1000) - frameUs);
    this.lastFrameAt = now;
    this.emit(rxFrame(code24, frameUs, gapUs));
  }

  noise() {
    if (this.transmitting || this.pressing || Math.random() < 0.4) return;
    this.rfFrame(Math.floor(Math.random() * 0x1000000), 12000 + Math.floor(Math.random() * 40000));
  }

  press(code24, frameUs, count) {
    if (this.transmitting) return;
    this.pressing = true;
    setTimeout(() => { this.pressing = false; }, count * frameUs / 1000 + 50);
    for (let i = 0; i < count; i++) {
      setTimeout(() => this.rfFrame(code24, frameUs + Math.floor(Math.random() * 300)), i * frameUs / 1000);
    }
  }

  onHostBytes(chunk, parser) {
    for (const byte of chunk) {
      parser.buf.push(byte);
      if (parser.buf.length === 1 && byte !== rf.HEADER1) parser.buf = [];
      if (parser.buf.length === 2 && byte !== rf.HEADER2) parser.buf = [];
      if (parser.buf.length === rf.TX_FRAME_LENGTH) {
        this.onCommand(parser.buf);
        parser.buf = [];
      }
    }
  }

  onCommand(c) {
    const [, , hi, mi, lo, ms, reps] = c;
    this.sessionUntil = performance.now() + rf.SESSION_TIMEOUT_MS;
    if (hi === 0x52 && mi === 0x46 && lo === 0x41 && ms === 0 && reps === 0) {
      this.emit(Uint8Array.of(0xff, 0x55, 0x52, 0x46, 0x41, 0x52, 0x46, 0x41, 1, 0, 0, 0, 0x0f));
      return;
    }
    const ack = (status) => Uint8Array.of(0xff, 0x55, 0x52, 0x46, 0x41, 0x54, 0x58, ms, reps, hi, mi, lo, status);
    if (reps === 0 || !rf.isValidFrameMs(ms)) {
      this.emit(ack(rf.TX_STATUS_REJECTED));
      return;
    }
    this.transmitting = true;
    setTimeout(() => {
      this.transmitting = false;
      this.emit(ack(rf.TX_STATUS_OK));
    }, rf.estimateTransmitMs(ms, reps));
  }
}
