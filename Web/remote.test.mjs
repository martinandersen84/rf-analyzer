// Run with: node --test Web/protocol.test.mjs Web/remote.test.mjs
// Expected values follow Software/frmMain.vb (DecodeData, GetVisualValue).
import test from 'node:test';
import assert from 'node:assert/strict';
import * as r from './remote.js';

test('fixed 4-channel code: bits, buttons and address pins', () => {
  const d = r.decodeCode(0x00cbee, 4);
  assert.equal(d.learning, false);
  assert.equal(d.codeType, 'Fixed');
  assert.equal(d.description, '(8 bits buttons / 16 bits address)');
  assert.equal(d.pattern, 'D0 ~ D3 / A7 ~ A0 <- LSB sent first');
  assert.equal(d.bits, '0b 00000000 11001011 11101110 (0x 00 CB EE)');
  assert.equal(d.buttonBits, '0b 00000000 (0x 00)');
  assert.equal(d.addressBits, '0b 11001011 11101110 (0x CB EE)');
  assert.deepEqual(d.buttons.slice(0, 4), ['low', 'low', 'low', 'low']);
  assert.equal(d.buttonCount, 4);
  // A1 is the lowest pair of the low byte: EE = 11 10 11 10, CB = 11 00 10 11
  assert.deepEqual(d.pins, [2, 3, 2, 3, 3, 2, 0, 3]);

  // High byte 11 00 00 10: D0 pressed, D3 floating.
  assert.deepEqual(r.decodeCode(0xc20000, 4).buttons.slice(0, 4), ['high', 'low', 'low', 'float']);
});

test('fixed 6-channel code uses the top of the middle byte for D4 and D5', () => {
  const d = r.decodeCode(0x00f0aa, 6);
  assert.equal(d.description, '(12 bits buttons / 12 bits address)');
  assert.equal(d.order, '  |     Btn     |  Address   |');
  assert.equal(d.buttonBits, '0b 00000000 1111 (0x 00 F)');
  assert.deepEqual(d.buttons.slice(0, 6), ['low', 'low', 'low', 'low', 'high', 'high']);
  assert.equal(d.addressBits, '0b 0000 10101010 (0x 0 AA)');
  assert.deepEqual(d.pins, [2, 2, 2, 2, 0, 0]);
  assert.equal(d.buttonCount, 6);
});

test('8-channel code through the button table, normal and inverted', () => {
  assert.equal(r.decodeCode(0x3f0000, 8).buttons.indexOf('high'), 1);
  assert.equal(r.decodeCode(0x3f0000, 8, true).buttons.indexOf('high'), 6);
  assert.equal(r.decodeCode(0xaa0000, 8).buttons.indexOf('high'), -1); // not in the table
  assert.equal(r.decodeCode(0x3f0000, 8).pattern, 'Data / A7 ~ A0 <- LSB sent first');
  assert.equal(r.decodeCode(0x3f0000, 8).buttonCount, 8);
});

test('learning code: detected by a 01 pair, always 4 channels', () => {
  const d = r.decodeCode(0x1813ee, 8);
  assert.equal(d.learning, true);
  assert.equal(d.mode, 4);
  assert.equal(d.codeType, 'Learning');
  assert.equal(d.pattern, 'D3 ~ D0 / A19 ~ A0 <- LSB sent first');
  assert.equal(d.buttonBits, '0b 0001 (0x 1)');
  assert.deepEqual(d.buttons.slice(0, 4), ['high', 'low', 'low', 'low']);
  assert.equal(d.addressBits, '0b 1000 00010011 11101110 (0x 8 13 EE)');
  assert.deepEqual(d.pins, [2, 3, 2, 3, 3, 0, 1, 0, 0, 2]);
  // Several buttons at once is not a single learning button.
  assert.equal(r.decodeCode(0x3013ee, 4).buttons.indexOf('high'), -1);
});

test('address drawing: invert pins and invert H/L', () => {
  const pins = [0, 3, 2, 1];
  assert.deepEqual(r.pinsForDrawing(pins, false, false).map((p) => [p.number, p.pair]), [[1, 0], [2, 3], [3, 2], [4, 1]]);
  assert.deepEqual(r.pinsForDrawing(pins, true, true).map((p) => [p.number, p.pair]), [[4, 1], [3, 2], [2, 0], [1, 3]]);
  assert.deepEqual(pins, [0, 3, 2, 1], 'input is not modified');
});

test('timing panel', () => {
  assert.deepEqual(r.describeTiming(59200, 70, false), {
    total: '59.20 ms', bit: '1,850 µs', sync: '14.80 ms', gap: '0.07 ms', osc: '4 or 116 µs',
  });
  assert.equal(r.describeTiming(59200, 70, true).osc, '14 µs');
  assert.equal(r.describeTiming(59200, 2500000, false).gap, '2.50 s');
});

test('visual send codes', () => {
  const floating = Array(10).fill(r.PAIR_FLOAT);
  const none = Array(8).fill('low');
  assert.equal(r.buildVisualCode({ channels: 4, address: floating, buttons: none }), 0x00aaaa);

  const d0 = ['high', ...Array(7).fill('low')];
  assert.equal(r.buildVisualCode({ channels: 4, learning: true, address: floating, buttons: d0 }), 0x1aaaaa);

  const d2 = ['low', 'low', 'high', 'low', 'low', 'low', 'low', 'low'];
  assert.equal(r.buildVisualCode({ channels: 8, address: floating, buttons: d2 }), 0x3caaaa);
  assert.equal(r.buildVisualCode({ channels: 8, inverted8: true, address: floating, buttons: d2 }), 0x0faaaa);

  const six = ['low', 'low', 'low', 'low', 'high', 'float', 'low', 'low'];
  assert.equal(r.buildVisualCode({ channels: 6, address: floating, buttons: six }), 0x00eaaa);
});

test('visual send and receive agree', () => {
  const address = [3, 0, 2, 3, 0, 2, 3, 0, 0, 0];
  const buttons = ['high', 'float', 'low', 'high', 'float', 'high', 'low', 'low'];
  for (const channels of [4, 6]) {
    const code = r.buildVisualCode({ channels, address, buttons });
    const d = r.decodeCode(code, channels);
    assert.deepEqual(d.buttons.slice(0, d.buttonCount), buttons.slice(0, d.buttonCount));
    assert.deepEqual(d.pins, address.slice(0, d.pins.length));
  }
  const learnAddress = [3, 0, 1, 2, 3, 0, 1, 2, 3, 1];
  const code = r.buildVisualCode({ channels: 4, learning: true, address: learnAddress, buttons: ['low', 'low', 'high', 'low'] });
  const d = r.decodeCode(code, 4);
  assert.equal(d.learning, true);
  assert.deepEqual(d.pins, learnAddress);
  assert.equal(d.buttons.indexOf('high'), 2);
});
