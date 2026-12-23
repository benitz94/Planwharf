using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public class SavedOutcomesTests
{
    [Fact]
    public void Saved_outcomes_are_kept_until_the_file_changes_and_a_caller_cannot_change_them()
    {
        var dir = Path.Combine(Path.GetTempPath(), "planwharf-kept-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Empty(StepOutcomes.ReadStepOutcomes(dir));
            StepOutcomes.AppendStepOutcome(dir, new JsonObject { ["model"] = "a", ["accepted"] = true });
            StepOutcomes.ReadStepOutcomes(dir)[0]["model"] = "changed";
            Assert.Equal("a", StepOutcomes.ReadStepOutcomes(dir)[0]["model"]!.GetValue<string>());
            StepOutcomes.AppendStepOutcome(dir, new JsonObject { ["model"] = "a", ["accepted"] = true });
            Assert.Equal(2, StepOutcomes.ReadStepOutcomes(dir).Count);
            Assert.Equal(2, Assert.Single(StepOutcomes.SavedSummary(dir))["steps"]!.GetValue<int>());
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
