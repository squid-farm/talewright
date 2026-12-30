using System.Text;

namespace Talewright.Player;

internal static class PhotinoTitle
{
    // Leave one byte for the null terminator in Photino's C string buffer.
    private const int MaximumUtf8ByteCount = 255;

    internal static string Clamp(string title)
    {
        ArgumentNullException.ThrowIfNull(title);

        var result = new StringBuilder(Math.Min(title.Length, MaximumUtf8ByteCount));
        var byteCount = 0;
        foreach (var rune in title.EnumerateRunes())
        {
            if (byteCount + rune.Utf8SequenceLength > MaximumUtf8ByteCount)
            {
                break;
            }

            result.Append(rune);
            byteCount += rune.Utf8SequenceLength;
        }

        return result.ToString();
    }
}
