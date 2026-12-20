using Talewright.Runtime;
using Talewright.Runtime.Saves;
using Talewright.Talemark.Model;

namespace Talewright.Player.Saves;

internal static class CheckpointSaveGuard
{
    public static Task CheckQuickAsync(ISaveStore store, StoryDefinition story) =>
        CheckAsync(() => store.ReadQuickAsync(story.Id), story, "Quick Save checkpoint");

    public static Task CheckTriggerAsync(ISaveStore store, StoryDefinition story) =>
        CheckAsync(async () => (await store.ReadTriggerAsync(story.Id)).Data, story, "trigger checkpoint");

    private static async Task CheckAsync(Func<Task<byte[]>> read, StoryDefinition story, string name)
    {
        byte[] existing;
        try
        {
            existing = await read();
        }
        catch (FileNotFoundException)
        {
            return;
        }
        catch (InvalidDataException ex)
        {
            throw CannotReplace(name, ex);
        }

        try
        {
            _ = StoryHistory.Restore(story, existing);
        }
        catch (InvalidDataException ex)
        {
            throw CannotReplace(name, ex);
        }
    }

    private static InvalidDataException CannotReplace(string name, InvalidDataException error) =>
        new($"The existing {name} cannot be loaded with this story, so it was not replaced. Open it with the story or version that created it; if available, export it from Saves. {error.Message}", error);
}
