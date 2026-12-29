using Talewright.Core.Identity;
using Talewright.Core.World;
using Talewright.Narrative.Templates;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Analysis;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Vocabulary;

namespace Talewright.Talemark.Parsing;

/// <summary>
/// Everything a reference can resolve to. Built from story.talewright.yaml plus syntax discovery across all .tale files
/// (scene ids, and flags/variables that some effect assigns).
/// </summary>
internal sealed class StorySymbols
{
    public AnalysisCollector? Analysis { get; init; }
    public StorySource? ImageSource { get; init; }
    public StatDiagnosticGuidance? StatGuidance { get; init; }
    public required WorldDefinition World { get; init; }
    public required IReadOnlySet<FlagId> Flags { get; init; }
    public required IReadOnlySet<VarId> Variables { get; init; }
    public IReadOnlySet<VarId> UnresolvedVariables { get; init; } = new HashSet<VarId>();
    public IReadOnlySet<VarId> ItemVariables { get; init; } = new HashSet<VarId>();
    public IReadOnlyDictionary<VarId, ItemId> InitialItemVariables { get; init; } =
        new Dictionary<VarId, ItemId>();
    // Null marks a manifest declaration; a missing entry means the origin is unknown.
    public IReadOnlyDictionary<VarId, SourceLocation?> VariableTypeOrigins { get; init; } =
        new Dictionary<VarId, SourceLocation?>();
    public IReadOnlyList<VariableDeclaration> VariableDeclarations { get; init; } = [];
    public required IReadOnlySet<SceneId> Scenes { get; init; }
    public IReadOnlyDictionary<SceneId, TaleDeclarationInfo> Declarations { get; init; } =
        new Dictionary<SceneId, TaleDeclarationInfo>();
    public required NamedPredicateRegistry Predicates { get; init; }
    public required TextModifierRegistry Modifiers { get; init; }
    public bool UsesCustomInterpolatedModifiers { get; set; }
    public FragmentSyntaxIndex Fragments { get; init; } = new();
    public IReadOnlyList<PartialUseScope> PartialUses { get; init; } = [];
    public IReadOnlyDictionary<SceneId, IReadOnlyList<string>> PartialLoopNames { get; init; } =
        new Dictionary<SceneId, IReadOnlyList<string>>();
    public IReadOnlyList<string> LoopNames { get; set; } = [];

    private StorySymbols? _withoutAnalysis;

    /// <summary>The same symbols without analysis, for binding text that analysis already saw elsewhere.</summary>
    public StorySymbols WithoutAnalysis()
    {
        if (Analysis is null)
            return this;

        var symbols = _withoutAnalysis ??= new StorySymbols
        {
            ImageSource = ImageSource,
            StatGuidance = StatGuidance,
            World = World,
            Flags = Flags,
            Variables = Variables,
            UnresolvedVariables = UnresolvedVariables,
            ItemVariables = ItemVariables,
            InitialItemVariables = InitialItemVariables,
            VariableTypeOrigins = VariableTypeOrigins,
            VariableDeclarations = VariableDeclarations,
            Scenes = Scenes,
            Declarations = Declarations,
            Predicates = Predicates,
            Modifiers = Modifiers,
            Fragments = Fragments,
        };
        symbols.LoopNames = LoopNames;
        return symbols;
    }

    public string NotSceneMessage(string id) =>
        Declarations.TryGetValue(new SceneId(id), out var declaration) && declaration.Kind != TaleDeclarationKind.Scene
            ? $"'{id}' is a {SceneVocabulary.KindSpelling(declaration.Kind)}, not a scene."
            : $"Unknown scene '{id}'.";
}
