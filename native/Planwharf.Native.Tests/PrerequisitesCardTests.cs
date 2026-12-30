using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

// Job 75a part 3: the missing-tools block in the native window, its Copy and its Check again.
public sealed class PrerequisitesCardTests
{
    sealed class CaptureConnection : IEngineConnection
    {
        public List<(string Method, string Path, string? Body)> Calls { get; } = [];
        public Func<string, string, string?, Task<EngineReply>>? Responder { get; set; }
        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;
        public async Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
        {
            lock (Calls) Calls.Add((method, path, jsonBody));
            return Responder is null ? new EngineReply(200, "{}") : await Responder(method, path, jsonBody);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    static JsonObject Block(string language = "en")
    {
        var tool = new PrerequisiteToolReport("dotnet", PrerequisiteProbeStatus.Missing, ["App/App.csproj"], "net10.0", null, "executable-missing",
            new PrerequisiteInstallGuidance("sudo apt install dotnet-sdk-10.0", "https://dotnet.microsoft.com/download/dotnet", "install-then-check-again"));
        var unknown = new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, "web/package.json", "invalid_json");
        return ProjectPrerequisites.ToJson(new ProjectPrerequisiteReport(null, ProjectPrerequisiteState.Blocked, [tool], [unknown], "linux", "t"), language);
    }

    [Fact]
    public void View_reads_the_block_and_ignores_a_ready_or_empty_check()
    {
        var view = ProjectViews.Prerequisites(new JsonObject { ["prerequisites"] = Block() })!;
        Assert.Equal("blocked", view.State);
        var problem = Assert.Single(view.Problems);
        Assert.Equal("dotnet", problem.Tool);
        Assert.Equal("sudo apt install dotnet-sdk-10.0", problem.InstallCommand);
        Assert.Contains("dotnet is missing (needed by App/App.csproj).", problem.Text);
        Assert.Contains(view.Issues, text => text.Contains("web/package.json", StringComparison.Ordinal));
        Assert.Null(ProjectViews.Prerequisites(new JsonObject()));
        Assert.Null(ProjectViews.Prerequisites(new JsonObject { ["prerequisites"] = new JsonObject { ["ready"] = true } }));
        Assert.Null(ProjectViews.Prerequisites(new JsonObject { ["prerequisites"] = new JsonObject { ["state"] = "blocked" } }));
    }

    [Fact]
    public void Project_view_keeps_the_pending_approval_beside_the_block()
    {
        var state = SampleState.Working();
        var row = state["projects"]![0]!.AsObject();
        state["autonomy"]!["weather"]!["enabled"] = false;
        row["status"] = "needs_approval";
        row["megaTask"]!["status"] = "READY_FOR_APPROVAL";
        row["prerequisites"] = Block();
        var view = ProjectViews.Project(state, Text(row["id"]))!;
        Assert.NotNull(view.Prerequisites);
        Assert.Equal(CrewAction.Approve, view.Action);
    }

    // Owner's Nakama, 31 December 2026: Approve was refused every time with "Start the goal again", and no button did it.
    [AvaloniaFact]
    public async Task A_proposal_held_by_a_split_goal_offers_a_button_that_starts_the_goal_again()
    {
        var state = SampleState.Working();
        var row = state["projects"]![0]!.AsObject();
        state["autonomy"]!["weather"]!["enabled"] = false;
        row["status"] = "needs_approval";
        row["megaTask"]!["status"] = "READY_FOR_APPROVAL";
        row["megaTaskId"] = Text(row["megaTask"]!["id"]);
        row["goalSplit"] = new JsonObject { ["heldMegaTaskId"] = "MT-another" };
        Assert.Equal(CrewAction.Approve, ProjectViews.Project(state, "weather")!.Action);
        row["goalSplit"]!["heldMegaTaskId"] = Text(row["megaTaskId"]);
        Assert.Equal(CrewAction.StartAgain, ProjectViews.Project(state, "weather")!.Action);

        var connection = new CaptureConnection { Responder = (_, path, _) => Task.FromResult(new EngineReply(200, path == "/api/plan" ? """{"version":"v7"}""" : state.ToJsonString())) };
        var window = new Planwharf.Native.MainWindow("test") { Width = 1920, Height = 1080 };
        try
        {
            window.Show();
            window.Connect(new PlanwharfApi(connection));
            window.Show(state);
            window.UpdateLayout();
            var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.IsVisible
                && b.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Start the goal again"));
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("Press Approve and start", StringComparison.Ordinal) == true);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && !button.IsEnabled) { await Task.Delay(20); window.UpdateLayout(); }
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            while (DateTime.UtcNow < deadline && !connection.Calls.ToArray().Any(call => call.Path == "/api/orchestrator/start"))
            {
                if (window.OwnedWindows.OfType<Planwharf.Native.ConfirmDialog>().FirstOrDefault() is { } ask)
                    ask.GetVisualDescendants().OfType<Button>().Last().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(20);
            }
            var call = Assert.Single(connection.Calls.ToArray(), call => call.Path == "/api/orchestrator/start");
            var body = JsonNode.Parse(call.Body!)!;
            Assert.Equal("weather", Text(body["projectId"]));
            Assert.Equal("v7", Text(body["version"]));
            Assert.True(body["again"]!.GetValue<bool>());
            Assert.DoesNotContain(connection.Calls.ToArray(), call => call.Path == "/api/orchestrator/approve");
        }
        finally { window.Close(); }
    }

    [Fact]
    public void Unknown_check_is_a_block_of_its_own_and_not_called_missing()
    {
        var tool = new PrerequisiteToolReport("bun", PrerequisiteProbeStatus.Unknown, ["package.json"], null, null, "unsupported-tool",
            new PrerequisiteInstallGuidance("", "", "check-yourself"));
        var block = ProjectPrerequisites.ToJson(new ProjectPrerequisiteReport(null, ProjectPrerequisiteState.Unknown, [tool], [], "linux", "t"));
        var view = ProjectViews.Prerequisites(new JsonObject { ["prerequisites"] = block })!;
        Assert.True(view.Unknown);
        var problem = Assert.Single(view.Problems);
        Assert.Equal("", problem.InstallCommand);
        Assert.Contains("cannot check it", problem.Text);
    }

    [Fact]
    public async Task Facade_posts_only_the_project_to_check_again()
    {
        var connection = new CaptureConnection();
        await new PlanwharfApi(connection).CheckPrerequisitesAsync("alpha");
        var (method, path, body) = Assert.Single(connection.Calls);
        Assert.Equal("POST", method);
        Assert.Equal("/api/orchestrator/prerequisites/check", path);
        var json = JsonNode.Parse(body!)!.AsObject();
        Assert.Equal("alpha", Text(json["projectId"]));
        Assert.Single(json);
    }

    [Fact]
    public void Block_texts_are_localized()
    {
        foreach (var key in new[] { "Project tools missing", "Project tools not confirmed", "Install command for this system:", "Download: {0}", "Copy", "Check again",
            "Planwharf cannot start work in this project until these tools are ready:",
            "Install them yourself, then press Check again. Planwharf never runs an install command.",
            "Nothing was started. Your proposal and approval are kept." })
        {
            Assert.Equal(key, Strings.T(key));
            Assert.NotEqual(key, Strings.T(key, "it"));
        }
        Assert.Contains("Manca dotnet", Text(Block("it")["problems"]![0]!["text"]));
    }

    [AvaloniaFact]
    public async Task Card_shows_command_copy_and_check_again_which_only_checks()
    {
        var state = SampleState.Working();
        state["providers"] = new JsonArray();
        var row = state["projects"]![0]!.AsObject();
        var projectId = Text(row["id"]);
        row["prerequisites"] = Block();
        var cleared = (JsonObject)state.DeepClone();
        cleared["projects"]![0]!.AsObject().Remove("prerequisites");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkedAgain = false;
        var connection = new CaptureConnection
        {
            Responder = async (method, path, _) =>
            {
                if (path == "/api/orchestrator/prerequisites/check")
                {
                    await gate.Task;
                    checkedAgain = true;
                    return new EngineReply(200, new JsonObject { ["ok"] = true, ["ready"] = true, ["snapshot"] = cleared.DeepClone() }.ToJsonString());
                }
                return new EngineReply(200, (checkedAgain ? cleared : state).ToJsonString());
            }
        };
        var window = new Planwharf.Native.MainWindow("test");
        try
        {
            window.Show();
            window.Show(state);
            window.Connect(new PlanwharfApi(connection));
            window.UpdateLayout();
            var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
            Assert.Contains(texts, text => text == "Project tools missing");
            Assert.Contains(texts, text => text.Contains("dotnet is missing", StringComparison.Ordinal));
            Assert.Contains(texts, text => text == "sudo apt install dotnet-sdk-10.0");
            Assert.Contains(texts, text => text.Contains("web/package.json", StringComparison.Ordinal));
            var copy = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, "sudo apt install dotnet-sdk-10.0"));
            Assert.Equal("Copy sudo apt install dotnet-sdk-10.0", Avalonia.Automation.AutomationProperties.GetName(copy));

            Button? Again() => window.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Check again");
            Again()!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.False(Again()!.IsEnabled);
            Again()!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            gate.SetResult();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && Again() is not null) { await Task.Delay(20); window.UpdateLayout(); }
            Assert.Null(Again());
            lock (connection.Calls)
            {
                Assert.Single(connection.Calls, call => call.Path == "/api/orchestrator/prerequisites/check");
                // Check again never approves, starts or resumes work.
                Assert.DoesNotContain(connection.Calls, call => call.Path is "/api/orchestrator/approve" or "/api/orchestrator/start" or "/api/orchestrator/resume");
            }
        }
        finally { window.Close(); }
    }

    [Fact]
    public void Signature_changes_when_problem_text_or_download_url_changes()
    {
        var first = new PrerequisitesView("blocked", "msg", [new("dotnet", "missing", "dotnet is missing (needed by A.csproj).", "", "https://a")], []);
        var textChanged = new PrerequisitesView("blocked", "msg", [new("dotnet", "missing", "dotnet is missing (needed by B.csproj).", "", "https://a")], []);
        var urlChanged = new PrerequisitesView("blocked", "msg", [new("dotnet", "missing", "dotnet is missing (needed by A.csproj).", "", "https://b")], []);
        Assert.NotEqual(first.Signature, textChanged.Signature);
        Assert.NotEqual(first.Signature, urlChanged.Signature);
    }

    [AvaloniaFact]
    public async Task Unknown_card_shows_download_url_and_check_again_error_reenables_button()
    {
        var state = SampleState.Working();
        state["providers"] = new JsonArray();
        var row = state["projects"]![0]!.AsObject();
        var tool = new PrerequisiteToolReport("go", PrerequisiteProbeStatus.Unknown, ["go.mod"], "1.22", null, "probe-failed",
            new PrerequisiteInstallGuidance(null, "https://go.dev/dl/", "vendor-download-required"));
        row["prerequisites"] = ProjectPrerequisites.ToJson(new ProjectPrerequisiteReport(null, ProjectPrerequisiteState.Unknown, [tool], [], "linux", "t"));
        var connection = new CaptureConnection
        {
            Responder = (_, path, _) => path == "/api/orchestrator/prerequisites/check"
                ? Task.FromResult(new EngineReply(500, """{"error":"Check failed"}"""))
                : Task.FromResult(new EngineReply(200, state.ToJsonString()))
        };
        var window = new Planwharf.Native.MainWindow("test");
        try
        {
            window.Show();
            window.Show(state);
            window.Connect(new PlanwharfApi(connection));
            window.UpdateLayout();
            var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
            Assert.Contains(texts, text => text == "Project tools not confirmed");
            Assert.Contains(texts, text => text == "Download: https://go.dev/dl/");
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
                b => (Avalonia.Automation.AutomationProperties.GetName(b) ?? "").StartsWith("Copy ", StringComparison.Ordinal));

            Button? Again() => window.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Check again");
            Again()!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && (Again()?.IsEnabled != true
                || !window.GetVisualDescendants().OfType<TextBlock>().Any(b => (b.Text ?? "").Contains("Check failed", StringComparison.Ordinal))))
            {
                await Task.Delay(20);
                window.UpdateLayout();
            }
            Assert.True(Again()!.IsEnabled);
            texts = window.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
            Assert.Contains(texts, text => text.Contains("Check failed", StringComparison.Ordinal));
        }
        finally { window.Close(); }
    }

    static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
}
