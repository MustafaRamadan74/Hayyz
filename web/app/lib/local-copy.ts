type DirectoryPicker = Window & {
  showDirectoryPicker?: (options: { mode: "readwrite" }) => Promise<FileSystemDirectoryHandle>;
};

function canChooseDirectory() {
  return typeof window !== "undefined" && typeof (window as DirectoryPicker).showDirectoryPicker === "function";
}

const noUpdates = () => () => {};
export const useDirectoryPickerSupport = () => useSyncExternalStore(noUpdates, canChooseDirectory, () => false);

export async function chooseDirectory() {
  const picker = (window as DirectoryPicker).showDirectoryPicker;
  if (!picker) throw new Error("unavailable");
  return picker.call(window, { mode: "readwrite" });
}

async function digest(content: ArrayBuffer) {
  const hash = await crypto.subtle.digest("SHA-256", content);
  return Array.from(new Uint8Array(hash), value => value.toString(16).padStart(2, "0")).join("");
}

export async function saveLocalCopy(folder: FileSystemDirectoryHandle, relativePath: string, url: string, hash: string) {
  const parts = relativePath.split("/");
  if (parts.length !== 4 || parts.some(part => !part || part === "." || part === ".." || /[\\:\x00-\x1f]/.test(part)))
    throw new Error("unavailable");
  const response = await fetch(url, { cache: "no-store" });
  if (!response.ok) throw new Error("unavailable");
  const bytes = await response.arrayBuffer();
  if (await digest(bytes) !== hash) throw new Error("unavailable");

  let directory = folder;
  for (const part of parts.slice(0, -1)) directory = await directory.getDirectoryHandle(part, { create: true });
  const name = parts.at(-1)!;
  let file;
  try {
    file = await directory.getFileHandle(name);
  } catch (error) {
    if (!(error instanceof DOMException) || error.name !== "NotFoundError") throw error;
    file = await directory.getFileHandle(name, { create: true });
    const existing = await file.getFile();
    if (existing.size === 0) {
      const writer = await file.createWritable();
      try {
        await writer.write(bytes);
        await writer.close();
      } catch (failure) {
        await writer.abort().catch(() => undefined);
        throw failure;
      }
    }
  }
  if (await digest(await (await file.getFile()).arrayBuffer()) !== hash) throw new Error("conflict");
}
import { useSyncExternalStore } from "react";


export async function saveTicketVersion(folder: FileSystemDirectoryHandle, ticket: string, documentId: string, versionNo: number) {
  const root = "/api/v1/tickets/" + ticket;
  const response = await fetch(root, { cache: "no-store" });
  if (!response.ok) throw new Error("unavailable");
  const detail = await response.json() as { sources: {
    documentId: string; versionNo: number; relativePath: string | null; sha256Hex: string;
  }[] };
  const source = detail.sources.find(item => item.documentId === documentId && item.versionNo === versionNo);
  if (!source?.relativePath) throw new Error("unavailable");
  await saveLocalCopy(folder, source.relativePath,
    root + "/sources/" + source.documentId + "/versions/" + source.versionNo + "/download", source.sha256Hex);
}
