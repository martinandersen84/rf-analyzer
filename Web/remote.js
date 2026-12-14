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
export function decodeCode(code24, channels, inverted8 = false, forceLearning = undefined) {
  const [hi, mi, lo] = bytesOf(code24);
  // The sender says whether its code is a learning one; a received code is
  // recognised by its 01 pairs.
  const learning = forceLearning ?? isLearningCode(code24);
  const mode = learning ? 4 : channels;
  const buttons = Array(8).fill('low');
  const buttonPairs = Array(8).fill('');   // the bits of each button, as sent
  let order, pattern, description, buttonBits, addressBits, addressHi = 0, addressMi = mi;

  if (learning) {
    order = '  |Btn |       Address       |';
    pattern = 'D3 ~ D0 / A19 ~ A0 <- LSB sent first';
    description = '(4 bits buttons / 20 bits address)';
    const value = hi >> 4;
    buttonBits = `0b ${bin(value, 4)} (0x ${hex(value, 1)})`;
    // One bit per button: several can be pressed at once.
    for (let d = 0; d < 4; d++) {
      buttons[d] = (value >> d) & 1 ? 'high' : 'low';
      buttonPairs[d] = String((value >> d) & 1);
    }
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
      for (let d = 0; d < 4; d++) {
        const pair = (hi >> (6 - 2 * d)) & 3;
        buttons[d] = pairState(pair);
        buttonPairs[d] = bin(pair, 2);
      }
      if (mode === 6) {
        const low4 = mi >> 4;
        buttons[4] = pairState((low4 >> 2) & 3);
        buttons[5] = pairState(low4 & 3);
        buttonPairs[4] = bin((low4 >> 2) & 3, 2);
        buttonPairs[5] = bin(low4 & 3, 2);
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
    buttonPairs,      // bits of each button ('' for 8 channels, which use a table)
    dataByte: hi,     // 8 channels: the table value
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

// ---- Auto mode: what kind of remote sent a code --------------------------

// 8-channel remotes put a value of EIGHT_CHANNEL_TABLE on the button byte.
// These ones a 4-channel remote would only give with two or three buttons at
// once. The normal and inverted orders use the same values, so the signal
// cannot tell them apart.
const EIGHT_CHANNEL_ONLY = new Set([0x3f, 0x3c, 0x33, 0x0f]);
// Pins 1-6 are address in every layout, so codes of one remote share them.
const SHARED_ADDRESS_MASK = 0x000fff;
const LEARNING_ADDRESS_MASK = 0x0fffff;

export const FAMILIES = {
  fixed: {
    name: 'PT2262-type',
    detail: 'Fixed trinary code: PT2260, PT2262, PT2264 and clones such as SC2262 or HX2262.',
  },
  learning: {
    name: 'EV1527-type',
    detail: 'Learning code, 20-bit address and 4 button bits: EV1527, PT2240, HS1527 and similar.',
  },
};

/**
 * Guesses the remote that sent code24 from the code and from other codes
 * received before (history), comparing the codes of the same remote: its
 * address stays, and what changes between buttons are the data pins.
 * The exact chip cannot be told: compatible encoders send the same frame.
 *
 * Returns { channels, learning, family, buttonsSeen, confidence } where
 * confidence is 'sure', 'likely' (several buttons agree) or 'guess' (one button).
 */
export function detectRemote(code24, history = []) {
  const codes = [...new Set([code24, ...history])];
  const learningSiblings = codes.filter((c) => (c & LEARNING_ADDRESS_MASK) === (code24 & LEARNING_ADDRESS_MASK));
  if (learningSiblings.some(isLearningCode)) {
    return {
      channels: 4, learning: true, family: FAMILIES.learning,
      buttonsSeen: learningSiblings.length, confidence: 'sure',
    };
  }
  const siblings = codes.filter((c) => !isLearningCode(c) && (c & SHARED_ADDRESS_MASK) === (code24 & SHARED_ADDRESS_MASK));
  const result = (channels, confidence) => ({
    channels, learning: false, family: FAMILIES.fixed, buttonsSeen: siblings.length, confidence,
  });
  const buttonBytes = siblings.map((c) => c >> 16);
  const changed = siblings.reduce((bits, c) => bits | (c ^ code24), 0);
  if (buttonBytes.some((b) => EIGHT_CHANNEL_ONLY.has(b))) return result(8, 'sure');
  if (changed & 0x00f000) return result(6, 'sure');
  if (siblings.length > 1) {
    // Several buttons, all on the top byte with one pair each (C0, 30, 0C, 03):
    // a 4-channel remote, or an 8-channel one that has not shown its other values yet.
    return result(4, 'likely');
  }
  // One button only: no button on the top byte and one on pins D4/D5 means 6 channels.
  const d4d5 = (code24 >> 12) & 0xf;
  if ((code24 >> 16) === 0 && (d4d5 === 0xc || d4d5 === 0x3)) return result(6, 'guess');
  return result(4, 'guess');
}

/**
 * Frame time of a press held over several frames: the shortest one. When a
 * frame is lost on air the next one measures two frames (and its sync), so
 * the latest frame is not a safe value to show, send or save.
 */
export function pressTiming(previous, report) {
  return previous && previous.frameUs <= report.frameUs
    ? { frameUs: previous.frameUs, gapUs: previous.gapUs }
    : { frameUs: report.frameUs, gapUs: report.gapUs };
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

export const invertPair = (pair) => (pair === PAIR_LOW ? PAIR_HIGH : pair === PAIR_HIGH ? PAIR_LOW : pair);

// Bit position of address pin 1..10 (pins 9 and 10 exist only in learning codes).
const pinShift = (pin) => (pin <= 8 ? 2 * (pin - 1) : 16 + 2 * (pin - 9));

/** Sets address pin 1..10 to a bit pair. */
export function setPinPair(code24, pin, pair) {
  const shift = pinShift(pin);
  return ((code24 & ~(3 << shift)) | ((pair & 3) << shift)) & 0xffffff;
}

/**
 * Sets button D0..D7 to 'high' | 'float' | 'low', as the Windows Visual Send
 * panel encodes it. 8 channels: one button at a time from the table ('low'
 * on the pressed one leaves no button). Learning: one bit per button.
 */
export function setButtonState(code24, index, state, { channels, inverted8 = false, learning = false }) {
  const pair = state === 'high' ? PAIR_HIGH : state === 'float' ? PAIR_FLOAT : PAIR_LOW;
  if (learning) {
    const bit = 1 << (20 + index);
    return state === 'high' ? code24 | bit : code24 & ~bit;
  }
  if (channels === 8) {
    const hi = state === 'high' ? encode8ChannelButton(index, inverted8) : 0;
    return ((hi << 16) | (code24 & 0xffff)) >>> 0;
  }
  // D0..D3: pairs of the high byte from the top; 6 channels: D4, D5 at the top of the middle byte.
  const shift = index < 4 ? 22 - 2 * index : index === 4 ? 14 : 12;
  return ((code24 & ~(3 << shift)) | (pair << shift)) & 0xffffff;
}

/** Next state of a send button when clicked: not pressed, pressed, floating. */
export function nextButtonState(state, { channels, learning = false }) {
  if (learning || channels === 8) return state === 'high' ? 'low' : 'high';
  return { low: 'high', high: 'float', float: 'low' }[state];
}

/** Next pair of an address pin when clicked: H, F, L (and learning float). */
export function nextPinPair(pair, learning) {
  return { [PAIR_HIGH]: PAIR_FLOAT, [PAIR_FLOAT]: PAIR_LOW, [PAIR_LOW]: learning ? PAIR_LEARNING_FLOAT : PAIR_HIGH, [PAIR_LEARNING_FLOAT]: PAIR_HIGH }[pair];
}

// A frame is 128 units: 24 bits of 4 units (0 = 1 high + 3 low, 1 = 3 high +
// 1 low), sent from bit 0, then the sync (1 high + 31 low). Same as the
// rf_library's RF_TX_Send().
export const WAVE_WIDTH = 640;
export const WAVE_HIGH_Y = 8;
export const WAVE_LOW_Y = 48;

/** SVG path of one frame as sent on air, and its bits in the same order. */
export function waveform(code24) {
  const unit = WAVE_WIDTH / 128;
  const bits = [];
  let x = 0;
  let path = `M0 ${WAVE_LOW_Y}`;
  const pulse = (high, total) => {
    path += ` V${WAVE_HIGH_Y} H${x + high * unit} V${WAVE_LOW_Y} H${x + total * unit}`;
    x += total * unit;
  };
  for (let i = 0; i < 24; i++) {
    const bit = (code24 >> i) & 1;
    bits.push(bit);
    pulse(bit ? 3 : 1, 4);
  }
  pulse(1, 32);
  return { path, bits };
}

/** The parts of a frame in the order they are sent, with their share of its time. */
export function frameRegions(decoded) {
  const share = (bits) => (bits * 4 * 100) / 128;
  let parts;
  if (decoded.learning) {
    parts = [['address', 20, 'Address · pin 1 → 10'], ['buttons', 4, 'D0 → D3']];
  } else if (decoded.mode === 6) {
    parts = [['address', 12, 'Address · pin 1 → 6'], ['buttons', 12, 'Buttons D5 → D0']];
  } else if (decoded.mode === 8) {
    parts = [['address', 16, 'Address · pin 1 → 8'], ['buttons', 8, 'Data']];
  } else {
    parts = [['address', 16, 'Address · pin 1 → 8'], ['buttons', 8, 'Buttons D3 → D0']];
  }
  return parts.map(([kind, bits, label]) => ({ kind, label, width: share(bits) }))
    .concat([{ kind: 'sync', label: 'Sync', width: 25 }]);
}

/** Timing of a send: each frame carries its own sync, plus one lead-in sync. */
export function describeTxTiming(frameMs, repetitions) {
  const leadIn = frameMs / 4;
  const total = leadIn + frameMs * repetitions;
  const n = (v, d) => v.toLocaleString('en-US', { maximumFractionDigits: d });
  return {
    bit: `${n((frameMs * 1000) / 32, 0)} µs`,
    sync: `${n(frameMs / 4, 2)} ms`,
    total: `${n(total, 2)} ms`,
    totalLabel: `${repetitions} × ${frameMs} ms + lead-in sync`,
    totalMs: total,
  };
}
