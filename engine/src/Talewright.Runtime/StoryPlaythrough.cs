using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Narrative.Rendering;
using Talewright.Runtime.Saves;
using Talewright.Talemark.Model;

namespace Talewright.Runtime;

public enum StoryPlaythroughTransitionType
{
    Started,
    Choice,
    Back,
    Forward,
    Restart,
    HistoryReplaced,
    Load,
}

public sealed record StoryPlaythroughTransition(StoryPlaythroughTransitionType Type, long Revision);

/// <summary>Owns the active player history and publishes committed playthrough transitions.</summary>
public sealed partial class StoryPlaythrough
{
    private readonly StoryDefinition _story;
    private readonly ulong? _seed;
    private readonly CharacterSelection? _character;
    private StoryHistory? _history;

    public StoryPlaythrough(StoryDefinition story, ulong? seed = null, CharacterSelection? character = null,
        ISaveStore? saveStore = null)
    {
        ArgumentNullException.ThrowIfNull(story);
        _story = story;
        _seed = seed;
        _character = character;
        InitializeSaveCoordination(saveStore);
    }

    public event Action<StoryPlaythroughTransition>? Transitioned;

    public StoryDefinition Story => _story;
    public CharacterSelection? Character => _history is { } history ? history.Character : _character;
    public bool IsStarted => _history is not null;
    public long Revision { get; private set; }
    public ulong Seed => History.Seed;
    public StoryFrame Current => History.Current;
    public IGameStateView State => History.State;
    public IReadOnlyList<HistoryFrame> Transcript => History.Transcript;
    public int Cursor => History.Cursor;
    public int PlaythroughLength => History.PlaythroughLength;
    public bool CanBack => History.CanBack;
    public bool CanForward => History.CanForward;
    public ContinuationReport? Continuation => History.Continuation;
    public string? TriggerSaveId => History.TriggerSaveId;
    public string? RestoredProgressKey => History.RestoredProgressKey;
    public string? AutomaticContinuationError => History.AutomaticContinuationError;

    /// <summary>Starts a new game or adopts an already-validated history after the host's resume decision.</summary>
    public void Start(StoryHistory? history = null)
    {
        ThrowIfDisposed();
        if (_history is not null)
        {
            throw new InvalidOperationException("This playthrough has already started.");
        }

        var startsNewGame = history is null;
        var candidate = history ?? new StoryHistory(_story, _seed, _character);
        EnsureStory(candidate);
        InvalidateQueuedSaves(clearTriggerError: true);
        _history = candidate;
        Commit(StoryPlaythroughTransitionType.Started);
        if (startsNewGame) QueueProgressSaves();
    }

    public void Choose(string key)
    {
        ThrowIfDisposed();
        History.Choose(key);
        InvalidateExplicitSaveOperation();
        Commit(StoryPlaythroughTransitionType.Choice);
        QueueProgressSaves();
    }

    public void Back()
    {
        ThrowIfDisposed();
        History.Back();
        InvalidateExplicitSaveOperation();
        Commit(StoryPlaythroughTransitionType.Back);
    }

    public void Forward()
    {
        ThrowIfDisposed();
        History.Forward();
        InvalidateExplicitSaveOperation();
        Commit(StoryPlaythroughTransitionType.Forward);
    }

    public void Restart()
    {
        ThrowIfDisposed();
        var active = History;
        var seed = active.Character is null ? _seed : active.Seed;
        var restarted = new StoryHistory(_story, seed, active.Character);
        InvalidateQueuedSaves(clearTriggerError: true);
        _history = restarted;
        Commit(StoryPlaythroughTransitionType.Restart);
        QueueProgressSaves();
    }

    /// <summary>Replaces active history after the host has successfully read and validated a save.</summary>
    public void ReplaceHistory(StoryHistory history)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(history);
        _ = History;
        EnsureStory(history);
        InvalidateQueuedSaves(clearTriggerError: true);
        _history = history;
        Commit(StoryPlaythroughTransitionType.HistoryReplaced);
    }

    public byte[] Save(SaveSummary? summary = null)
    {
        ThrowIfDisposed();
        return History.Save(summary);
    }

    public SaveSummary CaptureSummary(DateTimeOffset savedAt)
    {
        ThrowIfDisposed();
        return History.CaptureSummary(savedAt);
    }

    public bool TryProgressKey(out string? progressKey)
    {
        ThrowIfDisposed();
        return History.TryProgressKey(out progressKey);
    }

    private StoryHistory History =>
        _history ?? throw new InvalidOperationException("This playthrough has not started.");

    private void EnsureStory(StoryHistory history)
    {
        if (!ReferenceEquals(history.Story, _story))
        {
            throw new ArgumentException("The history belongs to a different story.", nameof(history));
        }
    }

    private void Commit(StoryPlaythroughTransitionType type)
    {
        var transition = new StoryPlaythroughTransition(type, ++Revision);
        Transitioned?.Invoke(transition);
    }
}
