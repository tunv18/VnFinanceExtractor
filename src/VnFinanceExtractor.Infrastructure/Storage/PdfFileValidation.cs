using System.Text;

namespace VnFinanceExtractor.Infrastructure.Storage;

/// <summary>Checks only header/tail, never loads a downloaded PDF into memory.</summary>
public static class PdfFileValidation
{
    public static bool IsComplete(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length < 8) return false;
            Span<byte> header = stackalloc byte[5];
            stream.ReadExactly(header);
            if (!header.SequenceEqual("%PDF-"u8)) return false;
            stream.Seek(Math.Max(0, stream.Length - 1024), SeekOrigin.Begin);
            Span<byte> tail = stackalloc byte[(int)(stream.Length - stream.Position)];
            stream.ReadExactly(tail);
            return Encoding.ASCII.GetString(tail).Contains("%%EOF", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
