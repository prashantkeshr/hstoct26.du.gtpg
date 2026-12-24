/** A file and where it sits inside what was picked or dropped, such as "photos/trip/a.jpg". */
export interface Item { file: File; path: string }

export const fromFiles = (files: ArrayLike<File>): Item[] =>
  Array.from(files, (file) => ({ file, path: file.webkitRelativePath || file.name }))

const MAX_ITEMS = 2000

async function walk(entry: FileSystemEntry, path: string, items: Item[]): Promise<void> {
  if (items.length >= MAX_ITEMS) throw new Error(`Too many files. Send at most ${MAX_ITEMS} at once, or zip them.`)
  if (entry.isFile) {
    const file = await new Promise<File>((ok, fail) => (entry as FileSystemFileEntry).file(ok, fail))
    items.push({ file, path })
    return
  }
  const reader = (entry as FileSystemDirectoryEntry).createReader()
  for (;;) {
    // A folder is listed in pieces; an empty piece means done
    const batch = await new Promise<FileSystemEntry[]>((ok, fail) => reader.readEntries(ok, fail))
    if (!batch.length) return
    for (const child of batch) await walk(child, `${path}/${child.name}`, items)
  }
}

/** Call straight from the drop event: the browser forgets the items afterwards. */
export function fromDrop(data: DataTransfer): Promise<Item[]> {
  const entries = Array.from(data.items, (i) => i.kind === 'file' ? i.webkitGetAsEntry?.() ?? null : null)
    .filter((e): e is FileSystemEntry => e !== null)
  if (!entries.some((e) => e.isDirectory)) return Promise.resolve(fromFiles(data.files))
  const items: Item[] = []
  return entries.reduce((done, e) => done.then(() => walk(e, e.name, items)), Promise.resolve()).then(() => items)
}
