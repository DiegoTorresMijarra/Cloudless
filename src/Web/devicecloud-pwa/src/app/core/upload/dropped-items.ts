/** What the user chose or dropped: files with their path inside the folder, and the folders with nothing inside. */
export interface Selection {
  readonly files: readonly { readonly path: string; readonly file: File }[];
  readonly emptyFolders: readonly string[];
  /** Paths the browser could not read. */
  readonly unreadable: readonly string[];
}

/** Files of a file input; a folder input gives the path of each one, but never the empty folders. */
export function selectionOfFiles(files: readonly File[]): Selection {
  return { files: files.map((file) => ({ path: file.webkitRelativePath || file.name, file })), emptyFolders: [], unreadable: [] };
}

/** Files and folders of a drop. Call it from the `drop` handler itself. */
export async function selectionOfDrop(data: DataTransfer): Promise<Selection> {
  // The DataTransfer is emptied when the handler returns: everything is taken from it before the first await.
  const roots = [...data.items]
    .filter((item) => item.kind === 'file')
    .map((item) => {
      const entry = item.webkitGetAsEntry?.() ?? null;
      return { entry, file: entry ? null : item.getAsFile() };
    });
  const found = { files: [] as { path: string; file: File }[], emptyFolders: [] as string[], unreadable: [] as string[] };
  for (const { entry, file } of roots) {
    if (entry) await walk(entry, entry.name, found);
    else if (file) found.files.push({ path: file.name, file });
  }
  return found;
}

async function walk(
  entry: FileSystemEntry,
  path: string,
  found: { files: { path: string; file: File }[]; emptyFolders: string[]; unreadable: string[] },
): Promise<void> {
  try {
    if (entry.isFile) {
      const file = await new Promise<File>((resolve, reject) => (entry as FileSystemFileEntry).file(resolve, reject));
      found.files.push({ path, file });
      return;
    }
    const reader = (entry as FileSystemDirectoryEntry).createReader();
    const children: FileSystemEntry[] = [];
    // A call gives only some of the entries (100 in Chromium): read until it gives none.
    for (;;) {
      const some = await new Promise<FileSystemEntry[]>((resolve, reject) => reader.readEntries(resolve, reject));
      if (some.length === 0) break;
      children.push(...some);
    }
    if (children.length === 0) found.emptyFolders.push(path);
    for (const child of children) await walk(child, `${path}/${child.name}`, found);
  } catch {
    found.unreadable.push(path);
  }
}
