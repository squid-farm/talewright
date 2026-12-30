using System.Text;
using Talewright.Talemark.Compilation;

namespace Talewright.Player.Library;

internal enum StoryCssReferenceKind { Image, Stylesheet }

internal readonly record struct StoryCssReference(int Start, int End, string Value, StoryCssReferenceKind Kind);

internal static class StoryCssReferences
{
    public const int MaxImportDepth = 16;

    public static bool IsExternal(string value) =>
        value.StartsWith('#') || value.StartsWith("https:", StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith("http:", StringComparison.OrdinalIgnoreCase) || value.StartsWith("data:", StringComparison.OrdinalIgnoreCase);

    public static bool TryResolvePath(string stylesheet, string reference, out string path)
    {
        path = "";
        var segments = stylesheet.Split('/').SkipLast(1).ToList();
        var parts = reference.Split('/');
        for (var index = 0; index < parts.Length; ++index)
        {
            var segment = Uri.UnescapeDataString(parts[index]);
            if (segment is "." or "..")
            {
                if (index == parts.Length - 1) return false;
                if (segment == ".") continue;
                if (segments.Count == 0) return false;
                segments.RemoveAt(segments.Count - 1);
            }
            else
            {
                if (segment.Contains('/') || !StoryImageResolver.IsSafePath(segment)) return false;
                segments.Add(segment);
            }
        }
        path = string.Join('/', segments);
        return StoryImageResolver.IsSafePath(path);
    }

    public static IEnumerable<StoryCssReference> Scan(string css)
    {
        var index = 0;
        while (index < css.Length)
        {
            SkipTrivia(css, ref index);
            if (index == css.Length) yield break;
            if (IsQuote(css[index]))
            {
                ReadString(css, ref index, out _);
                continue;
            }

            var prefix = css[index] is '@' or '#' ? css[index++] : '\0';
            var start = index;
            while (index < css.Length && IsName(css[index]))
            {
                if (css[index++] == '\\') ReadEscape(css, ref index);
            }
            if (index == start)
            {
                if (prefix == '\0') ++index;
                continue;
            }

            if (prefix == '@' && NameEquals(css.AsSpan(start, index - start), "import"))
            {
                SkipTrivia(css, ref index);
                start = index;
                if (index < css.Length && IsQuote(css[index]))
                {
                    if (ReadString(css, ref index, out var path))
                        yield return new(start, index, path, StoryCssReferenceKind.Stylesheet);
                }
                else if (ReadUrl(css, ref index, StoryCssReferenceKind.Stylesheet) is { } import)
                {
                    yield return import;
                }
            }
            else if (prefix == '\0' && NameEquals(css.AsSpan(start, index - start), "url"))
            {
                index = start;
                if (ReadUrl(css, ref index, StoryCssReferenceKind.Image) is { } image)
                    yield return image;
            }
        }
    }

    private static StoryCssReference? ReadUrl(string css, ref int index, StoryCssReferenceKind kind)
    {
        var start = index;
        while (index < css.Length && IsName(css[index]))
        {
            if (css[index++] == '\\') ReadEscape(css, ref index);
        }
        if (index == css.Length || css[index] != '(' || !NameEquals(css.AsSpan(start, index - start), "url"))
            return null;

        ++index;
        SkipTrivia(css, ref index);
        string value;
        if (index < css.Length && IsQuote(css[index]))
        {
            if (!ReadString(css, ref index, out value)) return null;
        }
        else
        {
            var decoded = new StringBuilder();
            while (index < css.Length && !IsSpace(css[index]) && css[index] != ')')
            {
                var c = css[index++];
                if (c is '(' or '\'' or '"' || char.IsControl(c)) return null;
                if (c == '\\' && (index == css.Length || IsNewline(css[index]))) return null;
                decoded.Append(c == '\\' ? ReadEscape(css, ref index) : c.ToString());
            }
            value = decoded.ToString();
        }

        SkipTrivia(css, ref index);
        return index < css.Length && css[index] == ')' ? new(start, ++index, value, kind) : null;
    }

    private static bool ReadString(string css, ref int index, out string value)
    {
        var quote = css[index++];
        var decoded = new StringBuilder();
        while (index < css.Length && !IsNewline(css[index]))
        {
            var c = css[index++];
            if (c == quote)
            {
                value = decoded.ToString();
                return true;
            }
            decoded.Append(c == '\\' ? ReadEscape(css, ref index) : c.ToString());
        }
        value = "";
        return false;
    }

    private static bool NameEquals(ReadOnlySpan<char> name, string expected)
    {
        if (!name.Contains('\\')) return name.Equals(expected, StringComparison.OrdinalIgnoreCase);
        var css = name.ToString();
        var decoded = new StringBuilder();
        for (var index = 0; index < css.Length;)
        {
            var c = css[index++];
            decoded.Append(c == '\\' ? ReadEscape(css, ref index) : c.ToString());
        }
        return decoded.ToString().Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadEscape(string css, ref int index)
    {
        if (index == css.Length) return "\ufffd";
        var c = css[index];
        if (IsNewline(c))
        {
            SkipSpace(css, ref index);
            return "";
        }
        if (!Uri.IsHexDigit(c)) return css[index++].ToString();

        var point = 0;
        for (var digits = 0; digits < 6 && index < css.Length && Uri.IsHexDigit(css[index]); ++digits)
            point = point * 16 + Uri.FromHex(css[index++]);
        if (index < css.Length && IsSpace(css[index])) SkipSpace(css, ref index);
        return char.ConvertFromUtf32(point is 0 or > 0x10ffff or >= 0xd800 and <= 0xdfff ? 0xfffd : point);
    }

    private static void SkipTrivia(string css, ref int index)
    {
        while (index < css.Length)
        {
            if (IsSpace(css[index])) ++index;
            else if (css.AsSpan(index).StartsWith("/*", StringComparison.Ordinal))
            {
                var end = css.IndexOf("*/", index + 2, StringComparison.Ordinal);
                index = end < 0 ? css.Length : end + 2;
            }
            else break;
        }
    }

    private static void SkipSpace(string css, ref int index)
    {
        if (css[index++] == '\r' && index < css.Length && css[index] == '\n') ++index;
    }

    private static bool IsQuote(char c) => c is '\'' or '"';
    private static bool IsNewline(char c) => c is '\r' or '\n' or '\f';
    private static bool IsSpace(char c) => c is ' ' or '\t' || IsNewline(c);
    private static bool IsName(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '\\' || c >= 0x80;
}
