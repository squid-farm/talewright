using Talewright.Core.State;

namespace Talewright.Runtime;

internal static class LoopItemBindings
{
    internal static IReadOnlyDictionary<string, string>? ForPass(
        IReadOnlyDictionary<string, string>? outer, string? name, ItemReference item)
    {
        if (name is null)
            return outer;
        var bindings = outer is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(outer, StringComparer.Ordinal);
        bindings[name] = item.Encode();
        return bindings;
    }
}
