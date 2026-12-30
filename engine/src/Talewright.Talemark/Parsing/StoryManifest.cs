using Talewright.Core.Identity;
using Talewright.Core;
using Talewright.Core.World;
using Talewright.Rules.Checks;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Model;

namespace Talewright.Talemark.Parsing;

/// <summary>A trigger written in story configuration, parsed later once all symbols are known.</summary>
internal sealed record RawTrigger(
    string Id,
    string When,
    SourceLocation WhenLocation,
    string? Effect,
    SourceLocation? EffectLocation,
    string? Divert,
    SourceLocation? DivertLocation,
    bool Once,
    bool Save,
    SourceLocation Source);
internal sealed record RawStatVisibilityRule(StatId Stat, bool? Visible, string? Condition, SourceLocation Location);

/// <summary>Core settings and declarations assembled from the story's configuration inputs.</summary>
internal sealed class StoryManifest
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Version { get; set; } = "0.0.0";
    public int TalemarkVersion { get; set; } = 2;
    public string Start { get; set; } = string.Empty;
    public SourceLocation StartLocation { get; set; }
    public RandomnessMode Randomness { get; set; } = RandomnessMode.ChecksOnly;
    public ulong? Seed { get; set; }
    public bool UndoEnabled { get; set; } = true;
    public bool AutosaveEnabled { get; set; } = true;
    public CharacterSheetVisibility CharacterSheet { get; set; } = CharacterSheetVisibility.Shown;
    public IReadOnlyList<RawStatVisibilityRule> CharacterSheetStatRules { get; set; } = [];
    public CharacterCreation? Creation { get; set; }
    public required WorldDefinition World { get; init; }
    public IReadOnlyDictionary<VarId, ItemId> InitialItemVariables { get; init; } =
        new Dictionary<VarId, ItemId>();
    public IReadOnlyDictionary<EntityId, SourceLocation> CharacterLocations { get; init; } =
        new Dictionary<EntityId, SourceLocation>();
    public List<RawTrigger> Triggers { get; } = [];
    public StoryTheme Theme { get; set; } = StoryTheme.Default;
    public IReadOnlyList<string>? Scripts { get; set; }

    /// <summary>Raw trigger text, for the flag/variable pre-scan.</summary>
    public IEnumerable<string> EffectText => Triggers.Where(trigger => trigger.Effect is not null)
        .Select(trigger => trigger.Effect!);
}
