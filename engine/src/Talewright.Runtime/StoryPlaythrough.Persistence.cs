using System.Globalization;
using Talewright.Runtime.Saves;

namespace Talewright.Runtime;

public sealed record AutosaveResumeResult(StoryHistory? History, Exception? Error, bool CanRetryCheck);

public sealed partial class StoryPlaythrough : IAsyncDisposable
{
    private ISaveStore? _saveStore;
    private Task _autosaveTail = Task.CompletedTask;
    private Task _triggerSaveTail = Task.CompletedTask;
    private AutosaveRecovery? _autosaveRecovery;
    private TriggerSave? _pendingTriggerSave;
    private Exception? _autosaveError;
    private Exception? _triggerSaveError;
    private Exception? _saveOperationError;
    private bool _autosavePending;
    private bool _triggerSaveWritePending;
    private bool _saveOperationPending;
    private bool _disposed;
    private int _saveGeneration;
    private int _autosaveSequence;
    private int _triggerSaveSequence;
    private int _loadSequence;
    private int _saveOperationSequence;
    private int _saveOperationEpoch;
    private int _activeSaveOperations;
    private readonly object _saveOperationLock = new();
    private readonly HashSet<Task> _saveOperationCompletions = [];

    public event Action? SaveStateChanged;

    public bool AutosavePending => _autosavePending;
    public Exception? AutosaveError => _autosaveError;
    public string? RecoveredAutosaveSlot => _autosaveRecovery?.RecoveredSlot;
    public bool AutosaveRecoveryNeedsPreservation => _autosaveRecovery?.NeedsPreservation == true;
    public bool TriggerSavePending => _pendingTriggerSave is not null;
    public bool TriggerSaveWritePending => _triggerSaveWritePending;
    public TriggerSave? PendingTriggerSave => _pendingTriggerSave;
    public Exception? TriggerSaveError => _triggerSaveError;
    public bool SaveOperationPending => _saveOperationPending;
    public Exception? SaveOperationError => _saveOperationError;
    public ISaveStore? SaveStore => _saveStore;

    private void InitializeSaveCoordination(ISaveStore? saveStore) => _saveStore = saveStore;

    public void SetSaveStore(ISaveStore? saveStore)
    {
        ThrowIfDisposed();
        if (ReferenceEquals(_saveStore, saveStore)) return;
        _saveStore = saveStore;
        InvalidateQueuedSaves(clearTriggerError: true, invalidateSaveOperation: false);
    }

    /// <summary>Protects bytes rejected during a host-owned startup check before the next autosave.</summary>
    public void ProtectRejectedAutosave(byte[]? rejectedData)
    {
        ThrowIfDisposed();
        _autosaveRecovery = new AutosaveRecovery(RequireSaveStore(), _story.Id, rejectedData);
    }

    /// <summary>Reads and validates the autosave without choosing whether to resume it.</summary>
    public async Task<AutosaveResumeResult> CheckAutosaveForResumeAsync()
    {
        ThrowIfDisposed();
        var store = RequireSaveStore();
        var generation = _saveGeneration;
        byte[]? bytes = null;
        try
        {
            bytes = await store.ReadAutosaveAsync(_story.Id);
            if (!AutosaveCheckIsCurrent(generation, store)) return new(null, null, CanRetryCheck: false);
            var history = StoryHistory.Restore(_story, bytes);
            if (!AutosaveCheckIsCurrent(generation, store)) return new(null, null, CanRetryCheck: false);
            _autosaveRecovery = null;
            _autosaveError = null;
            NotifySaveStateChanged();
            return new(history, null, CanRetryCheck: false);
        }
        catch (FileNotFoundException) when (bytes is null)
        {
            if (!AutosaveCheckIsCurrent(generation, store)) return new(null, null, CanRetryCheck: false);
            _autosaveRecovery = null;
            _autosaveError = null;
            NotifySaveStateChanged();
            return new(null, null, CanRetryCheck: false);
        }
        catch (Exception exception)
        {
            if (!AutosaveCheckIsCurrent(generation, store)) return new(null, null, CanRetryCheck: false);
            _autosaveRecovery = new AutosaveRecovery(store, _story.Id, bytes);
            NotifySaveStateChanged();
            return new(null, exception, CanRetryCheck: bytes is null);
        }
    }

    /// <summary>Saves the current history to a named slot and returns its catalog entry.</summary>
    public Task<SaveEntry> SaveAsync(string slot, bool overwrite = false) =>
        RunSaveOperationAsync(async () =>
        {
            SaveNames.Validate(_story.Id, slot);
            var data = History.Save(History.CaptureSummary(DateTimeOffset.UtcNow));
            await RequireSaveStore().WriteAsync(_story.Id, slot, data, overwrite);
            return StoryHistory.DescribeSave(slot, data);
        });

    /// <summary>Saves the current history to the dedicated Quick Save checkpoint.</summary>
    public Task<SaveEntry> QuickSaveAsync() =>
        RunSaveOperationAsync(async () =>
        {
            var store = RequireSaveStore();
            var data = History.Save(History.CaptureSummary(DateTimeOffset.UtcNow));
            await CheckCheckpointCanBeReplacedAsync(
                () => store.ReadQuickAsync(_story.Id), "Quick Save checkpoint");
            await store.WriteQuickAsync(_story.Id, data);
            return StoryHistory.DescribeSave(SaveEntry.QuickSlot, data);
        });

    /// <summary>Reads stored bytes unchanged, for host-owned export UI.</summary>
    public Task<byte[]> ReadSaveBytesAsync(string slot) =>
        RunSaveOperationAsync(() => ReadStoredSaveAsync(RequireSaveStore(), slot));

    /// <summary>
    /// Loads a stored history only if the active playthrough has not changed while the save was being
    /// read and validated. A stale operation returns false and publishes no transition.
    /// </summary>
    public Task<bool> LoadAsync(string slot) =>
        RunSaveOperationAsync(async () =>
        {
            var store = RequireSaveStore();
            _ = History;
            var revision = Revision;
            var generation = _saveGeneration;
            var operation = ++_loadSequence;
            await WaitForSaveOperationsAsync();
            if (!LoadIsCurrent(revision, generation, operation)) return false;

            var bytes = await ReadStoredSaveAsync(store, slot);
            if (!LoadIsCurrent(revision, generation, operation)) return false;

            var candidate = StoryHistory.Restore(_story, bytes);
            if (!LoadIsCurrent(revision, generation, operation)) return false;

            InvalidateQueuedSaves(clearTriggerError: true);
            _history = candidate;
            Commit(StoryPlaythroughTransitionType.Load);
            return true;
        });

    /// <summary>Waits for the latest autosave and trigger checkpoint writes to settle.</summary>
    public async Task WaitForSaveOperationsAsync()
    {
        var autosave = _autosaveTail;
        var trigger = _triggerSaveTail;
        await Task.WhenAll(autosave, trigger);
    }

    /// <summary>Retries the current autosave, preserving a rejected previous payload when necessary.</summary>
    public Task RetryAutosaveAsync() => QueueAutosaveAsync();

    /// <summary>Retries a failed trigger checkpoint write.</summary>
    public Task RetryTriggerSaveAsync() => _pendingTriggerSave is { } save
        ? QueueTriggerSaveAsync(save)
        : Task.CompletedTask;

    private void QueueProgressSaves()
    {
        QueueTriggerSave();
        QueueAutosave();
    }

    private void QueueAutosave()
    {
        if (_saveStore is null || !_story.AutosaveEnabled || _disposed) return;

        var sequence = ++_autosaveSequence;
        var generation = _saveGeneration;
        byte[] data;
        try
        {
            data = History.Save(History.CaptureSummary(DateTimeOffset.UtcNow));
        }
        catch (Exception exception)
        {
            if (SaveIsCurrent(generation, sequence))
            {
                _autosaveError = exception;
                _autosavePending = false;
                NotifySaveStateChanged();
            }
            return;
        }

        _autosavePending = true;
        NotifySaveStateChanged();
        var previous = _autosaveTail;
        _autosaveTail = PersistAutosaveAfterAsync(previous, _saveStore, data, generation, sequence);
    }

    private Task QueueAutosaveAsync()
    {
        QueueAutosave();
        return _autosaveTail;
    }

    private async Task PersistAutosaveAfterAsync(Task previous, ISaveStore store, byte[] data,
        int generation, int sequence)
    {
        await previous;
        if (!SaveIsCurrent(generation, sequence)) return;

        try
        {
            if (_autosaveRecovery is { } recovery)
            {
                if (!recovery.UsesStore(store))
                {
                    throw new InvalidOperationException("Save storage changed before the earlier autosave could be preserved.");
                }
                if (!await recovery.WriteAsync(data, () => SaveIsCurrent(generation, sequence))) return;
            }
            else
            {
                await store.WriteAutosaveAsync(_story.Id, data);
            }
        }
        catch (Exception exception)
        {
            if (SaveIsCurrent(generation, sequence))
            {
                _autosavePending = false;
                _autosaveError = exception;
                NotifySaveStateChanged();
            }
            return;
        }

        if (SaveIsCurrent(generation, sequence))
        {
            _autosavePending = false;
            _autosaveError = null;
            NotifySaveStateChanged();
        }
    }

    private void QueueTriggerSave(TriggerSave? retry = null)
    {
        if (_saveStore is null || _disposed) return;
        var save = retry;
        if (save is null)
        {
            if (TriggerSaveId is not { } triggerId) return;
            try
            {
                save = new TriggerSave(triggerId, History.Save(History.CaptureSummary(DateTimeOffset.UtcNow)));
            }
            catch (Exception exception)
            {
                _triggerSaveError = exception;
                _pendingTriggerSave = null;
                _triggerSaveWritePending = false;
                NotifySaveStateChanged();
                return;
            }
        }

        var sequence = ++_triggerSaveSequence;
        var generation = _saveGeneration;
        _pendingTriggerSave = save;
        _triggerSaveWritePending = true;
        NotifySaveStateChanged();
        var previous = _triggerSaveTail;
        _triggerSaveTail = PersistTriggerSaveAfterAsync(previous, _saveStore, save, generation, sequence);
    }

    private Task QueueTriggerSaveAsync(TriggerSave retry)
    {
        QueueTriggerSave(retry);
        return _triggerSaveTail;
    }

    private async Task PersistTriggerSaveAfterAsync(Task previous, ISaveStore store, TriggerSave save,
        int generation, int sequence)
    {
        await previous;
        if (!TriggerSaveIsCurrent(generation, sequence)) return;

        try
        {
            await CheckCheckpointCanBeReplacedAsync(
                async () => (await store.ReadTriggerAsync(_story.Id)).Data, "trigger checkpoint");
            if (!TriggerSaveIsCurrent(generation, sequence)) return;
            await store.WriteTriggerAsync(_story.Id, save);
        }
        catch (Exception exception)
        {
            if (TriggerSaveIsCurrent(generation, sequence))
            {
                _triggerSaveWritePending = false;
                _triggerSaveError = exception;
                NotifySaveStateChanged();
            }
            return;
        }

        if (TriggerSaveIsCurrent(generation, sequence))
        {
            _triggerSaveWritePending = false;
            _pendingTriggerSave = null;
            _triggerSaveError = null;
            NotifySaveStateChanged();
        }
    }

    private async Task CheckCheckpointCanBeReplacedAsync(Func<Task<byte[]>> read, string name)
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
        catch (InvalidDataException exception)
        {
            throw CannotReplaceCheckpoint(name, exception);
        }

        try
        {
            _ = StoryHistory.Restore(_story, existing);
        }
        catch (InvalidDataException exception)
        {
            throw CannotReplaceCheckpoint(name, exception);
        }
    }

    private static InvalidDataException CannotReplaceCheckpoint(string name, InvalidDataException error) =>
        new($"The existing {name} cannot be loaded with this story, so it was not replaced. Open it with the story or version that created it; if available, export it from Saves. {error.Message}", error);

    private Task<T> RunSaveOperationAsync<T>(Func<Task<T>> operation)
    {
        int epoch;
        int sequence;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_saveOperationLock)
        {
            ThrowIfDisposed();
            epoch = _saveOperationEpoch;
            sequence = ++_saveOperationSequence;
            _activeSaveOperations++;
            _saveOperationPending = true;
            _saveOperationError = null;
            _saveOperationCompletions.Add(completion.Task);
        }
        return RunSaveOperationCoreAsync(operation, epoch, sequence, completion);
    }

    private async Task<T> RunSaveOperationCoreAsync<T>(Func<Task<T>> operation, int epoch, int sequence,
        TaskCompletionSource completion)
    {
        try
        {
            NotifySaveStateChanged();
            ThrowIfDisposed();
            return await operation();
        }
        catch (Exception exception)
        {
            if (SaveOperationIsCurrent(epoch, sequence)) _saveOperationError = exception;
            throw;
        }
        finally
        {
            try
            {
                if (epoch == _saveOperationEpoch)
                {
                    _activeSaveOperations--;
                    _saveOperationPending = _activeSaveOperations > 0;
                    NotifySaveStateChanged();
                }
            }
            finally
            {
                lock (_saveOperationLock)
                {
                    _saveOperationCompletions.Remove(completion.Task);
                }
                completion.TrySetResult();
            }
        }
    }

    private async Task<byte[]> ReadStoredSaveAsync(ISaveStore store, string slot) => slot switch
    {
        SaveEntry.QuickSlot => await store.ReadQuickAsync(_story.Id),
        SaveEntry.AutosaveSlot => await store.ReadAutosaveAsync(_story.Id),
        SaveEntry.TriggerSlot => (await store.ReadTriggerAsync(_story.Id)).Data,
        _ => await store.ReadAsync(_story.Id, slot),
    };

    private bool LoadIsCurrent(long revision, int generation, int operation) =>
        !_disposed && Revision == revision && _saveGeneration == generation && _loadSequence == operation;

    private bool AutosaveCheckIsCurrent(int generation, ISaveStore store) =>
        !_disposed && generation == _saveGeneration && ReferenceEquals(store, _saveStore);

    private bool SaveIsCurrent(int generation, int sequence) =>
        !_disposed && generation == _saveGeneration && sequence == _autosaveSequence;

    private bool TriggerSaveIsCurrent(int generation, int sequence) =>
        !_disposed && generation == _saveGeneration && sequence == _triggerSaveSequence;

    private ISaveStore RequireSaveStore() =>
        _saveStore ?? throw new InvalidOperationException("No save store is configured for this playthrough.");

    private void InvalidateQueuedSaves(bool clearTriggerError, bool invalidateSaveOperation = true)
    {
        _saveGeneration++;
        _autosaveSequence++;
        _triggerSaveSequence++;
        _loadSequence++;
        _autosavePending = false;
        _triggerSaveWritePending = false;
        _pendingTriggerSave = null;
        if (invalidateSaveOperation)
        {
            _saveOperationSequence++;
            _saveOperationEpoch++;
            _activeSaveOperations = 0;
            _saveOperationPending = false;
            _saveOperationError = null;
        }
        if (clearTriggerError) _triggerSaveError = null;
        NotifySaveStateChanged();
    }

    private void InvalidateExplicitSaveOperation()
    {
        _saveOperationSequence++;
        _saveOperationEpoch++;
        _activeSaveOperations = 0;
        _saveOperationPending = false;
        _saveOperationError = null;
        NotifySaveStateChanged();
    }

    private bool SaveOperationIsCurrent(int epoch, int sequence) =>
        !_disposed && epoch == _saveOperationEpoch && sequence == _saveOperationSequence;

    private void NotifySaveStateChanged()
    {
        if (!_disposed) SaveStateChanged?.Invoke();
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public async ValueTask DisposeAsync()
    {
        Task[] operations;
        lock (_saveOperationLock)
        {
            if (_disposed) return;
            _disposed = true;
            _saveGeneration++;
            _autosaveSequence++;
            _triggerSaveSequence++;
            _loadSequence++;
            _saveOperationSequence++;
            _saveOperationEpoch++;
            _activeSaveOperations = 0;
            _autosavePending = false;
            _triggerSaveWritePending = false;
            _saveOperationPending = false;
            operations = _saveOperationCompletions.ToArray();
        }
        await Task.WhenAll(_autosaveTail, _triggerSaveTail, Task.WhenAll(operations));
    }
}

internal sealed class AutosaveRecovery(ISaveStore store, string storyId, byte[]? rejectedAutosave)
{
    private byte[]? _rejectedAutosave = rejectedAutosave;

    public bool NeedsPreservation { get; private set; } = true;
    public string? RecoveredSlot { get; private set; }

    public bool UsesStore(ISaveStore candidate) => ReferenceEquals(store, candidate);

    public async Task<bool> WriteAsync(byte[] data, Func<bool> isCurrent)
    {
        if (!isCurrent()) return false;

        if (NeedsPreservation)
        {
            try
            {
                _rejectedAutosave ??= await store.ReadAutosaveAsync(storyId);
            }
            catch (FileNotFoundException)
            {
                NeedsPreservation = false;
            }
        }

        if (NeedsPreservation)
        {
            var timestamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var suffix = Guid.NewGuid().ToString("N")[..12];
            var slot = $"Recovered autosave {timestamp}-{suffix}";
            await store.WriteAsync(storyId, slot, _rejectedAutosave!, overwrite: false);
            RecoveredSlot = slot;
            NeedsPreservation = false;
            _rejectedAutosave = null;
        }

        if (!isCurrent()) return false;
        await store.WriteAutosaveAsync(storyId, data);
        return true;
    }
}
