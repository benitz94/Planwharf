using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

// Owner, 22 December 2026: changing project was slow. The project shows at the click, before the engine answers.
public sealed class ProjectSwitchTests
{
    // Answers with the team of the project asked for; while held, the answers wait.
    sealed class HeldEngine : IEngineConnection
    {
        public bool Held;
        // The timer reads every two seconds: on a slow computer it reads this project before the test leaves it.
        public string? NotRead;
        public readonly List<(string Team, TaskCompletionSource<EngineReply> Reply)> Waiting = [];
        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;
        public Task<EngineReply> SendAsync(string method, string path, string? body, CancellationToken ct = default)
        {
            if (!path.StartsWith("/api/orchestrator?", StringComparison.Ordinal)) return Task.FromResult(new EngineReply(200, "{}"));
            var team = path.Contains("&team=") ? path[(path.IndexOf("&team=", StringComparison.Ordinal) + 6)..] : "";
            if (!Held) return Task.FromResult(Reply(team == NotRead ? "" : team));
            var wait = new TaskCompletionSource<EngineReply>();
            Waiting.Add((team, wait));
            return wait.Task;
        }
        public static EngineReply Reply(string team)
        {
            var state = SampleState.Working();
            state["teamProjectId"] = team.Length > 0 ? team : null;
            if (team == "notes") state["models"]![0]!["label"] = "Notes builder";
            return new EngineReply(200, state.ToJsonString());
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    static async Task Settle() { for (var i = 0; i < 20; i++) { await Task.Delay(5); Dispatcher.UIThread.RunJobs(); } }
    static bool Shows(MainWindow window, string text) => window.GetLogicalDescendants().OfType<TextBlock>().Any(block => block.IsEffectivelyVisible && block.Text == text);
    static ListBox Projects(MainWindow window) => window.GetLogicalDescendants().OfType<ListBox>().First(list => list.Items.OfType<ListBoxItem>().Any(item => (string?)item.Tag == "notes"));

    static void Open(MainWindow window, string id)
    {
        var list = Projects(window);
        list.SelectedItem = list.Items.OfType<ListBoxItem>().First(item => (string?)item.Tag == id);
        Dispatcher.UIThread.RunJobs();
    }

    static string? Selected(MainWindow window) => (Projects(window).SelectedItem as ListBoxItem)?.Tag as string;
    static int Titles(MainWindow window, string name) => window.GetLogicalDescendants().OfType<TextBlock>().Count(block => block.Text == name);

    [AvaloniaFact]
    public async Task A_project_shows_at_the_click_and_never_with_the_team_of_another()
    {
        var engine = new HeldEngine();
        var window = new MainWindow("v0.0.1") { Width = 1920, Height = 1080 };
        window.Show();
        try
        {
            window.Connect(new PlanwharfApi(engine));
            await Settle();
            window.OpenSide("team");
            Open(window, "notes"); await Settle();
            Open(window, "weather"); await Settle();
            Assert.Equal("weather", Selected(window));
            Assert.True(Shows(window, "Opus 5.5"));

            // The engine is busy with a reading for the project being left.
            engine.Held = true;
            for (var i = 0; i < 60 && engine.Waiting.Count == 0; i++) await Settle();
            var old = Assert.Single(engine.Waiting);
            Assert.Equal("weather", old.Team);
            var before = Titles(window, "Recipe notes app");

            Open(window, "notes");
            Assert.True(Titles(window, "Recipe notes app") > before);
            Assert.True(Shows(window, "Notes builder"));

            // The old answer does not bring the other team back, and the new project is asked for right after it.
            old.Reply.SetResult(HeldEngine.Reply("weather"));
            await Settle();
            Assert.True(Shows(window, "Notes builder"));
            Assert.Equal("notes", engine.Waiting[1].Team);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task A_team_not_seen_yet_says_it_is_being_read()
    {
        var engine = new HeldEngine { NotRead = "weather" };
        var window = new MainWindow("v0.0.1") { Width = 1920, Height = 1080 };
        window.Show();
        try
        {
            window.Connect(new PlanwharfApi(engine));
            await Settle();
            window.OpenSide("team");
            Open(window, "notes"); await Settle();
            engine.Held = true;
            Open(window, "weather");
            Assert.True(Shows(window, "Reading this project's team\u2026"));
            Assert.False(Shows(window, "AI tools"));
            for (var i = 0; i < 60 && engine.Waiting.Count == 0; i++) await Settle();
            engine.Held = false; engine.NotRead = null;
            foreach (var (team, reply) in engine.Waiting.ToArray()) reply.SetResult(HeldEngine.Reply(team));
            await Settle();
            Assert.True(Shows(window, "Opus 5.5"));
        }
        finally { window.Close(); }
    }
}
