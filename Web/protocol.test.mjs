// Run with: node --test Web/protocol.test.mjs
// Same vectors as Software/Tests/Program.vb.
import test from 'node:test';
import assert from 'node:assert/strict';
import * as p from './protocol.js';

function rxFrame(code24, frameUs, gapUs) {
  const b = new Uint8Array(13);
  b[0] = 0xff; b[1] = 0x55;
  b[2] = (code24 >> 16) & 0xff; b[3] = (code24 >> 8) & 0xff; b[4] = code24 & 0xff;
  new DataView(b.buffer).setUint32(5, frameUs);
  new DataView(b.buffer).setUint32(9, gapUs);
  return b;
}

const concat = (...parts) => Uint8Array.from(parts.flatMap((x) => Array.from(x)));

test('TX golden vector', () => {
  assert.deepEqual(Array.from(p.buildTransmitFrame(0x123456, 32, 10)), [0xff, 0x55, 0x12, 0x34, 0x56, 0x20, 0x0a]);
  assert.throws(() => p.buildTransmitFrame(0x123456, 9, 10), RangeError);
  assert.throws(() => p.buildTransmitFrame(0x123456, 101, 10), RangeError);
  assert.throws(() => p.buildTransmitFrame(0x123456, 32, 0), RangeError);
  assert.throws(() => p.buildTransmitFrame(0x123456, 32, 256), RangeError);
  assert.throws(() => p.buildTransmitFrame(0x1000000, 32, 10), RangeError);
  assert.deepEqual(Array.from(p.IDENTITY_QUERY), [0xff, 0x55, 0x52, 0x46, 0x41, 0, 0]);
});

test('code parsing and formatting', () => {
  assert.equal(p.parseCode24('0xAB CD-EF'), 0xabcdef);
  assert.equal(p.parseCode24('00:01:23'), 0x123);
  assert.equal(p.parseCode24('12_34_56'), 0x123456);
  assert.equal(p.parseCode24('12345'), null);
  assert.equal(p.parseCode24('GG0000'), null);
  assert.equal(p.formatCode24(0xabcdef), 'AB CD EF');
  assert.equal(p.formatCode24(0xabcdef, ''), 'ABCDEF');
  assert.equal(p.formatBits24(0x00cbee), '00000000 11001011 11101110');
});

test('RX golden vector, including the top bit of 32-bit fields', () => {
  const r = p.parseReceiveFrame(rxFrame(0xaabbcc, 0x10203, 0x80000000));
  assert.equal(r.kind, 'rf');
  assert.equal(r.code24, 0xaabbcc);
  assert.equal(r.frameUs, 0x10203);
  assert.equal(r.gapUs, 0x80000000);
  assert.equal(p.parseReceiveFrame(rxFrame(0, 0xffffffff, 0)).frameUs, 0xffffffff);
});

test('parser: fragments, noise, FF 55 inside a frame', () => {
  const stream = concat([0x11, 0xff], rxFrame(0xff5501, 0x1020304, 0x5060708), rxFrame(0xabcdef, 0xffffffff, 0x80000000));
  const parser = new p.FrameParser();
  const reports = [];
  const sizes = [1, 2, 5, 3, 11, 4, 7, 9];
  for (let offset = 0, i = 0; offset < stream.length; i++) {
    const n = Math.min(sizes[i % sizes.length], stream.length - offset);
    reports.push(...parser.push(stream.subarray(offset, offset + n)));
    offset += n;
  }
  assert.deepEqual(reports.map((r) => r.code24), [0xff5501, 0xabcdef]);
  assert.equal(parser.discarded, 2);

  const bad = rxFrame(0, 0, 0); bad[0] = 0;
  const p2 = new p.FrameParser();
  assert.deepEqual(p2.push(concat(bad, rxFrame(0xabcdef, 1, 1))).map((r) => r.code24), [0xabcdef]);
  assert.equal(p2.discarded, 13);
});

test('device info and TX ack frames', () => {
  const info = p.parseReceiveFrame([0xff, 0x55, 0x52, 0x46, 0x41, 0x52, 0x46, 0x41, 1, 0, 0, 0, 7]);
  assert.equal(info.kind, 'info');
  assert.equal(info.protocolVersion, 1);
  assert.equal(p.describeCapabilities(info.capabilities), 'RF receive/transmit, TX acknowledgement, frame time 10-100 ms');

  const ack = p.parseReceiveFrame([0xff, 0x55, 0x52, 0x46, 0x41, 0x54, 0x58, 59, 10, 0x00, 0x3b, 0xee, 0]);
  assert.equal(ack.kind, 'ack');
  assert.equal(ack.code24, 0x3bee);
  assert.equal(ack.frameMs, 59);
  assert.equal(ack.repetitions, 10);
  assert.equal(ack.status, p.TX_STATUS_OK);

  assert.equal(p.parseReceiveFrame(rxFrame(0x524641, 59000, 0)).kind, 'rf');
  const kinds = new p.FrameParser().push(concat(info.raw, rxFrame(0x3bee, 59000, 0), ack.raw)).map((r) => r.kind);
  assert.deepEqual(kinds, ['info', 'rf', 'ack']);
});

test('repeat filter', () => {
  const rx = (code, gap) => p.parseReceiveFrame(rxFrame(code, 58800, gap));
  const f = new p.RepeatFilter(2);
  assert.equal(f.accept(rx(0x1813ee, 7417542)), false); // isolated noise
  assert.equal(f.accept(rx(0x0c0bee, 1873)), false);    // first frame waits
  assert.equal(f.accept(rx(0x0c0bee, 76)), true);       // confirmed
  assert.equal(f.accept(rx(0x0c0bee, 66)), true);       // held
  assert.equal(f.filtered, 2);
  assert.equal(f.accept(rx(0x0c0bee, 900000)), false);  // new press after a pause
  assert.equal(f.accept(rx(0x0c0bee, 70)), true);
  assert.equal(f.accept(rx(0x300bee, 2000000)), false);
  assert.equal(f.accept(rx(0x300bee, 58900)), true);    // one lost frame allowed
  assert.equal(f.accept(rx(0x030bee, 2000000)), false);
  assert.equal(f.accept(rx(0x003bee, 70)), false);
  assert.equal(f.accept(rx(0x030bee, 70)), false);      // interleaved codes break the run
  assert.equal(new p.RepeatFilter(1).accept(rx(0x123456, 9e6)), true);
});

test('timing helpers', () => {
  assert.equal(p.frameMsFromMicroseconds(59200), 59);
  assert.equal(p.frameMsFromMicroseconds(59500), 60);
  assert.equal(p.estimateTransmitMs(32, 10), 328);
  assert.equal(p.estimateTransmitMs(100, 255), 25525);
  assert.equal(p.estimateTransmitMs(10, 1), 13);
  assert.equal(p.describeCapabilities(0x0f), 'RF receive/transmit, TX acknowledgement, frame time 10-100 ms, RX only while connected');
  assert.equal(p.describeCapabilities(0x1f), 'RF receive/transmit, TX acknowledgement, frame time 10-100 ms, RX only while connected, firmware update over USB');
  assert.equal(p.describeCapabilities(0), 'none');
  assert.equal(p.describeCapabilities(0x81), 'RF receive/transmit, unknown 0x80');
});
