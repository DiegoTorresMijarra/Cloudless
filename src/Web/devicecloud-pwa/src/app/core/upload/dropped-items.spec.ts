import { selectionOfDrop, selectionOfFiles } from './dropped-items';

const file = (name: string) => new File(['x'], name);

const fileEntry = (name: string, broken = false) => ({
  isFile: true,
  isDirectory: false,
  name,
  file: (ok: (f: File) => void, bad: (e: unknown) => void) => queueMicrotask(() => (broken ? bad(new Error('x')) : ok(file(name)))),
});

/** A directory whose reader gives its entries in several batches, as browsers do (100 at a time). */
const directory = (name: string, entries: unknown[], batch = 2) => ({
  isFile: false,
  isDirectory: true,
  name,
  createReader: () => {
    let at = 0;
    return {
      readEntries: (ok: (e: unknown[]) => void) => queueMicrotask(() => ok(entries.slice(at, (at += batch)))),
    };
  },
});

/** A DataTransfer that, like the real one, is empty once the drop handler has returned. */
function dropOf(...entries: unknown[]) {
  let alive = true;
  const items = entries.map((entry) => ({ kind: 'file', webkitGetAsEntry: () => (alive ? entry : null), getAsFile: () => null }));
  queueMicrotask(() => (alive = false));
  return { items } as unknown as DataTransfer;
}

const paths = (selection: { files: readonly { path: string }[] }) => selection.files.map((f) => f.path).sort();

describe('dropped items (issue 0159)', () => {
  it('walks folders reading every batch of entries, with relative paths and empty folders', async () => {
    const trip = directory('Viaje', [
      directory('dia1', [fileEntry('a.jpg'), fileEntry('c.jpg'), fileEntry('d.jpg'), fileEntry('e.jpg'), fileEntry('f.jpg')]),
      directory('dia2', [fileEntry('b.jpg')]),
      directory('pendiente', []),
    ]);

    const selection = await selectionOfDrop(dropOf(trip, fileEntry('suelto.txt')));

    expect(paths(selection)).toEqual(['Viaje/dia1/a.jpg', 'Viaje/dia1/c.jpg', 'Viaje/dia1/d.jpg', 'Viaje/dia1/e.jpg', 'Viaje/dia1/f.jpg', 'Viaje/dia2/b.jpg', 'suelto.txt']);
    expect(selection.emptyFolders).toEqual(['Viaje/pendiente']);
    expect(selection.unreadable).toEqual([]);
  });

  it('reports what cannot be read and keeps the rest', async () => {
    const selection = await selectionOfDrop(dropOf(directory('f', [fileEntry('bad', true), fileEntry('ok')])));

    expect(paths(selection)).toEqual(['f/ok']);
    expect(selection.unreadable).toEqual(['f/bad']);
  });

  it('takes the file of an item without an entry', async () => {
    const data = { items: [{ kind: 'file', webkitGetAsEntry: () => null, getAsFile: () => file('s.txt') }, { kind: 'string' }] } as unknown as DataTransfer;

    expect(paths(await selectionOfDrop(data))).toEqual(['s.txt']);
  });

  it('keeps the path inside the folder of a folder input', () => {
    const inside = file('a.jpg');
    Object.defineProperty(inside, 'webkitRelativePath', { value: 'Viaje/dia1/a.jpg' });

    expect(paths(selectionOfFiles([inside, file('b.txt')]))).toEqual(['Viaje/dia1/a.jpg', 'b.txt']);
  });
});
