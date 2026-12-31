namespace Talewright.Player.Library;

/// <summary>
/// Whether this host runs a story's declared <c>scripts:</c>. Hosts register <see cref="Enabled"/> only when they
/// trust the stories they open; without a registration, the player never executes story scripts.
/// </summary>
public sealed class StoryScriptCapability
{
    private StoryScriptCapability(bool isEnabled) => IsEnabled = isEnabled;

    public static StoryScriptCapability Enabled { get; } = new(true);
    public static StoryScriptCapability Disabled { get; } = new(false);

    public bool IsEnabled { get; }
}
