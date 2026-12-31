using Talewright.Core.Identity;
using Talewright.Core.World;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Parsing;
using Talewright.Talemark.Vocabulary;
using static Talewright.Talemark.Vocabulary.ExpressionVocabulary;

namespace Talewright.Talemark.Analysis;

internal readonly record struct ReferenceSlot(ExpressionSpan Span, TalemarkClassificationKind Classification,
    AuthoringSymbolKind? Symbol = null)
{
    internal static AuthoringSymbolKind? CompletionKind(AuthoringSymbolKind? symbol, ExpressionContextKind context) =>
        symbol switch
        {
            AuthoringSymbolKind.Flag when context == ExpressionContextKind.Number => null,
            AuthoringSymbolKind.Item when context is not (ExpressionContextKind.Substitution or
                ExpressionContextKind.Condition) => null,
            _ => symbol,
        };
}

internal sealed record NamedReference(ExprType? ValueType, ReferenceSlot[] Slots)
{
    internal static AuthoringSymbolKind? NameKind(ReferenceNamespace kind) => kind switch
    {
        ReferenceNamespace.Flag => AuthoringSymbolKind.Flag,
        ReferenceNamespace.Variable => AuthoringSymbolKind.Variable,
        ReferenceNamespace.Faction => AuthoringSymbolKind.Faction,
        ReferenceNamespace.Item => AuthoringSymbolKind.Item,
        _ => null,
    };

    internal static NamedReference Resolve(ReferenceExpressionNode reference, string text,
        Func<AuthoringSymbolKind, string, AuthoringSymbol?> findSymbol, WorldDefinition? world,
        IReadOnlySet<string> itemVariables, IReadOnlyList<LoopBinding> loopNames)
    {
        string Read(ExpressionSpan span) => text[span.Start..span.End];
        var owner = Read(reference.Namespace);
        var name = Read(reference.Name);
        var member = reference.Member is { } memberSpan ? Read(memberSpan) : null;
        var subMember = reference.SubMember is { } subMemberSpan ? Read(subMemberSpan) : null;
        var slots = new List<ReferenceSlot>();
        ExprType? type = null;

        void Add(ExpressionSpan span, TalemarkClassificationKind classification, AuthoringSymbolKind? symbol = null) =>
            slots.Add(new(span, classification, symbol));
        void Owner(AuthoringSymbolKind? symbol = null) =>
            Add(reference.Namespace, TalemarkClassificationKind.Namespace, symbol);
        void Property(ExpressionSpan span, AuthoringSymbolKind? symbol = null) =>
            Add(span, TalemarkClassificationKind.Property, symbol);

        if (reference.Kind == ReferenceNamespace.Character && member is null && loopNames.Find(owner) is { } binding)
        {
            Add(reference.Namespace, TalemarkClassificationKind.Identifier);
            Property(reference.Name);
            if (binding.Kind == LoopValueKind.Item)
                type = ItemReferenceType(world, name);
        }
        else if (name == Player && member == Visits)
        {
            Owner(owner == Scene ? null : AuthoringSymbolKind.Scene);
            Add(reference.Name, TalemarkClassificationKind.Identifier);
            Property(reference.Member!.Value);
            if (owner == Scene || findSymbol(AuthoringSymbolKind.Scene, owner) is not null)
                type = ExprType.Number;
        }
        else if (NameKind(reference.Kind) is { } kind)
        {
            Owner();
            Add(reference.Name, TalemarkClassificationKind.Identifier, kind);
            if (reference.Member is { } property)
                Property(property);

            type = reference.Kind switch
            {
                ReferenceNamespace.Flag when member is null => ExprType.Bool,
                ReferenceNamespace.Variable when itemVariables.Contains(name) => ItemReferenceType(world, member),
                ReferenceNamespace.Variable when member is null => findSymbol(kind, name)?.Type switch
                {
                    ManifestVocabulary.SymbolNumber or ManifestVocabulary.SymbolInteger => ExprType.Number,
                    ManifestVocabulary.SymbolText => ExprType.Text,
                    _ => null,
                },
                ReferenceNamespace.Faction => member switch
                {
                    null or Name => ExprType.Text,
                    Standing => ExprType.Number,
                    Tier => ExprType.Tier,
                    _ => null,
                },
                ReferenceNamespace.Item => member is null or Name
                    ? ExprType.Text
                    : ItemPropertyType(world, name, member),
                _ => null,
            };
        }
        else if (reference.Kind == ReferenceNamespace.Scene)
        {
            Owner();
            Add(reference.Name, TalemarkClassificationKind.Identifier);
            if (reference.Member is { } property)
                Property(property);
        }
        else
        {
            var ownerIsScene = findSymbol(AuthoringSymbolKind.Scene, owner) is not null;
            Owner(ownerIsScene ? AuthoringSymbolKind.Scene : AuthoringSymbolKind.Character);
            var isName = TryGetNamePart(name, out _);
            var isStat = member is null && name != Pronoun && !isName && name != Inventory && name != Visits;
            Property(reference.Name, isStat ? AuthoringSymbolKind.Stat : null);
            if (reference.Member is { } property)
                Property(property);
            if (reference.SubMember is { } subProperty)
                Property(subProperty);

            if (!ownerIsScene &&
                (owner == Player || findSymbol(AuthoringSymbolKind.Character, owner) is not null))
            {
                if (isStat && findSymbol(AuthoringSymbolKind.Stat, name) is not null)
                    type = ExprType.Number;
                else if (isName && member is null || name == Pronoun &&
                    (member is null || PronounProperties.Contains(member) &&
                        (member != PossessivePronoun || subMember is not null && PossessiveProperties.Contains(subMember))))
                    type = ExprType.Text;
            }
        }

        return new(type, slots.ToArray());
    }

    internal static ExprType? ItemPropertyType(WorldDefinition? world, string item, string property) =>
        ItemPropertyType(world?.Items.GetValueOrDefault(new ItemId(item))?.CustomProperties.GetValueOrDefault(property));

    private static ExprType? ItemPropertyType(ItemPropertyValue? value) => value switch
    {
        ItemPropertyValue.Number => ExprType.Number,
        ItemPropertyValue.Boolean => ExprType.Bool,
        ItemPropertyValue.Text => ExprType.Text,
        _ => null,
    };

    private static ExprType? ItemReferenceType(WorldDefinition? world, string? property)
    {
        if (property is null or Name) return ExprType.Text;
        var kinds = world?.Items.Values
            .Select(item => item.CustomProperties.GetValueOrDefault(property))
            .OfType<ItemPropertyValue>()
            .Select(ItemPropertyType).Distinct().Take(2).ToArray();
        return kinds is { Length: 1 } ? kinds[0] : null;
    }
}
