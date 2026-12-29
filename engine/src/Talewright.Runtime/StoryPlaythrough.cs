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
}

public sealed record StoryPlaythroughTransition(StoryPlaythroughTransitionType Type, long Revision);

/// <summary>Owns the active player history and publishes committed playthrough transitions.</summary>
public sealed class StoryPlaythrough
{
    private readonly StoryDefinition _story;
    private readonly ulong? _seed;
    private readonly CharacterSelection? _character;
    private StoryHistory? _history;

    public StoryPlaythrough(StoryDefinition story, ulong? seed = null, CharacterSelection? character = null)
    {
        ArgumentNullException.ThrowIfNull(story);
        _story = story;
        _seed = seed;
        _character = character;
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
        if (_history is not null)
        {
            throw new InvalidOperationException("This playthrough has already started.");
        }

        var candidate = history ?? new StoryHistory(_story, _seed, _character);
        EnsureStory(candidate);
        _history = candidate;
        Commit(StoryPlaythroughTransitionType.Started);
    }

    public void Choose(string key)
    {
        History.Choose(key);
        Commit(StoryPlaythroughTransitionType.Choice);
    }

    public void Back()
    {
        History.Back();
        Commit(StoryPlaythroughTransitionType.Back);
    }

    public void Forward()
    {
        History.Forward();
        Commit(StoryPlaythroughTransitionType.Forward);
    }

    public void Restart()
    {
        var active = History;
        var seed = active.Character is null ? _seed : active.Seed;
        var restarted = new StoryHistory(_story, seed, active.Character);
        _history = restarted;
        Commit(StoryPlaythroughTransitionType.Restart);
    }

    /// <summary>Replaces active history after the host has successfully read and validated a save.</summary>
    public void ReplaceHistory(StoryHistory history)
    {
        ArgumentNullException.ThrowIfNull(history);
        _ = History;
        EnsureStory(history);
        _history = history;
        Commit(StoryPlaythroughTransitionType.HistoryReplaced);
    }

    public byte[] Save(SaveSummary? summary = null) => History.Save(summary);

    public SaveSummary CaptureSummary(DateTimeOffset savedAt) => History.CaptureSummary(savedAt);

    public bool TryProgressKey(out string? progressKey) => History.TryProgressKey(out progressKey);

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
