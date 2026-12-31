using Talewright.Runtime;
using Talewright.Runtime.Saves;
using Talewright.Testing;

namespace Talewright.Player.E2E.Tests;

public sealed class AutosaveRecoveryTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"talewright-recovery-{Guid.NewGuid():N}");

    [Fact]
    public async Task Rejected_autosave_is_preserved_exactly_before_the_new_autosave_is_written()
    {
        var story = TestStories.Linear.Compile();
        var store = new FileSaveStore(_directory);
        byte[] previous = [0, 255, 1, 2];
        byte[] currentQuick = [6];
        byte[] currentNamed = [7];
        await store.WriteAutosaveAsync(story.Id, previous);
        await store.WriteQuickAsync(story.Id, currentQuick);
        await store.WriteAsync(story.Id, "Existing", currentNamed);
        await using var playthrough = new StoryPlaythrough(story, seed: 1, saveStore: store);

        var result = await playthrough.CheckAutosaveForResumeAsync();
        Assert.IsType<InvalidDataException>(result.Error);
        playthrough.Start();
        await playthrough.WaitForSaveOperationsAsync();

        Assert.False(playthrough.AutosaveRecoveryNeedsPreservation);
        Assert.StartsWith("Recovered autosave ", playthrough.RecoveredAutosaveSlot);
        Assert.Equal(previous, await store.ReadAsync(story.Id, playthrough.RecoveredAutosaveSlot!));
        Assert.NotEqual(previous, await store.ReadAutosaveAsync(story.Id));
        Assert.Equal(currentQuick, await store.ReadQuickAsync(story.Id));
        Assert.Equal(currentNamed, await store.ReadAsync(story.Id, "Existing"));
        Assert.Equal(2, (await store.ListAsync(story.Id)).Count);

        await playthrough.RetryAutosaveAsync();
        Assert.Equal(previous, await store.ReadAsync(story.Id, playthrough.RecoveredAutosaveSlot!));
        Assert.Equal(2, (await store.ListAsync(story.Id)).Count);
    }

    [Fact]
    public async Task A_failed_recovery_copy_never_overwrites_the_autosave_and_can_be_retried()
    {
        var story = TestStories.Linear.Compile();
        var fileStore = new FileSaveStore(_directory);
        byte[] previous = [1, 2, 3];
        await fileStore.WriteAutosaveAsync(story.Id, previous);
        var store = new FaultingSaveStore(fileStore) { FailNamedWrite = true };
        await using var playthrough = new StoryPlaythrough(story, seed: 1, saveStore: store);

        Assert.IsType<InvalidDataException>((await playthrough.CheckAutosaveForResumeAsync()).Error);
        playthrough.Start();
        await playthrough.WaitForSaveOperationsAsync();

        Assert.IsType<IOException>(playthrough.AutosaveError);
        Assert.True(playthrough.AutosaveRecoveryNeedsPreservation);
        Assert.Equal(0, store.AutosaveWrites);
        Assert.Equal(previous, await fileStore.ReadAutosaveAsync(story.Id));
        Assert.Empty(await fileStore.ListAsync(story.Id));

        store.FailNamedWrite = false;
        await playthrough.RetryAutosaveAsync();
        Assert.Equal(previous, await fileStore.ReadAsync(story.Id, playthrough.RecoveredAutosaveSlot!));
        Assert.NotEqual(previous, await fileStore.ReadAutosaveAsync(story.Id));
    }

    [Fact]
    public async Task An_unreadable_autosave_is_not_replaced_and_reading_is_retried()
    {
        var story = TestStories.Linear.Compile();
        var fileStore = new FileSaveStore(_directory);
        byte[] previous = [1, 2, 3];
        await fileStore.WriteAutosaveAsync(story.Id, previous);
        var store = new FaultingSaveStore(fileStore) { FailAutosaveRead = true };
        await using var playthrough = new StoryPlaythrough(story, seed: 1, saveStore: store);

        var result = await playthrough.CheckAutosaveForResumeAsync();
        Assert.IsType<IOException>(result.Error);
        Assert.True(result.CanRetryCheck);
        playthrough.Start();
        await playthrough.WaitForSaveOperationsAsync();

        Assert.IsType<IOException>(playthrough.AutosaveError);
        Assert.Equal(0, store.AutosaveWrites);
        Assert.Equal(previous, await fileStore.ReadAutosaveAsync(story.Id));

        store.FailAutosaveRead = false;
        await playthrough.RetryAutosaveAsync();
        Assert.Equal(previous, await fileStore.ReadAsync(story.Id, playthrough.RecoveredAutosaveSlot!));
        Assert.NotEqual(previous, await fileStore.ReadAutosaveAsync(story.Id));
    }

    [Fact]
    public async Task A_missing_autosave_needs_no_recovery_copy()
    {
        var story = TestStories.Linear.Compile();
        var store = new FileSaveStore(_directory);
        await using var playthrough = new StoryPlaythrough(story, seed: 1, saveStore: store);

        var result = await playthrough.CheckAutosaveForResumeAsync();
        Assert.Null(result.Error);
        Assert.Null(result.History);
        playthrough.Start();
        await playthrough.WaitForSaveOperationsAsync();

        Assert.False(playthrough.AutosaveRecoveryNeedsPreservation);
        Assert.Null(playthrough.RecoveredAutosaveSlot);
        Assert.NotEmpty(await store.ReadAutosaveAsync(story.Id));
        Assert.Empty(await store.ListAsync(story.Id));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(StoryHistory.MaxSaveBytes + 1)]
    public async Task Empty_or_oversized_autosaves_are_left_untouched(int length)
    {
        var story = TestStories.Linear.Compile();
        var fileStore = new FileSaveStore(_directory);
        await fileStore.WriteAutosaveAsync(story.Id, [1]);
        var path = Directory.EnumerateFiles(_directory, "autosave" + SaveFormat.FileExtension, SearchOption.AllDirectories).Single();
        using (var file = File.Open(path, FileMode.Truncate))
        {
            file.SetLength(length);
        }

        var store = new FaultingSaveStore(fileStore);
        await using var playthrough = new StoryPlaythrough(story, seed: 1, saveStore: store);
        Assert.IsType<InvalidDataException>((await playthrough.CheckAutosaveForResumeAsync()).Error);
        playthrough.Start();
        await playthrough.WaitForSaveOperationsAsync();

        Assert.True(playthrough.AutosaveRecoveryNeedsPreservation);
        Assert.IsType<InvalidDataException>(playthrough.AutosaveError);
        Assert.Equal(0, store.AutosaveWrites);
        Assert.Equal(length, new FileInfo(path).Length);
        Assert.Empty(await fileStore.ListAsync(story.Id));
    }

    [Fact]
    public async Task A_stale_recovery_copy_does_not_replace_the_restarted_playthrough_autosave()
    {
        var story = TestStories.Linear.Compile();
        var fileStore = new FileSaveStore(_directory);
        byte[] previous = [1, 2];
        await fileStore.WriteAutosaveAsync(story.Id, previous);
        var store = new FaultingSaveStore(fileStore) { BlockNamedWrite = true };
        await using var playthrough = new StoryPlaythrough(story, seed: 1, saveStore: store);
        Assert.IsType<InvalidDataException>((await playthrough.CheckAutosaveForResumeAsync()).Error);
        playthrough.Start();
        await store.NamedWriteStarted.Task;

        playthrough.Restart();
        store.ReleaseNamedWrite.TrySetResult();
        await playthrough.WaitForSaveOperationsAsync();

        Assert.Equal(previous, await fileStore.ReadAsync(story.Id, playthrough.RecoveredAutosaveSlot!));
        var saved = StoryHistory.Restore(story, await fileStore.ReadAutosaveAsync(story.Id));
        Assert.Equal(playthrough.Current.Scene, saved.Current.Scene);
        Assert.Equal(playthrough.Cursor, saved.Cursor);
    }

    [Fact]
    public async Task A_failed_new_autosave_keeps_the_recovery_copy_for_the_next_retry()
    {
        var story = TestStories.Linear.Compile();
        var fileStore = new FileSaveStore(_directory);
        byte[] previous = [1, 2];
        await fileStore.WriteAutosaveAsync(story.Id, previous);
        var store = new FaultingSaveStore(fileStore) { FailAutosaveWrite = true };
        await using var playthrough = new StoryPlaythrough(story, seed: 1, saveStore: store);
        Assert.IsType<InvalidDataException>((await playthrough.CheckAutosaveForResumeAsync()).Error);
        playthrough.Start();
        await playthrough.WaitForSaveOperationsAsync();

        Assert.IsType<IOException>(playthrough.AutosaveError);
        Assert.False(playthrough.AutosaveRecoveryNeedsPreservation);
        Assert.Equal(previous, await fileStore.ReadAutosaveAsync(story.Id));
        Assert.Equal(previous, await fileStore.ReadAsync(story.Id, playthrough.RecoveredAutosaveSlot!));
        store.FailAutosaveWrite = false;

        await playthrough.RetryAutosaveAsync();

        Assert.NotEqual(previous, await fileStore.ReadAutosaveAsync(story.Id));
        Assert.Single(await fileStore.ListAsync(story.Id));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private sealed class FaultingSaveStore(ISaveStore inner) : ISaveStore
    {
        public bool FailAutosaveRead { get; set; }
        public bool FailNamedWrite { get; set; }
        public bool FailAutosaveWrite { get; set; }
        public bool BlockNamedWrite { get; set; }
        public int AutosaveWrites { get; private set; }
        public TaskCompletionSource NamedWriteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseNamedWrite { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<string>> ListAsync(string storyId) => inner.ListAsync(storyId);
        public Task<byte[]> ReadAsync(string storyId, string slot) => inner.ReadAsync(storyId, slot);
        public Task<byte[]> ReadQuickAsync(string storyId) => inner.ReadQuickAsync(storyId);
        public Task WriteQuickAsync(string storyId, byte[] data) => inner.WriteQuickAsync(storyId, data);

        public Task<byte[]> ReadAutosaveAsync(string storyId) => FailAutosaveRead
            ? Task.FromException<byte[]>(new IOException("Read failed."))
            : inner.ReadAutosaveAsync(storyId);

        public Task<TriggerSave> ReadTriggerAsync(string storyId) => inner.ReadTriggerAsync(storyId);

        public Task WriteTriggerAsync(string storyId, TriggerSave save) => inner.WriteTriggerAsync(storyId, save);

        public async Task WriteAsync(string storyId, string slot, byte[] data, bool overwrite = false)
        {
            if (BlockNamedWrite)
            {
                BlockNamedWrite = false;
                NamedWriteStarted.TrySetResult();
                await ReleaseNamedWrite.Task;
            }
            if (FailNamedWrite) throw new IOException("Recovery copy failed.");
            await inner.WriteAsync(storyId, slot, data, overwrite);
        }

        public Task WriteAutosaveAsync(string storyId, byte[] data)
        {
            AutosaveWrites++;
            return FailAutosaveWrite
                ? Task.FromException(SetFailAndReturn())
                : inner.WriteAutosaveAsync(storyId, data);
        }

        private IOException SetFailAndReturn()
        {
            FailAutosaveWrite = false;
            return new IOException("Autosave failed.");
        }
    }
}
