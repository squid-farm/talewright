using System.Security.Cryptography;
using System.Diagnostics.CodeAnalysis;
using Talewright.Core.Randomness;
using Talewright.Core.Events;
using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Narrative.Rendering;
using Talewright.Runtime.Saves;
using Talewright.Talemark.Model;

namespace Talewright.Runtime;

public sealed record HistoryFrame(StoryFrame Frame, IReadOnlyList<RenderedInline>? Chosen = null)
{
    /// <summary>Whether this choice was accepted automatically by a bare scene divert.</summary>
    public bool ChosenAutomatically { get; init; }
}

internal enum ReplayTransitionKind
{
    SavedChoice,
    StoredAutomaticTransition,
    InsertedAutomaticTransition,
}

/// <summary>Deterministic choice history. Restores are built separately before replacing a live session.</summary>
public sealed partial class StoryHistory
{
    public const int MaxAutomaticTransitions = 1_000;
    public const int MaxSaveBytes = SaveFormat.MaxSaveBytes;
    private const string AutomaticContinuationErrorMessage =
        "Stopped after 1,000 automatic scene transitions to prevent a runaway chain. Check the story for a loop of bare or trigger diverts.";
    private enum StepOrigin { Player, Automatic }
    private readonly record struct ChoiceInput(string Key, ReadOnlyMemory<byte>? Identity);
    private readonly record struct HistoryStep(ChoiceInput Input, StepOrigin Origin);

    private readonly List<HistoryStep> _steps = [];
    private List<byte[]>? _evidence;
    private StorySession _session;
    private List<HistoryFrame> _frames;
    private ReplayCursor _timeline;

    public StoryHistory(StoryDefinition story, ulong? seed = null, CharacterSelection? character = null)
    {
        var resolvedSeed = DeterministicDice.ResolveSeed(seed, story.Seed);
        Character = CharacterSelection.Validate(story, character, resolvedSeed);
        Story = story;
        _timeline = new ReplayCursor(0, 0);
        _session = new StorySession(story, resolvedSeed, character: Character);
        var initialState = ReplayEvidence.InitialState(story, _session.State);
        var eventStart = _session.Events.Count;
        _frames = [new HistoryFrame(_session.Start())];
        TriggerSaveId = TriggerSaveFiredSince(eventStart);
        _evidence = CanRecordEvidence(story) ? [ReplayEvidence.Start(story, _session, Character, initialState)] : null;
        ContinueAutomatically();
    }

    private StoryHistory(StoryDefinition story, CharacterSelection? character, StorySession session,
        List<HistoryFrame> frames, List<HistoryStep> steps, ReplayCursor timeline, List<byte[]>? evidence,
        string? restoredProgressKey, string? automaticContinuationError)
    {
        Story = story;
        Character = character;
        _session = session;
        _frames = frames;
        _steps = steps;
        _timeline = timeline;
        _evidence = evidence;
        RestoredProgressKey = restoredProgressKey;
        AutomaticContinuationError = automaticContinuationError;
    }

    public StoryDefinition Story { get; }
    public CharacterSelection? Character { get; }
    public ulong Seed => _session.Seed;
    public IGameStateView State => _session.State;
    public IReadOnlyList<GameEvent> Events => _session.Events;
    public StoryFrame Current => _session.Current!;
    public IReadOnlyList<HistoryFrame> Transcript => _prefix.Count == 0 ? _frames.AsReadOnly() : [.. _prefix, .. _frames];
    public int Cursor => _timeline.Position;
    public int PlaythroughLength => _prefix.Count + Cursor;
    public bool CanBack => Story.UndoEnabled && PreviousPlayerChoice(_timeline.Position) is not null;
    public bool CanForward => Story.UndoEnabled && NextPlayerChoice(_timeline.Position) is not null;
    public ContinuationReport? Continuation { get; private set; }
    /// <summary>The last saving trigger to fire during the latest start or choice step, if any.</summary>
    public string? TriggerSaveId { get; private set; }
    /// <summary>The original slot's progress after a load, until the timeline changes.</summary>
    public string? RestoredProgressKey { get; private set; }
    /// <summary>Why play stopped when an automatic bare-divert chain exceeded its safety budget.</summary>
    public string? AutomaticContinuationError { get; private set; }

    /// <summary>
    /// Forks validated player replay inputs into isolated synthetic author tooling, retaining redo. Each decision
    /// becomes the current choice that replay selected, not the key recorded by an older story revision.
    /// </summary>
    public AuthorSession ForkAuthor(bool captureDecisions = true)
    {
        if (_origin is not null)
        {
            throw new InvalidOperationException("This playthrough continued across a story update, so it can't be opened in the Author Debugger. Use a save made from the start with the current story version.");
        }

        var keys = new List<string?>(_steps.Count);
        ReplayWithAutomaticContinuations(Story, Seed, _steps.Count, ReplayInputAt,
            Character, liveKeys: keys);
        var unavailable = keys.IndexOf(null);
        if (unavailable >= 0)
        {
            throw new InvalidOperationException(
                $"Choice {unavailable + 1} of this playthrough replays a recorded outcome that the current story no longer offers there, so it cannot be forked into an author timeline.");
        }

        return AuthorSession.RestoreTimeline(Story, Story.Start, new AuthorSetup(), Seed, Character,
            keys.Select(key => (AuthorCommand)new AuthorChoice(key!)).ToArray(), Cursor, captureDecisions);
    }

    public void Choose(string key)
    {
        var choice = Current.Choices.FirstOrDefault(c => c.Key == key)
            ?? throw new InvalidOperationException($"'{key}' is not an available choice.");
        var previousFrame = Current;
        var eventStart = _session.Events.Count;
        var frame = _session.Choose(key);
        TriggerSaveId = TriggerSaveFiredSince(eventStart);
        RecordLiveChoice(choice, previousFrame, frame, eventStart, StepOrigin.Player);
        RestoredProgressKey = null;
        ContinueAutomatically();
    }

    public void Back()
    {
        if (!CanBack)
        {
            throw new InvalidOperationException("There is no previous choice to restore.");
        }

        MoveTo(_timeline.At(PreviousPlayerChoice(_timeline.Position)!.Value));
    }

    public void Forward()
    {
        if (!CanForward)
        {
            throw new InvalidOperationException("There is no next choice to restore.");
        }

        var choice = NextPlayerChoice(_timeline.Position)!.Value;
        var target = choice + 1;
        while (target < _timeline.Length && IsAutomaticChoice(target))
        {
            target++;
        }
        MoveTo(_timeline.At(target));
    }

    private void MoveTo(ReplayCursor timeline)
    {
        var replay = ReplayWithAutomaticContinuations(Story, Seed,
            timeline.Position, ReplayInputAt, Character, origin: _origin);
        _session = replay.Session;
        _frames = replay.Frames;
        _timeline = new ReplayCursor(replay.Steps.Count, timeline.Length);
        AutomaticContinuationError = replay.AutomaticContinuationError;
        TriggerSaveId = null;
        RestoredProgressKey = null;
    }

    private string? TriggerSaveFiredSince(int eventStart)
    {
        var savingTriggers = Story.Triggers.Where(trigger => trigger.Save)
            .Select(trigger => trigger.Id).ToHashSet(StringComparer.Ordinal);
        return _session.Events.Skip(eventStart).OfType<TriggerFired>()
            .LastOrDefault(trigger => savingTriggers.Contains(trigger.TriggerId))?.TriggerId;
    }

    private void RecordLiveChoice(ChoiceView choice, StoryFrame previousFrame, StoryFrame frame,
        int eventStart, StepOrigin origin)
    {
        var step = new HistoryStep(new ChoiceInput(choice.Key, choice.ReplayIdentity), origin);
        RecordStep(_steps, _timeline.Position, step, ref _evidence, previousFrame, _session, eventStart);
        _timeline = _timeline.AfterAppend();
        AppendChoiceFrame(_frames, choice, frame, origin);
    }

    private static void RecordStep(List<HistoryStep> steps, int cursor, HistoryStep step,
        ref List<byte[]>? evidence, StoryFrame previousFrame, StorySession session, int eventStart,
        ReplayEvidence.HashContext? hashContext = null)
    {
        if (evidence is not null && step.Input.Identity is { } identity)
        {
            var next = hashContext is null
                ? ReplayEvidence.Next(evidence[cursor], previousFrame, identity, session.Events, eventStart)
                : ReplayEvidence.Next(hashContext, evidence[cursor], previousFrame, identity, session.Events, eventStart);
            evidence.RemoveRange(cursor + 1, evidence.Count - cursor - 1);
            evidence.Add(next);
        }
        else
        {
            evidence = null;
        }

        steps.RemoveRange(cursor, steps.Count - cursor);
        steps.Add(step);
    }

    private static void AppendChoiceFrame(List<HistoryFrame> frames, ChoiceView choice, StoryFrame frame,
        StepOrigin origin)
    {
        frames[^1] = frames[^1] with { Chosen = choice.Label, ChosenAutomatically = origin == StepOrigin.Automatic };
        frames.Add(new HistoryFrame(frame));
    }

    private void ContinueAutomatically()
    {
        var transitions = 0;
        while (_session.Current?.AutomaticallyContinue == true)
        {
            if (transitions == MaxAutomaticTransitions)
            {
                AutomaticContinuationError = AutomaticContinuationErrorMessage;
                _session.StopAutomaticContinuation();
                _frames[^1] = _frames[^1] with { Frame = _session.Current! };
                return;
            }

            var previousFrame = Current;
            var choice = previousFrame.Choices.Single(choice => choice.Key == StorySession.ContinueKey);
            var eventStart = _session.Events.Count;
            var frame = _session.Choose(StorySession.ContinueKey);
            TriggerSaveId = TriggerSaveFiredSince(eventStart) ?? TriggerSaveId;
            RecordLiveChoice(choice, previousFrame, frame, eventStart, StepOrigin.Automatic);
            transitions++;
        }
    }

    private int? PreviousPlayerChoice(int position)
    {
        for (var index = position - 1; index >= 0; index--)
        {
            if (!IsAutomaticChoice(index))
            {
                return index;
            }
        }
        return null;
    }

    private int? NextPlayerChoice(int position)
    {
        for (var index = position; index < _timeline.Length; index++)
        {
            if (!IsAutomaticChoice(index))
            {
                return index;
            }
        }
        return null;
    }

    private bool IsAutomaticChoice(int index) => _steps[index].Origin == StepOrigin.Automatic;

    private ChoiceInput ReplayInputAt(int index)
    {
        var input = _steps[index].Input;
        return _evidence is null ? input with { Identity = null } : input;
    }

    public byte[] Save(SaveSummary? summary = null)
    {
        var data = SaveFormat.Write(ToSavedGame(summary));
        if (data.Length > MaxSaveBytes)
        {
            throw new InvalidOperationException($"This playthrough is too large to save (maximum {MaxSaveBytes / 1024 / 1024} MiB). You can continue playing, but this save could not be created.");
        }

        return data;
    }

    /// <summary>Identifies replay progress. Equal for every save of the same playthrough, whatever its details.</summary>
    public string ProgressKey => KeyOf(ToSavedGame(null, progressKeyOnly: true));

    private SavedGame ToSavedGame(SaveSummary? summary, bool progressKeyOnly = false)
    {
        if (string.IsNullOrEmpty(Story.ContentFingerprint))
        {
            throw new InvalidOperationException("Saving is unavailable for this story. Ask the author to enable save compatibility for their custom extensions.");
        }

        if (_steps.Any(step => step.Input.Key.Length > SaveFormat.MaxChoiceKeyLength))
        {
            throw new InvalidOperationException("This story contains a choice identifier that is too long to save. Contact the story author.");
        }

        return new SavedGame
        {
            StoryId = Story.Id,
            StoryVersion = Story.Version,
            ContentFingerprint = Story.ContentFingerprint,
            Seed = Seed,
            Choices = _steps.Select(step => step.Input.Key).ToArray(),
            Cursor = Cursor,
            Character = Character,
            Summary = summary,
            ReplayEvidence = _evidence is null ? null : ReplayEvidence.Encode(_evidence[^1], Cursor),
            ReplayChoiceIdentities = _evidence is null ? null
                : _steps.Select(step => step.Input.Identity!.Value.ToArray()).ToArray(),
            Continuation = progressKeyOnly ? ProgressContinuation() : CaptureContinuation(),
            TalemarkVersion = Story.TalemarkVersion,
        };
    }

    private static string KeyOf(SavedGame save) =>
        Convert.ToHexString(SHA256.HashData(SaveFormat.EncodeBody(save with
        {
            Summary = null,
            Continuation = save.Continuation is null ? null : ProgressContinuation(save.Continuation.Payload),
        })));

    public bool TryProgressKey([NotNullWhen(true)] out string? progressKey)
    {
        try
        {
            progressKey = ProgressKey;
            return true;
        }
        catch (InvalidOperationException)
        {
            progressKey = null;
            return false;
        }
    }

    public SaveSummary CaptureSummary(DateTimeOffset savedAt)
    {
        var player = State.GetCharacterDefinition(EntityId.Player);
        var title = string.IsNullOrWhiteSpace(Current.Title)
            ? Current.Scene?.Value ?? (Current.IsEnded ? "The end" : "Untitled scene")
            : Current.Title;
        return new(title,
            savedAt, player.FullName);
    }

    /// <summary>Reads display metadata and replay identity without replaying a saved history.</summary>
    public static SaveEntry DescribeSave(string slot, ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is 0 or > MaxSaveBytes)
        {
            return new(slot, null, null, $"Saved game is empty or exceeds {MaxSaveBytes / 1024 / 1024} MiB.");
        }

        try
        {
            var save = SaveFormat.Read(bytes, out var summaryDamaged);
            return new(slot, save.Summary, KeyOf(save), summaryDamaged ? "Save details are unreadable." : null);
        }
        catch (InvalidDataException)
        {
            return new(slot, null, null, "Saved game is malformed; loading will show the error.");
        }
    }

    private static StoryHistory RestoreByReplay(StoryDefinition story, SavedGame save)
        => RestoreByReplay(story, save, replayTransitionObserved: null);

    private static StoryHistory RestoreByReplay(StoryDefinition story, SavedGame save,
        Action<ReplayTransitionKind>? replayTransitionObserved)
    {
        if (save.StoryId != story.Id)
        {
            throw new InvalidDataException("This save belongs to a different story. Open it with the story and player version that created it.");
        }

        if (string.IsNullOrEmpty(story.ContentFingerprint))
        {
            throw new InvalidDataException("This save is incompatible with the current story or player. Contact the story author.");
        }

        var changed = save.StoryVersion != story.Version || save.ContentFingerprint != story.ContentFingerprint;
        if (changed && (save.ReplayEvidence is null || save.ReplayChoiceIdentities is null
            || save.ReplayChoiceIdentities.Count != save.Choices.Count || !CanRecordEvidence(story)
            || !IsFingerprint(save.ContentFingerprint) || !IsFingerprint(story.ContentFingerprint)
            || save.ContentFingerprint == story.ContentFingerprint))
        {
            throw Incompatible(story, save);
        }

        // Validate redo choices too, not just the visible prefix.
        CharacterSelection? character;
        try
        {
            character = CharacterSelection.Validate(story, save.Character, save.Seed);
        }
        catch (ArgumentException ex)
        {
            if (changed) throw Incompatible(story, save, ex);
            throw new InvalidDataException($"Invalid saved character: {ex.Message}", ex);
        }
        AutomaticReplay replay;
        try
        {
            replay = ReplayWithAutomaticContinuations(story, save.Seed, save.Choices.Count,
                index => save.ReplayChoiceIdentities is { } identities
                    ? new ChoiceInput(save.Choices[index], identities[index])
                    : new ChoiceInput(save.Choices[index], null),
                character, recordEvidence: true,
                requestedCursor: save.Cursor, replayTransitionObserved: replayTransitionObserved);
        }
        catch (InvalidDataException ex) when (changed)
        {
            throw Incompatible(story, save, ex);
        }

        if (save.ReplayEvidence is { } savedEvidence
            && (replay.SavedEvidence is null
                || !ReplayEvidence.Matches(savedEvidence, replay.SavedEvidence, save.Cursor)))
        {
            throw ReplayMismatch(story, save, changed);
        }

        var normalizedCursor = replay.CursorPositions[save.Cursor];
        return new StoryHistory(story, character, replay.CursorSession, replay.CursorFrames, replay.Steps,
            new ReplayCursor(normalizedCursor, replay.Steps.Count), replay.Evidence, KeyOf(save),
            replay.CursorAutomaticContinuationError);
    }

    private static bool CanRecordEvidence(StoryDefinition story) =>
        !string.IsNullOrEmpty(story.ContentFingerprint) && !string.IsNullOrEmpty(story.ReplayCompatibilityId);

    private static bool IsFingerprint(string fingerprint) =>
        fingerprint.Length == 64 && fingerprint.All(Uri.IsHexDigit);

    private static InvalidDataException Incompatible(StoryDefinition story, SavedGame save, Exception? inner = null)
    {
        var version = save.StoryVersion;
        var subject = !string.IsNullOrWhiteSpace(version) && version.Length <= 64 && !version.Any(char.IsControl)
            ? $"Version {version} of {story.Title}" : story.Title;
        return new InvalidDataException($"{subject} has changed, and this save is no longer compatible. Open it with the story and player version that created it.", inner);
    }

    private static InvalidDataException ReplayMismatch(StoryDefinition story, SavedGame save, bool changed) =>
        changed ? Incompatible(story, save) : ReplayFailure();

    private static InvalidDataException ReplayFailure() =>
        new("This saved game cannot continue because the story has changed or the save is damaged. It is no longer compatible.");

    private sealed record AutomaticReplay(
        StorySession Session,
        List<HistoryFrame> Frames,
        List<HistoryStep> Steps,
        List<byte[]>? Evidence,
        int[] CursorPositions,
        string? AutomaticContinuationError,
        StorySession CursorSession,
        List<HistoryFrame> CursorFrames,
        string? CursorAutomaticContinuationError,
        byte[]? SavedEvidence);

    private static AutomaticReplay ReplayWithAutomaticContinuations(StoryDefinition story, ulong seed,
        int inputCount, Func<int, ChoiceInput> inputAt,
        CharacterSelection? character, bool recordEvidence = false, List<string?>? liveKeys = null,
        ContinuationCheckpoint? origin = null, int? requestedCursor = null,
        Action<ReplayTransitionKind>? replayTransitionObserved = null)
    {
        var session = origin is null ? new StorySession(story, seed, character: character)
            : origin.Resume(story, seed, character);
        var initialState = origin is null ? ReplayEvidence.InitialState(story, session.State) : [];
        var frames = new List<HistoryFrame>(inputCount + 1) { new(origin is null ? session.Start() : session.Current!) };
        var evidence = recordEvidence && origin is null && CanRecordEvidence(story)
            ? new List<byte[]>(inputCount + 1) { ReplayEvidence.Start(story, session, character, initialState) } : null;
        byte[]? savedEvidence = evidence is null ? null : evidence[0];
        using var evidenceHashContext = evidence is null ? null : ReplayEvidence.CreateHashContext();
        var steps = new List<HistoryStep>(inputCount);
        var cursorPositions = new int[inputCount + 1];
        var savedIndex = 0;
        string? automaticContinuationError = null;
        StorySession? cursorSession = null;
        List<HistoryFrame>? cursorFrames = null;
        string? cursorAutomaticContinuationError = null;

        void RecordReplayChoice(HistoryStep step, ChoiceView choice, StoryFrame previousFrame, StoryFrame nextFrame,
            int eventStart, ReplayTransitionKind transitionKind)
        {
            var previousEvidence = evidence?[^1];
            RecordStep(steps, steps.Count, step, ref evidence, previousFrame, session, eventStart, evidenceHashContext);
            // Inserted transitions count only in the normalized timeline's evidence.
            if (transitionKind != ReplayTransitionKind.InsertedAutomaticTransition && savedEvidence is not null)
            {
                savedEvidence = step.Input.Identity is not { } identity ? null
                    : ReferenceEquals(previousEvidence, savedEvidence) && evidence is not null ? evidence[^1]
                    : ReplayEvidence.Next(savedEvidence, previousFrame, identity, session.Events, eventStart);
            }

            AppendChoiceFrame(frames, choice, nextFrame, step.Origin);
            replayTransitionObserved?.Invoke(transitionKind);
        }

        void CaptureRequestedCursor()
        {
            if (requestedCursor is { } cursor && cursor < inputCount && cursor <= savedIndex
                && cursorPositions[cursor] == steps.Count && cursorSession is null)
            {
                cursorSession = session.ForkForReplayCursor();
                cursorFrames = [.. frames];
                cursorAutomaticContinuationError = automaticContinuationError;
            }
        }

        void ContinueAutomatically()
        {
            var boundaryStart = savedIndex;
            var transitions = 0;
            while (session.Current?.AutomaticallyContinue == true)
            {
                if (transitions == MaxAutomaticTransitions)
                {
                    if (savedIndex < inputCount)
                    {
                        throw ReplayFailure();
                    }
                    automaticContinuationError = AutomaticContinuationErrorMessage;
                    session.StopAutomaticContinuation();
                    frames[^1] = frames[^1] with { Frame = session.Current! };
                    return;
                }

                var previousFrame = session.Current!;
                var choice = previousFrame.Choices.Single(choice => choice.Key == StorySession.ContinueKey);
                var storedAutomaticChoice = savedIndex < inputCount
                    && MatchesAutomaticChoice(inputAt(savedIndex), choice.ReplayIdentity);
                var eventStart = session.Events.Count;
                var nextFrame = session.Choose(StorySession.ContinueKey);
                liveKeys?.Add(StorySession.ContinueKey);
                RecordReplayChoice(new(new ChoiceInput(choice.Key, choice.ReplayIdentity), StepOrigin.Automatic),
                    choice, previousFrame, nextFrame, eventStart,
                    storedAutomaticChoice
                        ? ReplayTransitionKind.StoredAutomaticTransition
                        : ReplayTransitionKind.InsertedAutomaticTransition);
                transitions++;

                if (storedAutomaticChoice)
                {
                    savedIndex++;
                }
                for (var index = boundaryStart; index <= savedIndex; index++)
                {
                    cursorPositions[index] = steps.Count;
                }
            }
        }

        ContinueAutomatically();
        cursorPositions[savedIndex] = steps.Count;
        CaptureRequestedCursor();
        while (savedIndex < inputCount && automaticContinuationError is null)
        {
            ContinueAutomatically();
            cursorPositions[savedIndex] = steps.Count;
            CaptureRequestedCursor();
            if (automaticContinuationError is not null || savedIndex >= inputCount)
            {
                break;
            }
            var input = inputAt(savedIndex);
            var previousFrame = session.Current!;
            var eventStart = session.Events.Count;
            ChoiceView? choice;
            if (input.Identity is { } identity)
            {
                if (!session.ChooseReplay(identity.Span, out choice) || choice is null)
                {
                    throw ReplayFailure();
                }
                var selectedKey = choice.Key;
                liveKeys?.Add(previousFrame.Choices.Any(offered => offered.Key == selectedKey) ? selectedKey : null);
            }
            else
            {
                choice = previousFrame.Choices.FirstOrDefault(candidate => candidate.Key == input.Key);
                if (choice is null)
                {
                    throw ReplayFailure();
                }
                input = input with { Identity = choice.ReplayIdentity };
                session.Choose(input.Key);
                liveKeys?.Add(input.Key);
            }

            RecordReplayChoice(new HistoryStep(input, StepOrigin.Player), choice, previousFrame, session.Current!,
                eventStart, ReplayTransitionKind.SavedChoice);
            savedIndex++;
            cursorPositions[savedIndex] = steps.Count;
        }

        if (automaticContinuationError is null)
        {
            ContinueAutomatically();
            cursorPositions[savedIndex] = steps.Count;
        }

        cursorPositions[savedIndex] = steps.Count;
        CaptureRequestedCursor();
        cursorSession ??= session;
        cursorFrames ??= frames;

        return new AutomaticReplay(session, frames, steps, evidence, cursorPositions, automaticContinuationError,
            cursorSession, cursorFrames,
            requestedCursor == inputCount ? automaticContinuationError : cursorAutomaticContinuationError,
            savedEvidence);
    }

    private static bool MatchesAutomaticChoice(ChoiceInput input, ReadOnlyMemory<byte>? identity) =>
        input.Key == StorySession.ContinueKey
        && (input.Identity is not { } stored
            || (identity is { } current && stored.Span.SequenceEqual(current.Span)));
}
