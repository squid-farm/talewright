using Talewright.Core;
using Talewright.Core.Identity;
using Talewright.Core.World;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Analysis;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Vocabulary;

namespace Talewright.Talemark.Parsing;

internal sealed record VariableDeclaration(VarId Id, string Expression, bool Numeric, SourceLocation Location)
{
    public IReadOnlyList<LoopNameInfo> LoopNames { get; init; } = [];
}

internal static class VariableDiscovery
{
    internal static HashSet<VarId> Resolve(WorldDefinition manifest, HashSet<FlagId> flags,
        HashSet<SceneId> scenes, IReadOnlyList<VariableDeclaration> declarations,
        Dictionary<VarId, ExactNumber> numbers, Dictionary<VarId, string> text,
        CompilerOptions options, DiagnosticBag diagnostics, HashSet<VarId> itemVariables)
    {
        var first = declarations.DistinctBy(declaration => declaration.Id)
            .Where(declaration => !numbers.ContainsKey(declaration.Id) && !text.ContainsKey(declaration.Id)).ToArray();
        var unresolved = first.Select(declaration => declaration.Id).ToHashSet();
        var world = new WorldDefinition(manifest.Ruleset, manifest.Characters.Values, manifest.ItemsInDeclarationOrder,
            manifest.Factions.Values, flags, numbers, text, manifest.InitialFlags, manifest.TalemarkVersion);
        var symbols = new StorySymbols
        {
            World = world, Flags = flags, Scenes = scenes,
            Variables = numbers.Keys.Concat(text.Keys).Concat(unresolved).ToHashSet(),
            UnresolvedVariables = unresolved, Predicates = options.Predicates, Modifiers = options.Modifiers,
            ItemVariables = itemVariables,
        };
        var syntax = first.Where(declaration => !declaration.Numeric).ToDictionary(declaration => declaration.Id,
            declaration =>
            {
                var diagnostics = new DiagnosticBag();
                return ExpressionSyntaxParser.ParseExpression(
                    Lexer.Tokenize(declaration.Expression, manifest.TalemarkVersion),
                    declaration.Expression.Length, declaration.Location.Offset, diagnostics, sumOnly: true,
                    allowSkillChecks: true);
            });
        var dependents = new Dictionary<VarId, List<VariableDeclaration>>();
        var pendingDependencies = new Dictionary<VarId, int>();
        var dynamicDependencies = new List<VariableDeclaration>();
        var ready = new Queue<VariableDeclaration>();
        var dependencies = new HashSet<VarId>();
        foreach (var declaration in first)
        {
            if (declaration.Numeric)
            {
                ready.Enqueue(declaration);
                continue;
            }

            dependencies.Clear();
            var hasDynamicDependencies = false;
            CollectReferences(syntax[declaration.Id].Root, syntax[declaration.Id].Tokens,
                dependencies, ref hasDynamicDependencies);
            if (hasDynamicDependencies)
                dynamicDependencies.Add(declaration);
            var pendingCount = 0;
            foreach (var dependency in dependencies)
            {
                if (!unresolved.Contains(dependency)) continue;
                pendingCount++;
                if (!dependents.TryGetValue(dependency, out var waiting))
                    dependents.Add(dependency, waiting = []);
                waiting.Add(declaration);
            }
            if (pendingCount == 0)
                ready.Enqueue(declaration);
            else
                pendingDependencies.Add(declaration.Id, pendingCount);
        }

        void ResolveDependents(VarId resolved)
        {
            if (!dependents.TryGetValue(resolved, out var waiting)) return;
            foreach (var dependent in waiting)
            {
                if (--pendingDependencies[dependent.Id] == 0)
                    ready.Enqueue(dependent);
            }
        }

        bool TryResolve(VariableDeclaration declaration)
        {
            var id = declaration.Id;
            symbols.LoopNameInfos = declaration.LoopNames;
            // Arithmetic and compound assignment constrain a variable to numbers, including self-increments.
            var expression = declaration.Numeric ? null :
                ExpressionBinder.Bind(syntax[id], symbols, new DiagnosticBag(), declaration.Location.Offset,
                    createSkillCheckIdentity: static (_, _) => default);
            var type = declaration.Numeric ? ExprType.Number : expression?.Type;
            if (type is not (ExprType.Number or ExprType.Text)) return false;

            if (!declaration.Numeric && ExpressionBinder.IsItemSource(syntax[id].Root, expression))
                itemVariables.Add(id);
            if (type == ExprType.Text) text.Add(id, "");
            else numbers.Add(id, ExactNumber.Zero);
            unresolved.Remove(id);
            ResolveDependents(id);
            return true;
        }

        void ResolveReady()
        {
            while (ready.TryDequeue(out var declaration))
            {
                if (unresolved.Contains(declaration.Id))
                    TryResolve(declaration);
            }
        }

        ResolveReady();
        bool resolvedDynamic;
        do
        {
            resolvedDynamic = false;
            foreach (var declaration in dynamicDependencies)
            {
                if (unresolved.Contains(declaration.Id) && TryResolve(declaration))
                    resolvedDynamic = true;
            }
            ResolveReady();
        } while (resolvedDynamic && unresolved.Count > 0);

        foreach (var declaration in first.Where(declaration => unresolved.Contains(declaration.Id)))
            diagnostics.Error(CompilerDiagnosticCodes.UnresolvedVariableType,
                $"Cannot infer a numeric or text type for variable '{declaration.Id}'. Declare an initial value under 'vars' in story.talewright.yaml.",
                declaration.Location);
        return unresolved;
    }

    private static void CollectReferences(ExpressionNode root, TokenBuffer tokens, HashSet<VarId> references,
        ref bool hasDynamicDependencies)
    {
        var pending = new Stack<ExpressionNode>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            switch (node)
            {
                case ReferenceExpressionNode { Kind: ReferenceNamespace.Variable } reference:
                    references.Add(new VarId(tokens.Source[reference.Name.Start..reference.Name.End]));
                    break;
                case TextExpressionNode text:
                    CollectTextReferences(text.Literal, tokens.TalemarkVersion, references,
                        ref hasDynamicDependencies);
                    break;
                case ParenthesizedExpressionNode parenthesized:
                    pending.Push(parenthesized.Inner);
                    break;
                case SkillCheckExpressionNode { Difficulty: { } difficulty }:
                    pending.Push(difficulty);
                    break;
                case HasItemExpressionNode { Quantity: { } quantity }:
                    pending.Push(quantity);
                    break;
                case UnaryExpressionNode unary:
                    pending.Push(unary.Operand);
                    break;
                case BinaryExpressionNode binary:
                    pending.Push(binary.Left);
                    pending.Push(binary.Right);
                    break;
            }
        }
    }

    private static void CollectTextReferences(QuotedStringSyntax.Result literal, int talemarkVersion,
        HashSet<VarId> references, ref bool hasDynamicDependencies)
    {
        for (var index = 0; index < literal.Value.Length; index++)
        {
            if (literal.Value[index] != '{' || literal.EscapedBraceIndexes.Contains(index)) continue;
            var close = PlainTextTemplateSyntax.FindClose(literal.Value, index);
            if (close < 0) return;

            var expression = literal.Value[(index + 1)..close];
            if (InlineParser.TryReadReusableUse(expression, out _))
            {
                hasDynamicDependencies = true;
            }
            else
            {
                var tokens = Lexer.Tokenize(expression, talemarkVersion);
                var syntax = ExpressionSyntaxParser.ParseSubstitution(tokens, expression.Length,
                    offset => new SourceLocation("", 1, offset + 1), new DiagnosticBag());
                CollectReferences(syntax.Value, tokens, references, ref hasDynamicDependencies);
                foreach (var modifier in syntax.Modifiers)
                {
                    if (modifier.ArgumentLiteral is { } argument)
                        CollectTextReferences(argument, talemarkVersion, references, ref hasDynamicDependencies);
                    if (modifier.PluralArgumentLiteral is { } plural)
                        CollectTextReferences(plural, talemarkVersion, references, ref hasDynamicDependencies);
                }
            }

            index = close;
        }
    }

    internal static IReadOnlyDictionary<VarId, ItemId> StaticallyKnownItemVariables(
        IReadOnlyList<VariableDeclaration> declarations, IReadOnlySet<VarId> itemVariables, int talemarkVersion,
        IReadOnlyDictionary<VarId, ItemId> initialItems)
    {
        var knownItems = initialItems.Where(pair => itemVariables.Contains(pair.Key)).ToDictionary();
        foreach (var group in declarations.Where(declaration => itemVariables.Contains(declaration.Id))
                     .GroupBy(declaration => declaration.Id))
        {
            ItemId? item = knownItems.TryGetValue(group.Key, out var initial) ? initial : null;
            var isKnown = true;
            foreach (var declaration in group)
            {
                if (declaration.Numeric)
                {
                    isKnown = false;
                    break;
                }

                var tokens = Lexer.Tokenize(declaration.Expression, talemarkVersion);
                var syntax = ExpressionSyntaxParser.ParseExpression(tokens, declaration.Expression.Length,
                    declaration.Location.Offset, new DiagnosticBag(), sumOnly: true, allowSkillChecks: true);
                var source = syntax.Root;
                while (source is ParenthesizedExpressionNode parenthesized)
                    source = parenthesized.Inner;
                if (syntax.HasErrors ||
                    source is not ReferenceExpressionNode { Kind: ReferenceNamespace.Item, Member: null } reference)
                {
                    isKnown = false;
                    break;
                }

                var value = new ItemId(tokens.Source[reference.Name.Start..reference.Name.End]);
                if (item is { } existing && existing != value)
                {
                    isKnown = false;
                    break;
                }
                item = value;
            }

            if (isKnown && item is { } known)
                knownItems[group.Key] = known;
            else
                knownItems.Remove(group.Key);
        }

        return knownItems;
    }
}
