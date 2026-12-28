using Talewright.Core.Identity;
using Talewright.Core.Rulesets;
using Talewright.Core.World;
using Talewright.Rules.Expressions;
using Talewright.Talemark.Analysis;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Diagnostics;
using Talewright.Talemark.Model;
using Talewright.Talemark.Parsing;

namespace Talewright.Talemark.Tests;

public sealed class LoopStepValidationTests
{
    [Fact]
    public void Validator_checks_loop_body_reachability_without_treating_its_divert_as_mandatory()
    {
        var source = new SourceRange(SourceLocation.None, SourceLocation.None);
        var steps = new LoopStep("loop", source, new InventoryLoopSource(EntityId.Player), null,
        [
            new DivertStep("divert", source, DivertTarget.End),
            new EffectStep("unreachable", source, []),
        ]);
        var scene = new SceneDefinition { Id = new SceneId("start"), Steps = [steps] };
        var world = new WorldDefinition(new RulesetBuilder("loop-validation").Build(),
            [], [], [], [], new Dictionary<VarId, int>());
        var manifest = new StoryManifest { Start = "start", World = world };
        var diagnostics = new DiagnosticBag();

        StoryValidator.Validate(manifest, [new(scene, SourceLocation.None) { EndLine = 1 }],
            diagnostics, CancellationToken.None);

        Assert.Contains(diagnostics.Items, diagnostic =>
            diagnostic.Code == CompilerDiagnosticCodes.UnreachableStep);
        Assert.DoesNotContain(diagnostics.Items, diagnostic =>
            diagnostic.Code == CompilerDiagnosticCodes.DeadEndScene);
        Assert.True(SceneSteps.CanContinue(steps));
    }
}
