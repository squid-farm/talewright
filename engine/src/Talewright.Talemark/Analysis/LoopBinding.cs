using Talewright.Rules.Expressions;

namespace Talewright.Talemark.Analysis;

/// <summary>The kind of value a named <c>{for}</c> loop binds on each pass.</summary>
public enum LoopValueKind
{
    /// <summary>One held item group, read as an item reference.</summary>
    Item,

    /// <summary>The 1-based pass number.</summary>
    Number,
}

/// <summary>A named loop in scope. Its <see cref="Kind"/> decides how the name binds and reads.</summary>
public sealed record LoopBinding(string Name, SourceRange Declaration, string SourceDescription, LoopValueKind Kind)
{
    public ExprType ValueType => Kind switch
    {
        LoopValueKind.Item => ExprType.Text,
        LoopValueKind.Number => ExprType.Number,
        _ => throw Unknown(),
    };

    /// <summary>How diagnostics name this binding.</summary>
    public string Label => Kind switch
    {
        LoopValueKind.Item => $"Loop item '{Name}'",
        LoopValueKind.Number => $"Loop number '{Name}'",
        _ => throw Unknown(),
    };

    /// <summary>The completion detail for this binding.</summary>
    public string Detail => Kind switch
    {
        LoopValueKind.Item => $"loop item ({SourceDescription})",
        LoopValueKind.Number => "number (loop pass)",
        _ => throw Unknown(),
    };

    /// <summary>The hover text for this binding.</summary>
    public string Help => Kind switch
    {
        LoopValueKind.Item =>
            $"Loop item: one held group from `{SourceDescription}` (line {Declaration.Start.Line})",
        LoopValueKind.Number =>
            $"Loop number: the current pass, starting at 1 (line {Declaration.Start.Line}). Read-only.",
        _ => throw Unknown(),
    };

    private NotSupportedException Unknown() => new($"Unknown loop value kind '{Kind}'.");
}

internal static class LoopBindingScope
{
    /// <summary>The innermost binding with <paramref name="name"/>, or <see langword="null"/>.</summary>
    internal static LoopBinding? Find(this IReadOnlyList<LoopBinding> bindings, ReadOnlySpan<char> name)
    {
        for (var index = bindings.Count - 1; index >= 0; index--)
            if (name.SequenceEqual(bindings[index].Name))
                return bindings[index];
        return null;
    }
}
