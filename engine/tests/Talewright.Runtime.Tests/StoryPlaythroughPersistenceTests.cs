using Talewright.Runtime.Saves;
using Talewright.Testing;

namespace Talewright.Runtime.Tests;

public sealed class StoryPlaythroughPersistenceTests
{
    [Fact]
    public async Task Headless_playthrough_saves_progress_and_commits_one_load_transition()
    {
        var story = TestStories.Linear.Compile();
        var store = new TestSaveStore();
        await using var playthrough = new StoryPlaythrough(story, seed: 7, saveStore: store);
        playthrough.Start();
        await playthrough.WaitForSaveOperationsAsync();
        playthrough.Choose("c0");
        var saved = playthrough.Save();
        await playthrough.SaveAsync("checkpoint");
        playthrough.Choose("c0");
        await playthrough.WaitForSaveOperationsAsync();

        var transitions = new List<StoryPlaythroughTransition>();
        playthrough.Transitioned += transitions.Add;
        var revisionBeforeLoad = playthrough.Revision;

        Assert.True(await playthrough.LoadAsync("checkpoint"));

        var restored = StoryHistory.Restore(story, saved);
        Assert.Equal(restored.Current.Scene, playthrough.Current.Scene);
        Assert.Equal(restored.Cursor, playthrough.Cursor);
        Assert.Equal(
            restored.State.GetCharacterDefinition(Talewright.Core.Identity.EntityId.Player).FullName,
            playthrough.State.GetCharacterDefinition(Talewright.Core.Identity.EntityId.Player).FullName);
        Assert.Equal(restored.Transcript.Select(frame => frame.Frame.Document.ToPlainText()),
            playthrough.Transcript.Select(frame => frame.Frame.Document.ToPlainText()));
        Assert.Equal(new[] { StoryPlaythroughTransitionType.Load }, transitions.Select(transition => transition.Type));
        Assert.Equal(revisionBeforeLoad + 1, transitions.Single().Revision);
    }

    [Fact]
    public async Task Failed_load_preserves_active_history_and_stored_bytes_without_a_transition()
    {
        var story = TestStories.Linear.Compile();
        var store = new TestSaveStore();
        await using var playthrough = new StoryPlaythrough(story, seed: 7, saveStore: store);
        playthrough.Start();
        await playthrough.WaitForSaveOperationsAsync();
        playthrough.Choose("c0");
        var before = playthrough.Save();
        byte[] rejected = [1, 2, 3];
        store.Named["broken"] = rejected;
        var transitions = new List<StoryPlaythroughTransition>();
        playthrough.Transitioned += transitions.Add;

        await Assert.ThrowsAsync<InvalidDataException>(() => playthrough.LoadAsync("broken"));

        Assert.Equal(before, playthrough.Save());
        Assert.Equal(rejected, store.Named["broken"]);
        Assert.Empty(transitions);
        Assert.IsType<InvalidDataException>(playthrough.SaveOperationError);
    }

    [Fact]
    public async Task Autosave_failure_is_reported_and_retry_saves_the_latest_progress()
    {
        var story = TestStories.Linear.Compile();
        var store = new TestSaveStore { FailNextAutosaveWrite = true };
        await using var playthrough = new StoryPlaythrough(story, seed: 7, saveStore: store);
        playthrough.Start();
        await playthrough.WaitForSaveOperationsAsync();

        Assert.IsType<IOException>(playthrough.AutosaveError);
        playthrough.Choose("c0");
        await playthrough.RetryAutosaveAsync();

        Assert.Null(playthrough.AutosaveError);
        var autosave = StoryHistory.Restore(story, store.Autosave!);
        Assert.Equal(playthrough.Current.Scene, autosave.Current.Scene);
        Assert.Equal(playthrough.Cursor, autosave.Cursor);
    }

    [Fact]
    public async Task Trigger_checkpoint_failure_is_reported_and_retry_writes_the_pending_trigger()
    {
        var story = TestStories.AutosaveOptOut("trigger-retry").Compile();
        var store = new TestSaveStore { FailNextTriggerWrite = true };
        await using var playthrough = new StoryPlaythrough(story, seed: 7, saveStore: store);
        playthrough.Start();
        playthrough.Choose("c0");
        await playthrough.WaitForSaveOperationsAsync();

        Assert.IsType<IOException>(playthrough.TriggerSaveError);
        Assert.True(playthrough.TriggerSavePending);
        Assert.NotNull(playthrough.PendingTriggerSave);

        await playthrough.RetryTriggerSaveAsync();

        Assert.Null(playthrough.TriggerSaveError);
        Assert.False(playthrough.TriggerSavePending);
        Assert.Equal("checkpoint", store.Trigger?.TriggerId);
        var restored = StoryHistory.Restore(story, store.Trigger!.Data);
        Assert.Equal(playthrough.Current.Scene, restored.Current.Scene);
        Assert.Equal(playthrough.Cursor, restored.Cursor);
    }

    [Theory]
    [InlineData("restart")]
    [InlineData("replace")]
    [InlineData("dispose")]
    public async Task Stale_autosave_completion_cannot_update_restarted_replaced_or_disposed_playthrough(string operation)
    {
        var story = TestStories.Linear.Compile();
        var store = new TestSaveStore { BlockNextAutosaveWrite = true, FailNextAutosaveWrite = true };
        var playthrough = new StoryPlaythrough(story, seed: 7, saveStore: store);
        var notifications = 0;
        playthrough.SaveStateChanged += () => notifications++;
        playthrough.Start();
        await store.AutosaveWriteStarted.Task;
        var notificationsBeforeStaleCompletion = notifications;

        Task? disposal = null;
        byte[]? historyAfterReplacement = null;
        switch (operation)
        {
            case "restart":
                playthrough.Restart();
                historyAfterReplacement = playthrough.Save();
                break;
            case "replace":
                playthrough.ReplaceHistory(new StoryHistory(story, 19));
                historyAfterReplacement = playthrough.Save();
                break;
            case "dispose":
                disposal = playthrough.DisposeAsync().AsTask();
                break;
        }

        store.ReleaseAutosaveWrite.TrySetResult();
        await playthrough.WaitForSaveOperationsAsync();
        if (disposal is not null) await disposal;

        Assert.Null(playthrough.AutosaveError);
        if (operation == "dispose")
        {
            Assert.Equal(notificationsBeforeStaleCompletion, notifications);
        }
        else if (operation == "restart")
        {
            var stored = StoryHistory.Restore(story, store.Autosave!);
            Assert.Equal(playthrough.Current.Scene, stored.Current.Scene);
            Assert.Equal(playthrough.Cursor, stored.Cursor);
        }
        else
        {
            Assert.Equal(historyAfterReplacement, playthrough.Save());
        }
    }

    [Theory]
    [InlineData("restart")]
    [InlineData("replace")]
    [InlineData("dispose")]
    public async Task Stale_load_completion_cannot_replace_restarted_replaced_or_disposed_playthrough(string operation)
    {
        var story = TestStories.Linear.Compile();
        var store = new TestSaveStore();
        var playthrough = new StoryPlaythrough(story, seed: 7, saveStore: store);
        playthrough.Start();
        await playthrough.WaitForSaveOperationsAsync();
        playthrough.Choose("c0");
        await playthrough.SaveAsync("checkpoint");
        await playthrough.WaitForSaveOperationsAsync();
        store.BlockNextNamedRead = true;
        var transitions = new List<StoryPlaythroughTransition>();
        playthrough.Transitioned += transitions.Add;
        var load = playthrough.LoadAsync("checkpoint");
        await store.NamedReadStarted.Task;
        var notifications = transitions.Count;

        Task? disposal = null;
        byte[]? historyAfterReplacement = null;
        switch (operation)
        {
            case "restart":
                playthrough.Restart();
                historyAfterReplacement = playthrough.Save();
                break;
            case "replace":
                playthrough.ReplaceHistory(new StoryHistory(story, 19));
                historyAfterReplacement = playthrough.Save();
                break;
            case "dispose":
                disposal = playthrough.DisposeAsync().AsTask();
                break;
        }

        store.ReleaseNamedRead.TrySetResult();
        Assert.False(await load);
        if (disposal is not null) await disposal;

        Assert.DoesNotContain(transitions.Skip(notifications), transition => transition.Type == StoryPlaythroughTransitionType.Load);
        if (operation != "dispose")
        {
            Assert.NotEqual(StoryPlaythroughTransitionType.Load,
                Assert.Single(transitions.Skip(notifications)).Type);
            Assert.Equal(historyAfterReplacement, playthrough.Save());
        }
    }

    [Fact]
    public async Task Stale_load_failure_does_not_publish_an_error_after_restart()
    {
        var story = TestStories.Linear.Compile();
        var store = new TestSaveStore();
        await using var playthrough = new StoryPlaythrough(story, seed: 7, saveStore: store);
        playthrough.Start();
        await playthrough.WaitForSaveOperationsAsync();
        playthrough.Choose("c0");
        await playthrough.SaveAsync("checkpoint");
        await playthrough.WaitForSaveOperationsAsync();
        store.BlockNextNamedRead = true;
        store.FailNextNamedRead = true;
        var load = playthrough.LoadAsync("checkpoint");
        await store.NamedReadStarted.Task;

        playthrough.Restart();
        var restartedHistory = playthrough.Save();
        store.ReleaseNamedRead.TrySetResult();

        await Assert.ThrowsAsync<IOException>(() => load);

        Assert.Equal(restartedHistory, playthrough.Save());
        Assert.Null(playthrough.SaveOperationError);
        Assert.False(playthrough.SaveOperationPending);
    }

    private sealed class TestSaveStore : ISaveStore
    {
        public Dictionary<string, byte[]> Named { get; } = new(StringComparer.Ordinal);
        public byte[]? Quick { get; private set; }
        public byte[]? Autosave { get; private set; }
        public TriggerSave? Trigger { get; private set; }
        public bool FailNextAutosaveWrite { get; set; }
        public bool FailNextTriggerWrite { get; set; }
        public bool FailNextNamedRead { get; set; }
        public bool BlockNextAutosaveWrite { get; set; }
        public bool BlockNextNamedRead { get; set; }
        public TaskCompletionSource AutosaveWriteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseAutosaveWrite { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource NamedReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseNamedRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<string>> ListAsync(string storyId) =>
            Task.FromResult<IReadOnlyList<string>>(Named.Keys.ToArray());

        public async Task<byte[]> ReadAsync(string storyId, string slot)
        {
            if (BlockNextNamedRead)
            {
                BlockNextNamedRead = false;
                NamedReadStarted.TrySetResult();
                await ReleaseNamedRead.Task;
            }
            if (FailNextNamedRead)
            {
                FailNextNamedRead = false;
                throw new IOException("Named save read failed.");
            }
            return Named.TryGetValue(slot, out var data) ? data.ToArray() : throw new FileNotFoundException();
        }

        public Task WriteAsync(string storyId, string slot, byte[] data, bool overwrite = false)
        {
            if (!overwrite && Named.ContainsKey(slot)) throw new IOException("Slot already exists.");
            Named[slot] = data.ToArray();
            return Task.CompletedTask;
        }

        public Task<byte[]> ReadQuickAsync(string storyId) =>
            Task.FromResult(Quick?.ToArray() ?? throw new FileNotFoundException());

        public Task WriteQuickAsync(string storyId, byte[] data)
        {
            Quick = data.ToArray();
            return Task.CompletedTask;
        }

        public Task<byte[]> ReadAutosaveAsync(string storyId) =>
            Task.FromResult(Autosave?.ToArray() ?? throw new FileNotFoundException());

        public async Task WriteAutosaveAsync(string storyId, byte[] data)
        {
            if (BlockNextAutosaveWrite)
            {
                BlockNextAutosaveWrite = false;
                AutosaveWriteStarted.TrySetResult();
                await ReleaseAutosaveWrite.Task;
            }
            if (FailNextAutosaveWrite)
            {
                FailNextAutosaveWrite = false;
                throw new IOException("Autosave write failed.");
            }
            Autosave = data.ToArray();
        }

        public Task<TriggerSave> ReadTriggerAsync(string storyId) =>
            Task.FromResult(Trigger ?? throw new FileNotFoundException());

        public Task WriteTriggerAsync(string storyId, TriggerSave save)
        {
            if (FailNextTriggerWrite)
            {
                FailNextTriggerWrite = false;
                throw new IOException("Trigger checkpoint write failed.");
            }
            Trigger = save;
            return Task.CompletedTask;
        }
    }
}
