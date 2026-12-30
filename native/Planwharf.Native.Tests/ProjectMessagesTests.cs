using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

// Owner, 30 December 2026: a push of the project Planwharf ended while AI_COMPANION_3D was open, and its branch and pull
// request were written there.
public sealed class ProjectMessagesTests
{
    // Every change and every reading of a repository waits until the test answers it.
    sealed class HeldEngine : IEngineConnection
    {
        public readonly List<(string Path, string? Body, TaskCompletionSource<EngineReply> Reply)> Waiting = [];
        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public Task<EngineReply> SendAsync(string method, string path, string? body, CancellationToken ct = default)
        {
            if (path.StartsWith("/api/orchestrator?", StringComparison.Ordinal))
            {
                var state = SampleState.Finished();
                state["teamProjectId"] = path.Contains("&team=notes") ? "notes" : "weather";
                return Task.FromResult(new EngineReply(200, state.ToJsonString()));
            }
            if (method != "POST" && !path.StartsWith("/api/repository", StringComparison.Ordinal)) return Task.FromResult(new EngineReply(200, "{}"));
            var wait = new TaskCompletionSource<EngineReply>();
            Waiting.Add((path, body, wait));
            return wait.Task;
        }
    }

    static async Task Settle() { for (var i = 0; i < 20; i++) { await Task.Delay(5); Dispatcher.UIThread.RunJobs(); } }
    static T Field<T>(MainWindow window, string name) => (T)typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
    static void Open(MainWindow window, string id)
    {
        var list = Field<ListBox>(window, "projectList");
        list.SelectedItem = list.Items.OfType<ListBoxItem>().First(item => (string?)item.Tag == id);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTheory]
    [InlineData("push", 200, """{"pushed":true,"branch":"job-80d","prUrl":"https://github.com/o/planwharf/pull/436"}""", "Pushed to job-80d on GitHub. https://github.com/o/planwharf/pull/436")]
    [InlineData("push", 400, """{"error":"Git could not push."}""", "Git could not push.")]
    [InlineData("save", 200, "{}", "Saved here.")]
    [InlineData("save", 400, """{"error":"Not saved."}""", "Not saved.")]
    public async Task What_an_action_answers_is_shown_only_in_its_own_project(string action, int status, string reply, string said)
    {
        foreach (var leaves in new[] { true, false })
        {
            var engine = new HeldEngine();
            var window = new MainWindow("test") { Width = 1920, Height = 1080 };
            window.Show();
            try
            {
                var api = new PlanwharfApi(engine);
                window.Connect(api);
                await Settle();
                Open(window, "weather"); await Settle();
                Task Call(string method, params object[] args) => (Task)typeof(MainWindow).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
                    .Single(item => item.Name == method && item.GetParameters().Length == args.Length && item.GetParameters()[^1].ParameterType == args[^1].GetType()).Invoke(window, args)!;
                foreach (var old in engine.Waiting) old.Reply.SetResult(new EngineReply(200, "{}"));
                engine.Waiting.Clear();
                var working = action == "push" ? Call("CommitAsync", "weather", "work", false, 1, "push", true)
                    : Call("DoAsync", (Func<Task>)(() => api.PostAsync("/api/orchestrator/chat-mode", new { projectId = "weather", mode = "talk" })), "Saved here.", false);
                await Settle();
                if (action == "push")
                {
                    var ask = Assert.Single(window.OwnedWindows.OfType<ConfirmDialog>());
                    ask.GetLogicalDescendants().OfType<Button>().Last().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Settle();
                }
                var sent = Assert.Single(engine.Waiting, item => !item.Path.StartsWith("/api/repository?", StringComparison.Ordinal));
                // The change always names the project where the button was pressed.
                Assert.Contains("\"projectId\":\"weather\"", sent.Body);
                if (leaves) { Open(window, "notes"); await Settle(); }
                var hint = Field<TextBlock>(window, "hint");
                var seen = new List<string>();
                hint.PropertyChanged += (_, change) => { if (change.Property == TextBlock.TextProperty) seen.Add(change.NewValue as string ?? ""); };
                sent.Reply.SetResult(new EngineReply(status, reply));
                await Settle();
                Assert.Equal(!leaves, seen.Contains(said));
                if (!leaves || action != "push") continue;
                // Back in its project, the card tells it.
                Assert.Equal(said, Field<Dictionary<string, (bool Ok, string Text)>>(window, "gitSaid")["weather"].Text);
            }
            finally { window.Close(); }
        }
    }
}
