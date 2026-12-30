using System.Security.Cryptography;
using System.Text;
using Talewright.Runtime.Saves;

namespace Talewright.Runtime;

internal static class LoopChoiceKey
{
    internal static string For(string choiceKey, string itemId, int groupIndex)
    {
        ArgumentException.ThrowIfNullOrEmpty(choiceKey);
        ArgumentException.ThrowIfNullOrEmpty(itemId);
        ArgumentOutOfRangeException.ThrowIfNegative(groupIndex);

        var key = $"{choiceKey}:{itemId}:{groupIndex}";
        if (key.Length <= SaveFormat.MaxChoiceKeyLength)
        {
            return key;
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return $"{choiceKey}:h{Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant()}";
    }
}
