namespace Talewright.Talemark.Model;

/// <summary>Presentation settings authored under <c>theme:</c> in story configuration.</summary>
public sealed record StoryTheme
{
    /// <summary>No <c>theme:</c> settings; the default.</summary>
    public static StoryTheme Default { get; } = new();

    /// <summary>Ordered, story-relative CSS paths, or null when <c>theme.stylesheets</c> is omitted.</summary>
    public IReadOnlyList<string>? Stylesheets { get; init; }
}
