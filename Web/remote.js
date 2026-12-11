// Remote-control code decoding and building, the same rules as the Windows
// application (Software/frmMain.vb: DecodeData, grpAddr_Paint, GetVisualValue).
//
// A code is 24 bits (Hi Mi Lo). Fixed-code remotes (PT2262 family) send
// trinary digits as bit pairs: HIGH 11, FLOAT 10, LOW 00. Learning-code
// remotes (EV1527) use 20 address bits + 4 button bits; the pair 01 only
// appears in learning codes, which is how they are told apart.

export const PAIR_LOW = 0b00;
export const PAIR_LEARNING_FLOAT = 0b01;
export const PAIR_FLOAT = 0b10;
export const PAIR_HIGH = 0b11;

// Rows are D0..D7; column 0 normal order, column 1 inverted (8CH Inv).
const EIGHT_CHANNEL_TABLE = [
  [0xc0, 0x03], [0x3f, 0x0c], [0x3c, 0x0f], [0x33, 0x30],
  [0x30, 0x33], [0x0f, 0x3c], [0x0c, 0x3f], [0x03, 0xc0],
];

export function encode8ChannelButton(index, inverted) {
  return EIGHT_CHANNEL_TABLE[index][inverted ? 1 : 0];
}

export function decode8ChannelButton(value, inverted) {
  return EIGHT_CHANNEL_TABLE.findIndex((row) => row[inverted ? 1 : 0] === value);
}

const bytesOf = (code24) => [(code24 >> 16) & 0xff, (code24 >> 8) & 0xff, code24 & 0xff];
const bin = (value, width) => value.toString(2).padStart(width, '0');
const hex = (value, width) => value.toString(16).toUpperCase().padStart(width, '0');

export function isLearningCode(code24) {
  for (const byte of bytesOf(code24)) {
    for (let shift = 0; shift <= 6; shift += 2) {
      if (((byte >> shift) & 3) === PAIR_LEARNING_FLOAT) return true;
    }
  }
  return false;
}

// Button indicator from a fixed-code bit pair: green when HIGH, gray when FLOAT.
function pairState(pair) {
  if (pair === PAIR_HIGH) return 'high';
  if (pair === PAIR_FLOAT) return 'float';
  return 'low';
}

/**
 * Splits a received code into what the Windows Data, Buttons and Address
 * panels show. channels: 4, 6 or 8; a learning code always reads as 4.
 */
export function decodeCode(code24, channels, inverted8 = false) {
  const [hi, mi, lo] = bytesOf(code24);
  const learning = isLearningCode(code24);
  const mode = learning ? 4 : channels;
  const buttons = Array(8).fill('low');
  let order, pattern, description, buttonBits, addressBits, addressHi = 0, addressMi = mi;

  if (learning) {
    order = '  |Btn |       Address       |';
    pattern = 'D3 ~ D0 / A19 ~ A0 <- LSB sent first';
    description = '(4 bits buttons / 20 bits address)';
    const value = hi >> 4;
    buttonBits = `0b ${bin(value, 4)} (0x ${hex(value, 1)})`;
    const single = [1, 2, 4, 8].indexOf(value);
    if (single >= 0) buttons[single] = 'high';
    addressHi = hi & 15;
    addressBits = `0b ${bin(addressHi, 4)} ${bin(mi, 8)} ${bin(lo, 8)} (0x ${hex(addressHi, 1)} ${hex(mi, 2)} ${hex(lo, 2)})`;
  } else {
    if (mode === 6) {
      order = '  |     Btn     |  Address   |';
      pattern = 'D0 ~ D5 / A5 ~ A0 <- LSB sent first';
      description = '(12 bits buttons / 12 bits address)';
    } else {
      order = '  |  Btn   |     Address     |';
      pattern = mode === 8 ? 'Data / A7 ~ A0 <- LSB sent first' : 'D0 ~ D3 / A7 ~ A0 <- LSB sent first';
      description = '(8 bits buttons / 16 bits address)';
    }

    if (mode === 8) {
      buttonBits = `0b ${bin(hi, 8)} (0x ${hex(hi, 2)})`;
      const index = decode8ChannelButton(hi, inverted8);
      if (index >= 0) buttons[index] = 'high';
    } else {
      // D0 is the top pair of the high byte, D3 the bottom one.
      for (let d = 0; d < 4; d++) buttons[d] = pairState((hi >> (6 - 2 * d)) & 3);
      if (mode === 6) {
        const low4 = mi >> 4;
        buttons[4] = pairState((low4 >> 2) & 3);
        buttons[5] = pairState(low4 & 3);
        buttonBits = `0b ${bin(hi, 8)} ${bin(low4, 4)} (0x ${hex(hi, 2)} ${hex(low4, 1)})`;
      } else {
        buttonBits = `0b ${bin(hi, 8)} (0x ${hex(hi, 2)})`;
      }
    }

    if (mode === 6) {
      addressMi = mi & 15;
      addressBits = `0b ${bin(addressMi, 4)} ${bin(lo, 8)} (0x ${hex(addressMi, 1)} ${hex(lo, 2)})`;
    } else {
      addressBits = `0b ${bin(mi, 8)} ${bin(lo, 8)} (0x ${hex(mi, 2)} ${hex(lo, 2)})`;
    }
  }

  // Address pins A1.. as bit pairs, A1 = the lowest pair of the low byte.
  const pinCount = learning ? 10 : mode === 6 ? 6 : 8;
  const pins = [];
  for (let i = 0; i < pinCount; i++) {
    const source = i < 4 ? lo : i < 8 ? addressMi : addressHi;
    pins.push((source >> (2 * (i % 4))) & 3);
  }

  return {
    learning,
    mode,
    codeType: learning ? 'Learning' : 'Fixed',
    description,
    order,
    pattern,
    bits: `0b ${bin(hi, 8)} ${bin(mi, 8)} ${bin(lo, 8)} (0x ${hex(hi, 2)} ${hex(mi, 2)} ${hex(lo, 2)})`,
    buttonBits,
    addressBits,
    buttons,          // 'high' | 'float' | 'low' for D0..D7
    buttonCount: mode === 4 ? 4 : mode,
    pins,             // bit pair per address pin
  };
}

/** Address pins in drawing order, after Invert pins and Invert H/L. */
export function pinsForDrawing(pins, invertPins, invertHL) {
  const ordered = pins.map((pair, index) => ({ number: index + 1, pair }));
  if (invertPins) ordered.reverse();
  if (invertHL) {
    for (const pin of ordered) {
      if (pin.pair === PAIR_LOW) pin.pair = PAIR_HIGH;
      else if (pin.pair === PAIR_HIGH) pin.pair = PAIR_LOW;
    }
  }
  return ordered;
}

/** The Timing panel values. */
export function describeTiming(frameUs, gapUs, learning) {
  const n2 = (v) => v.toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  const n0 = (v) => Math.round(v).toLocaleString('en-US');
  const gapMs = gapUs / 1000;
  return {
    total: `${n2(frameUs / 1000)} ms`,
    bit: `${n0(frameUs / 32)} µs`,
    sync: `${n2(frameUs / 32 * 8 / 1000)} ms`,
    gap: gapMs < 1000 ? `${n2(gapMs)} ms` : `${n2(gapMs / 1000)} s`,
    osc: learning ? `${n0(frameUs / 4096)} µs` : `${n0(frameUs / 16384)} or ${n0(frameUs / 512)} µs`,
  };
}

/**
 * Builds the code of the Visual Send panel.
 * address: bit pair for pins A1..A10 (A9, A10 used only for learning codes).
 * buttons: D0..D7 as 'high' | 'float' | 'low'.
 */
export function buildVisualCode({ channels, inverted8 = false, learning = false, address, buttons }) {
  const pair = (state) => (state === 'high' ? PAIR_HIGH : state === 'float' ? PAIR_FLOAT : PAIR_LOW);
  let hi = 0, mi = 0, lo = 0;

  for (let i = 0; i < 4; i++) lo |= (address[i] & 3) << (2 * i);
  mi |= (address[4] & 3) | ((address[5] & 3) << 2);
  if (channels === 6 && !learning) {
    mi |= (pair(buttons[4]) << 6) | (pair(buttons[5]) << 4);
  } else {
    mi |= ((address[6] & 3) << 4) | ((address[7] & 3) << 6);
  }

  if (learning) {
    hi = (address[8] & 3) | ((address[9] & 3) << 2);
    const bits = [0, 1, 2, 3].reduce((acc, d) => acc | (buttons[d] === 'high' ? 1 << d : 0), 0);
    hi |= bits << 4;
  } else if (channels === 8) {
    const selected = buttons.findIndex((state) => state === 'high');
    hi = selected >= 0 ? encode8ChannelButton(selected, inverted8) : 0;
  } else {
    hi = (pair(buttons[0]) << 6) | (pair(buttons[1]) << 4) | (pair(buttons[2]) << 2) | pair(buttons[3]);
  }
  return (hi << 16) | (mi << 8) | lo;
}
