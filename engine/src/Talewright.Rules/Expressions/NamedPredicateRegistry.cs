using Talewright.Core.State;
using Talewright.Core.Identity;

namespace Talewright.Rules.Expressions;

/// <summary>
/// Named predicates are the C# escape hatch for conditions too complex for inline expressions
/// (<c>@CanPickLock</c> in a story). Register them before compiling a story so references can be validated.
/// </summary>
public sealed class NamedPredicateRegistry
{
    private readonly Dictionary<string, Func<IGameStateView, bool>> _predicates = new(StringComparer.Ordinal);
    private readonly NamedPredicateRegistry? _parent;
    private readonly Func<PlainTextTemplate, EvaluationContext, string>? _renderPlainText;

    public NamedPredicateRegistry()
    {
    }

    private NamedPredicateRegistry(NamedPredicateRegistry parent,
        Func<PlainTextTemplate, EvaluationContext, string> renderPlainText)
    {
        _parent = parent;
        _renderPlainText = renderPlainText;
    }

    public static NamedPredicateRegistry Empty => new();

    public NamedPredicateRegistry Register(string name, Func<IGameStateView, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!IdentifierRules.IsValid(name))
        {
            throw new ArgumentException("Predicate names must use ASCII letters, digits or underscores, start with a letter or underscore, and use single dots or hyphens only between name segments.", nameof(name));
        }

        _predicates[name] = predicate;
        return this;
    }

    public bool Contains(string name) => _predicates.ContainsKey(name) || (_parent?.Contains(name) ?? false);

    public IEnumerable<string> Names => _parent is null
        ? _predicates.Keys
        : _parent.Names.Concat(_predicates.Keys).Distinct(StringComparer.Ordinal);

    public bool Evaluate(string name, IGameStateView state)
    {
        if (_predicates.TryGetValue(name, out var predicate))
            return predicate(state);
        if (_parent is not null)
            return _parent.Evaluate(name, state);
        throw new KeyNotFoundException($"Named predicate '@{name}' is not registered.");
    }

    public Func<PlainTextTemplate, EvaluationContext, string>? RenderPlainText =>
        _renderPlainText ?? _parent?.RenderPlainText;

    public NamedPredicateRegistry WithPlainTextRenderer(
        Func<PlainTextTemplate, EvaluationContext, string>? renderPlainText) =>
        renderPlainText is null || ReferenceEquals(RenderPlainText, renderPlainText)
            ? this
            : new NamedPredicateRegistry(this, renderPlainText);
}
