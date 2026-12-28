using IniaAi.FileFormats.Inspection;
using IniaAi.FileFormats.Inspection.Checks;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;

namespace IniaAi.FileFormats.Excel.CellCheck;

/// <summary>
/// A workbook package held as its zipped bytes. Its zip directory passed the same ceilings as <c>xlsx-edit</c>
/// (agent-runtime ADR 0172), and every entry was read to its end once, its length and CRC matched against what it
/// declares and a digest kept, so the check refuses no file the tool can write, reads no bomb, and compares an
/// unchanged part by its digest without holding it. A part is unpacked again only when it is read.
/// </summary>
internal sealed class CellCheckPackage
{
    private const long BYTES_PER_MEGABYTE = 1024 * 1024;
    private const long MAX_PACKAGE_BYTES = 20 * BYTES_PER_MEGABYTE;
    private const long MAX_UNPACKED_BYTES = 100 * BYTES_PER_MEGABYTE;
    private const int MAX_PARTS = 1000;
    private const string FOLDER_SUFFIX = "/";
    private const string PARENT_SEGMENT = "..";
    private const string CURRENT_SEGMENT = ".";
    private const int COPY_BUFFER_BYTES = 81920;

    private static readonly byte[] _zipSignature = [0x50, 0x4B, 0x03, 0x04];

    private static readonly FileInspectionLimits _limits = new()
    {
        MaxFileBytes = MAX_PACKAGE_BYTES,
        MaxArchiveEntries = MAX_PARTS,
        MaxExpandedBytes = MAX_UNPACKED_BYTES,
    };

    private readonly byte[] _bytes;
    private readonly Dictionary<string, PackageEntry> _entries;

    private CellCheckPackage(byte[] bytes, Dictionary<string, PackageEntry> entries, bool original)
    {
        _bytes = bytes;
        _entries = entries;
        IsOriginal = original;
    }

    public bool IsOriginal { get; }

    public IEnumerable<string> Parts => _entries.Keys;

    /// <summary>The stream's bytes, read without a second copy when the stream can seek; null when there are more than a package may hold.</summary>
    public static byte[]? Bytes(Stream stream)
    {
        if (stream.CanSeek)
        {
            long remaining = stream.Length - stream.Position;
            if (remaining > MAX_PACKAGE_BYTES)
            {
                return null;
            }

            byte[] bytes = new byte[remaining];
            stream.ReadExactly(bytes);
            return bytes;
        }

        using var copy = new MemoryStream();
        byte[] buffer = new byte[COPY_BUFFER_BYTES];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (copy.Length + read > MAX_PACKAGE_BYTES)
            {
                return null;
            }

            copy.Write(buffer, 0, read);
        }

        return copy.ToArray();
    }

    /// <summary>The bytes, without a copy when they fill an array of their own; null when there are more than a package may hold.</summary>
    public static byte[]? Bytes(ReadOnlyMemory<byte> memory)
    {
        if (memory.Length > MAX_PACKAGE_BYTES)
        {
            return null;
        }

        return MemoryMarshal.TryGetArray(memory, out ArraySegment<byte> segment) && segment.Array is { } array && segment.Offset == 0 && segment.Count == array.Length
            ? array
            : memory.ToArray();
    }

    /// <summary>The package, or null after a finding that says why it cannot be read.</summary>
    public static CellCheckPackage? Read(byte[]? bytes, bool original, CellCheckFindings findings)
    {
        if (bytes is null)
        {
            findings.Unreadable(original, CellCheckFindings.WHOLE_FILE, $"is larger than {MAX_PACKAGE_BYTES / BYTES_PER_MEGABYTE} MB, which a workbook edit never makes");
            return null;
        }

        if (!bytes.AsSpan().StartsWith(_zipSignature))
        {
            findings.Unreadable(original, CellCheckFindings.WHOLE_FILE, "is not an Excel workbook (.xlsx or .xlsm)");
            return null;
        }

        FileInspection? refusal = new ArchiveStructureCheck().Run(new FileInspectionContext(bytes, CellCheckFindings.WHOLE_FILE, _limits));
        if (refusal is not null)
        {
            findings.Unreadable(original, CellCheckFindings.WHOLE_FILE, $"cannot be read: {refusal.Detail}");
            return null;
        }

        try
        {
            return ReadEntries(bytes, original, findings);
        }
        catch (InvalidDataException)
        {
            findings.Unreadable(original, CellCheckFindings.WHOLE_FILE, "is damaged and cannot be read");
            return null;
        }
    }

    public bool Has(string part)
    {
        return _entries.ContainsKey(part);
    }

    /// <summary>Whether the part holds the same bytes in the other package.</summary>
    public bool SameContent(string part, CellCheckPackage other)
    {
        return _entries.TryGetValue(part, out PackageEntry? mine) && other._entries.TryGetValue(part, out PackageEntry? theirs)
            && mine.Length == theirs.Length && mine.Digest.AsSpan().SequenceEqual(theirs.Digest);
    }

    /// <summary>The part's content, unpacked as it is read.</summary>
    public Stream Open(string part)
    {
        return Open(_bytes, _entries[part].Data);
    }

    /// <summary>The part as XML with document type declarations refused, or null when the package lacks it or it is not XML.</summary>
    public XDocument? Xml(string part)
    {
        if (!Has(part))
        {
            return null;
        }

        try
        {
            using Stream stream = Open(part);
            return PackageXml.Load(stream);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static CellCheckPackage? ReadEntries(byte[] bytes, bool original, CellCheckFindings findings)
    {
        PackageDirectoryRecords? directory = PackageDirectory.Read(bytes);
        using var stream = new MemoryStream(bytes, writable: false);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        if (directory is null || directory.Records.Count != archive.Entries.Count)
        {
            findings.Unreadable(original, CellCheckFindings.WHOLE_FILE, "is damaged and cannot be read");
            return null;
        }

        List<DirectoryRecord> records = directory.Records;
        List<(uint LocalHeader, EntryData Data)> layout = new(records.Count);
        Dictionary<string, PackageEntry> entries = new(StringComparer.Ordinal);
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < records.Count; index++)
        {
            ZipArchiveEntry entry = archive.Entries[index];
            if (!IsSafeName(entry.FullName) || !seen.Add(entry.FullName))
            {
                findings.Unreadable(original, CellCheckFindings.WHOLE_FILE, $"holds an entry whose name a workbook never has ({entry.FullName})");
                return null;
            }

            if (!entry.FullName.EndsWith(FOLDER_SUFFIX, StringComparison.Ordinal) && !ZipEntries.IsContent(entry))
            {
                findings.Unreadable(original, CellCheckFindings.WHOLE_FILE, $"holds an entry that is not a plain file ({entry.FullName})");
                return null;
            }

            if (PackageDirectory.Locate(bytes, records[index], directory.Start) is not { } data)
            {
                findings.Unreadable(original, CellCheckFindings.WHOLE_FILE,
                    $"holds an entry whose own header or data descriptor does not match the archive's list of entries ({entry.FullName})");
                return null;
            }

            if (Digest(bytes, data, records[index]) is not { } digest)
            {
                findings.Unreadable(original, CellCheckFindings.WHOLE_FILE,
                    $"holds an entry whose content does not match the length or checksum it declares ({entry.FullName})");
                return null;
            }

            entries[entry.FullName] = new PackageEntry(data, records[index].Length, digest);
            layout.Add((records[index].LocalHeader, data));
        }

        if (!PackageDirectory.CoversFile(layout, directory.Start))
        {
            findings.Unreadable(original, CellCheckFindings.WHOLE_FILE, "holds bytes that no entry of its directory names");
            return null;
        }

        return new CellCheckPackage(bytes, entries, original);
    }

    /// <summary>Reads the entry to the end of its data: the digest of its content, or null when the content is longer or shorter than declared or fails its CRC.</summary>
    private static byte[]? Digest(byte[] bytes, EntryData data, DirectoryRecord record)
    {
        using Stream content = Open(bytes, data);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[COPY_BUFFER_BYTES];
        uint crc = ZipChecksum.START;
        long total = 0;
        int read;
        while ((read = content.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > record.Length)
            {
                return null;
            }

            crc = ZipChecksum.Append(crc, buffer.AsSpan(0, read));
            hash.AppendData(buffer, 0, read);
        }

        return total == record.Length && ZipChecksum.Finish(crc) == record.Crc ? hash.GetHashAndReset() : null;
    }

    private static Stream Open(byte[] bytes, EntryData data)
    {
        var stored = new MemoryStream(bytes, data.Offset, data.CompressedLength, writable: false);
        return data.Deflated ? new DeflateStream(stored, CompressionMode.Decompress) : stored;
    }

    private static bool IsSafeName(string name)
    {
        if (name.Length == 0 || name.StartsWith('/') || name.Contains('\\', StringComparison.Ordinal) || name.Contains(':', StringComparison.Ordinal)
            || name.Contains('\0', StringComparison.Ordinal))
        {
            return false;
        }

        string[] segments = name.TrimEnd('/').Split('/');
        return segments.All(segment => segment.Length > 0 && segment != PARENT_SEGMENT && segment != CURRENT_SEGMENT);
    }

    private sealed record PackageEntry(EntryData Data, long Length, byte[] Digest);
}
