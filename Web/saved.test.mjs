// Run with: node --test Web/saved.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import * as saved from './saved.js';

function memoryStorage() {
  const data = new Map();
  return { getItem: (k) => (data.has(k) ? data.get(k) : null), setItem: (k, v) => data.set(k, String(v)) };
}

const signal = (name, code24) => ({ name, code24, frameMs: 41, repetitions: 10 });

test('add signals, grouped by remote', () => {
  let list = saved.addSignal([], 'Garage gate', signal('Open', 0x1813ee));
  list = saved.addSignal(list, 'garage gate', signal('Close', 0x2813ee));
  list = saved.addSignal(list, '', signal('Lights on', 0xc0cbee));
  assert.deepEqual(list.map((g) => [g.name, g.items.map((i) => i.name)]),
    [['Garage gate', ['Open', 'Close']], ['Unsorted', ['Lights on']]]);
  assert.equal(saved.countSignals(list), 3);
  assert.throws(() => saved.addSignal(list, 'X', signal('Bad', 0x1000000)));
});

test('rename, move and remove', () => {
  let list = saved.addSignal([], 'A', signal('One', 1));
  list = saved.addSignal(list, 'A', signal('Two', 2));
  const id = list[0].items[0].id;
  list = saved.updateSignal(list, id, { name: 'First', remoteName: 'A' });
  assert.equal(list[0].items[0].name, 'First');
  list = saved.updateSignal(list, id, { name: 'First', remoteName: 'B' });
  assert.deepEqual(list.map((g) => [g.name, g.items.map((i) => i.name)]), [['A', ['Two']], ['B', ['First']]]);
  list = saved.removeSignal(list, list[0].items[0].id);
  assert.deepEqual(list.map((g) => g.name), ['B'], 'an empty remote goes too');
  list = saved.renameRemote(list, list[0].id, 'Gate');
  assert.equal(list[0].name, 'Gate');
  assert.deepEqual(saved.removeRemote(list, list[0].id), []);
});

test('stored in the browser and read back', () => {
  const storage = memoryStorage();
  assert.deepEqual(saved.load(storage), []);
  const list = saved.addSignal([], 'Gate', signal('Open', 0x1813ee));
  saved.store(storage, list);
  assert.deepEqual(saved.load(storage), list);
  storage.setItem(saved.STORAGE_KEY, '{broken');
  assert.deepEqual(saved.load(storage), [], 'damaged data does not break the page');
});

test('export and import', () => {
  const list = saved.addSignal([], 'Gate', signal('Open', 0x1813ee));
  const file = JSON.parse(saved.toJson(list));
  assert.equal(file.format, saved.FILE_FORMAT);
  // Importing the same file again adds nothing; a new signal joins its remote.
  assert.equal(saved.countSignals(saved.merge(list, file)), 1);
  const other = { remotes: [{ name: 'gate', items: [signal('Close', 0x2813ee), { name: 'junk', code24: 'x' }] }] };
  const merged = saved.merge(list, other);
  assert.deepEqual(merged.map((g) => [g.name, g.items.map((i) => i.name)]), [['Gate', ['Open', 'Close']]]);
  assert.throws(() => saved.merge(list, { hello: 1 }));
  // Out-of-range timings are brought into range.
  const fixed = saved.normalize([{ name: 'R', items: [{ name: 'S', code24: 5, frameMs: 500, repetitions: 0 }] }]);
  assert.deepEqual([fixed[0].items[0].frameMs, fixed[0].items[0].repetitions], [100, 1]);
});
