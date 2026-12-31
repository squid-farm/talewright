using Talewright.Core.World;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Parsing;
using Talewright.Talemark.Vocabulary;
using static Talewright.Talemark.Vocabulary.ExpressionVocabulary;

namespace Talewright.Talemark.Analysis;

internal sealed record ReferenceResolution(Func<AuthoringSymbolKind, string, AuthoringSymbol?> FindSymbol,
    WorldDefinition? World, IReadOnlySet<string> ItemVariables)
{
    internal NamedReference Resolve(ReferenceExpressionNode reference, string text, IReadOnlyList<LoopBinding> loopNames) =>
        NamedReference.Resolve(reference, text, FindSymbol, World, ItemVariables, loopNames);
}

internal sealed class ExpressionReferences
{
    internal List<NameOccurrence> Names { get; } = [];
    internal Dictionary<int, (ReferenceSlot Slot, SourceRange Range)> Slots { get; } = [];
    internal Dictionary<ExpressionSpan, ExprType?> ValueTypes { get; } = [];

    internal static ExpressionReferences Collect(ExpressionSiteSource source, ReferenceResolution resolution)
    {
        var result = new ExpressionReferences();
        var map = new ExpressionSourceMap(source);
        var diagnostics = new DiagnosticBag();
        SourceLocation Locate(int offset) => map.Map(offset, 0).Start;
        string Text(ExpressionSpan span) => source.Text[span.Start..span.End];
        void Add(AuthoringSymbolKind kind, ExpressionSpan span)
        {
            if (span.Length > 0) result.Names.Add(new(kind, Text(span), map.Map(span.Start, span.Length), false));
        }

        void Slot(ReferenceSlot slot)
        {
            if (slot.Span.Length == 0) return;
            var range = map.Map(slot.Span.Start, slot.Span.Length);
            result.Slots[slot.Span.Start] = (slot, range);
            if (slot.Symbol is { } symbol)
                result.Names.Add(new(symbol, Text(slot.Span), range, false));
        }

        bool ItemComparisonLeft(ExpressionNode node)
        {
            while (node is ParenthesizedExpressionNode parenthesized) node = parenthesized.Inner;
            return node switch
            {
                ReferenceExpressionNode { Kind: ReferenceNamespace.Item, Member: null } => true,
                ReferenceExpressionNode { Kind: ReferenceNamespace.Variable } variable =>
                    (variable.Member is null || Text(variable.Member.Value) == Name) &&
                    resolution.ItemVariables.Contains(Text(variable.Name)),
                InventoryItemNameExpressionNode => true,
                _ => false,
            };
        }

        string? ItemOperand(ExpressionSpan span)
        {
            var value = Text(span);
            var separator = value.IndexOf(Separator);
            if (separator < 0)
            {
                Slot(new(span, TalemarkClassificationKind.Identifier, AuthoringSymbolKind.Item));
                return value;
            }

            var prefixLength = value.AsSpan(0, separator).TrimEnd().Length;
            Slot(new(new(span.Start, prefixLength), TalemarkClassificationKind.Namespace));
            var nameStart = separator + 1;
            while (nameStart < value.Length && char.IsWhiteSpace(value[nameStart])) nameStart++;
            Slot(new(new(span.Start + nameStart, span.Length - nameStart), TalemarkClassificationKind.Identifier,
                AuthoringSymbolKind.Variable));
            return null;
        }

        void InventoryOwner(ExpressionSpan span) =>
            Slot(new(span, TalemarkClassificationKind.Namespace, AuthoringSymbolKind.Character));

        void Reference(ReferenceExpressionNode reference, bool assignment = false)
        {
            var resolved = resolution.Resolve(reference, source.Text, source.LoopNames);
            if (!assignment)
                result.ValueTypes[reference.Span] = resolved.ValueType;
            foreach (var slot in resolved.Slots)
                Slot(slot);
        }

        void Expression(ExpressionNode? node)
        {
            switch (node)
            {
                case ParenthesizedExpressionNode parenthesized: Expression(parenthesized.Inner); break;
                case UnaryExpressionNode unary: Expression(unary.Operand); break;
                case BinaryExpressionNode binary:
                    Expression(binary.Left);
                    Expression(binary.Right);
                    if (binary.Operator is BinaryOp.Equal or BinaryOp.NotEqual && ItemComparisonLeft(binary.Left))
                    {
                        if (binary.Right is NameExpressionNode itemComparison)
                            Slot(new(itemComparison.Name, TalemarkClassificationKind.Identifier, AuthoringSymbolKind.Item));
                        else if (binary.Right is BooleanExpressionNode boolean)
                            Slot(new(boolean.Span, TalemarkClassificationKind.Identifier, AuthoringSymbolKind.Item));
                    }
                    break;
                case SkillCheckExpressionNode skillCheck:
                    if (skillCheck.Actor is { } actor)
                        Add(AuthoringSymbolKind.Character, actor);
                    Add(AuthoringSymbolKind.Stat, skillCheck.Skill);
                    Expression(skillCheck.Difficulty);
                    break;
                case PlayerVisitedExpressionNode visited:
                    Add(AuthoringSymbolKind.Character, visited.Character);
                    Add(AuthoringSymbolKind.Scene, visited.Scene);
                    break;
                case InventoryItemPropertyExpressionNode property:
                    InventoryOwner(property.Character);
                    var item = ItemOperand(property.Item);
                    Slot(new(property.Property, TalemarkClassificationKind.Property));
                    result.ValueTypes[property.Span] = Text(property.Property) == Count
                        ? ExprType.Number
                        : item is not null ? NamedReference.ItemPropertyType(resolution.World, item, Text(property.Property)) : null;
                    break;
                case InventoryItemNameExpressionNode itemName:
                    InventoryOwner(itemName.Character);
                    ItemOperand(itemName.Item);
                    result.ValueTypes[itemName.Span] = ExprType.Text;
                    break;
                case HasItemExpressionNode hasItem:
                    Add(AuthoringSymbolKind.Character, hasItem.Character);
                    ItemOperand(hasItem.Item);
                    Expression(hasItem.Quantity);
                    break;
                case ReferenceExpressionNode reference: Reference(reference); break;
            }
        }

        ExpressionNode ParseValue(int end) => source.Kind == ExpressionContextKind.Substitution
            ? ExpressionSyntaxParser.ParseSubstitution(source.Tokens, end, Locate, diagnostics).Value
            : ExpressionSyntaxParser.ParseExpression(source.Tokens, end, Locate, diagnostics, allowSkillChecks: true).Root;

        switch (source.Kind)
        {
            case ExpressionContextKind.Condition or ExpressionContextKind.Number or ExpressionContextKind.Substitution:
                var value = ParseValue(source.ExpressionLength);
                // An unfinished member does not change the identity of the name before its colon.
                if (value is ErrorExpressionNode && source.Tokens.Count >= 2 &&
                    source.Tokens[source.Tokens.Count - 2] is { Kind: TokenKind.Colon } colon &&
                    ParseValue(colon.Offset) is ReferenceExpressionNode partial &&
                    NamedReference.NameKind(partial.Kind) is not null)
                    value = partial;
                Expression(value);
                break;
            case ExpressionContextKind.Effects:
                foreach (var effect in ExpressionSyntaxParser.ParseEffects(source.Tokens, source.ExpressionLength,
                             Locate, diagnostics, allowSkillChecks: true).Effects)
                {
                    switch (effect)
                    {
                        case SetFlagEffectSyntax setFlag:
                            Slot(new(setFlag.Flag, TalemarkClassificationKind.Identifier, AuthoringSymbolKind.Flag));
                            break;
                        case GiveTakeEffectSyntax giveTake:
                            Add(AuthoringSymbolKind.Character, giveTake.Character);
                            ItemOperand(giveTake.Item);
                            Expression(giveTake.Quantity);
                            break;
                        case AssignmentEffectSyntax assignment:
                            Reference(new(assignment.Kind, assignment.Namespace, assignment.Target, assignment.Member, null,
                                assignment.Span), assignment: true);
                            Expression(assignment.Amount);
                            break;
                        case InventoryPropertyAssignmentEffectSyntax inventory:
                            InventoryOwner(inventory.Character);
                            ItemOperand(inventory.Item);
                            Slot(new(inventory.Property, TalemarkClassificationKind.Property));
                            Expression(inventory.Amount);
                            break;
                    }
                }
                break;
        }

        return result;
    }
}
