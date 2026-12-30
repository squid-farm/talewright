using System.Text;
using Talewright.Player;

namespace Talewright.Cli.Tests;

public sealed class PhotinoTitleTests
{
    [Fact]
    public void Clamp_preserves_ascii_title_at_the_byte_limit()
    {
        var title = new string('a', 255);

        Assert.Equal(title, PhotinoTitle.Clamp(title));
    }

    [Fact]
    public void Clamp_truncates_long_ascii_title_to_the_byte_limit()
    {
        var title = new string('a', 300);
        var clamped = PhotinoTitle.Clamp(title);

        Assert.Equal(255, Encoding.UTF8.GetByteCount(clamped));
        Assert.Equal(new string('a', 255), clamped);
    }

    [Fact]
    public void Clamp_does_not_split_multibyte_characters()
    {
        var title = new string('é', 200);
        var clamped = PhotinoTitle.Clamp(title);
        var utf8 = new UTF8Encoding(false, true);

        Assert.Equal(254, utf8.GetByteCount(clamped));
        Assert.Equal(new string('é', 127), clamped);
        Assert.Equal(clamped, utf8.GetString(utf8.GetBytes(clamped)));
    }
}
