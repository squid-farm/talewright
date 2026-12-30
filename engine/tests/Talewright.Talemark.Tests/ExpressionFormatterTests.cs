using System.Globalization;
using Talewright.Core;
using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Narrative.Templates;
using Talewright.Rules.Effects;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Formatting;
using Talewright.Talemark.Model;
using Talewright.Testing;

namespace Talewright.Talemark.Tests;

public class ExpressionFormatterTests
{
    private static readonly string Manifest = TestStories.ExpressionManifest("formatter", "Formatter", "a").Build()
        .Replace("    name: Lantern", "    name: Lantern\n    color: blue", StringComparison.Ordinal);

    private static readonly CompilerOptions Options = new()
    {
        Predicates = new NamedPredicateRegistry().Register("CanGo", _ => true)
            .Register("_Can.Open-door", _ => false),
    };

    private static CompilationResult Compile(string source, bool condition = false, string? manifest = null) =>
        StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            ["story.talewright.yaml"] = manifest ?? Manifest,
            ["main.tale"] = condition ? $"=== a\n@requires {source}\n-> END" : $"=== a\n{{{source}}}\n-> END",
        }), Options);

    private static Expr Parse(string source, string? manifest = null)
    {
        var result = Compile(source, manifest: manifest);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var paragraph = Assert.IsType<ParagraphTemplate>(Assert.Single(CompilerTests.Templates(result.Story!.Scenes[0])));
        return Assert.IsType<SubstitutionTemplate>(Assert.Single(paragraph.Inlines)).Value;
    }

    private static Expr ParseCondition(string source)
    {
        var result = Compile(source, condition: true);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result.Story!.Scenes[0].Requires!;
    }

    [Theory]
    [InlineData(" 42 ", "42")]
    [InlineData("-2147483648", "-2147483648")]
    [InlineData("true", "true")]
    [InlineData("false", "false")]
    [InlineData("\"River Guild\"", "\"River Guild\"")]
    [InlineData("\"\"", "\"\"")]
    [InlineData("\"Joel's cat\"", "\"Joel's cat\"")]
    [InlineData("\"a\\\\b # \\{text\\} (x)\"", "\"a\\\\b # \\{text\\} (x)\"")]
    [InlineData(" \"say \\\"hi\\\"\" ", "\"say \\\"hi\\\"\"")]
    [InlineData("\"\\\\\\\"\"", "\"\\\\\\\"\"")]
    [InlineData("(\"a \\\" \\} # , ] )\")", "\"a \\\" \\} # , ] )\"")]
    [InlineData("\"雪\"", "\"雪\"")]
    [InlineData("friendly", "friendly")]
    [InlineData("player:dex", "player:dex")]
    [InlineData("faction:river", "faction:river")]
    [InlineData("faction:river:standing", "faction:river:standing")]
    [InlineData("faction:river:tier", "faction:river:tier")]
    [InlineData("flag:ready", "flag:ready")]
    [InlineData("var:coins", "var:coins")]
    [InlineData("var:weather", "var:weather")]
    [InlineData("player:first-name", "player:first-name")]
    [InlineData("player:last-name", "player:last-name")]
    [InlineData("player:name", "player:name")]
    [InlineData("player:pronoun", "player:pronoun")]
    [InlineData("player:pronoun:subject", "player:pronoun")]
    [InlineData("player:pronoun:object", "player:pronoun:object")]
    [InlineData("player:pronoun:possessive-pronoun:determiner", "player:pronoun:possessive-pronoun:determiner")]
    [InlineData("player:pronoun:possessive-pronoun:independent", "player:pronoun:possessive-pronoun:independent")]
    [InlineData("player:pronoun:reflexive", "player:pronoun:reflexive")]
    [InlineData("faction:river:name", "faction:river")]
    [InlineData("item:lantern", "item:lantern")]
    [InlineData("player:inventory:lantern", "player:inventory:lantern")]
    [InlineData("player:inventory:lantern:name", "player:inventory:lantern")]
    [InlineData("player has lantern", "player has lantern")]
    [InlineData("player has lantern 20", "player has lantern 20")]
    [InlineData("player has lantern var:coins + 2", "player has lantern var:coins + 2")]
    [InlineData("(player has lantern) == true", "player has lantern == true")]
    [InlineData("player visited a", "player visited a")]
    [InlineData("scene:player:visits", "scene:player:visits")]
    [InlineData("a:player:visits", "a:player:visits")]
    [InlineData("player:inventory:lantern:count", "player:inventory:lantern:count")]
    [InlineData("@CanGo", "@CanGo")]
    [InlineData("@_Can.Open-door", "@_Can.Open-door")]
    [InlineData("faction:river:tier >= friendly", "faction:river:tier >= friendly")]
    [InlineData("friendly <= faction:river:tier", "friendly <= faction:river:tier")]
    [InlineData("faction:river:tier == faction:river:tier", "faction:river:tier == faction:river:tier")]
    [InlineData("faction:river:name == \"River Guild\"", "faction:river == \"River Guild\"")]
    [InlineData("var:weather != \"sun\"", "var:weather != \"sun\"")]
    [InlineData("player:pronoun:object == \"her\"", "player:pronoun:object == \"her\"")]
    [InlineData("player has lantern and faction:river:standing >= 3", "player has lantern and faction:river:standing >= 3")]
    [InlineData("not (player:dex > 1)", "not player:dex > 1")]
    [InlineData("(not true) == false", "(not true) == false")]
    [InlineData("true == (not false)", "true == (not false)")]
    [InlineData("not (true and false)", "not (true and false)")]
    [InlineData("not (true or false)", "not (true or false)")]
    [InlineData("not not true", "not not true")]
    [InlineData("(true or false) and true", "(true or false) and true")]
    [InlineData("true or false and not true", "true or false and not true")]
    [InlineData("true and (false and true)", "true and (false and true)")]
    [InlineData("(true and false) and true", "true and false and true")]
    [InlineData("true or (false or true)", "true or (false or true)")]
    [InlineData("(true == false) == (false != true)", "(true == false) == (false != true)")]
    [InlineData("(true and false) == (true or false)", "(true and false) == (true or false)")]
    [InlineData("-(var:coins + 1)", "-(var:coins + 1)")]
    [InlineData("-var:coins * 2", "-var:coins * 2")]
    [InlineData("-(var:coins * 2)", "-(var:coins * 2)")]
    [InlineData("--var:coins", "--var:coins")]
    [InlineData("-(1)", "-1")]
    [InlineData("1 + 2 * 3 > -var:coins and not false or @CanGo", "1 + 2 * 3 > -var:coins and not false or @CanGo")]
    [InlineData("(1 + 2) * (3 - 4)", "(1 + 2) * (3 - 4)")]
    [InlineData("2147483647 + (1 + -1)", "2147483647 + (1 + -1)")]
    public void Every_node_and_representative_grouping_round_trips_with_exact_text(string source, string expected)
    {
        var parsed = Parse(source);
        var formatted = ExpressionFormatter.Format(parsed);
        Assert.Equal(expected, formatted);
        Assert.Equal(parsed, Parse(formatted));
        if (parsed.Type == ExprType.Bool)
        {
            var condition = Compile(formatted, condition: true);
            Assert.True(condition.Success, string.Join("\n", condition.Diagnostics));
            Assert.Equal(parsed, condition.Story!.Scenes[0].Requires);
        }
    }

    [Theory]
    [InlineData("\"\\{literal\\}\"")]
    [InlineData("\"Nested: {\"\\{literal\\}\"}\"")]
    public void Talemark_two_formatting_round_trips_literal_braces(string source)
    {
        var parsed = Parse(source);
        var formatted = ExpressionFormatter.Format(parsed);
        Assert.Equal(source, formatted);
        Assert.Equal(formatted, ExpressionFormatter.Format(Parse(formatted)));
    }

    [Fact]
    public void Formats_long_left_deep_expressions_without_recursion()
    {
        Expr expression = new NumberLiteral(0);
        for (var index = 0; index < 10_000; index++)
            expression = new BinaryExpr(BinaryOp.Add, expression, new NumberLiteral(1));

        var formatted = ExpressionFormatter.Format(expression);

        Assert.Equal(10_001, formatted.Split(" + ").Length);
        Assert.StartsWith("0 + 1 + 1", formatted);
        Assert.EndsWith(" + 1", formatted);
    }

    public static IEnumerable<object[]> OperatorBoundaries()
    {
        string[] arithmetic = ["+", "-", "*", "/"];
        foreach (var parent in arithmetic)
        {
            foreach (var child in arithmetic)
            {
                yield return [$"(var:coins {child} 2) {parent} 3"];
                yield return [$"var:coins {parent} (2 {child} 3)"];
            }
        }

        foreach (var comparison in new[] { "==", "!=", "<", "<=", ">", ">=" })
        {
            yield return [$"var:coins + 1 {comparison} -player:dex * 2"];
            yield return [$"not var:coins {comparison} 2"];
        }

        foreach (var parent in new[] { "and", "or" })
        {
            foreach (var child in new[] { "and", "or" })
            {
                yield return [$"(true {child} false) {parent} @CanGo"];
                yield return [$"true {parent} (false {child} @CanGo)"];
            }
        }
    }

    [Theory]
    [MemberData(nameof(OperatorBoundaries))]
    public void All_operator_precedence_and_associativity_boundaries_preserve_structure(string source)
    {
        var parsed = Parse(source);
        Assert.Equal(parsed, Parse(ExpressionFormatter.Format(parsed)));
    }

    [Theory]
    [InlineData("1 + (2 + 3)", "1 + (2 + 3)")]
    [InlineData("1 * (2 * 3)", "1 * (2 * 3)")]
    [InlineData("1 - (2 - 3)", "1 - (2 - 3)")]
    [InlineData("1 / (2 / 3)", "1 / (2 / 3)")]
    [InlineData("(1 + 2) + 3", "1 + 2 + 3")]
    [InlineData("(1 * 2) * 3", "1 * 2 * 3")]
    [InlineData("1 * -2", "1 * -2")]
    [InlineData("-(-var:coins)", "--var:coins")]
    [InlineData("not (not (true == false))", "not not true == false")]
    public void Parentheses_are_only_emitted_where_required_to_preserve_structure(string source, string expected)
    {
        var parsed = Parse(source);
        Assert.Equal(expected, ExpressionFormatter.Format(parsed));
        Assert.Equal(parsed, Parse(expected));
    }

    [Fact]
    public void Node_coverage_matches_the_complete_builtin_expression_model()
    {
        string[] representatives =
        [
            "1", "true", "\"text\"", "friendly", "player:dex", "faction:river", "faction:river:standing",
            "faction:river:tier",
            "flag:ready", "var:coins", "var:weather", "player:name", "player:pronoun", "faction:river:name",
            "item:lantern", "item:lantern:color", "player has lantern", "player visited a", "scene:player:visits",
            "player:inventory:lantern:count", "@CanGo", "not true", "1 + 2",
        ];
        var covered = representatives.Select(source => Parse(source).GetType()).ToHashSet();
        covered.Add(Parse("\"{var:coins}\"").GetType());
        covered.Add(Parse("player:inventory:lantern").GetType());
        covered.Add(Parse("player:inventory:lantern:color").GetType());
        var itemVariable = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = Manifest,
            ["main.tale"] = """
                === a
                ~ var:tool = item:lantern
                {var:tool == lantern} {var:tool:color}
                {for gear in player:inventory}
                ~ var:captured = gear
                {/for}
                -> END
                """,
        }), Options);
        Assert.True(itemVariable.Success, string.Join("\n", itemVariable.Diagnostics));
        foreach (var substitution in CompilerTests.Templates(itemVariable.Story!.Scenes[0])
                     .OfType<ParagraphTemplate>().SelectMany(paragraph => paragraph.Inlines).OfType<SubstitutionTemplate>())
            covered.Add(substitution.Value.GetType());
        var loop = Assert.Single(itemVariable.Story!.Scenes[0].Steps.OfType<LoopStep>());
        var captured = Assert.IsType<SetTextVariable>(Assert.Single(Assert.IsType<EffectStep>(Assert.Single(loop.Body)).Effects));
        Assert.Equal("gear", ExpressionFormatter.Format(captured.Value));
        covered.Add(captured.Value.GetType());
        var pass = new LoopNumberRef("round");
        Assert.Equal("round", ExpressionFormatter.Format(pass));
        covered.Add(pass.GetType());
        covered.Add(ParseCondition("skill-check perception dc 12").GetType());
        var nodes = typeof(Expr).Assembly.GetTypes().Where(type => type.IsSubclassOf(typeof(Expr)) && !type.IsAbstract);
        Assert.Equal(nodes.OrderBy(type => type.Name), covered.OrderBy(type => type.Name));
    }

    [Theory]
    [InlineData(UnaryOp.Negate, 1)]
    [InlineData(UnaryOp.Negate, int.MinValue)]
    [InlineData(UnaryOp.Negate, int.MaxValue)]
    public void Constructed_numeric_negations_normalize_without_changing_meaning(UnaryOp op, int number)
    {
        var expression = new UnaryExpr(op, new NumberLiteral(number));
        var reparsed = Parse(ExpressionFormatter.Format(expression));
        Assert.IsType<NumberLiteral>(reparsed);
        var story = Compile("true").Story!;
        var context = EvaluationContext.For(GameState.CreateInitial(story.World, 1));
        Assert.Equal(ExpressionEvaluator.Evaluate(expression, context), ExpressionEvaluator.Evaluate(reparsed, context));
    }

    [Fact]
    public void Subtraction_grouping_preserves_the_exact_result()
    {
        var expression = Parse("2147483647 - (.5 - .5)");
        var flat = Parse("2147483647 - .5 - .5");
        var story = Compile("true").Story!;
        var context = EvaluationContext.For(GameState.CreateInitial(story.World, 1));
        Assert.Equal(ExactNumber.FromInteger(int.MaxValue),
            ExpressionEvaluator.EvaluateExactNumber(Parse(ExpressionFormatter.Format(expression)), context));
        Assert.Equal(ExactNumber.FromInteger(int.MaxValue - 1), ExpressionEvaluator.EvaluateExactNumber(flat, context));
    }

    [Fact]
    public void Formatting_is_culture_independent()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA");
            Assert.Equal("-2147483648", ExpressionFormatter.Format(new NumberLiteral(int.MinValue)));
            Assert.Equal("\"a\\\\b\"", ExpressionFormatter.Format(new TextLiteral("a\\b")));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void Host_built_quoted_text_round_trips_even_when_nested()
    {
        var expression = new BinaryExpr(BinaryOp.Equal, new TextVarRef(new("weather")), new TextLiteral("a\"b"));
        var formatted = ExpressionFormatter.Format(expression);
        Assert.Equal("""var:weather == "a\"b" """.TrimEnd(), formatted);
        Assert.Equal(expression, Parse(formatted));
    }

    [Fact]
    public void Resolved_item_operands_format_their_source_expression()
    {
        var operand = new TextVarRef(new("picked-item"));

        Assert.Equal("var:picked-item", ExpressionFormatter.Format(new ItemNameRef(operand)));
        Assert.Equal("player has var:picked-item", ExpressionFormatter.Format(new HasItem(EntityId.Player, operand)));
        Assert.Equal("player:inventory:var:picked-item:count",
            ExpressionFormatter.Format(new InventoryCountRef(EntityId.Player, operand)));
    }

    [Theory]
    [InlineData("\"\\\\n\"", "\\n")]
    [InlineData("\"\\\\u0041\"", "\\u0041")]
    [InlineData("\"\\\\\\\"\"", "\\\"")]
    [InlineData("\"\\\\\"", "\\")]
    [InlineData("\"\\\"\"", "\"")]
    public void Escapes_decode_exactly_once_and_format_canonically(string source, string value)
    {
        var literal = Assert.IsType<TextLiteral>(Parse(source));
        Assert.Equal(value, literal.Value);
        Assert.Equal(source, ExpressionFormatter.Format(literal));
    }

    [Fact]
    public void Invalid_inputs_do_not_produce_success_shaped_text()
    {
        Expr[] invalid =
        [
            new NamedPredicate("Can..Go"),
            new Visited(new("bad scene")),
            new StatRef(EntityId.Player, new("name")),
            new StatRef(new("faction"), new("dex")),
            new NameRef(EntityId.Player, (NamePart)99),
            new PronounRef(EntityId.Player, (PronounForm)99),
            new UnaryExpr((UnaryOp)99, new NumberLiteral(1)),
            new BinaryExpr((BinaryOp)99, new NumberLiteral(1), new NumberLiteral(2)),
            new UnaryExpr(UnaryOp.Not, new NumberLiteral(1)),
            new BinaryExpr(BinaryOp.Add, new BoolLiteral(true), new NumberLiteral(1)),
            new BinaryExpr(BinaryOp.Less, new TextLiteral("a"), new TextLiteral("b")),
            new BinaryExpr(BinaryOp.Equal, new NumberLiteral(1), new TextLiteral("1")),
        ];
        foreach (var expression in invalid)
        {
            Assert.Throws<ArgumentException>(() => ExpressionFormatter.Format(expression));
        }

        Assert.Throws<ArgumentNullException>(() => ExpressionFormatter.Format(null!));
        Assert.Throws<NotSupportedException>(() => ExpressionFormatter.Format(new ExtensionExpr()));
    }

    private sealed record ExtensionExpr : Expr
    {
        public override ExprType Type => ExprType.Bool;
    }
}
