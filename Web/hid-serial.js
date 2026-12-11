// WebHID transport for the native-USB analyzer built in HID mode (PIC16F1455,
// firmware build.ps1 -Hid): the page's Connect HID button. It looks like
// navigator.serial to app.js, so the rest of the page is the same as with a port.
//
// Each 64-byte HID report carries the same bytes as the serial port:
//   byte 0      number of useful bytes (0..63)
//   bytes 1..n  protocol bytes (7-byte commands to the analyzer, 13-byte frames
//               from it, up to 4 per report)

// PROVISIONAL: Microchip's custom-HID demo ID, like the firmware (usb_desc_hid.h).
export const HID_FILTER = { vendorId: 0x04d8, productId: 0x003f, usagePage: 0xff00 };
const REPORT_SIZE = 64;
const PAYLOAD_MAX = REPORT_SIZE - 1;

const matches = (d) => d.vendorId === HID_FILTER.vendorId && d.productId === HID_FILTER.productId &&
  d.collections.some((c) => c.usagePage === HID_FILTER.usagePage);

class HidPort {
  constructor(device) {
    this.device = device;
    this.readable = null;
    this.writable = null;
    this.controller = null;
    this.onReport = null;
    this.isHid = true;
  }

  getInfo() { return { usbVendorId: this.device.vendorId, usbProductId: this.device.productId }; }

  async open() {
    if (!this.device.opened) await this.device.open();
    this.readable = new ReadableStream({
      start: (controller) => {
        this.controller = controller;
        this.onReport = (e) => {
          const n = Math.min(e.data.getUint8(0), PAYLOAD_MAX);
          if (n > 0) controller.enqueue(new Uint8Array(e.data.buffer, e.data.byteOffset + 1, n).slice());
        };
        this.device.addEventListener('inputreport', this.onReport);
      },
      cancel: () => this.stopReading(),
    });
    this.writable = new WritableStream({
      write: async (chunk) => {
        for (let i = 0; i < chunk.length; i += PAYLOAD_MAX) {
          const part = chunk.subarray(i, i + PAYLOAD_MAX);
          const report = new Uint8Array(REPORT_SIZE);
          report[0] = part.length;
          report.set(part, 1);
          await this.device.sendReport(0, report);
        }
      },
    });
  }

  // Serial-only: nothing to do over HID.
  async setSignals() {}

  stopReading() {
    if (this.onReport) this.device.removeEventListener('inputreport', this.onReport);
    this.onReport = null;
    this.controller = null;
  }

  // The device went away: the page's read loop sees the same error as with a serial port.
  lost() {
    const c = this.controller;
    this.stopReading();
    try { c?.error(new DOMException('The analyzer was disconnected.', 'NetworkError')); } catch { /* already closed */ }
  }

  async close() {
    const c = this.controller;
    this.stopReading();
    try { c?.close(); } catch { /* already cancelled */ }
    this.readable = null;
    this.writable = null;
    if (this.device.opened) await this.device.close();
  }
}

class HidSerial {
  constructor() {
    this.ports = new Map();       // HIDDevice -> HidPort, so events and getPorts() give the same object
    this.listeners = { connect: [], disconnect: [] };
    navigator.hid.addEventListener('connect', (e) => {
      if (matches(e.device)) this.emit('connect', this.portFor(e.device));
    });
    navigator.hid.addEventListener('disconnect', (e) => {
      const port = this.ports.get(e.device);
      if (!port) return;
      port.lost();
      this.emit('disconnect', port);
    });
  }

  portFor(device) {
    let port = this.ports.get(device);
    if (!port) { port = new HidPort(device); this.ports.set(device, port); }
    return port;
  }

  // app.js reads e.target as the port, as with navigator.serial.
  emit(type, port) { for (const fn of this.listeners[type]) fn({ target: port }); }
  addEventListener(type, fn) { this.listeners[type]?.push(fn); }

  // The serial filters app.js passes do not apply: the HID filter is fixed.
  async requestPort() {
    const [device] = await navigator.hid.requestDevice({ filters: [HID_FILTER] });
    if (!device) throw new DOMException('No device selected.', 'NotFoundError');
    return this.portFor(device);
  }

  async getPorts() {
    return (await navigator.hid.getDevices()).filter(matches).map((d) => this.portFor(d));
  }
}

export const hidSerial = ('hid' in navigator) ? new HidSerial() : null;
