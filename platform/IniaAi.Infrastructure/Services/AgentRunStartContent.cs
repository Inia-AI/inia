using System.Buffers;
using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace IniaAi.Infrastructure.Services;

/// <summary>
/// A run start's JSON body, sent without building it whole in memory: the body is serialized once
/// with a short marker in place of each file's base64 content, and on every send the content is
/// encoded straight from the file's bytes into the request stream, a chunk at a time. A 60 MB
/// message would otherwise hold an 80 MB buffer of base64 on the large-object heap for its whole
/// start. The length is known before sending, so the request declares a Content-Length, which the
/// runtime's upload budget needs. The content can be sent again, as an admission retry does.
/// </summary>
internal sealed class AgentRunStartContent : HttpContent
{
    private const string JSON_MEDIA_TYPE = "application/json";
    private const string UTF8_CHARSET = "utf-8";
    private const int CHUNK_INPUT_BYTES = 3 * 16 * 1024;
    private const int NONCE_BYTES = 12;

    [ThreadStatic]
    private static Collector? _collector;

    private readonly List<ReadOnlyMemory<byte>> _segments;
    private readonly List<ReadOnlyMemory<byte>> _contents;

    private AgentRunStartContent(List<ReadOnlyMemory<byte>> segments, List<ReadOnlyMemory<byte>> contents)
    {
        _segments = segments;
        _contents = contents;
        Headers.ContentType = new MediaTypeHeaderValue(JSON_MEDIA_TYPE) { CharSet = UTF8_CHARSET };
    }

    /// <summary>
    /// The body <paramref name="serialize"/> writes, each content passed to <see cref="Write"/> while
    /// it runs left out until the body is sent.
    /// </summary>
    public static AgentRunStartContent Build(Func<ReadOnlyMemory<byte>> serialize)
    {
        var collector = new Collector(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(NONCE_BYTES)));
        _collector = collector;
        ReadOnlyMemory<byte> skeleton;
        try
        {
            skeleton = serialize();
        }
        finally
        {
            _collector = null;
        }

        var segments = new List<ReadOnlyMemory<byte>>(collector.Contents.Count + 1);
        int start = 0;
        for (int index = 0; index < collector.Contents.Count; index++)
        {
            byte[] marker = Encoding.ASCII.GetBytes(collector.Marker(index));
            int at = skeleton.Span[start..].IndexOf(marker);
            if (at < 0)
            {
                throw new InvalidOperationException("A run start's body lost the place of one of its files");
            }

            segments.Add(skeleton.Slice(start, at));
            start += at + marker.Length;
        }

        segments.Add(skeleton[start..]);
        return new AgentRunStartContent(segments, collector.Contents);
    }

    /// <summary>
    /// Writes <paramref name="content"/> as a base64 string value: a marker while a body is being
    /// built for sending, the base64 itself otherwise.
    /// </summary>
    public static void Write(System.Text.Json.Utf8JsonWriter writer, ReadOnlyMemory<byte> content)
    {
        if (_collector is not Collector collector)
        {
            writer.WriteBase64StringValue(content.Span);
            return;
        }

        writer.WriteStringValue(collector.Marker(collector.Contents.Count));
        collector.Contents.Add(content);
    }

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        byte[] encoded = ArrayPool<byte>.Shared.Rent(Base64.GetMaxEncodedToUtf8Length(CHUNK_INPUT_BYTES));
        try
        {
            for (int index = 0; index < _segments.Count; index++)
            {
                await stream.WriteAsync(_segments[index], cancellationToken);
                if (index < _contents.Count)
                {
                    await WriteBase64Async(stream, _contents[index], encoded, cancellationToken);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(encoded);
        }
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
    {
        return SerializeToStreamAsync(stream, context, CancellationToken.None);
    }

    protected override bool TryComputeLength(out long length)
    {
        length = _segments.Sum(static segment => (long)segment.Length)
            + _contents.Sum(static content => (content.Length + 2L) / 3 * 4);
        return true;
    }

    private static async Task WriteBase64Async(Stream stream, ReadOnlyMemory<byte> content, byte[] encoded, CancellationToken cancellationToken)
    {
        for (int offset = 0; offset < content.Length; offset += CHUNK_INPUT_BYTES)
        {
            ReadOnlyMemory<byte> chunk = content.Slice(offset, Math.Min(CHUNK_INPUT_BYTES, content.Length - offset));
            _ = Base64.EncodeToUtf8(chunk.Span, encoded, out _, out int written, isFinalBlock: true);
            await stream.WriteAsync(encoded.AsMemory(0, written), cancellationToken);
        }
    }

    private sealed class Collector(string nonce)
    {
        public List<ReadOnlyMemory<byte>> Contents { get; } = [];

        public string Marker(int index)
        {
            return nonce + "." + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
