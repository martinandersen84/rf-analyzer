// Saved remotes, kept in the browser (localStorage) so they survive closing
// the tab, and exported or imported as JSON. Pure functions: every change
// returns a new list; app.js stores it.
//
// Shape: [{ id, name, items: [{ id, name, code24, frameMs, repetitions }] }]

export const STORAGE_KEY = 'rf-analyzer.saved-remotes.v1';
export const FILE_FORMAT = 'rf-analyzer-remotes';

let counter = 0;
const newId = () => `${Date.now().toString(36)}-${(counter++).toString(36)}-${Math.random().toString(36).slice(2, 6)}`;

const clampInt = (value, min, max, fallback) => {
  const n = Math.round(Number(value));
  return Number.isFinite(n) ? Math.min(max, Math.max(min, n)) : fallback;
};

function cleanItem(item) {
  const code24 = Number(item?.code24);
  if (!Number.isInteger(code24) || code24 < 0 || code24 > 0xffffff) return null;
  return {
    id: typeof item.id === 'string' && item.id ? item.id : newId(),
    name: String(item.name ?? '').trim().slice(0, 60) || 'Signal',
    code24,
    frameMs: clampInt(item.frameMs, 10, 100, 32),
    repetitions: clampInt(item.repetitions, 1, 255, 10),
  };
}

/** Keeps only well-formed remotes and signals; anything else is dropped. */
export function normalize(data) {
  const groups = Array.isArray(data) ? data : Array.isArray(data?.remotes) ? data.remotes : null;
  if (!groups) throw new Error('Not a list of saved remotes.');
  return groups
    .filter((g) => g && typeof g === 'object')
    .map((g) => ({
      id: typeof g.id === 'string' && g.id ? g.id : newId(),
      name: String(g.name ?? '').trim().slice(0, 60) || 'Remote',
      items: (Array.isArray(g.items) ? g.items : []).map(cleanItem).filter(Boolean),
    }));
}

export function load(storage) {
  try {
    const text = storage.getItem(STORAGE_KEY);
    return text ? normalize(JSON.parse(text)) : [];
  } catch {
    return [];
  }
}

export function store(storage, remotes) {
  storage.setItem(STORAGE_KEY, JSON.stringify(remotes));
}

/** Adds a signal to the remote with that name, creating the remote if needed. */
export function addSignal(remotes, remoteName, signal) {
  const name = String(remoteName ?? '').trim() || 'Unsorted';
  const item = cleanItem(signal);
  if (!item) throw new Error('Invalid code.');
  const existing = remotes.find((g) => g.name.toLowerCase() === name.toLowerCase());
  if (existing) {
    return remotes.map((g) => (g === existing ? { ...g, items: [...g.items, item] } : g));
  }
  return [...remotes, { id: newId(), name, items: [item] }];
}

/** Renames a signal and moves it to another remote if the remote name changed. */
export function updateSignal(remotes, signalId, { name, remoteName }) {
  const from = remotes.find((g) => g.items.some((i) => i.id === signalId));
  if (!from) return remotes;
  const item = { ...from.items.find((i) => i.id === signalId), name: String(name ?? '').trim() || 'Signal' };
  const target = String(remoteName ?? '').trim() || from.name;
  if (target.toLowerCase() === from.name.toLowerCase()) {
    return remotes.map((g) => (g === from ? { ...g, items: g.items.map((i) => (i.id === signalId ? item : i)) } : g));
  }
  const without = removeSignal(remotes, signalId);
  return addSignal(without, target, item);
}

/** Removes a signal; a remote left empty goes too. */
export function removeSignal(remotes, signalId) {
  return remotes
    .map((g) => ({ ...g, items: g.items.filter((i) => i.id !== signalId) }))
    .filter((g) => g.items.length > 0);
}

export function renameRemote(remotes, remoteId, name) {
  const clean = String(name ?? '').trim();
  if (!clean) return remotes;
  return remotes.map((g) => (g.id === remoteId ? { ...g, name: clean.slice(0, 60) } : g));
}

export function removeRemote(remotes, remoteId) {
  return remotes.filter((g) => g.id !== remoteId);
}

/** Adds imported remotes; signals of a remote with the same name join it. */
export function merge(remotes, imported) {
  let result = remotes;
  for (const g of normalize(imported)) {
    for (const item of g.items) {
      const duplicate = result.some((r) => r.name.toLowerCase() === g.name.toLowerCase() &&
        r.items.some((i) => i.code24 === item.code24 && i.name === item.name));
      if (!duplicate) result = addSignal(result, g.name, { ...item, id: newId() });
    }
  }
  return result;
}

export function toJson(remotes) {
  return JSON.stringify({ format: FILE_FORMAT, version: 1, remotes }, null, 2);
}

export const countSignals = (remotes) => remotes.reduce((n, g) => n + g.items.length, 0);
