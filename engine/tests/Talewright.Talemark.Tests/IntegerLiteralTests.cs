using Talewright.Core;
using Talewright.Core.State;
using Talewright.Narrative.Rendering;
using Talewright.Rules.Effects;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Model;

namespace Talewright.Talemark.Tests;

public class IntegerLiteralTests
{
    private static CompilationResult Compile(string source) =>
        StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            ["story.talewright.yaml"] = """
                game: { id: integers, title: Integers, start: a }
                characters:
                  player: { first-name: Tester }
                vars: { count: 0 }
                """,
            ["main.tale"] = source,
        }));

    [Theory]
    [InlineData("-2147483648", int.MinValue)]
    [InlineData("2147483647", int.MaxValue)]
    [InlineData("0", 0)]
    [InlineData("-0", 0)]
    [InlineData("-(2147483648)", int.MinValue)]
    [InlineData("-((2147483648))", int.MinValue)]
    [InlineData("(-2147483648)", int.MinValue)]
    [InlineData("--2147483648", 2147483648L)]
    [InlineData("-(-2147483648)", 2147483648L)]
    [InlineData("---2147483648", -2147483648L)]
    [InlineData("-2147483648 + 1", int.MinValue + 1)]
    [InlineData("2147483648", 2147483648L)]
    [InlineData("-2147483649", -2147483649L)]
    [InlineData("-(2147483648 + 0)", -2147483648L)]
    public void Literals_work_in_assignments_comparisons_and_substitutions(string source, long expected)
    {
        var result = Compile($"=== a\n@requires {source} == var:count\n~ var:count = {source}\n{{{source}}}\n-> END");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var story = result.Story!;
        var scene = story.Scenes[0];
        var log = new EventLog(story.World, 1);
        foreach (var batch in scene.Steps.OfType<EffectStep>())
        {
            EffectExecutor.ExecuteAll(batch.Effects, log, story.Predicates);
        }

        var expectedNumber = ExactNumber.Parse(expected.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(expectedNumber, log.State.GetExactVariable(new("count")));
        Assert.True(ExpressionEvaluator.IsTrue(scene.Requires!, EvaluationContext.For(log.State)));
        Assert.Equal(expected.ToString(System.Globalization.CultureInfo.InvariantCulture),
            new TemplateRenderer().Render(CompilerTests.Templates(scene), log.State).ToPlainText());
        var amount = Assert.IsType<ChangeVariable>(Assert.Single(Assert.Single(scene.Steps.OfType<EffectStep>()).Effects)).Amount;
        if (!source.Contains(" + ", StringComparison.Ordinal))
        {
            Assert.Equal(new NumberLiteral(expectedNumber), amount);
        }
    }

    [Theory]
    [InlineData("999999999999999999999999999999999999999")]
    [InlineData("-999999999999999999999999999999999999999")]
    public void Arbitrary_precision_magnitudes_are_not_limited_to_int32(string source)
    {
        var result = Compile($"=== a\n~ var:count = {source}\n-> END");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var effect = Assert.IsType<ChangeVariable>(Assert.Single(
            Assert.Single(result.Story!.Scenes[0].Steps.OfType<EffectStep>()).Effects));
        Assert.Equal(source, Assert.IsType<NumberLiteral>(effect.Amount).Value.ToCanonicalString());
    }

    [Theory]
    [InlineData("-")]
    [InlineData("-(")]
    [InlineData("-(2147483648")]
    [InlineData("-2147483648)")]
    public void Malformed_negation_reports_diagnostics(string source)
    {
        var result = Compile($"=== a\n~ var:count = {source}\n-> END");
        Assert.False(result.Success);
        Assert.Contains(result.Errors, diagnostic => diagnostic.Location.Line == 2);
    }
}
