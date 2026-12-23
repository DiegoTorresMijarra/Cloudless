/** What the user chose or dropped: files with their path inside the folder, and the folders with nothing inside. */
export interface Selection {
  readonly files: readonly { readonly path: string; readonly file: File }[];
  readonly emptyFolders: readonly string[];
  /** Paths the browser could not read. */
  readonly unreadable: readonly string[];
}

/** Files of a file input; a folder input gives the path of each one, but never the empty folders. */
export function selectionOfFiles(_files: readonly File[]): Selection {
  return { files: [], emptyFolders: [], unreadable: [] };
}

/** Files and folders of a drop. Call it from the `drop` handler itself. */
export async function selectionOfDrop(_data: DataTransfer): Promise<Selection> {
  return { files: [], emptyFolders: [], unreadable: [] };
}
