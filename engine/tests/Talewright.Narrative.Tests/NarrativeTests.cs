using Talewright.Core.Identity;
using Talewright.Core.Rulesets;
using Talewright.Core.State;
using Talewright.Core.World;
using Talewright.Narrative.Grammar;
using Talewright.Narrative.Rendering;
using Talewright.Narrative.Templates;
using Talewright.Rules.Expressions;

namespace Talewright.Narrative.Tests;

public class NarrativeTests
{
    private static readonly EntityId Guards = new("guards");
    private static readonly TextModifierRegistry Modifiers = TextModifierRegistry.CreateDefault();

    private static GameState State() => GameState.CreateInitial(
        new WorldDefinition(
            Ruleset.Empty,
            [
                new CharacterDefinition(EntityId.Player, "Mara", "Burns", Pronouns.She, new Dictionary<StatId, int>(), new Dictionary<ItemId, int>()),
                new CharacterDefinition(Guards, "the guards", "", Pronouns.They, new Dictionary<StatId, int>(), new Dictionary<ItemId, int>(), NameAgreement: GrammaticalNumber.Plural),
            ],
            [], [], [new FlagId("lit")], new Dictionary<VarId, int>()),
        1);

    private static ITextModifier Mod(string name) => Modifiers.TryGet(name, out var m) ? m : throw new KeyNotFoundException(name);

    private static string RenderInline(params TemplateInline[] inlines) =>
        RenderedInline.ToPlainText(new TemplateRenderer().RenderInlines(inlines, State()));

    [Theory]
    [InlineData("Mara", false, "Mara's")]
    [InlineData("Burns", false, "Burns's")]
    [InlineData("the guards", true, "the guards'")]
    [InlineData("HANDCUFFS", true, "HANDCUFFS'")]
    [InlineData("ARMOR", false, "ARMOR's")]
    [InlineData("the children", true, "the children's")]
    public void Possessives_follow_chicago_style(string word, bool plural, string expected)
    {
        Assert.Equal(expected, EnglishGrammar.Instance.Possessive(word, plural));
    }

    [Theory]
    [InlineData("relic", "a relic")]
    [InlineData("ancient door", "an ancient door")]
    [InlineData("hour", "an hour")]
    [InlineData("unicorn", "a unicorn")]
    public void Indefinite_articles(string phrase, string expected)
    {
        Assert.Equal(expected, EnglishGrammar.Instance.WithIndefiniteArticle(phrase));
    }

    [Fact]
    public void Substitutions_apply_modifier_chain()
    {
        var text = RenderInline(
            new SubstitutionTemplate(new NameRef(EntityId.Player, NamePart.First), [Mod("possessive")]),
            new TextTemplate(" and "),
            new SubstitutionTemplate(new NameRef(EntityId.Player, NamePart.Last), [Mod("possessive")]),
            new TextTemplate(" and "),
            new SubstitutionTemplate(new NameRef(Guards, NamePart.First), [Mod("possessive"), Mod("capitalize")], IsPlural: true),
            new TextTemplate(". "),
            new SubstitutionTemplate(new PronounRef(EntityId.Player, PronounForm.Subject), [Mod("capitalize")]),
            new TextTemplate(" smiles."));

        Assert.Equal("Mara's and Burns's and The guards'. She smiles.", text);
    }

    [Fact]
    public void CSharp_item_references_keep_original_grammar_after_custom_transformations()
    {
        var world = State().World;
        var item = new ItemDefinition(new("supplies"), "supplies", new Dictionary<StatId, int>(),
            NameAgreement: GrammaticalNumber.Plural, Uncountable: true);
        var state = GameState.CreateInitial(new WorldDefinition(world.Ruleset, world.Characters.Values,
            [item], [], [], new Dictionary<VarId, int>()), 1);
        var renamed = new DelegateTextModifier("rename", (_, context) =>
        {
            Assert.True(context.IsPlural);
            Assert.True(context.IsUncountable);
            return "goods";
        });
        var template = new SubstitutionTemplate(new ItemNameRef(item.Id),
            [renamed, Mod("a"), Mod("capitalize")]);
        var rendered = new TemplateRenderer().RenderInlines([template], state);
        Assert.Equal("Some goods", RenderedInline.ToPlainText(rendered));
        Assert.Equal("are", RenderedInline.ToPlainText(new TemplateRenderer().RenderInlines(
            [template with { Modifiers = [renamed, new OneManyTextModifier("is", "are")] }], state)));
    }

    [Fact]
    public void CSharp_resolved_item_references_use_item_grammar()
    {
        var world = State().World;
        var item = new ItemDefinition(new("pants"), "pants", new Dictionary<StatId, int>(),
            NameAgreement: GrammaticalNumber.Plural, Uncountable: true);
        var state = GameState.CreateInitial(new WorldDefinition(world.Ruleset, world.Characters.Values,
            [item], [], [], new Dictionary<VarId, int>()), 1);
        var template = new SubstitutionTemplate(new ItemNameRef(new TextLiteral("pants")), [Mod("that")]);
        var renderer = new TemplateRenderer();

        Assert.Equal("those pants", RenderedInline.ToPlainText(renderer.RenderInlines([template], state)));
        Assert.Equal("some pants", RenderedInline.ToPlainText(renderer.RenderInlines(
            [template with { Modifiers = [Mod("a")] }], state)));
    }

    [Theory]
    [InlineData("0.995", "one")]
    [InlineData("1.004", "one")]
    [InlineData("0.994", "many")]
    [InlineData("1/3", "many")]
    [InlineData("1", "one")]
    public void One_many_uses_the_displayed_rounded_value(string text, string expected)
    {
        var modifier = new OneManyTextModifier("one", "many");
        var context = new ModifierContext(EnglishGrammar.Instance, false)
        {
            ExactNumberValue = Talewright.Core.ExactNumber.Parse(text),
        };

        Assert.Equal(expected, modifier.Apply(text, context));
    }

    [Theory]
    [InlineData("0.995", "1")]
    [InlineData("-0.995", "-1")]
    [InlineData("1/3", "0.33")]
    public void Numeric_substitutions_use_reader_display_without_rounding_the_value(string value, string expected)
    {
        var exact = Talewright.Core.ExactNumber.Parse(value);
        var rendered = RenderInline(new SubstitutionTemplate(new NumberLiteral(exact), []));

        Assert.Equal(expected, rendered);
        Assert.Equal(value, Value.Of(exact).ToString());
    }

    [Fact]
    public void Inline_conditionals_collapse_extra_whitespace()
    {
        var text = RenderInline(
            new TextTemplate("The torch "),
            new ConditionalInlineTemplate(new FlagRef(new FlagId("lit")), [new TextTemplate("blazes")], []),
            new TextTemplate(" sits there."));

        Assert.Equal("The torch sits there.", text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rendering_with_a_supplied_context_preserves_its_predicates_including_interpolated_text(bool hasRenderer)
    {
        var rendererPredicates = new NamedPredicateRegistry().Register("Shared", _ => false);
        var contextPredicates = new NamedPredicateRegistry()
            .Register("Shared", _ => true)
            .Register("ContextOnly", _ => true);
        Func<PlainTextTemplate, EvaluationContext, string> previousRenderer = (_, _) => "wrong renderer";
        if (hasRenderer)
            contextPredicates = contextPredicates.WithPlainTextRenderer(previousRenderer);
        var renderer = new TemplateRenderer(EnglishGrammar.Instance, rendererPredicates);
        var context = new EvaluationContext(State(), contextPredicates);
        var interpolated = new InterpolatedTextExpr(new PlainTextTemplate(
            [new PlainTextSubstitutionPart(new NamedPredicate("ContextOnly"), [], false, false)]));
        TemplateInline[] inlines =
        [
            new ConditionalInlineTemplate(new NamedPredicate("Shared"),
                [new SubstitutionTemplate(interpolated, [])], [new TextTemplate("wrong")]),
        ];

        Assert.Equal("true", RenderedInline.ToPlainText(renderer.RenderInlines(inlines, context)));
        Assert.Equal("true", renderer.Render(
            [new ConditionalBlockTemplate(new NamedPredicate("Shared"),
                [new ParagraphTemplate(inlines)], [new ParagraphTemplate([new TextTemplate("wrong")])])],
            context).ToPlainText());
        Assert.Equal("true", renderer.RenderPlainText(interpolated.Template, context));
        Assert.Same(hasRenderer ? previousRenderer : null, contextPredicates.RenderPlainText);
    }

    [Fact]
    public void Decorating_a_context_preserves_context_properties_and_reuses_the_overlay()
    {
        var renderer = new TemplateRenderer();
        var context = new EvaluationContext(State(), new NamedPredicateRegistry().Register("CanGo", _ => true))
        {
            Trace = _ => { },
            ResolveSkillCheck = _ => Value.Of(true),
        };

        var decorated = renderer.WithPlainTextRenderer(context);

        Assert.Same(context.State, decorated.State);
        Assert.Same(context.Trace, decorated.Trace);
        Assert.Same(context.ResolveSkillCheck, decorated.ResolveSkillCheck);
        Assert.True(decorated.Predicates.Evaluate("CanGo", context.State));
        Assert.Same(decorated, renderer.WithPlainTextRenderer(decorated));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \t ")]
    [InlineData("  One   two \t")]
    [InlineData("\tOne\n two ")]
    [InlineData("One  \u00a0  two")]
    public void Single_literal_inline_normalizes_like_adjacent_literal_inlines(string text)
    {
        var split = text.Length / 2;
        var renderer = new TemplateRenderer();
        var state = State();
        var single = renderer.RenderInlines([new TextTemplate(text)], state);
        var adjacent = renderer.RenderInlines([new TextTemplate(text[..split]), new TextTemplate(text[split..])], state);
        Assert.Equal(adjacent, single);
    }

    [Fact]
    public void Blocks_render_styles_speech_and_conditionals()
    {
        var document = new TemplateRenderer().Render(
        [
            new ParagraphTemplate([new TextTemplate("Cold "), new StyledTemplate(TextStyle.Strong, [new TextTemplate("air "), new StyledTemplate(TextStyle.Emphasis, [new TextTemplate("rushes")])])]),
            new ConditionalBlockTemplate(new FlagRef(new FlagId("lit")), [new ParagraphTemplate([new TextTemplate("Light!")])], [new ParagraphTemplate([new TextTemplate("Darkness.")])]),
            new SpeechTemplate(EntityId.Player, [[new TextTemplate("Hello.")]]),
        ], State());

        Assert.Equal("Cold air rushes\n\nDarkness.\n\nMara: Hello.", document.ToPlainText());
        var first = Assert.IsType<RenderedParagraph>(document.Blocks[0]);
        Assert.Equal(
            [new RenderedText("Cold ", TextStyle.None), new RenderedText("air ", TextStyle.Strong), new RenderedText("rushes", TextStyle.Strong | TextStyle.Emphasis)],
            first.Inlines);
        var speech = Assert.IsType<RenderedSpeech>(document.Blocks[2]);
        Assert.Equal([[new RenderedText("Hello.", TextStyle.None)]], speech.Paragraphs);
    }

    [Fact]
    public void Blank_line_blocks_contribute_one_newline_each_to_plain_text()
    {
        var renderer = new TemplateRenderer();
        var document = renderer.Render([
            new BlankLineTemplate(),
            new ParagraphTemplate([new TextTemplate("First")]),
            new BlankLineTemplate(),
            new BlankLineTemplate(),
            new ParagraphTemplate([new TextTemplate("Second")]),
            new BlankLineTemplate(),
        ], State());

        Assert.Equal("\nFirst\n\n\n\nSecond\n", document.ToPlainText());
        Assert.Equal("First\n\n\n\nSecond", document.TrimUnboundedBlankLines().ToPlainText());
    }

    [Fact]
    public void Speech_paragraphs_render_as_one_speaker_block()
    {
        var document = new TemplateRenderer().Render(
        [
            new SpeechTemplate(EntityId.Player,
            [
                [new TextTemplate("First paragraph.")],
                [new TextTemplate("Second paragraph.")],
            ]),
        ], State());

        var speech = Assert.IsType<RenderedSpeech>(Assert.Single(document.Blocks));
        Assert.Equal("Mara: First paragraph.\n\nSecond paragraph.", speech.ToPlainText());
        Assert.Equal(
        [
            (IReadOnlyList<RenderedInline>)[new RenderedText("First paragraph.", TextStyle.None)],
            [new RenderedText("Second paragraph.", TextStyle.None)],
        ], speech.Paragraphs);
    }

    [Fact]
    public void Media_preserves_effective_alt_order_and_inherited_styles_without_io()
    {
        var rendered = new TemplateRenderer().RenderInlines(
        [
            new TextTemplate("Before "),
            new StyledTemplate(TextStyle.Strong, [
                new StyledTemplate(TextStyle.Emphasis | TextStyle.Code, [
                    new ConditionalInlineTemplate(new BoolLiteral(true),
                        [new MediaTemplate("images/map.png", "A map")], []),
                ]),
            ]),
            new TextTemplate(" after."),
        ], State());
        Assert.Equal(new RenderedText("Before ", TextStyle.None), rendered[0]);
        Assert.Equal(new RenderedMedia("images/map.png", "A map")
        {
            Style = TextStyle.Strong | TextStyle.Emphasis | TextStyle.Code,
        }, rendered[1]);
        Assert.Equal(new RenderedText(" after.", TextStyle.None), rendered[2]);
    }

    [Fact]
    public void A_line_with_only_media_remains_visible()
    {
        var rendered = new TemplateRenderer().RenderInlines(
        [
            new TextTemplate("Before"),
            new LineBreakTemplate(),
            new TextTemplate(" "),
            new MediaTemplate("images/map.png", ""),
            new TextTemplate(" "),
            new LineBreakTemplate(),
            new TextTemplate("After"),
        ], State());

        Assert.Equal<RenderedInline>(
        [
            new RenderedText("Before", TextStyle.None),
            new RenderedLineBreak(),
            new RenderedText(" ", TextStyle.None),
            new RenderedMedia("images/map.png", ""),
            new RenderedText(" ", TextStyle.None),
            new RenderedLineBreak(),
            new RenderedText("After", TextStyle.None),
        ], rendered);
    }

    [Fact]
    public void Media_alt_template_renders_with_state_and_literal_alt_is_unchanged()
    {
        var rendered = new TemplateRenderer().RenderInlines(
        [
            new MediaTemplate("images/map.png", "A map"),
            new MediaTemplate("images/portrait.png", "{player:first-name}")
            {
                AltTemplate = [new SubstitutionTemplate(new NameRef(EntityId.Player, NamePart.First), [])],
            },
        ], State());
        Assert.Equal("A map", Assert.IsType<RenderedMedia>(rendered[0]).AltText);
        Assert.Equal("Mara", Assert.IsType<RenderedMedia>(rendered[1]).AltText);
    }

    [Fact]
    public void Empty_paragraphs_are_dropped()
    {
        var document = new TemplateRenderer().Render(
            [new ParagraphTemplate([new ConditionalInlineTemplate(new BoolLiteral(false), [new TextTemplate("hidden")], [])])],
            State());

        Assert.Empty(document.Blocks);
    }
}
