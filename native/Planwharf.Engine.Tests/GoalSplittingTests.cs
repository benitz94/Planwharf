using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public class GoalSplittingTests
{
    static AssessContext Context(string branch = "feat/goal") =>
        new(GoalSplitting.GoalId("Ship goal"), branch, "2026-12-11T12:00:00.000Z", new SizeEvidence(0, 0, 0, 4, ["docs/work.md"]));

    static string Reply(string verdict = "too-big", string? parts = null, int files = 20) =>
        $$"""{"verdict":"{{verdict}}","why":"Work spans the engine and card.","areas":3,"files":{{files}},"steps":2,"cases":1,"parts":{{parts ?? "[{\"title\":\"Engine\",\"detail\":\"Build the engine.\",\"files\":[\"native\\\\Engine.cs\"],\"dependsOn\":[]},{\"title\":\"Card\",\"detail\":\"Build the card.\",\"files\":[\"native/Card.cs\"],\"dependsOn\":[0]}]"}}}""";

    [Fact]
    public void Goal_identity_normalizes_white_space_and_branch_fallback_is_bounded()
    {
        var id = GoalSplitting.GoalId(" Ship\r\n  goal ");
        Assert.Equal(GoalSplitting.GoalId("Ship goal"), id);
        Assert.Matches("^g-[0-9a-f]{12}$", id);
        Assert.NotEqual(id, GoalSplitting.GoalId("Another goal"));
        Assert.Equal("", GoalSplitting.GoalId(" \r\n "));
        Assert.Equal("feat/goal-part-2", GoalSplitting.PartBranch("feat/goal", id, 2));
        foreach (var invalid in new[] { "feat/..", "feat//goal", "feat/", "feat/a.lock", "a b", new string('a', 115) })
            Assert.Equal($"planwharf/{id}-part-2", GoalSplitting.PartBranch(invalid, id, 2));
    }

    [Fact]
    public void Measured_cases_only_come_from_acceptance_headings()
    {
        var docs = new JsonArray
        {
            new JsonObject { ["path"] = "docs/one.md", ["text"] = "# Check\r\n1. yes\r\n## Other\r\n2. no\r\n## Tests\r\n3) yes" },
            new JsonObject { ["path"] = "docs/two.md", ["text"] = "# Acceptance cases\n1. yes" }
        };
        var measured = GoalSplitting.Measure(docs);
        Assert.Equal(3, measured.Cases);
        Assert.Equal(["docs/one.md", "docs/two.md"], measured.Documents);
        Assert.Equal(0, measured.Areas);
    }

    [Fact]
    public void Fits_uses_bounded_evidence_and_no_parts()
    {
        var result = GoalSplitting.ParseAssessment(Reply("fits", "[]", 2), Context());
        Assert.True(result.Ok, result.Problem);
        Assert.Empty(result.Assessment!.Parts);
        Assert.Equal(4, result.Assessment.Evidence.Cases);
        Assert.Equal(["docs/work.md"], result.Assessment.Evidence.Documents);
    }

    [Fact]
    public void Oversized_parts_have_stable_id_branch_scope_and_one_based_dependencies()
    {
        var result = GoalSplitting.ParseAssessment(Reply(), Context());
        Assert.True(result.Ok, result.Problem);
        var parts = result.Assessment!.Parts;
        Assert.Equal(2, parts.Count);
        Assert.Equal(Context().GoalId + "-p1", parts[0].Id);
        Assert.Equal("feat/goal-part-1", parts[0].Branch);
        Assert.Equal("native/Engine.cs", parts[0].Scope[0]);
        Assert.Equal([1], parts[1].DependsOn);
        Assert.Equal("suggested", parts[1].Status);
        Assert.Equal(Context().NowIso, result.Assessment.AssessedAt);
    }

    [Fact]
    public void Malformed_or_unbounded_answers_are_never_success()
    {
        var good = Reply();
        foreach (var bad in new[]
        {
            "no JSON", "{broken", good.Replace("too-big", "maybe"), good.Replace("\"files\":20", "\"files\":-1"),
            good.Replace("\"files\":20", "\"files\":10001"), good.Replace("\"files\":20", "\"files\":0").Replace("\"areas\":3", "\"areas\":0"),
            good.Replace("native/Card.cs", "../Card.cs"), good.Replace("native/Card.cs", "/etc/passwd"),
            good.Replace("\"dependsOn\":[0]", "\"dependsOn\":[1]"), good.Replace("\"title\":\"Card\"", "\"title\":\"Engine\"")
        })
        {
            var result = GoalSplitting.ParseAssessment(bad, Context());
            Assert.False(result.Ok, bad);
            Assert.NotEmpty(result.Problem);
        }
    }

    [Fact]
    public void Invalid_part_counts_paths_and_dependencies_are_rejected()
    {
        static JsonObject Base() => JsonNode.Parse(Reply())!.AsObject();
        var invalid = new List<JsonObject>();
        var one = Base();
        one["parts"]!.AsArray().RemoveAt(1);
        invalid.Add(one);
        var seven = Base();
        for (var n = 3; n <= 7; n++) seven["parts"]!.AsArray().Add(new JsonObject
        {
            ["title"] = "Part " + n, ["detail"] = "More work", ["files"] = new JsonArray("native/More.cs"), ["dependsOn"] = new JsonArray()
        });
        invalid.Add(seven);
        foreach (var path in new[] { "C:\\work\\file.cs", "\\\\server\\file.cs", "native/../file.cs", "native/\0file.cs" })
        {
            var value = Base();
            value["parts"]![1]!["files"]![0] = path;
            invalid.Add(value);
        }
        var tooManyFiles = Base();
        tooManyFiles["parts"]![1]!["files"] = new JsonArray(Enumerable.Range(0, GoalSplitting.MaxScope + 1)
            .Select(n => (JsonNode?)JsonValue.Create($"native/File{n}.cs")).ToArray());
        invalid.Add(tooManyFiles);
        var firstDepends = Base();
        firstDepends["parts"]![0]!["dependsOn"] = new JsonArray(0);
        invalid.Add(firstDepends);
        var duplicate = Base();
        duplicate["parts"]![1]!["dependsOn"] = new JsonArray(0, 0);
        invalid.Add(duplicate);
        var nonInteger = Base();
        nonInteger["parts"]![1]!["dependsOn"] = new JsonArray("zero");
        invalid.Add(nonInteger);
        var missingCount = Base();
        missingCount.Remove("files");
        invalid.Add(missingCount);
        foreach (var value in invalid)
        {
            var result = GoalSplitting.ParseAssessment(value.ToJsonString(), Context());
            Assert.False(result.Ok, value.ToJsonString());
            Assert.NotEmpty(result.Problem);
        }
    }

    [Fact]
    public void Long_reasons_are_clipped_but_long_titles_are_rejected()
    {
        var reply = JsonNode.Parse(Reply())!.AsObject();
        reply["why"] = new string('w', GoalSplitting.MaxWhy + 10);
        reply["parts"]![0]!["detail"] = new string('d', GoalSplitting.MaxDetail + 10);
        var result = GoalSplitting.ParseAssessment(reply.ToJsonString(), Context());
        Assert.True(result.Ok, result.Problem);
        Assert.Equal(GoalSplitting.MaxWhy, result.Assessment!.Why.Length);
        Assert.Equal(GoalSplitting.MaxDetail, result.Assessment.Parts[0].Detail.Length);
        reply["parts"]![0]!["title"] = new string('t', GoalSplitting.MaxTitle + 1);
        Assert.False(GoalSplitting.ParseAssessment(reply.ToJsonString(), Context()).Ok);
    }

    [Fact]
    public void Prompt_and_owner_message_show_evidence_and_the_saved_state()
    {
        var context = Context();
        var prompt = GoalSplitting.AssessPrompt(new("Project", "Ship goal", ["native/Engine.cs"],
            new JsonArray { new JsonObject { ["path"] = "docs/work.md", ["text"] = "# Check" } }, ["Build engine"], context.Measured));
        Assert.Contains("Ship goal", prompt);
        Assert.Contains("docs/work.md", prompt);
        Assert.Contains("Build engine", prompt);
        Assert.Contains("Measured cases: 4", prompt);
        var assessment = GoalSplitting.ParseAssessment(Reply(), context).Assessment!;
        var saved = GoalSplitting.OwnerMessage(assessment, true);
        Assert.Contains("Nothing was started", saved);
        Assert.Contains("feat/goal-part-1", saved);
        Assert.Contains("saved in .planwharf/plan.md", saved);
        Assert.Contains("could not be saved", GoalSplitting.OwnerMessage(assessment, false));
        Assert.True(saved.Length <= 1900);
    }

    [Fact]
    public void Owner_message_keeps_all_six_part_labels_within_the_limit()
    {
        var context = Context();
        var parts = Enumerable.Range(1, GoalSplitting.MaxParts).Select(number => new GoalPart(number,
            $"{context.GoalId}-p{number}", $"Part {number} " + new string('t', 80), new string('d', GoalSplitting.MaxDetail),
            ["native/Engine.cs"], number == 1 ? [] : [number - 1], "feat/" + new string('b', 105) + number)).ToArray();
        var assessment = new SizeAssessment(context.GoalId, GoalSplitting.TooBig, "Several areas", context.Measured, context.NowIso, parts);
        var message = GoalSplitting.OwnerMessage(assessment, true);
        Assert.True(message.Length <= 1900);
        foreach (var part in parts) Assert.Contains($"{part.Number}. {part.Title} (branch {part.Branch})", message);
    }
}
