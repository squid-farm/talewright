using Talewright.Runtime;
using Talewright.Runtime.Saves;
using Talewright.Talemark.Model;

namespace Talewright.BenchmarkDotNet;

internal static class BenchmarkSaveFixture
{
    public static StoryHistory RestoreAtRedoCursor(StoryDefinition story, ReadOnlySpan<byte> endSave, int cursor)
    {
        // Stage the new cursor in one replay, without the evidence and checkpoint from the old cursor.
        // Saving the resulting history regenerates both for the measured workload.
        var stagingSave = SaveFormat.Read(endSave) with
        {
            Cursor = cursor,
            ReplayEvidence = null,
            ReplayChoiceIdentities = null,
            Continuation = null,
        };
        return StoryHistory.Restore(story, SaveFormat.Write(stagingSave));
    }
}
