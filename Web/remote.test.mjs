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
  assert.deepEqual(d.buttonPairs.slice(0, 4), ['1', '0', '0', '0']);
  // One bit per button: several can be pressed at once.
  assert.deepEqual(r.decodeCode(0x3013ee, 4).buttons.slice(0, 4), ['high', 'high', 'low', 'low']);
  // The sender can say it is a learning code even without a 01 pair.
  assert.equal(r.decodeCode(0x2aaaaa, 4).learning, false);
  assert.equal(r.decodeCode(0x2aaaaa, 4, false, true).learning, true);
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

// Builds a code the way the Send panel does: address pins, then buttons.
function build(opts, address, buttons) {
  let code = 0;
  address.forEach((pair, i) => { code = r.setPinPair(code, i + 1, pair); });
  buttons.forEach((state, i) => { if (state !== 'low') code = r.setButtonState(code, i, state, opts); });
  return code;
}

test('send codes match the Windows Visual Send panel', () => {
  const floating = (n) => Array(n).fill(r.PAIR_FLOAT);
  assert.equal(build({ channels: 4 }, floating(8), []), 0x00aaaa);
  assert.equal(build({ channels: 4, learning: true }, floating(10), ['high']), 0x1aaaaa);
  assert.equal(build({ channels: 8 }, floating(8), ['low', 'low', 'high']), 0x3caaaa);
  assert.equal(build({ channels: 8, inverted8: true }, floating(8), ['low', 'low', 'high']), 0x0faaaa);
  assert.equal(build({ channels: 6 }, floating(6), ['low', 'low', 'low', 'low', 'high', 'float']), 0x00eaaa);
  // 8 channels: one button at a time, and releasing it leaves none.
  let code = r.setButtonState(0x3caaaa, 5, 'high', { channels: 8 });
  assert.equal(code, 0x0faaaa);
  assert.equal(r.setButtonState(code, 5, 'low', { channels: 8 }), 0x00aaaa);
});

test('click cycles', () => {
  assert.deepEqual(['low', 'high', 'float'].map((s) => r.nextButtonState(s, { channels: 4 })), ['high', 'float', 'low']);
  assert.equal(r.nextButtonState('high', { channels: 8 }), 'low');
  assert.equal(r.nextButtonState('low', { channels: 4, learning: true }), 'high');
  assert.deepEqual([3, 2, 0].map((p) => r.nextPinPair(p, false)), [2, 0, 3]);
  assert.deepEqual([0, 1].map((p) => r.nextPinPair(p, true)), [1, 3]);
  assert.deepEqual([0, 1, 2, 3].map(r.invertPair), [3, 1, 2, 0]);
});

test('send and receive agree', () => {
  const address = [3, 0, 2, 3, 0, 2, 3, 0];
  const buttons = ['high', 'float', 'low', 'high', 'float', 'high'];
  for (const channels of [4, 6]) {
    const d = r.decodeCode(build({ channels }, address.slice(0, channels === 6 ? 6 : 8), buttons.slice(0, channels)), channels);
    assert.deepEqual(d.buttons.slice(0, d.buttonCount), buttons.slice(0, d.buttonCount));
    assert.deepEqual(d.pins, address.slice(0, d.pins.length));
  }
  const learnAddress = [3, 0, 1, 2, 3, 0, 1, 2, 3, 1];
  const d = r.decodeCode(build({ channels: 4, learning: true }, learnAddress, ['low', 'low', 'high', 'high']), 4);
  assert.equal(d.learning, true);
  assert.deepEqual(d.pins, learnAddress);
  assert.deepEqual(d.buttons.slice(0, 4), ['low', 'low', 'high', 'high']);
});

test('bit frame as sent on air', () => {
  const { path, bits } = r.waveform(0x000001);
  assert.deepEqual(bits, [1, ...Array(23).fill(0)]);
  // Bit 0 is a one: 3 units high (5 px each), 1 low; the next is a zero.
  assert.ok(path.startsWith('M0 48 V8 H15 V48 H20 V8 H25 V48 H40'));
  assert.ok(path.endsWith('V8 H485 V48 H640'), 'the sync closes the 640 px frame');
  const widths = (code, ch) => r.frameRegions(r.decodeCode(code, ch)).map((x) => x.width);
  assert.deepEqual(widths(0x00cbee, 4), [50, 25, 25]);
  assert.deepEqual(widths(0x00cbee, 6), [37.5, 37.5, 25]);
  assert.deepEqual(widths(0x1813ee, 4), [62.5, 12.5, 25]);
});

test('send timing: each frame has its sync, plus one lead-in sync', () => {
  const t = r.describeTxTiming(16, 10);
  assert.equal(t.bit, '500 µs');
  assert.equal(t.sync, '4 ms');
  assert.equal(t.total, '164 ms');
  assert.equal(r.describeTxTiming(59, 3).total, '191.75 ms');
});

test('a held press keeps its shortest frame', () => {
  const first = { frameUs: 59230, gapUs: 60 };
  assert.deepEqual(r.pressTiming(null, first), first);
  // A lost frame makes the next one measure two: the press keeps 59.23 ms.
  assert.deepEqual(r.pressTiming(first, { frameUs: 117320, gapUs: 70 }), first);
  assert.deepEqual(r.pressTiming({ frameUs: 117320, gapUs: 70 }, first), first);
});

test('Auto: channels and family from the codes of one remote', () => {
  // A real 6-channel remote: D0..D3 on the top byte, D4 and D5 on bits 12-15.
  const sixChannel = [0xc00bee, 0x300bee, 0x0c0bee, 0x030bee, 0x003bee, 0x00cbee];
  const pick = (code, history) => {
    const a = r.detectRemote(code, history);
    return [a.channels, a.learning, a.confidence, a.family.name];
  };
  assert.deepEqual(pick(0xc00bee, []), [4, false, 'guess', 'PT2262-type']);
  assert.deepEqual(pick(0x00cbee, []), [6, false, 'guess', 'PT2262-type']);
  assert.deepEqual(pick(0xc00bee, [0x300bee]), [4, false, 'likely', 'PT2262-type']);
  assert.deepEqual(pick(0xc00bee, sixChannel), [6, false, 'sure', 'PT2262-type']);
  assert.equal(r.detectRemote(0xc00bee, sixChannel).buttonsSeen, 6);
  // Codes of another remote (other address) do not count.
  assert.deepEqual(pick(0xc0aaaa, sixChannel), [4, false, 'guess', 'PT2262-type']);
  // 8 channels: 3F, 3C, 33 or 0F on the button byte.
  assert.deepEqual(pick(0x3faaaa, []), [8, false, 'sure', 'PT2262-type']);
  assert.deepEqual(pick(0xc0aaaa, [0x3caaaa]), [8, false, 'sure', 'PT2262-type']);
  // Learning: a 01 pair in this code or in another button of the same remote.
  assert.deepEqual(pick(0x1813ee, []), [4, true, 'sure', 'EV1527-type']);
  assert.equal(r.isLearningCode(0x2aaaaa), false);
  assert.deepEqual(pick(0x2aaaaa, [0x1aaaaa]), [4, true, 'sure', 'EV1527-type']);
});
