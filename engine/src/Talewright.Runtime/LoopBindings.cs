using Talewright.Core.State;
using Talewright.Rules.Expressions;

namespace Talewright.Runtime;

internal static class LoopBindings
{
    /// <summary>An inventory loop binds the pass's held item as <c>ItemReference</c> text.</summary>
    internal static Value Item(ItemReference item) => Value.Of(item.Encode());

    /// <summary>A counted loop binds the 1-based number of a zero-based pass.</summary>
    internal static Value PassNumber(int pass) => Value.Of(pass + 1);

    /// <summary>Adds a named loop's value for one pass to the outer loops' bindings.</summary>
    internal static IReadOnlyDictionary<string, Value>? ForPass(
        IReadOnlyDictionary<string, Value>? outer, string? name, Value value)
    {
        if (name is null)
            return outer;
        var bindings = outer is null
            ? new Dictionary<string, Value>(StringComparer.Ordinal)
            : new Dictionary<string, Value>(outer, StringComparer.Ordinal);
        bindings[name] = value;
        return bindings;
    }
}
