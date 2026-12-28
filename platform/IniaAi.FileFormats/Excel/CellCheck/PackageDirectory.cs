using System.Buffers.Binary;

namespace IniaAi.FileFormats.Excel.CellCheck;

/// <summary>An entry's record in the zip directory: its flags, how its data is stored, where its local header and name sit, and what it declares.</summary>
internal readonly record struct DirectoryRecord(ushort Flags, ushort Method, uint Crc, uint CompressedLength, uint Length, uint LocalHeader, int NameOffset, int NameLength);

/// <summary>Where an entry's data starts, once its local header agrees with the directory, and where the entry ends.</summary>
internal readonly record struct EntryData(int Offset, int CompressedLength, bool Deflated, int End);

/// <summary>The zip directory of a package: its records in order and where the directory starts.</summary>
internal sealed record PackageDirectoryRecords(List<DirectoryRecord> Records, int Start);

/// <summary>
/// Reads the zip directory and the local headers of a package itself, so the check can read each entry's data to its
/// end and hold the archive to an exact layout: local entries one after another from the first byte, then the
/// directory, then its end record with no comment, and nothing else. The runtime's zip reader stops at an entry's
/// declared length and skips what no record names, so bytes another program reads could hide from it.
/// </summary>
internal static class PackageDirectory
{
    private const int END_RECORD_LENGTH = 22;
    private const int END_DISK = 4;
    private const int END_DIRECTORY_DISK = 6;
    private const int END_DISK_ENTRY_COUNT = 8;
    private const int END_ENTRY_COUNT = 10;
    private const int END_DIRECTORY_SIZE = 12;
    private const int END_DIRECTORY_OFFSET = 16;
    private const int END_COMMENT_LENGTH = 20;

    private const int DIRECTORY_HEADER_LENGTH = 46;
    private const int DIRECTORY_FLAGS = 8;
    private const int DIRECTORY_METHOD = 10;
    private const int DIRECTORY_CRC = 16;
    private const int DIRECTORY_COMPRESSED = 20;
    private const int DIRECTORY_LENGTH = 24;
    private const int DIRECTORY_NAME_LENGTH = 28;
    private const int DIRECTORY_EXTRA_LENGTH = 30;
    private const int DIRECTORY_COMMENT_LENGTH = 32;
    private const int DIRECTORY_DISK = 34;
    private const int DIRECTORY_LOCAL_HEADER = 42;

    private const int LOCAL_HEADER_LENGTH = 30;
    private const int LOCAL_FLAGS = 6;
    private const int LOCAL_METHOD = 8;
    private const int LOCAL_CRC = 14;
    private const int LOCAL_COMPRESSED = 18;
    private const int LOCAL_LENGTH = 22;
    private const int LOCAL_NAME_LENGTH = 26;
    private const int LOCAL_EXTRA_LENGTH = 28;

    private const int DESCRIPTOR_FIELDS_LENGTH = 12;
    private const int DESCRIPTOR_CRC = 0;
    private const int DESCRIPTOR_COMPRESSED = 4;
    private const int DESCRIPTOR_LENGTH = 8;

    private const ushort DEFLATE_LEVEL_FLAGS = 0x0006;
    private const ushort DATA_DESCRIPTOR_FLAG = 0x0008;
    private const ushort UTF8_NAME_FLAG = 0x0800;

    // Any other flag, encryption first among them, is refused.
    private const ushort ALLOWED_FLAGS = DEFLATE_LEVEL_FLAGS | DATA_DESCRIPTOR_FLAG | UTF8_NAME_FLAG;
    private const ushort STORED = 0;
    private const ushort DEFLATED = 8;
    private const uint ZIP64_MARKER = uint.MaxValue;

    private static readonly byte[] _endSignature = [0x50, 0x4B, 0x05, 0x06];
    private static readonly byte[] _directorySignature = [0x50, 0x4B, 0x01, 0x02];
    private static readonly byte[] _localSignature = [0x50, 0x4B, 0x03, 0x04];
    private static readonly byte[] _descriptorSignature = [0x50, 0x4B, 0x07, 0x08];

    /// <summary>
    /// The directory's records in order, or null when the directory is damaged, is not followed by an end record with
    /// no comment that closes the file, names a flag other than the deflate level, a data descriptor and a UTF-8 name,
    /// or uses zip64, which a workbook this size never needs.
    /// </summary>
    public static PackageDirectoryRecords? Read(byte[] bytes)
    {
        int end = bytes.Length - END_RECORD_LENGTH;
        if (end < 0 || !bytes.AsSpan(end).StartsWith(_endSignature))
        {
            return null;
        }

        ReadOnlySpan<byte> record = bytes.AsSpan(end, END_RECORD_LENGTH);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(record[END_ENTRY_COUNT..]);
        long size = BinaryPrimitives.ReadUInt32LittleEndian(record[END_DIRECTORY_SIZE..]);
        long position = BinaryPrimitives.ReadUInt32LittleEndian(record[END_DIRECTORY_OFFSET..]);
        if (BinaryPrimitives.ReadUInt16LittleEndian(record[END_DISK..]) != 0 || BinaryPrimitives.ReadUInt16LittleEndian(record[END_DIRECTORY_DISK..]) != 0
            || BinaryPrimitives.ReadUInt16LittleEndian(record[END_DISK_ENTRY_COUNT..]) != count
            || BinaryPrimitives.ReadUInt16LittleEndian(record[END_COMMENT_LENGTH..]) != 0
            || position + size != end)
        {
            return null;
        }

        int start = (int)position;
        List<DirectoryRecord> records = new(count);
        for (int index = 0; index < count; index++)
        {
            if (position + DIRECTORY_HEADER_LENGTH > end || !bytes.AsSpan((int)position).StartsWith(_directorySignature))
            {
                return null;
            }

            ReadOnlySpan<byte> header = bytes.AsSpan((int)position, DIRECTORY_HEADER_LENGTH);
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header[DIRECTORY_NAME_LENGTH..]);
            var entry = new DirectoryRecord(
                BinaryPrimitives.ReadUInt16LittleEndian(header[DIRECTORY_FLAGS..]),
                BinaryPrimitives.ReadUInt16LittleEndian(header[DIRECTORY_METHOD..]),
                BinaryPrimitives.ReadUInt32LittleEndian(header[DIRECTORY_CRC..]),
                BinaryPrimitives.ReadUInt32LittleEndian(header[DIRECTORY_COMPRESSED..]),
                BinaryPrimitives.ReadUInt32LittleEndian(header[DIRECTORY_LENGTH..]),
                BinaryPrimitives.ReadUInt32LittleEndian(header[DIRECTORY_LOCAL_HEADER..]),
                (int)position + DIRECTORY_HEADER_LENGTH,
                nameLength);
            if (entry.CompressedLength == ZIP64_MARKER || entry.Length == ZIP64_MARKER || entry.LocalHeader == ZIP64_MARKER
                || (entry.Flags & ~ALLOWED_FLAGS) != 0 || BinaryPrimitives.ReadUInt16LittleEndian(header[DIRECTORY_DISK..]) != 0)
            {
                return null;
            }

            records.Add(entry);
            position += DIRECTORY_HEADER_LENGTH + nameLength
                + BinaryPrimitives.ReadUInt16LittleEndian(header[DIRECTORY_EXTRA_LENGTH..])
                + BinaryPrimitives.ReadUInt16LittleEndian(header[DIRECTORY_COMMENT_LENGTH..]);
        }

        return position == end ? new PackageDirectoryRecords(records, start) : null;
    }

    /// <summary>
    /// Where the entry's data sits and where the entry ends, or null when its local header is missing or disagrees with
    /// the directory in flags, method, name or what it declares, when a data descriptor it announces is missing or
    /// disagrees, or when its data runs into the directory.
    /// </summary>
    public static EntryData? Locate(byte[] bytes, DirectoryRecord record, int directoryStart)
    {
        long local = record.LocalHeader;
        if (local + LOCAL_HEADER_LENGTH > directoryStart || !bytes.AsSpan((int)local).StartsWith(_localSignature))
        {
            return null;
        }

        ReadOnlySpan<byte> header = bytes.AsSpan((int)local, LOCAL_HEADER_LENGTH);
        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(header[LOCAL_FLAGS..]);
        ushort method = BinaryPrimitives.ReadUInt16LittleEndian(header[LOCAL_METHOD..]);
        int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header[LOCAL_NAME_LENGTH..]);
        uint crc = BinaryPrimitives.ReadUInt32LittleEndian(header[LOCAL_CRC..]);
        uint compressed = BinaryPrimitives.ReadUInt32LittleEndian(header[LOCAL_COMPRESSED..]);
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(header[LOCAL_LENGTH..]);
        bool descriptor = (flags & DATA_DESCRIPTOR_FLAG) != 0;
        bool declaredHere = crc == record.Crc && compressed == record.CompressedLength && length == record.Length;
        bool declaredAfter = descriptor && crc == 0 && compressed == 0 && length == 0;
        if (flags != record.Flags || method != record.Method || (method != STORED && method != DEFLATED) || nameLength != record.NameLength
            || (!declaredHere && !declaredAfter)
            || (method == STORED && record.CompressedLength != record.Length))
        {
            return null;
        }

        long name = local + LOCAL_HEADER_LENGTH;
        long data = name + nameLength + BinaryPrimitives.ReadUInt16LittleEndian(header[LOCAL_EXTRA_LENGTH..]);
        long dataEnd = data + record.CompressedLength;
        if (dataEnd > directoryStart || !bytes.AsSpan((int)name, nameLength).SequenceEqual(bytes.AsSpan(record.NameOffset, record.NameLength)))
        {
            return null;
        }

        long entryEnd = dataEnd;
        if (descriptor)
        {
            if (DescriptorLength(bytes, (int)dataEnd, directoryStart, record) is not { } descriptorLength)
            {
                return null;
            }

            entryEnd += descriptorLength;
        }

        return new EntryData((int)data, (int)record.CompressedLength, method == DEFLATED, (int)entryEnd);
    }

    /// <summary>Whether the entries, laid end to end from the first byte, reach the directory with no gap, overlap or hidden entry between them.</summary>
    public static bool CoversFile(IEnumerable<(uint LocalHeader, EntryData Data)> entries, int directoryStart)
    {
        long expected = 0;
        foreach ((uint localHeader, EntryData data) in entries.OrderBy(entry => entry.LocalHeader))
        {
            if (localHeader != expected)
            {
                return false;
            }

            expected = data.End;
        }

        return expected == directoryStart;
    }

    /// <summary>The length of the data descriptor after the data, with or without its signature, or null when it is missing or disagrees with the directory.</summary>
    private static int? DescriptorLength(byte[] bytes, int start, int directoryStart, DirectoryRecord record)
    {
        int signature = bytes.AsSpan(start).StartsWith(_descriptorSignature) ? _descriptorSignature.Length : 0;
        if (start + signature + DESCRIPTOR_FIELDS_LENGTH > directoryStart)
        {
            return null;
        }

        ReadOnlySpan<byte> fields = bytes.AsSpan(start + signature, DESCRIPTOR_FIELDS_LENGTH);
        bool agrees = BinaryPrimitives.ReadUInt32LittleEndian(fields[DESCRIPTOR_CRC..]) == record.Crc
            && BinaryPrimitives.ReadUInt32LittleEndian(fields[DESCRIPTOR_COMPRESSED..]) == record.CompressedLength
            && BinaryPrimitives.ReadUInt32LittleEndian(fields[DESCRIPTOR_LENGTH..]) == record.Length;
        return agrees ? signature + DESCRIPTOR_FIELDS_LENGTH : null;
    }
}

/// <summary>The CRC-32 a zip entry declares for its content.</summary>
internal static class ZipChecksum
{
    public const uint START = uint.MaxValue;

    private const uint POLYNOMIAL = 0xEDB88320;
    private const int TABLE_SIZE = 256;
    private const int BITS = 8;

    private static readonly uint[] _table = Table();

    public static uint Append(uint state, ReadOnlySpan<byte> data)
    {
        foreach (byte value in data)
        {
            state = _table[(state ^ value) & 0xFF] ^ (state >> BITS);
        }

        return state;
    }

    public static uint Finish(uint state)
    {
        return state ^ uint.MaxValue;
    }

    private static uint[] Table()
    {
        uint[] table = new uint[TABLE_SIZE];
        for (uint index = 0; index < TABLE_SIZE; index++)
        {
            uint value = index;
            for (int bit = 0; bit < BITS; bit++)
            {
                value = (value & 1) == 1 ? POLYNOMIAL ^ (value >> 1) : value >> 1;
            }

            table[index] = value;
        }

        return table;
    }
}
