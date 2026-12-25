namespace Nopds.Formats.Pdf;

/// <summary>
/// Random access to a PDF with a limit on bytes and time, so that a broken or hostile file (whose repair means reading
/// all of it, or reading it over and over) costs a bounded amount of work. Reads fail once the limit is reached.
/// </summary>
internal sealed class PdfSource(Stream stream, long maxBytes, TimeSpan maxTime)
{
    private readonly long _deadline = Environment.TickCount64 + (long)maxTime.TotalMilliseconds;
    private long _remaining = maxBytes;

    public long Length { get; } = stream.Length;

    public long Deadline => _deadline;

    public bool Exhausted { get; private set; }

    /// <summary>The disk or network failed; the file itself may be fine.</summary>
    public IOException? Error { get; private set; }

    public bool Read(long position, Span<byte> buffer)
    {
        if (Exhausted || Error is not null || position < 0 || position > Length - buffer.Length)
        {
            return false;
        }

        _remaining -= buffer.Length;
        if (_remaining < 0 || Environment.TickCount64 > _deadline)
        {
            Exhausted = true;
            return false;
        }

        try
        {
            stream.Position = position;
            stream.ReadExactly(buffer);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = ex as IOException ?? new IOException(ex.Message, ex);
            return false;
        }
    }

    /// <summary>Up to <paramref name="count"/> bytes from <paramref name="position"/>; fewer at the end of the file.</summary>
    public byte[] Window(long position, int count)
    {
        if (position < 0 || position >= Length)
        {
            throw new FormatException("Position outside the PDF.");
        }

        var buffer = new byte[Math.Min(count, Length - position)];
        return Read(position, buffer) ? buffer : throw new FormatException("PDF cannot be read.");
    }
}
