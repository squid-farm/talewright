using Talewright.Core.Events;
using Talewright.Core.Identity;
using Talewright.Core.Randomness;
using Talewright.Core.State;
using Talewright.Core.World;
using Talewright.Narrative.Grammar;
using Talewright.Narrative.Rendering;
using Talewright.Narrative.Templates;
using Talewright.Rules.Diagnostics;
using Talewright.Rules.Effects;
using Talewright.Rules.Expressions;
using Talewright.Rules.Triggers;
using Talewright.Talemark.Model;

namespace Talewright.Runtime;

/// <summary>
/// The engine loop: drives a <see cref="StoryDefinition"/> through the rules layer (effects, checks, triggers,
/// storylet selection) and the narrative layer (rendering), recording everything in an <see cref="EventLog"/>.
/// </summary>
/// <remarks>
/// <para>Scenes execute top to bottom through <see cref="SceneExecutor"/>. Triggers and leveling settle
/// after each effect batch. An immediate divert stops execution; otherwise collected choices and hub
/// storylets are offered. Choices always have explicit targets.</para>
/// <para>All randomness comes from the seeded dice, so a seed plus the list of choice keys reproduces a
/// playthrough exactly (the basis for M2 saves).</para>
/// </remarks>
public sealed class StorySession : IStorySession
{
    /// <summary>Key of the synthetic "Continue" choice.</summary>
    public const string ContinueKey = "continue";

    /// <summary>Prefix of hub storylet choice keys (<c>storylet:scene.id</c>).</summary>
    public const string StoryletKeyPrefix = "storylet:";

    private readonly EventLog _log;
    private readonly TriggerEngine _triggers;
    private readonly SceneExecutor _executor;
    private readonly ReplayIdentityTable _replayIdentities;
    private readonly CharacterSelection? _character;
    private readonly bool _captureEntry;
    private readonly Action<RuleDecision>? _observer;
    private readonly Action<SceneEntryBoundary, IReadOnlyList<GameEvent>>? _beforeEntry;
    private readonly Action<SceneId, IReadOnlyList<AuthorEntryReplayStep>>? _afterEntry;
    private readonly Dictionary<string,
        (Action<List<RenderedBlock>> Execute, ReadOnlyMemory<byte>? ReplayIdentity, ChoiceExecution Execution)> _actions = new(StringComparer.Ordinal);
    private IReadOnlyList<RenderedBlock> _pendingNotes = [];
    private IReadOnlyList<RenderedBlock> _entryPrelude = [];
    private DivertTarget? _pendingEntryRedirect;
    private readonly List<RenderedBlock> _editNotes = [];
    private readonly List<bool?> _statVisibilityBeforeEvents = [];
    private bool? _nextStatVisibility;

    /// <summary>Creates a session. <paramref name="seed"/> defaults to the story's seed, else a random one.</summary>
    public StorySession(StoryDefinition story, ulong? seed = null, IGrammar? grammar = null, CharacterSelection? character = null)
        : this(story, seed, grammar, character, setup: null, observer: null)
    {
    }

    public StorySession(StoryDefinition story, ulong? seed, IGrammar? grammar,
        CharacterSelection? character, Action<RuleDecision>? observer)
        : this(story, seed, grammar, character, setup: null, observer)
    {
    }

    internal StorySession(StoryDefinition story, ulong seed, CharacterSelection? character, AuthorSetup setup,
        Action<RuleDecision>? observer = null, Action<SceneEntryBoundary, IReadOnlyList<GameEvent>>? beforeEntry = null,
        Action<SceneId, IReadOnlyList<AuthorEntryReplayStep>>? afterEntry = null)
        : this(story, seed, grammar: null, character, setup, observer, beforeEntry, afterEntry)
    {
    }

    private StorySession(StoryDefinition story, ulong? seed, IGrammar? grammar, CharacterSelection? character,
        AuthorSetup? setup, Action<RuleDecision>? observer,
        Action<SceneEntryBoundary, IReadOnlyList<GameEvent>>? beforeEntry = null,
        Action<SceneId, IReadOnlyList<AuthorEntryReplayStep>>? afterEntry = null,
        IReadOnlyList<GameEvent>? initialEvents = null, IReadOnlyList<string>? triggerEdges = null,
        bool? captureEntry = null, EventLog? eventLog = null,
        IReadOnlyList<bool?>? statVisibilityBeforeEvents = null, TriggerEngine? triggerEngine = null)
    {
        ValidateTargets(story);
        Seed = DeterministicDice.ResolveSeed(seed, story.Seed);
        character = CharacterSelection.Validate(story, character, Seed);
        _character = character;
        _replayIdentities = story.ReplayIdentities;
        Story = story;
        _log = eventLog ?? (initialEvents is null
            ? new EventLog(story.World, Seed)
            : EventLog.Replay(story.World, Seed, initialEvents));
        if (eventLog is not null)
        {
            if (statVisibilityBeforeEvents is null || statVisibilityBeforeEvents.Count != _log.Events.Count)
            {
                throw new ArgumentException("A forked session must preserve event visibility state.", nameof(statVisibilityBeforeEvents));
            }
            _statVisibilityBeforeEvents.AddRange(statVisibilityBeforeEvents);
        }
        else if (initialEvents is not null)
        {
            var visibilityState = GameState.CreateInitial(story.World, Seed);
            foreach (var gameEvent in initialEvents)
            {
                var stat = StatDisclosureVisibility.StatFor(gameEvent, story.World.Ruleset);
                _statVisibilityBeforeEvents.Add(stat is { } id
                    ? story.IsStatVisible(id, visibilityState)
                    : null);
                visibilityState.Apply(gameEvent);
            }
        }
        _log.Appending += gameEvent =>
        {
            _nextStatVisibility = StatDisclosureVisibility.StatFor(gameEvent, story.World.Ruleset) is { } stat
                ? story.IsStatVisible(stat, _log.State)
                : null;
        };
        _log.Appended += _ =>
        {
            _statVisibilityBeforeEvents.Add(_nextStatVisibility);
            _nextStatVisibility = null;
        };
        if (initialEvents is null && eventLog is null && character is not null)
        {
            var player = story.World.Characters[EntityId.Player];
            _log.Append(new CharacterIdentityChanged(EntityId.Player,
                character.FirstName ?? player.FirstName, character.LastName ?? player.LastName,
                character.Pronouns is null ? player.Pronouns : Pronouns.FromKeyword(character.Pronouns)!));
            var stats = new Dictionary<StatId, int>();
            if (story.Creation!.Presets.FirstOrDefault(p => p.Id == character.Preset) is { } preset)
            {
                foreach (var (stat, value) in preset.Stats)
                {
                    stats[stat] = value;
                }
            }
            foreach (var (stat, value) in character.Stats)
            {
                stats[new StatId(stat)] = value;
            }
            foreach (var (stat, value) in stats.OrderBy(kv => kv.Key.Value, StringComparer.Ordinal))
            {
                if (story.World.Ruleset.IsFractionalResource(stat))
                {
                    var exact = !character.Stats.ContainsKey(stat.Value)
                        && story.Creation.Presets.FirstOrDefault(p => p.Id == character.Preset)?.ExactStats is { } exactStats
                        && exactStats.TryGetValue(stat, out var presetValue) ? presetValue : value;
                    _log.AppendRange(StateChanges.SetStat(_log.State, EntityId.Player, stat, exact));
                }
                else
                    _log.Append(new StatChanged(EntityId.Player, stat, _log.State.GetBaseStat(EntityId.Player, stat), value));
            }
        }
        if (initialEvents is null)
        {
            setup?.Apply(_log);
        }
        _captureEntry = captureEntry ?? (setup is not null || initialEvents is not null);
        _observer = observer;
        _beforeEntry = beforeEntry;
        _afterEntry = afterEntry;
        var renderer = new TemplateRenderer(grammar ?? new EnglishGrammar(), story.Predicates, story.Modifiers);
        _triggers = triggerEngine?.Fork(_log.State, ResolveTriggerSkillCheck, renderer.RenderPlainText)
            ?? new TriggerEngine(story.Triggers, story.Predicates, _log.State, observer,
                _log.Events.Count, ResolveTriggerSkillCheck, triggerEdges, renderer.RenderPlainText);
        _executor = new SceneExecutor(story, _log, renderer, AfterBatch, observer, _captureEntry, MakeChoice, NotesSince);
    }

    private static void ValidateTargets(StoryDefinition story)
    {
        var sceneIds = story.Scenes.Select(scene => scene.Id).ToHashSet();
        if (!sceneIds.Contains(story.Start))
        {
            throw new ArgumentException($"Start scene '{story.Start}' does not exist.", nameof(story));
        }

        void ValidateTarget(SceneId? target, string reference)
        {
            if (target is { } scene && !sceneIds.Contains(scene))
            {
                throw new ArgumentException($"Missing target scene '{scene}' referenced by {reference}.", nameof(story));
            }
        }

        foreach (var trigger in story.Triggers)
        {
            ValidateTarget(trigger.Divert?.Scene, $"trigger '{trigger.Id}'");
        }

        foreach (var scene in story.Scenes)
        {
            foreach (var step in SceneSteps.Reachable(scene.Steps))
            {
                switch (step)
                {
                    case DivertStep divert:
                        ValidateTarget(divert.Target.Scene, $"scene '{scene.Id}' step '{divert.Id}'");
                        break;
                    case ChoiceStep { Choice: var choice }:
                        ValidateTarget(choice.Divert?.Scene, $"choice '{choice.Key}' (step '{step.Id}') in scene '{scene.Id}'");
                        if (choice.Check is { } choiceCheck)
                        {
                            var reference = $"outcome of choice '{choice.Key}' (step '{step.Id}') in scene '{scene.Id}'";
                            ValidateTarget(choiceCheck.Success.Divert?.Scene,
                                $"success {reference}");
                            ValidateTarget(choiceCheck.Failure.Divert?.Scene,
                                $"failure {reference}");
                        }
                        break;
                    case CheckStep check:
                        var checkReference = $"skill check (step '{step.Id}') in scene '{scene.Id}'";
                        ValidateTarget(check.Check.Success.Divert?.Scene, $"success outcome of {checkReference}");
                        ValidateTarget(check.Check.Failure.Divert?.Scene, $"failure outcome of {checkReference}");
                        break;
                }
            }
        }
    }

    /// <inheritdoc/>
    public StoryDefinition Story { get; }

    /// <inheritdoc/>
    public ulong Seed { get; }

    /// <inheritdoc/>
    public IGameStateView State => _log.State;

    /// <inheritdoc/>
    public IReadOnlyList<GameEvent> Events => _log.Events;

    /// <inheritdoc/>
    public StoryFrame? Current { get; private set; }

    private EvaluationContext Context => _executor.Context;

    /// <inheritdoc/>
    public StoryFrame Start()
        => StartAt(Story.Start);

    internal StoryFrame StartAt(SceneId scene)
    {
        if (Current is not null)
        {
            throw new InvalidOperationException("The session has already started.");
        }

        return Enter(new DivertTarget(scene), []);
    }

    internal StoryFrame ContinueAt(SceneId scene, IReadOnlyList<RenderedBlock> pending)
    {
        if (Current is not null || !_captureEntry)
        {
            throw new InvalidOperationException("Only a fresh author continuation can enter a scene.");
        }

        return Enter(new DivertTarget(scene), pending.ToList());
    }

    internal static StorySession Continue(StoryDefinition story, ulong seed, CharacterSelection? character,
        IReadOnlyList<GameEvent> events,
        IReadOnlyList<string> triggerEdges, Action<RuleDecision>? observer,
        Action<SceneEntryBoundary, IReadOnlyList<GameEvent>>? beforeEntry,
        Action<SceneId, IReadOnlyList<AuthorEntryReplayStep>>? afterEntry) =>
        new(story, seed, null, character, null, observer, beforeEntry, afterEntry, events, triggerEdges);

    /// <summary>Rebuilds a player session and enters the checkpoint's target once.</summary>
    internal static StorySession Resume(StoryDefinition story, ulong seed, CharacterSelection? character,
        IReadOnlyList<GameEvent> events, IReadOnlyList<string> triggerEdges, DivertTarget target,
        IReadOnlyList<RenderedBlock> pending)
    {
        var session = new StorySession(story, seed, null, character, null, null, null, null, events, triggerEdges,
            captureEntry: false);
        return Resume(session, story, target, pending);
    }

    internal static StorySession Resume(StoryDefinition story, ulong seed, CharacterSelection? character,
        EventLog eventLog, IReadOnlyList<bool?> statVisibilityBeforeEvents, IReadOnlyList<string> triggerEdges,
        DivertTarget target, IReadOnlyList<RenderedBlock> pending)
    {
        var session = new StorySession(story, seed, null, character, null, null, null, null,
            triggerEdges: triggerEdges, captureEntry: false, eventLog: eventLog,
            statVisibilityBeforeEvents: statVisibilityBeforeEvents);
        return Resume(session, story, target, pending);
    }

    private static StorySession Resume(StorySession session, StoryDefinition story, DivertTarget target,
        IReadOnlyList<RenderedBlock> pending)
    {
        if (target.IsEnd && session.State.CurrentScene is { } sourceId)
        {
            // A direct ending normally inherits the frame it was chosen from.
            var source = story.GetScene(sourceId);
            session.Current = new StoryFrame(source.Id, source.Title, new RenderedDocument([]), [], IsEnded: false)
            {
                ContinuesPrevious = source.ContinuesPrevious,
            };
        }
        session.Enter(target, pending.ToList());
        return session;
    }

    /// <summary>The state boundary immediately before the current frame's scene (or ending) was entered.</summary>
    internal PlayerEntryBoundary? LastEntry { get; private set; }

    internal StorySession ForkForReplayCursor()
    {
        var eventLog = _log.Fork();
        var fork = new StorySession(Story, Seed, grammar: null, _character, setup: null, observer: null,
            initialEvents: null, triggerEdges: _triggers.CaptureEdgeMemory(), captureEntry: _captureEntry,
            eventLog: eventLog, statVisibilityBeforeEvents: _statVisibilityBeforeEvents,
            triggerEngine: _triggers)
        {
            Current = Current,
            LastEntry = LastEntry,
            _pendingNotes = _pendingNotes,
            _entryPrelude = _entryPrelude,
            _pendingEntryRedirect = _pendingEntryRedirect,
        };
        foreach (var (key, action) in _actions)
        {
            fork._actions.Add(key, (fork.Bind(action.Execution), action.ReplayIdentity, action.Execution));
        }
        return fork;
    }

    private Action<List<RenderedBlock>> Bind(ChoiceExecution execution) => execution switch
    {
        ChoiceStepExecution choice => notes => MakeChoice(choice.Scene, choice.Step, choice.Pass, notes),
        HubOfferExecution offer => notes => ChooseHubOffer(offer.Scene, offer.Storylet, notes),
        DivertExecution divert => notes =>
        {
            _log.Append(new ChoiceMade(divert.Scene.Id, divert.Key));
            Enter(divert.Target, notes);
        },
        _ => throw new NotSupportedException($"Unknown choice execution '{execution.GetType().Name}'."),
    };

    internal void EditAuthorState(AuthorSetup values)
    {
        RequireAuthorBoundary();
        var mark = _log.Events.Count;
        values.Apply(_log);
        var triggerDivert = AfterBatch();
        _editNotes.AddRange(NotesSince(mark));
        if (triggerDivert is not null)
        {
            var pending = new List<RenderedBlock>(_pendingNotes);
            pending.AddRange(_entryPrelude);
            pending.AddRange(_editNotes);
            Enter(triggerDivert, pending);
            return;
        }
        if (_pendingEntryRedirect is { } pendingRedirect)
        {
            var redirectScene = Story.GetScene(Current!.Scene!.Value);
            var redirectBlocks = new List<RenderedBlock>(_pendingNotes);
            redirectBlocks.AddRange(_entryPrelude);
            redirectBlocks.AddRange(_editNotes);
            if (pendingRedirect.IsEnd)
            {
                EndStory(redirectBlocks, redirectScene);
                return;
            }
            Present(redirectScene, redirectBlocks,
                BuildMenu(redirectScene, ContinueTo(redirectScene, pendingRedirect), includeHubOffers: false),
                automaticallyContinue: true);
            return;
        }

        var scene = Story.GetScene(Current!.Scene!.Value);
        var execution = _executor.Run(scene, refresh: true);
        var blocks = new List<RenderedBlock>(_pendingNotes);
        blocks.AddRange(_entryPrelude);
        blocks.AddRange(execution.Blocks);
        blocks.AddRange(_editNotes);
        if (execution.Target is not null) SkipHub(scene);
        if (execution.Target?.IsEnd == true)
        {
            throw new InvalidOperationException("This edit leaves no live continuation. Start a fresh scene with prerequisite overrides instead.");
        }
        var choices = execution.Target is null ? execution.Choices : ContinueTo(scene, execution.Target);
        var menuMark = _log.Events.Count;
        var menu = BuildMenu(scene, choices, includeHubOffers: execution.Target is null);
        blocks.AddRange(NotesSince(menuMark));
        if (menu.Choices.Count == 0)
        {
            throw new InvalidOperationException("This edit leaves no live continuation. Start a fresh scene with prerequisite overrides instead.");
        }
        Present(scene, blocks, menu);
    }

    internal void JumpAuthor(SceneId target)
    {
        RequireAuthorBoundary();
        Story.GetScene(target);
        Enter(new DivertTarget(target), []);
    }

    private void RequireAuthorBoundary()
    {
        if (!_captureEntry || Current is null || Current.IsEnded || Current.Scene is null)
        {
            throw new InvalidOperationException("Live edits and preserve-state jumps require an active passage. For an ended run, use a fresh-world scene start.");
        }
    }

    /// <inheritdoc/>
    public StoryFrame Choose(string key)
    {
        if (Current is null)
        {
            throw new InvalidOperationException("Call Start() first.");
        }

        if (!_actions.TryGetValue(key, out var action))
        {
            throw new InvalidOperationException(
                $"'{key}' is not an available choice. Available: {string.Join(", ", _actions.Keys)}.");
        }

        var notes = new List<RenderedBlock>();
        action.Execute(notes);
        return Current;
    }

    internal bool ChooseReplay(ReadOnlySpan<byte> replayIdentity, out ChoiceView? selected)
    {
        selected = null;
        if (Current?.Scene is not { } currentScene)
        {
            return false;
        }

        var scene = Story.GetScene(currentScene);
        foreach (var (step, pass) in _executor.ReplayChoices)
        {
            var identity = pass?.ReplayIdentity ?? _replayIdentities.For(step.Choice);
            if (!identity.AsSpan().SequenceEqual(replayIdentity))
            {
                continue;
            }

            var key = pass?.Key ?? step.Choice.Key;
            foreach (var offered in Current.Choices)
            {
                if (offered.Key == key)
                {
                    selected = offered;
                    break;
                }
            }
            selected ??= _executor.View(step, pass);
            MakeChoice(scene, step, pass, []);
            return true;
        }

        if (scene.Hub is not null)
        {
            foreach (var (storylet, _) in Story.Scenes.Select((candidate, index) => (candidate, index))
                .Where(entry => entry.candidate.Id != scene.Id)
                .OrderByDescending(entry => entry.candidate.Priority)
                .ThenBy(entry => entry.index))
            {
                var identity = _replayIdentities.ForHubOffer(scene.Id, storylet);
                if (!identity.Span.SequenceEqual(replayIdentity))
                {
                    continue;
                }

                var key = StoryletKeyPrefix + storylet.Id.Value;
                if (_actions.TryGetValue(key, out var action))
                {
                    selected = Current.Choices.First(choice => choice.Key == key);
                    action.Execute([]);
                }
                else
                {
                    selected = ChoiceAvailability.CreateView(key, HubLabelSource(storylet), identity);
                    ChooseHubOffer(scene, storylet, []);
                }
                return true;
            }
        }

        foreach (var (key, action) in _actions)
        {
            if (action.ReplayIdentity is not { } identity || !identity.Span.SequenceEqual(replayIdentity))
            {
                continue;
            }

            selected = Current.Choices.First(choice => choice.Key == key);
            action.Execute([]);
            return true;
        }

        return false;
    }

    // ---- scene entry -----------------------------------------------------------------------------------------------

    internal SceneEntryBoundary? EntryBoundary { get; private set; }
    private StoryFrame Enter(DivertTarget target, List<RenderedBlock> pending)
    {
        BeforeTransition();
        _pendingEntryRedirect = null;
        LastEntry = new PlayerEntryBoundary(target, _log.Events.Count, _triggers.CaptureEdgeMemory(),
            pending.Count == 0 ? [] : Array.AsReadOnly(pending.ToArray()));
        if (target.IsEnd)
        {
            return EndStory(pending, scene: null);
        }

        var scene = Story.GetScene(target.Scene!.Value);
        var mark = _log.Events.Count;
        if (_captureEntry)
        {
            EntryBoundary = new SceneEntryBoundary(scene.Id, mark, Array.AsReadOnly(pending.ToArray()),
                _triggers.CaptureEdgeMemory());
            _beforeEntry?.Invoke(EntryBoundary, _log.Events);
        }
        _log.Append(new SceneEntered(scene.Id));
        var triggerDivert = AfterBatch();
        var prelude = NotesSince(mark).ToArray();
        if (_captureEntry)
        {
            _pendingNotes = pending.ToArray();
            _entryPrelude = prelude;
            _editNotes.Clear();
        }
        if (triggerDivert is not null)
        {
            _executor.ResetEntry();
            _afterEntry?.Invoke(scene.Id, []);
            _pendingEntryRedirect = triggerDivert;
            var redirectBlocks = new List<RenderedBlock>(pending);
            redirectBlocks.AddRange(prelude);
            if (triggerDivert.IsEnd)
            {
                return EndStory(redirectBlocks, scene);
            }

            return Present(scene, redirectBlocks,
                BuildMenu(scene, ContinueTo(scene, triggerDivert), includeHubOffers: false),
                automaticallyContinue: true);
        }

        var execution = _executor.Run(scene);
        _afterEntry?.Invoke(scene.Id, _executor.EntryReplay);
        var blocks = new List<RenderedBlock>(pending);
        blocks.AddRange(prelude);
        blocks.AddRange(execution.Blocks);
        if (execution.Target is { } next)
        {
            SkipHub(scene);
            return next.IsEnd ? EndStory(blocks, scene) : Present(scene, blocks,
                BuildMenu(scene, ContinueTo(scene, next), includeHubOffers: false),
                automaticallyContinue: execution.AutomaticallyContinue);
        }
        var menuMark = _log.Events.Count;
        var menu = BuildMenu(scene, execution.Choices);
        blocks.AddRange(NotesSince(menuMark));
        if (menu.Choices.Count == 0)
        {
            blocks.Add(new RenderedNote(NoteKind.Info, $"The story cannot continue from '{scene.Id}': no choice or divert applies here."));
            return EndStory(blocks, scene);
        }
        return Present(scene, blocks, menu);
    }

    private void BeforeTransition()
    {
        EntryBoundary = null;
        _actions.Clear();
    }

    private void SkipHub(SceneDefinition scene)
    {
        if (_observer is null || scene.Hub is null) return;
        foreach (var storylet in Story.Scenes)
            _observer(new(DecisionKind.Storylet, storylet.Id.Value, scene.Id, DecisionOutcome.NotEvaluated,
                DecisionReason.ExplicitTarget,
                storylet.Requires is null ? null : ExpressionTrace.NotEvaluated(storylet.Requires),
                _log.Events.Count, _log.Events.Count));
    }

    private StoryMenu BuildMenu(SceneDefinition scene, IReadOnlyList<VisibleChoice> choices,
        bool includeHubOffers = true) =>
        !includeHubOffers || scene.Hub is null
            ? StoryMenuBuilder.BuildWithoutHubOffers(choices)
            : StoryMenuBuilder.Build(Story, scene, choices, Context,
                storylet => CreateHubCandidate(scene, storylet), _observer, _log.Events.Count);

    private ChoiceCandidate CreateHubCandidate(SceneDefinition scene, SceneDefinition storylet)
    {
        var key = StoryletKeyPrefix + storylet.Id.Value;
        var label = HubLabelSource(storylet);
        return new ChoiceCandidate(key, storylet.Requires, label,
            _observer is null
                ? ChoiceAvailability.ShownLabelSource(storylet.Shown, label, _executor.Render)
                : ChoiceAvailability.ShownLabelSource(storylet.Shown, label, _executor.Render, storylet.Id.Value),
            notes => ChooseHubOffer(scene, storylet, notes),
            _replayIdentities.ForHubOffer(scene.Id, storylet), new HubOfferExecution(scene, storylet));
    }

    private Func<IReadOnlyList<RenderedInline>> HubLabelSource(SceneDefinition storylet)
    {
        if (storylet.ChoiceLabel is not { } choiceLabel)
            return () => [new RenderedText(storylet.Title ?? storylet.Id.Value, TextStyle.None)];

        return _observer is null
            ? HubLabelSource(choiceLabel)
            : HubLabelSource(choiceLabel, storylet.Id.Value);
    }

    private Func<IReadOnlyList<RenderedInline>> HubLabelSource(IReadOnlyList<TemplateInline> choiceLabel) =>
        () => _executor.Render(choiceLabel);

    private Func<IReadOnlyList<RenderedInline>> HubLabelSource(IReadOnlyList<TemplateInline> choiceLabel,
        string subject) =>
        () => _executor.Render(choiceLabel, subject);

    private List<VisibleChoice> ContinueTo(
        SceneDefinition source, DivertTarget target)
    {
        var candidate = new ChoiceCandidate(ContinueKey, null, () => ChoiceView.ContinueLabel, null,
            notes =>
            {
                _log.Append(new ChoiceMade(source.Id, ContinueKey));
                Enter(target, notes);
            },
            _replayIdentities.ForDivert(source.Id, target), new DivertExecution(source, ContinueKey, target));
        return [new(candidate, ChoiceAvailability.CreateView(candidate), IsAvailable: true)];
    }

    // ---- choosing --------------------------------------------------------------------------------------------------

    private void MakeChoice(SceneDefinition scene, ChoiceStep step, LoopChoicePass? pass,
        List<RenderedBlock> notes) =>
        ExecuteChoice(scene, pass?.Key ?? step.Choice.Key, step.Choice.Effects, step.Id,
            step.Choice.Check, step.Choice.Divert,
            notes, pass);

    private void ChooseHubOffer(SceneDefinition scene, SceneDefinition storylet, List<RenderedBlock> notes) =>
        ExecuteChoice(scene, StoryletKeyPrefix + storylet.Id.Value, storylet.HubEffects, storylet.Id.Value,
            check: null, new DivertTarget(storylet.Id), notes);

    /// <summary>
    /// The one execution path for every player choice (authored choices and hub offers, including replay and
    /// forks): record <see cref="ChoiceMade"/>, apply the effect batch and settle triggers, then follow a
    /// trigger divert if one fired, otherwise resolve the choice's check or enter its target.
    /// </summary>
    private void ExecuteChoice(SceneDefinition scene, string key, IReadOnlyList<Effect> effects, string subject,
        CheckBranch? check, DivertTarget? divert, List<RenderedBlock> notes, LoopChoicePass? pass = null)
    {
        var mark = _log.Events.Count;
        _log.Append(new ChoiceMade(scene.Id, key));
        DivertTarget? target;
        if (pass is null)
        {
            var triggerDivert = _executor.ApplyBatch(effects, subject);
            target = triggerDivert
                ?? (check is not null ? _executor.ResolveCheck(check, subject).Target : divert);
        }
        else
        {
            target = _executor.WithLoopChoicePass(pass, () =>
            {
                var triggerDivert = _executor.ApplyBatch(effects, subject);
                return triggerDivert
                    ?? (check is not null ? _executor.ResolveCheck(check, subject).Target : divert);
            });
        }
        notes.AddRange(NotesSince(mark));
        if (target is null)
        {
            throw new InvalidOperationException($"Choice '{key}' in '{scene.Id}' has no explicit target.");
        }

        Enter(target, notes);
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------

    /// <summary>Runs triggers, then applies any level-ups, after any batch of changes.</summary>
    private DivertTarget? AfterBatch()
    {
        TriggerRedirect? redirect = null;
        void RunTriggers()
        {
            var result = _triggers.RunWithResult(_log);
            redirect = result.Redirect ?? redirect;
        }

        if (Story.World.Ruleset.LevelingRule is null)
        {
            RunTriggers();
        }
        else
        {
            var settled = false;
            for (var pass = 0; pass < TriggerEngine.MaxPasses; pass++)
            {
                RunTriggers();
                var levelChanges = LevelChanges();
                if (levelChanges.Count == 0)
                {
                    settled = true;
                    break;
                }

                _log.AppendRange(levelChanges);
            }

            if (!settled)
            {
                RunTriggers();
                if (LevelChanges().Count > 0)
                {
                    throw new InvalidOperationException(
                        $"Level-up consequences did not settle after {TriggerEngine.MaxPasses} passes.");
                }
            }
        }

        if (redirect is not { } finalRedirect)
        {
            return null;
        }

        var target = finalRedirect.Destination.Scene;
        _log.Append(new TriggerDiverted(_log.State.CurrentScene, finalRedirect.TriggerId, target));
        return new DivertTarget(target);
    }

    private Value ResolveTriggerSkillCheck(SkillCheckExpr expression) =>
        _executor.ResolveExpressionCheck(expression);

    private List<GameEvent> LevelChanges()
    {
        var changes = new List<GameEvent>();
        foreach (var character in Story.World.Characters.Keys)
        {
            changes.AddRange(StateChanges.CheckLevel(_log.State, character));
        }

        return changes;
    }

    private IEnumerable<RenderedBlock> NotesSince(int mark)
    {
        var count = _log.Events.Count - mark;
        var hasNarratableEvent = false;
        for (var index = mark; index < _log.Events.Count; index++)
        {
            if (EventNarrator.MayDescribe(_log.Events[index]))
            {
                hasNarratableEvent = true;
                break;
            }
        }
        if (!hasNarratableEvent)
        {
            return [];
        }

        var events = new GameEvent[count];
        var visibility = new bool?[count];
        for (var index = 0; index < count; index++)
        {
            events[index] = _log.Events[mark + index];
            visibility[index] = _statVisibilityBeforeEvents[mark + index];
        }
        return EventNarrator.Describe(events, _log.State, visibility);
    }

    private StoryFrame Present(SceneDefinition scene, List<RenderedBlock> blocks, StoryMenu menu)
        => Present(scene, blocks, menu, automaticallyContinue: false);

    private StoryFrame Present(SceneDefinition scene, List<RenderedBlock> blocks, StoryMenu menu,
        bool automaticallyContinue)
    {
        _actions.Clear();
        foreach (var choice in menu.Choices.Where(choice => choice.IsAvailable))
        {
            var execution = choice.Candidate.Execution
                ?? throw new InvalidOperationException($"Choice '{choice.Candidate.Key}' has no replayable execution.");
            _actions[choice.Candidate.Key] =
                (choice.Candidate.Destination, choice.View.ReplayIdentity, execution);
        }

        Current = new StoryFrame(scene.Id, scene.Title, new RenderedDocument(blocks),
            menu.AvailableChoices, IsEnded: false)
        {
            AutomaticallyContinue = automaticallyContinue,
            ContinuesPrevious = scene.ContinuesPrevious,
            ClearsPrevious = scene.ClearsPrevious,
            Menu = menu.Entries,
        };
        return Current;
    }

    internal void StopAutomaticContinuation()
    {
        if (Current?.AutomaticallyContinue != true)
        {
            throw new InvalidOperationException("The current passage is not an automatic continuation.");
        }

        _actions.Clear();
        Current = Current with
        {
            AutomaticallyContinue = false,
            Choices = [],
            Menu = [],
        };
    }

    private StoryFrame EndStory(List<RenderedBlock> blocks, SceneDefinition? scene)
    {
        if (!_log.State.IsEnded)
        {
            _log.Append(new StoryEnded());
        }

        _actions.Clear();
        var title = scene is { ChoiceLabel: not null } ? scene.Title : scene?.Title ?? Current?.Title;
        Current = new StoryFrame(scene?.Id ?? Current?.Scene, title,
            new RenderedDocument(blocks), [], IsEnded: true)
        {
            ContinuesPrevious = scene?.ContinuesPrevious ?? Current?.ContinuesPrevious ?? false,
            ClearsPrevious = scene?.ClearsPrevious ?? false,
        };
        return Current;
    }
}

internal sealed record SceneEntryBoundary(SceneId Scene, int EventCount, IReadOnlyList<RenderedBlock> Pending,
    IReadOnlyList<string> TriggerEdges);

internal sealed record PlayerEntryBoundary(DivertTarget Target, int EventCount, IReadOnlyList<string> TriggerEdges,
    IReadOnlyList<RenderedBlock> Pending);
