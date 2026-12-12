using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public class GoalSplittingTests
{
    [Fact]
    public void Chain_selection_obeys_dependencies_and_number_order()
    {
        GoalPart Part(int number, string status, params int[] dependencies) =>
            new(number, "p" + number, "Part " + number, "Build", ["Engine.cs"], dependencies, "feat/p" + number, status);
        var assessment = new SizeAssessment("goal", "too-big", "", new(0, 0, 0, 0, []), "",
            [Part(4, "suggested", 9), Part(3, "suggested", 1, 2), Part(2, "suggested", 1), Part(1, "merged")]);
        Assert.Equal(2, GoalSplitting.NextReadyPart(assessment)!.Number);
        Assert.False(GoalSplitting.AllPartsMerged(assessment));
        var advanced = assessment with { Parts = assessment.Parts.Select(p => p.Number == 2 ? p with { Status = "merged" } : p).ToArray() };
        Assert.Equal(3, GoalSplitting.NextReadyPart(advanced)!.Number);
        var merged = assessment with { Parts = assessment.Parts.Select(p => p with { Status = "merged" }).ToArray() };
        Assert.Null(GoalSplitting.NextReadyPart(merged));
        Assert.True(GoalSplitting.AllPartsMerged(merged));
        Assert.False(GoalSplitting.AllPartsMerged(assessment with { Parts = [] }));
        Assert.Null(GoalSplitting.NextReadyPart(assessment with { Parts = [Part(2, "building"), Part(3, "suggested", 1)] }));
        Assert.Equal("Part 1 of 4 was merged: Planwharf started part 2, Part 2.",
            GoalSplitting.PartMergedStartedMessage(1, 4, assessment.Parts[2]));
        Assert.Equal("All 4 parts were merged: the original goal is complete.", GoalSplitting.AllPartsMergedMessage(4));
    }

    [Fact]
    public void Diamond_dag_and_non_merged_statuses_gate_next_part_and_completion()
    {
        GoalPart Part(int number, string status, params int[] dependencies) =>
            new(number, "p" + number, "Part " + number, "Build", ["Engine.cs"], dependencies, "feat/p" + number, status);
        var diamond = new SizeAssessment("goal", "too-big", "", new(0, 0, 0, 0, []), "",
            [Part(1, "merged"), Part(2, "suggested", 1), Part(3, "suggested", 1), Part(4, "suggested", 2, 3)]);
        Assert.Equal(2, GoalSplitting.NextReadyPart(diamond)!.Number);
        var twoBuilt = diamond with { Parts = [Part(1, "merged"), Part(2, "built", 1), Part(3, "suggested", 1), Part(4, "suggested", 2, 3)] };
        Assert.Equal(3, GoalSplitting.NextReadyPart(twoBuilt)!.Number);
        var twoMergedThreeMerged = diamond with { Parts = [Part(1, "merged"), Part(2, "merged", 1), Part(3, "merged", 1), Part(4, "suggested", 2, 3)] };
        Assert.Equal(4, GoalSplitting.NextReadyPart(twoMergedThreeMerged)!.Number);
        var blockedByDropped = diamond with { Parts = [Part(1, "merged"), Part(2, "dropped", 1), Part(3, "merged", 1), Part(4, "suggested", 2, 3)] };
        Assert.Null(GoalSplitting.NextReadyPart(blockedByDropped));
        Assert.False(GoalSplitting.AllPartsMerged(blockedByDropped));
    }

    [Fact]
    public void Part_goal_identity_is_independent_of_lifecycle_and_commit()
    {
        var suggested = new GoalPart(1, "g-123456789abc-p1", "Engine", "Build engine", ["Engine.cs"], [], "feat/part-1");
        var built = suggested with { Status = "built", Commit = "abcdef0123456789" };
        Assert.Equal("Engine: Build engine", GoalSplitting.PartGoal(suggested));
        Assert.Equal(GoalSplitting.GoalId(GoalSplitting.PartGoal(suggested)), GoalSplitting.GoalId(GoalSplitting.PartGoal(built)));
        Assert.Equal("", suggested.Commit);
    }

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

    [Fact]
    public void Edge_cases_for_identities_case_counting_and_validation_hold()
    {
        Assert.Equal("", GoalSplitting.GoalId(null));
        var id = GoalSplitting.GoalId("Ship goal");
        Assert.True(GoalSplitting.ValidBranch("feat/goal-1"));
        foreach (var invalid in new[] { "feat/.", "-feat", "feat/..", "feat//a", "feat/", "a.lock", "a b", new string('a', 121) })
        {
            Assert.False(GoalSplitting.ValidBranch(invalid));
            Assert.Equal($"planwharf/{id}-part-2", GoalSplitting.PartBranch(invalid, id, 2));
        }

        Assert.Equal(2, GoalSplitting.CountCases("# Acceptance\r\n1. one\r\n    2. indented code\r\n   3) two\r\n## Summary\r\n4. ignored"));

        var fitsWithParts = GoalSplitting.ParseAssessment(Reply("fits", null, 1), Context());
        Assert.True(fitsWithParts.Ok);
        Assert.Empty(fitsWithParts.Assessment!.Parts);

        var measuredContext = new AssessContext(id, "feat/goal", "2026-12-11T12:00:00.000Z", new SizeEvidence(0, 0, 0, 15, ["docs/spec.md"]));
        var threeParts = """
            {"verdict":"too-big","why":"Three standalone PRs.","areas":1,"files":1,"steps":1,"cases":0,"parts":[
            {"title":"Core","detail":"Core.","files":["native/foo..bar.cs"],"dependsOn":[]},
            {"title":"API","detail":"API.","files":["native/api.cs"],"dependsOn":[0]},
            {"title":"UI","detail":"UI.","files":["native/ui.cs"],"dependsOn":[0,1]}]}
            """;
        var parsedThree = GoalSplitting.ParseAssessment(threeParts, measuredContext);
        Assert.True(parsedThree.Ok, parsedThree.Problem);
        Assert.Equal(3, parsedThree.Assessment!.Parts.Count);
        Assert.Equal(15, parsedThree.Assessment.Evidence.Cases);
        Assert.Equal([1, 2], parsedThree.Assessment.Parts[2].DependsOn);

        static JsonObject Base() => JsonNode.Parse(Reply())!.AsObject();
        var emptyTitle = Base(); emptyTitle["parts"]![0]!["title"] = "   ";
        var caseDupTitle = Base(); caseDupTitle["parts"]![1]!["title"] = "engine";
        var emptyFiles = Base(); emptyFiles["parts"]![0]!["files"] = new JsonArray();
        var newlineFile = Base(); newlineFile["parts"]![0]!["files"]![0] = "native/a.cs\nb.cs";
        var laterDep = Base(); laterDep["parts"]![1]!["dependsOn"] = new JsonArray(2);
        foreach (var bad in new[] { emptyTitle, caseDupTitle, emptyFiles, newlineFile, laterDep })
        {
            var res = GoalSplitting.ParseAssessment(bad.ToJsonString(), Context());
            Assert.False(res.Ok, bad.ToJsonString());
            Assert.NotEmpty(res.Problem);
        }
    }
}
