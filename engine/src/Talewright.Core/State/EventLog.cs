using Talewright.Core.Events;
using Talewright.Core.Randomness;
using Talewright.Core.World;

namespace Talewright.Core.State;

/// <summary>
/// The append-only event log of a playthrough plus its current projected <see cref="GameState"/>.
/// Folding an existing log reconstructs its state. Player saves use <c>StoryHistory</c>
/// and store replay inputs and a continuation checkpoint, not this event list.
/// </summary>
public sealed class EventLog
{
    private readonly List<GameEvent> _events = [];
    private Dictionary<(SkillCheckIdentity Identity, string? LoopPass), SkillCheckResolved>? _visitChecks;

    public EventLog(WorldDefinition world, ulong seed)
    {
        World = world;
        State = GameState.CreateInitial(world, seed);
    }

    private EventLog(EventLog source)
    {
        World = source.World;
        State = source.State.Fork();
        _events.AddRange(source._events);
        if (source._visitChecks is not null)
            _visitChecks = new(source._visitChecks);
    }

    public WorldDefinition World { get; }

    public GameState State { get; private set; }

    public IReadOnlyList<GameEvent> Events => _events;

    /// <summary>Returns the latest matching check since the last scene entry (or since the start of the log).</summary>
    public SkillCheckResolved? FindSkillCheckInCurrentVisit(SkillCheckIdentity identity, string? loopPass) =>
        _visitChecks?.GetValueOrDefault((identity, loopPass));

    /// <summary>Raised after each event is applied.</summary>
    public event Action<GameEvent>? Appended;

    /// <summary>Raised immediately before an event is applied.</summary>
    public event Action<GameEvent>? Appending;

    public void Append(GameEvent gameEvent)
    {
        Appending?.Invoke(gameEvent);
        ApplyAndRecord(gameEvent);
        Appended?.Invoke(gameEvent);
    }

    private void ApplyAndRecord(GameEvent gameEvent)
    {
        State.Apply(gameEvent);
        _events.Add(gameEvent);
        switch (gameEvent)
        {
            case SceneEntered:
                _visitChecks = null;
                break;
            case SkillCheckResolved check:
                (_visitChecks ??= [])[(check.Identity, check.LoopPass)] = check;
                break;
        }
    }

    public void AppendRange(IEnumerable<GameEvent> events)
    {
        foreach (var e in events)
        {
            Append(e);
        }
    }

    /// <summary>Rebuilds a log and its state by folding existing events; recorded dice results are not rerolled.</summary>
    public static EventLog Replay(WorldDefinition world, ulong seed, IEnumerable<GameEvent> events)
    {
        var log = new EventLog(world, seed);
        foreach (var e in events)
            log.ApplyAndRecord(e);

        return log;
    }

    internal EventLog Fork() => new(this);

    /// <summary>Rewinds to the first <paramref name="count"/> events (undo / time travel).</summary>
    public void Truncate(int count)
    {
        if (count < 0 || count > _events.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }

        var kept = _events.Take(count).ToArray();
        _events.Clear();
        _visitChecks = null;
        State = GameState.CreateInitial(World, State.Seed);
        foreach (var e in kept)
            ApplyAndRecord(e);
    }
}
