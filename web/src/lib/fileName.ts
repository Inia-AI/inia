export interface NamedFile {
  name: string
  extension?: string | null
}

/**
 * Mirrors the server's own composition (`Document.FileName` — `Name.TrimEnd().WithExtension(...)`,
 * `IniaAi.Common/Extensions/StringExtensions.cs`). `FileMetadata.Name` holds the stem, but files
 * stored before the platform split every uploaded name into stem and extension still hold the whole
 * file name, so any consumer that concatenates name and extension doubles it.
 */
export function fullFileName(file: NamedFile): string {
  const name = file.name.trimEnd()
  const extension = file.extension ?? ''
  if (extension === '' || name.toLowerCase().endsWith(extension.toLowerCase())) {
    return name
  }
  return `${name}${extension}`
}

const STORED_ID = /[\s_-]+[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}(?=(?:\.[a-z0-9]{1,5})?$)/i

/** The file name without the id a run adds at its end, for a place that shows the full name nearby or on hover. */
export const readableFileName = (name: string): string => name.replace(STORED_ID, '') || name

/** The readable name of each file, by its full name. Two files that would read the same keep their full names. */
export function readableFileNames(names: readonly string[]): Map<string, string> {
  const readable = new Map(names.map(name => [name, readableFileName(name)]))
  const shown = [...readable.values()]
  return new Map([...readable].map(([name, short]) => [name, shown.filter(other => other === short).length > 1 ? name : short]))
}

export const fileExtension = (fileName: string | undefined): string =>
  fileName?.split('.').pop()?.toLowerCase() ?? ''
