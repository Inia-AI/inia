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

export const fileExtension = (fileName: string | undefined): string =>
  fileName?.split('.').pop()?.toLowerCase() ?? ''
