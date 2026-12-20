using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Parsing;

namespace Talewright.Talemark.Tests;

public sealed class TaleDeclarationsTests
{
    [Fact]
    public void Effects_are_collected_in_source_order_from_every_line_the_binder_binds()
    {
        var syntax = TaleSyntaxParser.Parse("""
            === first
            ~ set flag:line
            * [Go] { set flag:choice } { set flag:duplicate } -> second
            * [Drop] { set flag:dropped } next
            * [Climb] skill-check athletics dc 5
              success: { set flag:won } -> END
              failure: -> END
            Prose ends the check.
            success: { set flag:stray }
            === second
            ::: skill-check dex dc 5
            success: -> END
            failure: { var:misses += 1 }
            :::
            -> END
            """);
        var scenes = new List<(string, SourceLocation)>();
        var effects = new List<(string, SourceLocation)>();

        TaleDeclarations.Collect("main.tale", syntax, declaration =>
                scenes.Add((declaration.Id.ToString(), declaration.Location)),
            (text, at) => effects.Add((text.Trim(), at)));

        Assert.Equal([("first", new SourceLocation("main.tale", 1, 1)), ("second", new SourceLocation("main.tale", 10, 1))],
            scenes);
        Assert.Equal(
        [
            ("set flag:line", new SourceLocation("main.tale", 2, 3)),
            ("set flag:choice", new SourceLocation("main.tale", 3, 9)),
            ("set flag:duplicate", new SourceLocation("main.tale", 3, 29)),
            ("set flag:dropped", new SourceLocation("main.tale", 4, 11)),
            ("set flag:won", new SourceLocation("main.tale", 6, 13)),
            ("var:misses += 1", new SourceLocation("main.tale", 13, 11)),
        ], effects);
    }

    [Fact]
    public void Suppressed_lines_declare_nothing()
    {
        var nested = string.Concat(Enumerable.Repeat("{if true}\n", TaleSyntaxParser.MaximumBlockConditionDepth + 1));
        var syntax = TaleSyntaxParser.Parse($"=== first\n{nested}~ set flag:hidden\n* [Go] {{ set flag:hidden }} -> END\n");
        var effects = new List<string>();

        TaleDeclarations.Collect("main.tale", syntax, _ => { }, (text, _) => effects.Add(text));

        Assert.Empty(effects);
    }

    [Fact]
    public void Scene_only_collection_skips_effects()
    {
        var syntax = TaleSyntaxParser.Parse("=== first\n~ set flag:x\n=== second\n-> END");
        var scenes = new List<string>();

        TaleDeclarations.Collect("main.tale", syntax, declaration => scenes.Add(declaration.Id.ToString()), null);

        Assert.Equal(["first", "second"], scenes);
    }

    [Fact]
    public void Choice_effect_metadata_declares_its_flags_and_variables()
    {
        var syntax = TaleSyntaxParser.Parse("""
            === offered
            @choice-effect var:leads += var:later; set flag:questioned
            -> END
            """);
        var effects = new List<(string, SourceLocation)>();

        TaleDeclarations.Collect("main.tale", syntax, _ => { }, (text, at) => effects.Add((text, at)));

        Assert.Equal([("var:leads += var:later; set flag:questioned",
            new SourceLocation("main.tale", 2, 16))], effects);
    }

    [Fact]
    public void Collection_exposes_each_header_syntax_including_duplicate_names()
    {
        var syntax = TaleSyntaxParser.Parse("""
              === shared
              @tags first
              === shared
              @tags second
            """);
        var declarations = new List<TaleDeclaration>();

        TaleDeclarations.Collect("main.tale", syntax, declarations.Add, null);

        Assert.Equal(2, declarations.Count);
        Assert.Same(syntax.Scenes[0], declarations[0].Syntax);
        Assert.Same(syntax.Scenes[1], declarations[1].Syntax);
        Assert.Equal(new SourceLocation("main.tale", 1, 3), declarations[0].Location);
        Assert.Equal(new SourceLocation("main.tale", 3, 3), declarations[1].Location);
    }
}
