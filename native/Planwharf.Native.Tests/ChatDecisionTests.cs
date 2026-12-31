using System.Reflection;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

// Job 80b: open decisions render as orange inline boxes in the thread with safe answering.
public class ChatDecisionTests : IDisposable
{
    readonly string previousLanguage = Strings.CurrentLanguage;

    public ChatDecisionTests() => Strings.CurrentLanguage = "en";

    public void Dispose() => Strings.CurrentLanguage = previousLanguage;

    static IEnumerable<string> Texts(Control root) => root.GetVisualDescendants()
        .OfType<TextBlock>().Select(block => block.Text).OfType<string>();

    static SectionCard? FindCard(MainWindow window, string heading) =>
        window.GetVisualDescendants().OfType<SectionCard>().FirstOrDefault(card => Texts(card).FirstOrDefault() == heading);

    static SectionCard Card(MainWindow window, string heading) =>
        FindCard(window, heading) ?? throw new InvalidOperationException($"No section card with heading '{heading}'.");

    static Button Button(Control root, string label) => root.GetVisualDescendants().OfType<Button>()
        .Single(button => Texts(button).Contains(label));

    static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

    static JsonNode OneDecision(JsonObject decision)
    {
        var state = SampleState.Working();
        state["projects"]![0]!["openDecisions"] = new JsonArray(decision);
        return state;
    }

    static JsonObject Decision(string id, string text, string suggestion = "", JsonArray? options = null, string kind = "", bool breaks = false) =>
        new()
        {
            ["id"] = id,
            ["projectId"] = "weather",
            ["text"] = text,
            ["suggestion"] = suggestion,
            ["at"] = "2026-11-11T15:55:00Z",
            ["breaks"] = breaks,
            ["kind"] = kind,
            ["options"] = options ?? new JsonArray(),
        };

    static MainWindow Open(JsonNode state, int width = 1360)
    {
        var window = new MainWindow("test") { Width = width, Height = 1100 };
        window.Show();
        window.Show(state);
        window.UpdateLayout();
        return window;
    }

    [AvaloniaFact]
    public void Inline_box_shows_fallback_accept_suggestion_button_when_no_options_are_recorded()
    {
        var state = OneDecision(Decision("d1", "Cache weather for fifteen minutes?", suggestion: "Yes, cache for 15 min"));
        var window = Open(state);
        try
        {
            var card = Card(window, "Cache weather for fifteen minutes?");
            var heading = card.GetVisualDescendants().OfType<TextBlock>()
                .Single(tb => tb.Text == "Lead asks for your decision");
            Assert.Equal(Palette.Warn, heading.Foreground);
            Assert.Same(Palette.Warn, card.BorderBrush);
            Assert.Same(Palette.WarnSoft, card.Background);
            Assert.Contains("Suggestion: Yes, cache for 15 min", Texts(card));
            Assert.NotNull(Button(card, "Yes"));
            Assert.NotNull(Button(card, "No"));
            Assert.NotNull(Button(card, "Accept suggestion"));
            Assert.NotNull(Button(card, "Let the lead decide"));
            Assert.NotNull(Button(card, "Send"));
            Assert.Single(card.GetVisualDescendants().OfType<TextBox>());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Inline_box_shows_recorded_options_as_buttons_in_recorded_order()
    {
        var state = OneDecision(Decision("d1", "Date in Italian or numeric?", options: new JsonArray("In Italian", "Numeric")));
        var window = Open(state);
        try
        {
            var card = Card(window, "Date in Italian or numeric?");
            var labels = card.GetVisualDescendants().OfType<Button>()
                .Select(b => Texts(b).FirstOrDefault() ?? "").ToList();
            Assert.Contains("In Italian", labels);
            Assert.Contains("Numeric", labels);
            var ital = labels.IndexOf("In Italian");
            var num = labels.IndexOf("Numeric");
            Assert.True(ital < num, "Options are rendered in the recorded order.");
            Assert.DoesNotContain("Accept: In Italian", labels);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Fallback_without_recorded_choices_keeps_standard_actions_delegate_and_custom()
    {
        var state = OneDecision(Decision("d1", "Italian or numeric? yes/no?"));
        var window = Open(state);
        try
        {
            var card = Card(window, "Italian or numeric? yes/no?");
            var labels = card.GetVisualDescendants().OfType<Button>()
                .Select(b => Texts(b).FirstOrDefault() ?? "").ToList();
            Assert.Equal(new[] { "Yes", "No", "Let the lead decide", "Send" }, labels);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Recorded_options_exclude_fallback_yes_no_and_accept_suggestion_buttons()
    {
        var state = OneDecision(Decision("d1", "Choose a format", suggestion: "Keep both",
            options: new JsonArray(" Italian ", "Numeric", "italian", null, 7)));
        var window = Open(state);
        try
        {
            var card = Card(window, "Choose a format");
            var labels = card.GetVisualDescendants().OfType<Button>()
                .Select(button => Texts(button).FirstOrDefault()).ToArray();
            Assert.Equal(new[] { "Italian", "Numeric", "Let the lead decide", "Send" }, labels);
            // Suggestion remains visible even with explicit choices.
            Assert.Contains("Suggestion: Keep both", Texts(card));
        }
        finally { window.Close(); }

        // Case-insensitive dedup preserves first-seen spelling/order from recorded options.
        var duplicate = OneDecision(Decision("d2", "Choose again", suggestion: "yes", options: new JsonArray("yes", "YES", "no")));
        window = Open(duplicate);
        try
        {
            var labels = Card(window, "Choose again").GetVisualDescendants().OfType<Button>()
                .Select(button => Texts(button).FirstOrDefault()).ToArray();
            Assert.Equal(new[] { "yes", "no", "Let the lead decide", "Send" }, labels);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Plain_section_mode_keeps_the_orange_box()
    {
        var previous = Look.SectionCards;
        Look.SectionCards = false;
        try
        {
            var window = Open(OneDecision(Decision("d1", "Choose a format", breaks: true)));
            try
            {
                var card = Card(window, "Choose a format");
                Assert.False(card.IsCard);
                Assert.Same(Palette.Warn, card.BorderBrush);
                Assert.Same(Palette.WarnSoft, card.Background);
                Assert.Contains("Could break something", Texts(card));
            }
            finally { window.Close(); }
        }
        finally { Look.SectionCards = previous; }
    }

    [AvaloniaFact]
    public void Equal_length_decision_edits_refresh_the_visible_actions()
    {
        var state = OneDecision(Decision("d1", "Choose a format", suggestion: "Compact", options: new JsonArray("Numeric")));
        var window = Open(state);
        try
        {
            var before = Card(window, "Choose a format");
            Assert.NotNull(Button(before, "Numeric"));
            Assert.Contains("Suggestion: Compact", Texts(before));
            var decision = state["projects"]![0]!["openDecisions"]![0]!;
            decision["options"] = new JsonArray("Italian");
            decision["suggestion"] = "Roomier";
            window.Show(state);
            window.UpdateLayout();
            var after = Card(window, "Choose a format");
            Assert.NotNull(Button(after, "Italian"));
            Assert.Contains("Suggestion: Roomier", Texts(after));
            Assert.DoesNotContain("Numeric", after.GetVisualDescendants().OfType<Button>().SelectMany(Texts));
            Assert.DoesNotContain("Suggestion: Compact", Texts(after));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Breaks_marker_adds_the_localized_warning_strip()
    {
        var state = OneDecision(Decision("d1", "Replace existing records?", suggestion: "Replace", breaks: true));
        var window = Open(state);
        try
        {
            var card = Card(window, "Replace existing records?");
            Assert.Contains("Could break something", Texts(card));
        }
        finally { window.Close(); }
    }

    sealed class RecordingConnection : IEngineConnection
    {
        public JsonNode Snapshot = default!;
        public readonly List<(string Method, string Path, string? Body)> Calls = new();
        public TaskCompletionSource<EngineReply>? PendingPost;
        public readonly Queue<TaskCompletionSource<EngineReply>> PendingSnapshots = new();
        public bool FailNextPost;
        public Action? Answered;
        public bool FailSnapshots;
        public string FailMessage = "Simulated save error";
        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public Task<EngineReply> SendAsync(string method, string path, string? body, CancellationToken ct = default)
        {
            Calls.Add((method, path, body));
            if (method == "POST" && path.StartsWith("/api/decisions/", StringComparison.Ordinal))
            {
                if (PendingPost != null) return PendingPost.Task;
                if (FailNextPost)
                {
                    FailNextPost = false;
                    return Task.FromResult(new EngineReply(500, "{\"error\":\"" + FailMessage + "\"}"));
                }
                Answered?.Invoke();
                return Task.FromResult(new EngineReply(200, "{\"ok\":true}"));
            }
            if (path.StartsWith("/api/orchestrator?", StringComparison.Ordinal))
            {
                if (PendingSnapshots.TryDequeue(out var pending)) return pending.Task;
                if (FailSnapshots) return Task.FromResult(new EngineReply(503, "{\"error\":\"Refresh unavailable\"}"));
                return Task.FromResult(new EngineReply(200, Snapshot.ToJsonString()));
            }
            return Task.FromResult(new EngineReply(200, "{\"ok\":true}"));
        }
    }

    static async Task Until(Func<bool> condition, string? message = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.True(condition(), message ?? "The expected condition did not occur.");
    }

    static Task Refresh(MainWindow window) => (Task)typeof(MainWindow)
        .GetMethod("RefreshAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
        .Invoke(window, new object[] { true, false })!;

    static T Field<T>(MainWindow window, string name) => (T)typeof(MainWindow)
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Pre_save_snapshot_cannot_resurrect_a_completed_decision(bool delegateAnswer, bool newerFirst)
    {
        var state = OneDecision(Decision("resolved", "Resolved choice?"));
        var service = new RecordingConnection { Snapshot = state };
        var window = Open(state);
        var oldResponse = new TaskCompletionSource<EngineReply>();
        var newResponse = new TaskCompletionSource<EngineReply>();
        try
        {
            window.Connect(new PlanwharfApi(service));
            service.PendingSnapshots.Enqueue(oldResponse);
            var oldRead = Refresh(window);
            service.PendingSnapshots.Enqueue(newResponse);
            var card = Card(window, "Resolved choice?");
            Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).Text = "  Discard after saving  ";
            var reads = service.Calls.Count(call => call.Path.StartsWith("/api/orchestrator?", StringComparison.Ordinal));
            Press(Button(card, delegateAnswer ? "Let the lead decide" : "Yes"));
            window.UpdateLayout();
            Assert.Null(FindCard(window, "Resolved choice?"));
            await Until(() => service.Calls.Count(call => call.Path.StartsWith("/api/orchestrator?", StringComparison.Ordinal)) > reads);
            var resolved = state.DeepClone();
            resolved["projects"]![0]!["openDecisions"] = new JsonArray();
            if (newerFirst)
            {
                newResponse.SetResult(new EngineReply(200, resolved.ToJsonString()));
                await Until(() => !Field<bool>(window, "refreshing"));
            }
            oldResponse.SetResult(new EngineReply(200, state.ToJsonString()));
            await oldRead;
            window.UpdateLayout();
            Assert.Null(FindCard(window, "Resolved choice?"));
            if (!newerFirst)
            {
                newResponse.SetResult(new EngineReply(200, resolved.ToJsonString()));
                await Until(() => !Field<bool>(window, "refreshing"));
            }
            var post = Assert.Single(service.Calls, call => call.Method == "POST");
            Assert.Equal(delegateAnswer ? "/api/decisions/delegate" : "/api/decisions/answer", post.Path);
            Assert.Equal("resolved", JsonNode.Parse(post.Body!)!["decisionId"]!.GetValue<string>());
            Assert.Equal("weather", JsonNode.Parse(post.Body!)!["projectId"]!.GetValue<string>());
            Assert.False(Field<Dictionary<(string, string), string>>(window, "decisionDraft").ContainsKey(("weather", "resolved")));
            Assert.False(Field<Dictionary<(string, string), (string, string)>>(window, "decisionError").ContainsKey(("weather", "resolved")));
            Assert.Empty(Field<Dictionary<(string, string), long>>(window, "decisionCompleted"));
        }
        finally
        {
            window.Close();
            oldResponse.TrySetResult(new EngineReply(200, state.ToJsonString()));
            newResponse.TrySetResult(new EngineReply(200, state.ToJsonString()));
        }
    }

    [AvaloniaTheory]
    [InlineData(false, "400")]
    [InlineData(false, "500")]
    [InlineData(false, "transport")]
    [InlineData(false, "rejected")]
    [InlineData(true, "400")]
    [InlineData(true, "500")]
    [InlineData(true, "transport")]
    [InlineData(true, "rejected")]
    public async Task Answer_and_delegate_failures_preserve_drafts_and_allow_retry(bool delegateAnswer, string failure)
    {
        var state = OneDecision(Decision("retry", "Retry choice?"));
        var response = new TaskCompletionSource<EngineReply>();
        var service = new RecordingConnection { Snapshot = state, PendingPost = response };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            var reads = service.Calls.Count(call => call.Method == "GET");
            var card = Card(window, "Retry choice?");
            Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).Text = "  Keep my exact draft  ";
            var label = delegateAnswer ? "Let the lead decide" : "Send";
            Press(Button(card, label));
            Assert.All(card.GetVisualDescendants().OfType<Button>(), button => Assert.False(button.IsEnabled));
            var detail = failure == "transport" ? "Connection closed before a response" : "Rejected by decision route";
            if (failure == "transport") response.SetException(new HttpRequestException(detail));
            else response.SetResult(new EngineReply(failure == "rejected" ? 200 : int.Parse(failure),
                new JsonObject { ["ok"] = false, ["error"] = detail }.ToJsonString()));
            await Until(() => !Field<HashSet<(string, string)>>(window, "decisionPending").Contains(("weather", "retry")));
            window.UpdateLayout();
            Assert.False(Field<Dictionary<(string, string), long>>(window, "decisionCompleted").ContainsKey(("weather", "retry")),
                $"The {failure} response must remain a retryable failure, not mark the decision saved.");
            card = Card(window, "Retry choice?");
            Assert.Contains(Texts(card), text => text.Contains(detail, StringComparison.Ordinal));
            Assert.Contains(Texts(card), text => text.StartsWith("Could not save your answer. Try again.", StringComparison.Ordinal));
            Assert.Equal("  Keep my exact draft  ", Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).Text);
            Assert.All(card.GetVisualDescendants().OfType<Button>(), button => Assert.True(button.IsEnabled));
            Assert.True(Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).IsEnabled);
            Assert.Equal(reads, service.Calls.Count(call => call.Method == "GET"));
            service.PendingPost = null;
            service.Snapshot = state.DeepClone();
            service.Snapshot["projects"]![0]!["openDecisions"] = new JsonArray();
            Press(Button(card, label));
            await Until(() => FindCard(window, "Retry choice?") == null);
            var posts = service.Calls.Where(call => call.Method == "POST").ToArray();
            Assert.Equal(2, posts.Length);
            Assert.All(posts, post =>
            {
                Assert.Equal(delegateAnswer ? "/api/decisions/delegate" : "/api/decisions/answer", post.Path);
                var body = JsonNode.Parse(post.Body!)!;
                Assert.Equal("weather", body["projectId"]!.GetValue<string>());
                Assert.Equal("retry", body["decisionId"]!.GetValue<string>());
                Assert.Equal(delegateAnswer ? 2 : 3, body.AsObject().Count);
                if (delegateAnswer) Assert.Null(body["answer"]);
                else Assert.Equal("Keep my exact draft", body["answer"]!.GetValue<string>());
            });
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Completion_and_failed_refresh_preserve_other_pairs_through_stale_snapshots(bool delegateAnswer)
    {
        var state = OneDecision(Decision("resolved", "Resolved choice?"));
        state["projects"]![0]!["openDecisions"]!.AsArray().Add(Decision("pending", "Pending choice?"));
        state["projects"]![0]!["openDecisions"]!.AsArray().Add(Decision("error", "Failed choice?"));
        var service = new RecordingConnection { Snapshot = state, FailNextPost = true, FailMessage = "Other pair failed" };
        var window = Open(state);
        var pendingPost = new TaskCompletionSource<EngineReply>();
        var oldResponse = new TaskCompletionSource<EngineReply>();
        try
        {
            window.Connect(new PlanwharfApi(service));
            var failed = Card(window, "Failed choice?");
            Assert.Single(failed.GetVisualDescendants().OfType<TextBox>()).Text = "  Error draft  ";
            Press(Button(failed, "Send"));
            await Until(() => Texts(window).Any(text => text.Contains("Other pair failed", StringComparison.Ordinal)));
            window.UpdateLayout();
            var pending = Card(window, "Pending choice?");
            Assert.Single(pending.GetVisualDescendants().OfType<TextBox>()).Text = "  Pending draft  ";
            service.PendingPost = pendingPost;
            Press(Button(pending, "Send"));
            service.PendingPost = null;
            service.PendingSnapshots.Enqueue(oldResponse);
            var oldRead = Refresh(window);
            service.FailSnapshots = true;
            var resolvedCard = Card(window, "Resolved choice?");
            var staleAnswerButton = Button(resolvedCard, "Yes");
            Assert.Single(resolvedCard.GetVisualDescendants().OfType<TextBox>()).Text = "  Completed draft  ";
            Press(Button(resolvedCard, delegateAnswer ? "Let the lead decide" : "Yes"));
            await Until(() => Texts(window).Any(text => text.Contains("Planwharf is not answering:", StringComparison.Ordinal)));
            Assert.Null(FindCard(window, "Resolved choice?"));
            Assert.Contains(("weather", "resolved"), Field<Dictionary<(string, string), long>>(window, "decisionCompleted").Keys);
            // Even retained references to the detached controls cannot resubmit a saved decision.
            Press(staleAnswerButton);
            Assert.Equal(3, service.Calls.Count(call => call.Method == "POST"));
            oldResponse.SetResult(new EngineReply(200, state.ToJsonString()));
            await oldRead;
            Assert.Null(FindCard(window, "Resolved choice?"));
            Assert.Contains("Planwharf is not answering:", Field<TextBlock>(window, "hint").Text!);
            service.FailSnapshots = false;
            // A successful post-save read that still contains the pair is not confirmation of removal.
            await Refresh(window);
            Assert.Null(FindCard(window, "Resolved choice?"));
            Assert.Contains(("weather", "resolved"), Field<Dictionary<(string, string), long>>(window, "decisionCompleted").Keys);
            // A temporarily omitted pair must not lose local pending/error/draft state.
            var omitted = state.DeepClone();
            omitted["projects"]![0]!["openDecisions"] = new JsonArray();
            service.Snapshot = omitted;
            await Refresh(window);
            Assert.Empty(Field<Dictionary<(string, string), long>>(window, "decisionCompleted"));
            service.Snapshot = state.DeepClone();
            service.Snapshot["projects"]![0]!["openDecisions"]!.AsArray().RemoveAt(0);
            await Refresh(window);
            window.UpdateLayout();
            pending = Card(window, "Pending choice?");
            Assert.Equal("  Pending draft  ", Assert.Single(pending.GetVisualDescendants().OfType<TextBox>()).Text);
            Assert.All(pending.GetVisualDescendants().OfType<Button>(), button => Assert.False(button.IsEnabled));
            Assert.False(Assert.Single(pending.GetVisualDescendants().OfType<TextBox>()).IsEnabled);
            failed = Card(window, "Failed choice?");
            Assert.Equal("  Error draft  ", Assert.Single(failed.GetVisualDescendants().OfType<TextBox>()).Text);
            Assert.Contains(Texts(failed), text => text.Contains("Other pair failed", StringComparison.Ordinal));
            Assert.All(failed.GetVisualDescendants().OfType<Button>(), button => Assert.True(button.IsEnabled));
            var errors = Field<Dictionary<(string, string), (string, string)>>(window, "decisionError");
            Assert.Equal(new[] { ("weather", "error") }, errors.Keys);
            var drafts = Field<Dictionary<(string, string), string>>(window, "decisionDraft");
            Assert.False(drafts.ContainsKey(("weather", "resolved")));
            Assert.Equal(3, service.Calls.Count(call => call.Method == "POST"));
            Assert.Equal(3, state["projects"]![0]!["openDecisions"]!.AsArray().Count);
        }
        finally
        {
            window.Close();
            oldResponse.TrySetResult(new EngineReply(200, state.ToJsonString()));
            pendingPost.TrySetResult(new EngineReply(200, "{\"ok\":true}"));
        }
    }

    static void SelectProject(MainWindow window, string projectId)
    {
        var list = window.GetVisualDescendants().OfType<ListBox>().First();
        list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(item => Equals(item.Tag, projectId));
        window.UpdateLayout();
    }

    [AvaloniaFact]
    public void Commas_in_recorded_choices_do_not_hide_a_changed_option_list()
    {
        var state = OneDecision(Decision("commas", "Choose punctuation", options: new JsonArray("a,b", "c")));
        var window = Open(state);
        try
        {
            Assert.NotNull(Button(Card(window, "Choose punctuation"), "a,b"));
            // Reuse the snapshot so Show cannot bypass ThreadItemSig through its raw-row comparison.
            state["projects"]![0]!["openDecisions"]![0]!["options"] = new JsonArray("a", "b,c");
            window.Show(state);
            window.UpdateLayout();
            var card = Card(window, "Choose punctuation");
            Assert.NotNull(Button(card, "a"));
            Assert.NotNull(Button(card, "b,c"));
            Assert.DoesNotContain("a,b", card.GetVisualDescendants().OfType<Button>().SelectMany(Texts));
            Assert.DoesNotContain("c", card.GetVisualDescendants().OfType<Button>().SelectMany(Texts));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Existing_error_changes_language_without_resending_or_losing_the_draft()
    {
        var old = Strings.CurrentLanguage;
        Strings.CurrentLanguage = "en";
        var state = OneDecision(Decision("language", "Choose a format"));
        var service = new RecordingConnection { Snapshot = state, FailNextPost = true };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            var card = Card(window, "Choose a format");
            Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).Text = "  Keep my words  ";
            Press(Button(card, "Send"));
            await Until(() => Texts(window).Any(text => text.StartsWith("Could not save your answer.", StringComparison.Ordinal)));
            foreach (var language in new[] { "it", "en" })
            {
                Strings.CurrentLanguage = language;
                window.Show(state.DeepClone());
                window.UpdateLayout();
                card = Card(window, "Choose a format");
                var expected = language == "it" ? "Non è stato possibile salvare la risposta. Riprova." : "Could not save your answer. Try again.";
                var unexpected = language == "it" ? "Could not save your answer." : "Non è stato possibile salvare la risposta.";
                Assert.Contains(Texts(card), text => text.StartsWith(expected, StringComparison.Ordinal));
                Assert.DoesNotContain(Texts(card), text => text.StartsWith(unexpected, StringComparison.Ordinal));
                Assert.Equal("  Keep my words  ", Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).Text);
                Assert.Equal(language == "it" ? "Invia" : "Send", AutomationProperties.GetName(Button(card, language == "it" ? "Invia" : "Send")));
                Assert.Single(service.Calls, call => call.Method == "POST");
            }
        }
        finally { window.Close(); Strings.CurrentLanguage = old; }
    }

    [AvaloniaFact]
    public async Task Equal_length_error_details_invalidate_the_thread_signature()
    {
        var state = OneDecision(Decision("error-sig", "Choose a format"));
        var service = new RecordingConnection { Snapshot = state, FailNextPost = true, FailMessage = "First failure" };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            Press(Button(Card(window, "Choose a format"), "Yes"));
            await Until(() => Texts(window).Any(text => text.Contains("First failure", StringComparison.Ordinal)));
            // Change only stored error detail, leaving the snapshot and prior signature intact.
            var errors = Assert.IsType<Dictionary<(string, string), (string, string)>>(
                typeof(MainWindow).GetField("decisionError", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window));
            errors[("weather", "error-sig")] = ("Could not save your answer. Try again.", "Other failure");
            window.Show(state.DeepClone());
            window.UpdateLayout();
            Assert.Contains(Texts(Card(window, "Choose a format")), text => text.Contains("Other failure", StringComparison.Ordinal));
            Assert.DoesNotContain(Texts(window), text => text.Contains("First failure", StringComparison.Ordinal));
            Assert.Single(service.Calls, call => call.Method == "POST");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Confirmed_save_followed_by_failed_refresh_never_resends_the_answer()
    {
        var state = OneDecision(Decision("refresh", "Choose a format"));
        var service = new RecordingConnection { Snapshot = state };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            await Until(() => service.Calls.Any(call => call.Path.StartsWith("/api/orchestrator?", StringComparison.Ordinal)));
            service.FailSnapshots = true;
            var reads = service.Calls.Count(call => call.Path.StartsWith("/api/orchestrator?", StringComparison.Ordinal));
            Press(Button(Card(window, "Choose a format"), "Yes"));
            await Until(() => service.Calls.Count(call => call.Path.StartsWith("/api/orchestrator?", StringComparison.Ordinal)) > reads);
            service.FailSnapshots = false;
            service.Snapshot = state.DeepClone();
            service.Snapshot["projects"]![0]!["openDecisions"] = new JsonArray();
            window.Show(service.Snapshot);
            window.UpdateLayout();
            Assert.Null(FindCard(window, "Choose a format"));
            Assert.DoesNotContain(Texts(window), text => text.StartsWith("Could not save your answer", StringComparison.Ordinal));
            var post = Assert.Single(service.Calls, call => call.Method == "POST");
            Assert.Equal("/api/decisions/answer", post.Path);
            Assert.Equal("yes", JsonNode.Parse(post.Body!)!["answer"]!.GetValue<string>());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Delimiter_colliding_pairs_keep_pending_drafts_and_errors_isolated()
    {
        var state = OneDecision(Decision("two", "First project choice"));
        state["projects"]![0]!["id"] = "scope:one";
        state["projects"]![0]!["openDecisions"]![0]!["projectId"] = "scope:one";
        state["projects"]![1]!["id"] = "scope";
        state["projects"]![1]!["openDecisions"] = new JsonArray(new JsonObject
        {
            ["id"] = "one:two", ["projectId"] = "scope", ["text"] = "Second project choice"
        });
        var service = new RecordingConnection { Snapshot = state };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            var first = Card(window, "First project choice");
            Assert.Single(first.GetVisualDescendants().OfType<TextBox>()).Text = "  First draft  ";
            service.PendingPost = new TaskCompletionSource<EngineReply>();
            Press(Button(first, "Yes"));
            SelectProject(window, "scope");
            var second = Card(window, "Second project choice");
            var secondBox = Assert.Single(second.GetVisualDescendants().OfType<TextBox>());
            Assert.True(string.IsNullOrEmpty(secondBox.Text));
            Assert.True(secondBox.IsEnabled);
            Assert.All(second.GetVisualDescendants().OfType<Button>(), button => Assert.True(button.IsEnabled));
            secondBox.Text = "  Second draft  ";
            Dispatcher.UIThread.RunJobs();
            SelectProject(window, "scope:one");
            var omitted = state.DeepClone();
            omitted["projects"]![0]!["openDecisions"] = new JsonArray();
            window.Show(omitted);
            Assert.Null(FindCard(window, "First project choice"));
            window.Show(state);
            window.UpdateLayout();
            first = Card(window, "First project choice");
            Assert.Equal("  First draft  ", Assert.Single(first.GetVisualDescendants().OfType<TextBox>()).Text);
            Assert.All(first.GetVisualDescendants().OfType<Button>(), button => Assert.False(button.IsEnabled));
            Press(Button(first, "No"));
            Assert.Single(service.Calls, call => call.Method == "POST");
            SelectProject(window, "scope");
            service.PendingPost.SetResult(new EngineReply(500, "{\"error\":\"First project failure\"}"));
            SelectProject(window, "scope:one");
            await Until(() => Texts(window).Any(text => text.Contains("First project failure", StringComparison.Ordinal)));
            SelectProject(window, "scope");
            second = Card(window, "Second project choice");
            Assert.Equal("  Second draft  ", Assert.Single(second.GetVisualDescendants().OfType<TextBox>()).Text);
            Assert.DoesNotContain(Texts(second), text => text.Contains("First project failure", StringComparison.Ordinal));
            Assert.All(second.GetVisualDescendants().OfType<Button>(), button => Assert.True(button.IsEnabled));
            SelectProject(window, "scope:one");
            service.PendingPost = null;
            service.Snapshot = omitted;
            Press(Button(Card(window, "First project choice"), "Send"));
            await Until(() => FindCard(window, "First project choice") == null);
            SelectProject(window, "scope");
            Assert.Equal("  Second draft  ", Assert.Single(Card(window, "Second project choice").GetVisualDescendants().OfType<TextBox>()).Text);
            var posts = service.Calls.Where(call => call.Method == "POST").ToArray();
            Assert.Equal(2, posts.Length);
            Assert.All(posts, post =>
            {
                var body = JsonNode.Parse(post.Body!)!;
                Assert.Equal("scope:one", body["projectId"]!.GetValue<string>());
                Assert.Equal("two", body["decisionId"]!.GetValue<string>());
            });
            Assert.Equal("First draft", JsonNode.Parse(posts[1].Body!)!["answer"]!.GetValue<string>());
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("draft")]
    [InlineData("send")]
    [InlineData("answer:yes")]
    [InlineData("delegate")]
    public async Task Retryable_failure_restores_focused_action_without_scrolling_the_thread(string action)
    {
        var state = OneDecision(Decision("focus", "Choose a format"));
        for (var i = 0; i < 12; i++)
            state["projects"]![0]!["openDecisions"]!.AsArray().Add(Decision($"padding-{i}", $"Padding decision {i}"));
        var service = new RecordingConnection { Snapshot = state };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            Dispatcher.UIThread.RunJobs();
            var card = Card(window, "Choose a format");
            Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).Text = "  Keep my draft  ";
            var target = card.GetVisualDescendants().OfType<Control>()
                .Single(control => Equals(control.Tag, ("weather", "focus", action)));
            Assert.True(target.Focus());
            var scroll = card.GetVisualAncestors().OfType<ScrollViewer>().First();
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height + 400);
            scroll.Offset = new Vector(0, 200);
            window.UpdateLayout();
            var offset = scroll.Offset;
            Assert.True(offset.Y > 0);
            service.PendingPost = new TaskCompletionSource<EngineReply>();
            Press(Button(card, action == "delegate" ? "Let the lead decide" : action == "answer:yes" ? "Yes" : "Send"));
            service.PendingPost.SetResult(new EngineReply(500, "{\"error\":\"Retry this answer\"}"));
            await Until(() => Texts(window).Any(text => text.Contains("Retry this answer", StringComparison.Ordinal)));
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var restored = Card(window, "Choose a format");
            var focused = Assert.IsAssignableFrom<Control>(window.FocusManager!.GetFocusedElement());
            Assert.Equal(("weather", "focus", action), focused.Tag);
            Assert.Contains(focused, restored.GetVisualDescendants());
            Assert.True(focused.IsEnabled);
            Assert.Equal("  Keep my draft  ", Assert.Single(restored.GetVisualDescendants().OfType<TextBox>()).Text);
            Assert.InRange(Math.Abs(scroll.Offset.Y - offset.Y), 0, 1);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Accept_suggestion_button_posts_accepted_sentinel_to_the_answer_route()
    {
        var state = OneDecision(Decision("dec-1", "Pick a cache window?", suggestion: "15 minutes"));
        var service = new RecordingConnection { Snapshot = state };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            var card = Card(window, "Pick a cache window?");
            Press(Button(card, "Accept suggestion"));
            await Until(() => service.Calls.Any(call => call.Method == "POST"));
            var post = Assert.Single(service.Calls, call => call.Method == "POST");
            Assert.Equal("/api/decisions/answer", post.Path);
            var body = JsonNode.Parse(post.Body!)!;
            Assert.Equal("dec-1", body["decisionId"]!.GetValue<string>());
            Assert.Equal("weather", body["projectId"]!.GetValue<string>());
            Assert.Equal("accepted", body["answer"]!.GetValue<string>());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Accept_suggestion_fallback_only_appears_without_recorded_options()
    {
        // With recorded options, no Accept suggestion fallback button is rendered even when a suggestion exists.
        var state = OneDecision(Decision("dec-no-fallback", "Pick a format?", suggestion: "Keep both", options: new JsonArray("Keep", "Replace")));
        var window = Open(state);
        try
        {
            var labels = Card(window, "Pick a format?").GetVisualDescendants().OfType<Button>()
                .Select(button => Texts(button).FirstOrDefault() ?? "").ToArray();
            Assert.DoesNotContain("Accept suggestion", labels);
            Assert.DoesNotContain("Yes", labels);
            Assert.DoesNotContain("No", labels);
            Assert.Equal(new[] { "Keep", "Replace", "Let the lead decide", "Send" }, labels);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Without_suggestion_no_accept_button_appears_even_as_fallback()
    {
        var state = OneDecision(Decision("dec-no-sug", "Choose a format"));
        var window = Open(state);
        try
        {
            var labels = Card(window, "Choose a format").GetVisualDescendants().OfType<Button>()
                .Select(button => Texts(button).FirstOrDefault() ?? "").ToArray();
            Assert.Equal(new[] { "Yes", "No", "Let the lead decide", "Send" }, labels);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Recorded_option_button_posts_verbatim_choice_to_the_answer_route()
    {
        var state = OneDecision(Decision("dec-opt", "Date in Italian or numeric?", options: new JsonArray("In Italian", "Numeric")));
        var service = new RecordingConnection { Snapshot = state };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            var card = Card(window, "Date in Italian or numeric?");
            Press(Button(card, "In Italian"));
            await Until(() => service.Calls.Any(call => call.Method == "POST"));
            var post = Assert.Single(service.Calls, call => call.Method == "POST");
            Assert.Equal("/api/decisions/answer", post.Path);
            var body = JsonNode.Parse(post.Body!)!;
            Assert.Equal("dec-opt", body["decisionId"]!.GetValue<string>());
            Assert.Equal("weather", body["projectId"]!.GetValue<string>());
            Assert.Equal("In Italian", body["answer"]!.GetValue<string>());
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("fallback", "Yes", "yes")]
    [InlineData("fallback", "No", "no")]
    [InlineData("recorded", "Numeric", "Numeric")]
    [InlineData("recorded", "In Italian", "In Italian")]
    public async Task Standard_and_recorded_actions_send_their_exact_wire_values(string mode, string label, string answer)
    {
        var decision = mode == "recorded"
            ? Decision("dec-wire", "Choose a format", options: new JsonArray("Numeric", "In Italian"))
            : Decision("dec-wire", "Choose a format");
        var state = OneDecision(decision);
        var service = new RecordingConnection { Snapshot = state };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            Press(Button(Card(window, "Choose a format"), label));
            await Until(() => service.Calls.Any(call => call.Method == "POST"));
            var post = Assert.Single(service.Calls, call => call.Method == "POST");
            Assert.Equal("/api/decisions/answer", post.Path);
            var body = JsonNode.Parse(post.Body!)!;
            Assert.Equal("weather", body["projectId"]!.GetValue<string>());
            Assert.Equal("dec-wire", body["decisionId"]!.GetValue<string>());
            Assert.Equal(answer, body["answer"]!.GetValue<string>());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Let_the_lead_decide_posts_to_the_delegate_route()
    {
        var state = OneDecision(Decision("dec-2", "Really complicated?"));
        var service = new RecordingConnection { Snapshot = state };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            var card = Card(window, "Really complicated?");
            Press(Button(card, "Let the lead decide"));
            await Until(() => service.Calls.Any(call => call.Method == "POST"));
            var post = Assert.Single(service.Calls, call => call.Method == "POST");
            Assert.Equal("/api/decisions/delegate", post.Path);
            var body = JsonNode.Parse(post.Body!)!;
            Assert.Equal("dec-2", body["decisionId"]!.GetValue<string>());
            Assert.Equal("weather", body["projectId"]!.GetValue<string>());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Send_posts_the_trimmed_custom_answer_and_a_blank_send_does_nothing()
    {
        var state = OneDecision(Decision("dec-3", "What should the cache window be?"));
        var service = new RecordingConnection { Snapshot = state };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            var card = Card(window, "What should the cache window be?");
            var box = Assert.Single(card.GetVisualDescendants().OfType<TextBox>());
            foreach (var blank in new[] { "", "   ", " \t " })
            {
                box.Text = blank;
                Press(Button(card, "Send"));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(blank, box.Text);
                Assert.True(box.IsEnabled);
                Assert.True(Button(card, "Send").IsEnabled);
                Assert.DoesNotContain(service.Calls, call => call.Method == "POST");
            }
            box.Text = "  twelve minutes  ";
            Press(Button(card, "Send"));
            await Until(() => service.Calls.Any(call => call.Method == "POST"));
            var post = Assert.Single(service.Calls, call => call.Method == "POST");
            Assert.Equal("/api/decisions/answer", post.Path);
            var body = JsonNode.Parse(post.Body!)!;
            Assert.Equal("dec-3", body["decisionId"]!.GetValue<string>());
            Assert.Equal("weather", body["projectId"]!.GetValue<string>());
            Assert.Equal("twelve minutes", body["answer"]!.GetValue<string>());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Duplicate_presses_send_exactly_one_request_and_disable_every_control()
    {
        var state = OneDecision(Decision("dec-4", "Pick a cache window?", options: new JsonArray("yes", "no")));
        var service = new RecordingConnection { Snapshot = state };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            var card = Card(window, "Pick a cache window?");
            service.PendingPost = new TaskCompletionSource<EngineReply>();
            Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).Text = "Competing custom answer";
            Press(Button(card, "yes"));
            Press(Button(card, "yes"));
            Press(Button(card, "no"));
            Press(Button(card, "Let the lead decide"));
            Press(Button(card, "Send"));
            // Every control is disabled while a request is pending.
            Assert.All(card.GetVisualDescendants().OfType<Button>(), button => Assert.False(button.IsEnabled));
            Assert.False(Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).IsEnabled);
            // Only one POST reaches the server, even with four extra presses.
            Assert.Single(service.Calls, call => call.Method == "POST");
            service.PendingPost.SetResult(new EngineReply(200, "{\"ok\":true}"));
            await Until(() => FindCard(window, "Pick a cache window?") == null);
            Assert.Single(service.Calls, call => call.Method == "POST");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task A_pending_decision_does_not_block_another_decision()
    {
        var state = OneDecision(Decision("first", "First choice?"));
        state["projects"]![0]!["openDecisions"]!.AsArray().Add(Decision("second", "Second choice?"));
        var service = new RecordingConnection { Snapshot = state, PendingPost = new TaskCompletionSource<EngineReply>() };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            Press(Button(Card(window, "First choice?"), "Yes"));
            Press(Button(Card(window, "Second choice?"), "No"));
            await Until(() => service.Calls.Count(call => call.Method == "POST") == 2);
            var posts = service.Calls.Where(call => call.Method == "POST").ToArray();
            Assert.All(posts, post => Assert.Equal("/api/decisions/answer", post.Path));
            var bodies = posts.Select(post => JsonNode.Parse(post.Body!)!).ToArray();
            Assert.Equal(new[] { "first", "second" }, bodies.Select(body => body["decisionId"]!.GetValue<string>()));
            Assert.Equal(new[] { "yes", "no" }, bodies.Select(body => body["answer"]!.GetValue<string>()));
            Assert.All(bodies, body => Assert.Equal("weather", body["projectId"]!.GetValue<string>()));
            foreach (var heading in new[] { "First choice?", "Second choice?" })
            {
                var buttons = Card(window, heading).GetVisualDescendants().OfType<Button>().ToList();
                Assert.NotEmpty(buttons);
                Assert.All(buttons, button => Assert.False(button.IsEnabled));
            }
            service.PendingPost.SetResult(new EngineReply(200, "{\"ok\":true}"));
            await Until(() => FindCard(window, "First choice?") == null && FindCard(window, "Second choice?") == null);
            Assert.Equal(2, service.Calls.Count(call => call.Method == "POST"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Failed_save_shows_inline_error_keeps_custom_text_and_retry_succeeds()
    {
        var state = OneDecision(Decision("dec-5", "Which default region?", options: new JsonArray("yes", "no")));
        var service = new RecordingConnection { Snapshot = state, FailNextPost = true };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            var card = Card(window, "Which default region?");
            var box = Assert.Single(card.GetVisualDescendants().OfType<TextBox>());
            box.Text = "Europe";
            Press(Button(card, "yes"));
            await Until(() => Texts(window).Any(text => text.StartsWith("Could not save your answer", StringComparison.Ordinal)));
            window.UpdateLayout();
            // Controls are re-enabled for retry.
            var reopened = Card(window, "Which default region?");
            Assert.All(reopened.GetVisualDescendants().OfType<Button>(), button => Assert.True(button.IsEnabled));
            Assert.True(Assert.Single(reopened.GetVisualDescendants().OfType<TextBox>()).IsEnabled);
            // Typed text is preserved after re-render.
            Assert.Equal("Europe", Assert.Single(reopened.GetVisualDescendants().OfType<TextBox>()).Text);
            // Retry succeeds.
            Press(Button(Card(window, "Which default region?"), "yes"));
            await Until(() => service.Calls.Count(call => call.Method == "POST") == 2);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Failed_custom_save_preserves_the_exact_draft_and_successful_retry_removes_the_card()
    {
        var state = OneDecision(Decision("dec-custom", "Which format?"));
        var service = new RecordingConnection { Snapshot = state, FailNextPost = true };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            var card = Card(window, "Which format?");
            Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).Text = "  Keep both  ";
            Press(Button(card, "Send"));
            await Until(() => Texts(Card(window, "Which format?")).Any(text => text.StartsWith("Could not save your answer", StringComparison.Ordinal)));
            window.UpdateLayout();
            card = Card(window, "Which format?");
            Assert.Equal("  Keep both  ", Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).Text);
            var retryButtons = card.GetVisualDescendants().OfType<Button>().ToList();
            Assert.NotEmpty(retryButtons);
            Assert.All(retryButtons, button => Assert.True(button.IsEnabled));
            Assert.True(Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).IsEnabled);
            service.Snapshot = state.DeepClone();
            service.Snapshot["projects"]![0]!["openDecisions"] = new JsonArray();
            Press(Button(card, "Send"));
            await Until(() => service.Calls.Count(call => call.Method == "POST") == 2);
            await Until(() => FindCard(window, "Which format?") == null);
            var posts = service.Calls.Where(call => call.Method == "POST").ToArray();
            Assert.All(posts, post => Assert.Equal("Keep both", JsonNode.Parse(post.Body!)!["answer"]!.GetValue<string>()));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Stale_refresh_during_a_pending_request_keeps_controls_disabled_and_does_not_resend()
    {
        var state = OneDecision(Decision("dec-6", "Pick a cache window?", options: new JsonArray("yes", "no")));
        var service = new RecordingConnection { Snapshot = state };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            var card = Card(window, "Pick a cache window?");
            Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).Text = "  Keep my draft  ";
            service.PendingPost = new TaskCompletionSource<EngineReply>();
            Press(Button(card, "yes"));
            Assert.Single(service.Calls, call => call.Method == "POST");
            // A refresh briefly omits the decision, then an older snapshot brings it back.
            var omitted = state.DeepClone();
            omitted["projects"]![0]!["openDecisions"] = new JsonArray();
            window.Show(omitted);
            window.UpdateLayout();
            Assert.Null(FindCard(window, "Pick a cache window?"));
            window.Show(state);
            window.UpdateLayout();
            var refreshed = Card(window, "Pick a cache window?");
            Assert.All(refreshed.GetVisualDescendants().OfType<Button>(), button => Assert.False(button.IsEnabled));
            var box = Assert.Single(refreshed.GetVisualDescendants().OfType<TextBox>());
            Assert.False(box.IsEnabled);
            Assert.Equal("  Keep my draft  ", box.Text);
            // A click during the pending state sends nothing.
            Press(Button(refreshed, "yes"));
            Assert.Single(service.Calls, call => call.Method == "POST");
            service.Snapshot = omitted;
            service.PendingPost.SetResult(new EngineReply(200, "{\"ok\":true}"));
            await Until(() => FindCard(window, "Pick a cache window?") == null);
            Assert.Single(service.Calls, call => call.Method == "POST");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Project_switch_preserves_pending_draft_and_failure_for_retry_on_return()
    {
        var state = OneDecision(Decision("dec-7", "Pick a cache window?", options: new JsonArray("yes", "no")));
        state["projects"]![1]!["openDecisions"] = new JsonArray(new JsonObject
        {
            ["id"] = "dec-7", ["projectId"] = "notes", ["text"] = "Keep recipe notes?",
            ["at"] = "2026-11-11T15:55:00Z"
        });
        var service = new RecordingConnection { Snapshot = state, FailNextPost = true };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            var card = Card(window, "Pick a cache window?");
            Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).Text = "My weather draft";
            service.PendingPost = new TaskCompletionSource<EngineReply>();
            service.FailNextPost = false;
            Press(Button(card, "yes"));
            // Switch to another project while the request is in flight.
            var list = window.GetVisualDescendants().OfType<ListBox>().First();
            list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(item => Equals(item.Tag, "notes"));
            window.UpdateLayout();
            await Until(() => FindCard(window, "Keep recipe notes?") != null);
            var other = Card(window, "Keep recipe notes?");
            var otherButtons = other.GetVisualDescendants().OfType<Button>().ToList();
            Assert.NotEmpty(otherButtons);
            Assert.All(otherButtons, button => Assert.True(button.IsEnabled));
            Assert.Null(FindCard(window, "Pick a cache window?"));
            list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(item => Equals(item.Tag, "weather"));
            window.UpdateLayout();
            await Until(() => FindCard(window, "Pick a cache window?") != null);
            card = Card(window, "Pick a cache window?");
            Assert.Equal("My weather draft", Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).Text);
            var pendingButtons = card.GetVisualDescendants().OfType<Button>().ToList();
            Assert.NotEmpty(pendingButtons);
            Assert.All(pendingButtons, button => Assert.False(button.IsEnabled));
            list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(item => Equals(item.Tag, "notes"));
            window.UpdateLayout();
            // The pending request fails while the other project is selected.
            service.PendingPost.SetResult(new EngineReply(500, "{\"error\":\"later\"}"));
            list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(item => Equals(item.Tag, "weather"));
            window.UpdateLayout();
            await Until(() => FindCard(window, "Pick a cache window?") is { } retryCard
                && retryCard.GetVisualDescendants().OfType<Button>().All(button => button.IsEnabled));
            list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(item => Equals(item.Tag, "notes"));
            window.UpdateLayout();
            // The other project's view has no error strip after the failed request settles.
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(),
                tb => (tb.Text ?? "").StartsWith("Could not save your answer", StringComparison.Ordinal));
            Assert.Null(FindCard(window, "Pick a cache window?"));
            list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(item => Equals(item.Tag, "weather"));
            window.UpdateLayout();
            await Until(() => FindCard(window, "Pick a cache window?") != null);
            card = Card(window, "Pick a cache window?");
            Assert.Equal("My weather draft", Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).Text);
            Assert.Contains(Texts(card), text => text.StartsWith("Could not save your answer", StringComparison.Ordinal));
            Assert.All(card.GetVisualDescendants().OfType<Button>(), button => Assert.True(button.IsEnabled));
            service.PendingPost = null;
            service.Snapshot = state.DeepClone();
            service.Snapshot["projects"]![0]!["openDecisions"] = new JsonArray();
            Press(Button(card, "yes"));
            await Until(() => service.Calls.Count(call => call.Method == "POST") == 2);
            await Until(() => FindCard(window, "Pick a cache window?") == null);
            Assert.All(service.Calls.Where(call => call.Method == "POST"), post =>
                Assert.Equal("weather", JsonNode.Parse(post.Body!)!["projectId"]!.GetValue<string>()));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void English_and_italian_wording_appear_for_the_same_decision()
    {
        var old = Strings.CurrentLanguage;
        try
        {
            foreach (var language in new[] { "en", "it" })
            {
                Strings.CurrentLanguage = language;
                var state = OneDecision(Decision("d1", "Cache weather for fifteen minutes?", suggestion: "15 minutes", breaks: true));
                var window = Open(state);
                try
                {
                    var card = Card(window, "Cache weather for fifteen minutes?");
                    Assert.Contains(language == "en" ? "Lead asks for your decision" : "Il lead chiede una tua decisione", Texts(card));
                    Assert.Contains(language == "en" ? "Suggestion: 15 minutes" : "Suggerimento: 15 minutes", Texts(card));
                    Assert.Contains(language == "en" ? "Accept suggestion" : "Accetta suggerimento",
                        card.GetVisualDescendants().OfType<Button>().SelectMany(b => Texts(b)));
                    Assert.Contains(language == "en" ? "Let the lead decide" : "Lascia decidere al lead",
                        card.GetVisualDescendants().OfType<Button>().SelectMany(b => Texts(b)));
                    Assert.Contains(language == "en" ? "Send" : "Invia",
                        card.GetVisualDescendants().OfType<Button>().SelectMany(b => Texts(b)));
                    Assert.Contains(language == "en" ? "Yes" : "Sì",
                        card.GetVisualDescendants().OfType<Button>().SelectMany(b => Texts(b)));
                    Assert.Contains("No", card.GetVisualDescendants().OfType<Button>().SelectMany(b => Texts(b)));
                    Assert.Contains(language == "en" ? "Could break something" : "Potrebbe rompere qualcosa", Texts(card));
                    var box = Assert.Single(card.GetVisualDescendants().OfType<TextBox>());
                    var inputName = language == "en" ? "Or write your answer" : "Oppure scrivi la tua risposta";
                    Assert.Equal(inputName, box.Watermark);
                    Assert.Equal(inputName, AutomationProperties.GetName(box));
                    Assert.True(box.Focusable);
                    var buttons = card.GetVisualDescendants().OfType<Button>().ToList();
                    Assert.NotEmpty(buttons);
                    Assert.All(buttons, button =>
                    {
                        Assert.True(button.Focusable);
                        Assert.Equal(Texts(button).Single(), AutomationProperties.GetName(button));
                    });
                }
                finally { window.Close(); }
            }
        }
        finally { Strings.CurrentLanguage = old; }
    }

    // Owner, 31 December 2026: the box took one line and kept only the first line of a pasted answer, so a long answer had
    // to go in the chat with the lead.
    [AvaloniaFact]
    public async Task A_long_answer_with_many_lines_is_kept_whole_and_enter_sends_it()
    {
        var long1 = "Done. The new report is in artifacts/run/report.json.\n" + string.Join("\n", Enumerable.Range(1, 9).Select(i => $"{i}. Compare the choice and the probability of row {i} with the official model, and say it when one is missing."));
        var state = OneDecision(Decision("d-long", "The crew cannot go on without you. It needs the real comparison."));
        var service = new RecordingConnection { Snapshot = state };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            TextBox Box() => Assert.Single(Card(window, "The crew cannot go on without you. It needs the real comparison.").GetVisualDescendants().OfType<TextBox>());
            var empty = Box().Bounds.Height;
            Assert.True(empty >= 46, $"the empty box is as high as the one of the chat, not {empty}");
            await window.Clipboard!.SetTextAsync(long1);
            Box().Focus();
            Box().Paste();
            await Until(() => Box().Text?.Length > 0);
            window.UpdateLayout();
            Assert.Equal(long1, Box().Text!.ReplaceLineEndings("\n"));
            Assert.InRange(Box().Bounds.Height, empty + 60, 240);

            Box().CaretIndex = Box().Text!.Length;
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Shift);
            Assert.EndsWith("\n", Box().Text!.ReplaceLineEndings("\n"));
            Assert.DoesNotContain(service.Calls.ToArray(), call => call.Path == "/api/decisions/answer");
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await Until(() => service.Calls.ToArray().Any(call => call.Path == "/api/decisions/answer"));
            var sent = JsonNode.Parse(service.Calls.ToArray().First(call => call.Path == "/api/decisions/answer").Body!)!;
            Assert.Equal(long1, sent["answer"]!.GetValue<string>().ReplaceLineEndings("\n"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Every_button_and_the_text_box_have_an_automation_name()
    {
        var state = OneDecision(Decision("d1", "Pick a cache window?", options: new JsonArray("yes", "no")));
        var window = Open(state);
        try
        {
            var card = Card(window, "Pick a cache window?");
            var buttonNames = card.GetVisualDescendants().OfType<Button>()
                .Select(AutomationProperties.GetName).ToList();
            Assert.All(buttonNames, name => Assert.False(string.IsNullOrEmpty(name)));
            Assert.Equal(new[] { "yes", "no", "Let the lead decide", "Send" }, buttonNames);
            var box = Assert.Single(card.GetVisualDescendants().OfType<TextBox>());
            Assert.Equal("Or write your answer", AutomationProperties.GetName(box));
            Assert.True(box.Focusable);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("en", "Could not save your answer. Try again.")]
    [InlineData("it", "Non è stato possibile salvare la risposta. Riprova.")]
    public async Task Failed_save_uses_the_selected_language_for_the_inline_error(string language, string expected)
    {
        var old = Strings.CurrentLanguage;
        Strings.CurrentLanguage = language;
        try
        {
            var state = OneDecision(Decision("dec-error", "Choose a format"));
            var service = new RecordingConnection { Snapshot = state, FailNextPost = true };
            var window = Open(state);
            try
            {
                window.Connect(new PlanwharfApi(service));
                Press(Button(Card(window, "Choose a format"), language == "en" ? "Yes" : "Sì"));
                await Until(() => Texts(window).Any(text => text.StartsWith(expected, StringComparison.Ordinal)));
                window.UpdateLayout();
                var card = Card(window, "Choose a format");
                Assert.Contains(Texts(card), text => text.StartsWith(expected, StringComparison.Ordinal));
                Assert.True(Button(card, language == "en" ? "Yes" : "Sì").IsEnabled);
            }
            finally { window.Close(); }
        }
        finally { Strings.CurrentLanguage = old; }
    }

    [AvaloniaFact]
    public void A_decision_never_shows_twice_in_the_conversation_view()
    {
        var state = OneDecision(Decision("d1", "Pick a cache window?", suggestion: "15 minutes"));
        state["projects"]![0]!["megaTask"]!["status"] = "READY_FOR_APPROVAL";
        var window = Open(state);
        try
        {
            var cards = window.GetVisualDescendants().OfType<SectionCard>()
                .Where(c => Texts(c).FirstOrDefault() == "Pick a cache window?").ToList();
            Assert.Single(cards);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void The_box_stays_usable_at_narrow_widths()
    {
        var state = OneDecision(Decision("d1",
            "Should the forecast page keep the existing metric defaults when the person opens a forecast from another region and has not saved a preference yet?",
            suggestion: "Keep the existing Celsius default and let the person choose another unit later.",
            options: new JsonArray("Yes", "No")));
        var window = Open(state, width: 900);
        try
        {
            Assert.Equal(900, window.Bounds.Width);
            Assert.Equal(900, window.ClientSize.Width);
            var card = Card(window, Texts(window).First(t => t.StartsWith("Should the forecast", StringComparison.Ordinal)));
            foreach (var button in card.GetVisualDescendants().OfType<Button>())
            {
                var location = button.TranslatePoint(new Point(), card)!.Value;
                Assert.True(location.X + button.Bounds.Width <= card.Bounds.Width + 1,
                    $"Button '{Texts(button).FirstOrDefault()}' extends past the card edge.");
                Assert.True(button.Bounds.Height > 0);
            }
            var box = Assert.Single(card.GetVisualDescendants().OfType<TextBox>());
            Assert.True(box.Bounds.Width > 0);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("it")]
    public async Task Narrow_decisions_wrap_actions_and_errors_with_localized_accessible_names(string language)
    {
        var old = Strings.CurrentLanguage;
        Strings.CurrentLanguage = language;
        const string question = "Should the forecast page keep the existing metric defaults when the person opens a forecast from another region and has not saved a preference yet?";
        var options = new[]
        {
            "Keep metric defaults for every region until the person explicitly saves a different preference, including when a forecast is opened from a link to another region",
            "Use each region's saved preferences", "Offer both unit systems on the charts"
        };
        var state = OneDecision(Decision("wrap", question, suggestion: "Keep the existing Celsius default and let the person choose another unit later.",
            options: new JsonArray(options.Select(option => JsonValue.Create(option)).ToArray())));
        var error = string.Join(" ", Enumerable.Repeat("The sample service could not save this decision.", 8));
        var service = new RecordingConnection { Snapshot = state, FailNextPost = true, FailMessage = error };
        var window = Open(state, width: 900);
        try
        {
            window.Connect(new PlanwharfApi(service));
            var draft = string.Join(" ", Enumerable.Repeat("Preserve this custom answer exactly.", 12));
            Assert.Single(Card(window, question).GetVisualDescendants().OfType<TextBox>()).Text = draft;
            Press(Button(Card(window, question), options[0]));
            await Until(() => Texts(window).Any(text => text.Contains(error, StringComparison.Ordinal)));
            window.UpdateLayout();
            var card = Card(window, question);
            Assert.Equal(draft, Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).Text);
            Assert.Equal(900, window.Bounds.Width);
            var actions = Assert.Single(card.GetVisualDescendants().OfType<WrapPanel>());
            Assert.True(actions.Children.OfType<Button>().Select(button => button.Bounds.Y).Distinct().Count() > 1,
                "Choice and delegate actions should occupy multiple rows at 900px.");
            foreach (var control in card.GetVisualDescendants().OfType<Control>().Where(control => control is Avalonia.Controls.Button or TextBox && control.TemplatedParent is not ScrollBar))
            {
                Assert.True(control.IsEnabled && control.Focusable);
                Assert.True(control.Bounds.Width > 0 && control.Bounds.Height > 0);
                var location = control.TranslatePoint(default, card)!.Value;
                Assert.InRange(location.X, 0, card.Bounds.Width);
                Assert.InRange(location.X + control.Bounds.Width, 0, card.Bounds.Width + 1);
                var expected = control is Button button ? Texts(button).Single() : Strings.T("Or write your answer");
                Assert.Equal(expected, AutomationProperties.GetName(control));
            }
            // Recorded options present → no fallback Yes/No. Delegate + Send always present.
            Assert.DoesNotContain(language == "it" ? "Sì" : "Yes",
                card.GetVisualDescendants().OfType<Button>().Select(b => Texts(b).FirstOrDefault()));
            var longOption = Button(card, options[0]).GetVisualDescendants().OfType<TextBlock>().Single();
            Assert.Equal(Avalonia.Media.TextWrapping.Wrap, longOption.TextWrapping);
            Assert.True(longOption.Bounds.Height > 2 * longOption.FontSize,
                "The complete long recorded choice should wrap to multiple readable lines at 900px.");
            Assert.NotNull(Button(card, language == "it" ? "Lascia decidere al lead" : "Let the lead decide"));
            Assert.NotNull(Button(card, language == "it" ? "Invia" : "Send"));
            foreach (var text in card.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.Text == question || text.Text?.Contains(error, StringComparison.Ordinal) == true
                    || text.Text?.StartsWith(language == "it" ? "Suggerimento:" : "Suggestion:", StringComparison.Ordinal) == true))
            {
                Assert.Equal(Avalonia.Media.TextWrapping.Wrap, text.TextWrapping);
                Assert.True(text.Bounds.Height > 20);
                var location = text.TranslatePoint(default, card)!.Value;
                Assert.InRange(location.X + text.Bounds.Width, 0, card.Bounds.Width + 1);
            }
            Assert.Contains(Texts(card), text => text.StartsWith(Strings.T("Could not save your answer. Try again."), StringComparison.Ordinal));
        }
        finally { window.Close(); Strings.CurrentLanguage = old; }
    }

    [AvaloniaFact]
    public void Buttons_are_keyboard_focusable()
    {
        var state = OneDecision(Decision("d1", "Pick a cache window?", options: new JsonArray("yes", "no")));
        var window = Open(state);
        try
        {
            var card = Card(window, "Pick a cache window?");
            foreach (var button in card.GetVisualDescendants().OfType<Button>())
                Assert.True(button.Focusable, $"Button '{Texts(button).FirstOrDefault()}' is not focusable.");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void A_decision_from_another_project_never_appears_in_this_threads_box()
    {
        var state = SampleState.Working();
        state["projects"]![0]!["openDecisions"] = new JsonArray(Decision("own", "Here is mine?", suggestion: "Yes"));
        state["projects"]![1]!["openDecisions"] = new JsonArray(new JsonObject
        {
            ["id"] = "other",
            ["projectId"] = "notes",
            ["text"] = "This should not appear",
            ["suggestion"] = "It should not",
            ["at"] = "2026-11-11T15:55:00Z",
        });
        var window = Open(state);
        try
        {
            Assert.NotNull(FindCard(window, "Here is mine?"));
            Assert.Null(FindCard(window, "This should not appear"));
            Assert.DoesNotContain("This should not appear", Texts(window));
        }
        finally { window.Close(); }
    }

    // SampleState.DecisionThread() mirrors the fixture used by the 80b screenshot tests:
    // (a) recorded options + suggestion + breaks, (b) suggestion-only, (c) no recorded options/suggestion.
    [AvaloniaFact]
    public void SampleState_decision_thread_renders_three_boxes_in_conversation_order()
    {
        var state = SampleState.DecisionThread();
        var window = Open(state);
        try
        {
            var options = Card(window, "Which unit should the forecast charts use?");
            var suggestion = Card(window, "How long should the forecast cache last?");
            var free = Card(window, "Which city should appear first on the home screen?");

            Assert.Same(Palette.Warn, options.BorderBrush);
            Assert.Same(Palette.WarnSoft, options.Background);
            Assert.Same(Palette.Warn, suggestion.BorderBrush);
            Assert.Same(Palette.WarnSoft, suggestion.Background);
            Assert.Same(Palette.Warn, free.BorderBrush);
            Assert.Same(Palette.WarnSoft, free.Background);

            // The recorded-options card shows its four recorded choices and the breaks warning.
            var optionLabels = options.GetVisualDescendants().OfType<Button>()
                .Select(button => Texts(button).FirstOrDefault() ?? "").ToArray();
            Assert.Equal(new[] { "Celsius", "Fahrenheit", "Kelvin", "Keep the current project setting", "Let the lead decide", "Send" }, optionLabels);
            Assert.Contains("Could break something", Texts(options));
            Assert.Contains("Suggestion: Celsius with Fahrenheit labels", Texts(options));

            // The suggestion-only card falls back to Yes/No + Accept suggestion.
            var suggestionLabels = suggestion.GetVisualDescendants().OfType<Button>()
                .Select(button => Texts(button).FirstOrDefault() ?? "").ToArray();
            Assert.Equal(new[] { "Yes", "No", "Accept suggestion", "Let the lead decide", "Send" }, suggestionLabels);
            Assert.Contains("Suggestion: 15 minutes", Texts(suggestion));
            Assert.DoesNotContain("Could break something", Texts(suggestion));

            // The no-choice/no-suggestion card falls back to Yes/No only (no Accept suggestion).
            var freeLabels = free.GetVisualDescendants().OfType<Button>()
                .Select(button => Texts(button).FirstOrDefault() ?? "").ToArray();
            Assert.Equal(new[] { "Yes", "No", "Let the lead decide", "Send" }, freeLabels);
            Assert.DoesNotContain(Texts(free), text => text.StartsWith("Suggestion:", StringComparison.Ordinal));

            // Conversation order: options card (15:53) → suggestion card (15:54) → free card (15:55).
            var y1 = options.TranslatePoint(default, window)!.Value.Y;
            var y2 = suggestion.TranslatePoint(default, window)!.Value.Y;
            var y3 = free.TranslatePoint(default, window)!.Value.Y;
            Assert.True(y1 < y2 && y2 < y3, $"Decisions should render in chronological order: {y1}, {y2}, {y3}.");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Delegate_failure_shows_inline_error_preserves_draft_and_retry_succeeds()
    {
        var state = OneDecision(Decision("dec-del", "Pick a cache window?"));
        var service = new RecordingConnection { Snapshot = state, FailNextPost = true, FailMessage = "Delegate route refused" };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            var card = Card(window, "Pick a cache window?");
            Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).Text = "  Weather draft  ";
            Press(Button(card, "Let the lead decide"));
            await Until(() => Texts(window).Any(text => text.Contains("Delegate route refused", StringComparison.Ordinal)));
            window.UpdateLayout();
            card = Card(window, "Pick a cache window?");
            // Draft is preserved exactly (untrimmed).
            Assert.Equal("  Weather draft  ", Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).Text);
            Assert.Contains(Texts(card), text => text.StartsWith("Could not save your answer", StringComparison.Ordinal));
            // Controls re-enable for retry.
            Assert.All(card.GetVisualDescendants().OfType<Button>(), button => Assert.True(button.IsEnabled));
            Assert.True(Assert.Single(card.GetVisualDescendants().OfType<TextBox>()).IsEnabled);
            // Retry uses the delegate route and succeeds.
            service.Snapshot = state.DeepClone();
            service.Snapshot["projects"]![0]!["openDecisions"] = new JsonArray();
            Press(Button(card, "Let the lead decide"));
            await Until(() => service.Calls.Count(call => call.Method == "POST") == 2);
            var posts = service.Calls.Where(call => call.Method == "POST").ToArray();
            Assert.All(posts, post => Assert.Equal("/api/decisions/delegate", post.Path));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Successful_answer_triggers_a_queued_read_only_refresh_without_resending()
    {
        var state = OneDecision(Decision("dec-stale", "Pick a cache window?", options: new JsonArray("Yes", "No")));
        var service = new RecordingConnection { Snapshot = state };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            await Until(() => service.Calls.Any(call => call.Path.StartsWith("/api/orchestrator?", StringComparison.Ordinal)));
            var reads = service.Calls.Count(call => call.Path.StartsWith("/api/orchestrator?", StringComparison.Ordinal));
            Press(Button(Card(window, "Pick a cache window?"), "Yes"));
            await Until(() => service.Calls.Any(call => call.Method == "POST"));
            // After a confirmed save the renderer queues a fresh snapshot read — resolved truth removes the card.
            var resolved = state.DeepClone();
            resolved["projects"]![0]!["openDecisions"] = new JsonArray();
            service.Snapshot = resolved;
            await Until(() => service.Calls.Count(call => call.Path.StartsWith("/api/orchestrator?", StringComparison.Ordinal)) > reads);
            await Until(() => FindCard(window, "Pick a cache window?") == null);
            // Exactly one answer POST; the refresh never resends it.
            Assert.Single(service.Calls, call => call.Method == "POST");
        }
        finally { window.Close(); }
    }

    public static IEnumerable<object[]> LocalizedActions()
    {
        foreach (var language in new[] { "en", "it" })
        {
            foreach (var choice in new[] { "Celsius", "Fahrenheit", "Kelvin", "Keep the current project setting" })
                yield return new object[] { language, "recorded", choice, choice };
            yield return new object[] { language, "fallback", language == "it" ? "Sì" : "Yes", "yes" };
            yield return new object[] { language, "fallback", "No", "no" };
            yield return new object[] { language, "fallback", language == "it" ? "Accetta suggerimento" : "Accept suggestion", "accepted" };
            yield return new object[] { language, "delegate", language == "it" ? "Lascia decidere al lead" : "Let the lead decide", "" };
            yield return new object[] { language, "custom", language == "it" ? "Invia" : "Send", "Keep both" };
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(LocalizedActions))]
    public async Task Localized_actions_keep_recorded_text_original_ids_and_exact_wire_values(
        string language, string action, string label, string expected)
    {
        Strings.CurrentLanguage = language;
        const string decisionId = "original:decision-è";
        var choices = action == "recorded" ? new JsonArray(" Celsius ", "Fahrenheit", "Kelvin", "Keep the current project setting", "celsius") : null;
        var state = OneDecision(Decision(decisionId, "Which units?", "Keep both, or ask later", choices));
        var response = new TaskCompletionSource<EngineReply>();
        var service = new RecordingConnection { Snapshot = state, PendingPost = response };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            var card = Card(window, "Which units?");
            Assert.Equal(Strings.T("Lead asks for your decision") + ": Which units?", AutomationProperties.GetName(card));
            var box = Assert.Single(card.GetVisualDescendants().OfType<TextBox>());
            box.Text = "  Keep both  ";
            var button = Button(card, label);
            Assert.Equal(label, AutomationProperties.GetName(button));
            Press(button);
            var post = Assert.Single(service.Calls, call => call.Method == "POST");
            Assert.Equal(action == "delegate" ? "/api/decisions/delegate" : "/api/decisions/answer", post.Path);
            var body = JsonNode.Parse(post.Body!)!.AsObject();
            Assert.Equal("weather", body["projectId"]!.GetValue<string>());
            Assert.Equal(decisionId, body["decisionId"]!.GetValue<string>());
            Assert.Equal(action == "delegate" ? 2 : 3, body.Count);
            if (action == "delegate") Assert.False(body.ContainsKey("answer"));
            else Assert.Equal(expected, body["answer"]!.GetValue<string>());
            service.Snapshot = state.DeepClone();
            service.Snapshot["projects"]![0]!["openDecisions"] = new JsonArray();
            response.SetResult(new EngineReply(200, "{\"ok\":true}"));
            await Until(() => FindCard(window, "Which units?") == null);
            Assert.Single(service.Calls, call => call.Method == "POST");
        }
        finally { window.Close(); response.TrySetResult(new EngineReply(200, "{\"ok\":true}")); }
    }

    static void Key(MainWindow window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        window.UpdateLayout();
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("it")]
    public async Task Keyboard_navigation_reaches_actions_custom_input_and_send_and_activates_buttons(string language)
    {
        Strings.CurrentLanguage = language;
        var state = OneDecision(Decision("keyboard", "Keyboard choice?", "Keep both"));
        var response = new TaskCompletionSource<EngineReply>();
        var service = new RecordingConnection { Snapshot = state, PendingPost = response };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            var card = Card(window, "Keyboard choice?");
            var actions = card.GetVisualDescendants().OfType<Button>().ToArray();
            var box = Assert.Single(card.GetVisualDescendants().OfType<TextBox>());
            Assert.True(actions[0].Focus());
            foreach (var target in new Control[] { actions[1], actions[2], actions[3], box, actions[4] })
            {
                Key(window, PhysicalKey.Tab);
                Assert.Same(target, window.FocusManager!.GetFocusedElement());
            }
            // Blank custom input is ignored by actual keyboard activation too.
            Key(window, PhysicalKey.Enter);
            Assert.DoesNotContain(service.Calls, call => call.Method == "POST");
            Key(window, PhysicalKey.Tab, RawInputModifiers.Shift);
            Assert.Same(box, window.FocusManager!.GetFocusedElement());
            Assert.True(actions[0].Focus());
            Key(window, PhysicalKey.Space);
            Assert.All(actions, button => Assert.False(button.IsEnabled));
            Assert.False(box.IsEnabled);
            var post = Assert.Single(service.Calls, call => call.Method == "POST");
            Assert.Equal("/api/decisions/answer", post.Path);
            Assert.Equal("yes", JsonNode.Parse(post.Body!)!["answer"]!.GetValue<string>());
            Assert.Equal("keyboard", JsonNode.Parse(post.Body!)!["decisionId"]!.GetValue<string>());
            Assert.Equal("weather", JsonNode.Parse(post.Body!)!["projectId"]!.GetValue<string>());
            response.SetResult(new EngineReply(500, "{\"error\":\"Keyboard retry\"}"));
            await Until(() => Texts(window).Any(text => text.Contains("Keyboard retry", StringComparison.Ordinal)));
            window.UpdateLayout();
            card = Card(window, "Keyboard choice?");
            box = Assert.Single(card.GetVisualDescendants().OfType<TextBox>());
            box.Text = "  Keep both  ";
            Assert.True(Button(card, Strings.T("Send")).Focus());
            service.PendingPost = null;
            // The decision is gone only once the answer has arrived: the window reads by itself every 2 seconds, and a
            // reading just before the key took the card away, so nothing was sent (Windows CI, 26 December 2026).
            service.Answered = () =>
            {
                service.Snapshot = state.DeepClone();
                service.Snapshot["projects"]![0]!["openDecisions"] = new JsonArray();
            };
            await Refresh(window);
            Key(window, PhysicalKey.Enter);
            await Until(() => FindCard(window, "Keyboard choice?") == null);
            var posts = service.Calls.Where(call => call.Method == "POST").ToArray();
            Assert.Equal(2, posts.Length);
            Assert.Equal("Keep both", JsonNode.Parse(posts[1].Body!)!["answer"]!.GetValue<string>());
        }
        finally { window.Close(); response.TrySetResult(new EngineReply(200, "{\"ok\":true}")); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Save_completing_in_another_project_preserves_its_draft_with_a_reused_decision_id(bool delegateAnswer)
    {
        var state = OneDecision(Decision("shared", "Weather decision?"));
        var otherDecision = Decision("shared", "Notes decision?");
        otherDecision["projectId"] = "notes";
        state["projects"]![1]!["openDecisions"] = new JsonArray(otherDecision);
        var response = new TaskCompletionSource<EngineReply>();
        var service = new RecordingConnection { Snapshot = state, PendingPost = response };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            var weather = Card(window, "Weather decision?");
            Assert.Single(weather.GetVisualDescendants().OfType<TextBox>()).Text = "  Weather draft  ";
            var oldAction = Button(weather, delegateAnswer ? "Let the lead decide" : "Send");
            Press(oldAction);
            SelectProject(window, "notes");
            var notes = Card(window, "Notes decision?");
            var notesBox = Assert.Single(notes.GetVisualDescendants().OfType<TextBox>());
            Assert.True(string.IsNullOrEmpty(notesBox.Text));
            Assert.All(notes.GetVisualDescendants().OfType<Button>(), button => Assert.True(button.IsEnabled));
            notesBox.Text = "  Notes draft  ";
            Dispatcher.UIThread.RunJobs();
            SelectProject(window, "weather");
            weather = Card(window, "Weather decision?");
            Assert.Equal("  Weather draft  ", Assert.Single(weather.GetVisualDescendants().OfType<TextBox>()).Text);
            Assert.All(weather.GetVisualDescendants().OfType<Button>(), button => Assert.False(button.IsEnabled));
            SelectProject(window, "notes");
            Assert.Null(oldAction.GetVisualRoot());
            service.Snapshot = state.DeepClone();
            service.Snapshot["projects"]![0]!["openDecisions"] = new JsonArray();
            response.SetResult(new EngineReply(200, "{\"ok\":true}"));
            await Until(() => !Field<HashSet<(string, string)>>(window, "decisionPending").Contains(("weather", "shared")));
            window.UpdateLayout();
            notes = Card(window, "Notes decision?");
            Assert.Equal("  Notes draft  ", Assert.Single(notes.GetVisualDescendants().OfType<TextBox>()).Text);
            Assert.All(notes.GetVisualDescendants().OfType<Button>(), button => Assert.True(button.IsEnabled));
            Assert.DoesNotContain(Texts(notes), text => text.StartsWith("Could not save your answer", StringComparison.Ordinal));
            SelectProject(window, "weather");
            Assert.Null(FindCard(window, "Weather decision?"));
            Assert.False(Field<Dictionary<(string, string), string>>(window, "decisionDraft").ContainsKey(("weather", "shared")));
            Assert.False(oldAction.IsEnabled);
            Press(oldAction);
            var post = Assert.Single(service.Calls, call => call.Method == "POST");
            Assert.Equal(delegateAnswer ? "/api/decisions/delegate" : "/api/decisions/answer", post.Path);
            Assert.Equal("weather", JsonNode.Parse(post.Body!)!["projectId"]!.GetValue<string>());
            Assert.Equal("shared", JsonNode.Parse(post.Body!)!["decisionId"]!.GetValue<string>());
            if (!delegateAnswer) Assert.Equal("Weather draft", JsonNode.Parse(post.Body!)!["answer"]!.GetValue<string>());
            SelectProject(window, "notes");
            Assert.Equal("  Notes draft  ", Assert.Single(Card(window, "Notes decision?").GetVisualDescendants().OfType<TextBox>()).Text);
        }
        finally { window.Close(); response.TrySetResult(new EngineReply(200, "{\"ok\":true}")); }
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("it")]
    public async Task Unusable_options_fall_back_to_recorded_choices_without_translating_their_values(string language)
    {
        Strings.CurrentLanguage = language;
        var decision = Decision("choices", "Choose detail", options: new JsonArray(null, 7, " "));
        decision["choices"] = new JsonArray(" Compact ", "Detailed", "COMPACT");
        var state = OneDecision(decision);
        var response = new TaskCompletionSource<EngineReply>();
        var service = new RecordingConnection { Snapshot = state, PendingPost = response };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            var card = Card(window, "Choose detail");
            Assert.Equal(new[] { "Compact", "Detailed", Strings.T("Let the lead decide"), Strings.T("Send") },
                card.GetVisualDescendants().OfType<Button>().SelectMany(Texts));
            Press(Button(card, "Compact"));
            var post = Assert.Single(service.Calls, call => call.Method == "POST");
            Assert.Equal("/api/decisions/answer", post.Path);
            var body = JsonNode.Parse(post.Body!)!;
            Assert.Equal("weather", body["projectId"]!.GetValue<string>());
            Assert.Equal("choices", body["decisionId"]!.GetValue<string>());
            Assert.Equal("Compact", body["answer"]!.GetValue<string>());
            response.SetResult(new EngineReply(200, "{\"ok\":true}"));
            await Until(() => FindCard(window, "Choose detail") == null);
        }
        finally { window.Close(); response.TrySetResult(new EngineReply(200, "{\"ok\":true}")); }
    }

    [AvaloniaTheory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Orange_boundary_and_danger_cue_use_the_current_theme_in_card_and_plain_modes(bool dark, bool cards)
    {
        var previousDark = Palette.Dark;
        var previousInk = Palette.ColorOf(Palette.Text).ToString();
        var previousAccent = Palette.Accents.FirstOrDefault(item =>
            Avalonia.Media.Color.Parse(previousDark ? item.Dark : item.Light) == Palette.ColorOf(Palette.Accent)).Key;
        var previousCards = Look.SectionCards;
        var previousTheme = Application.Current!.RequestedThemeVariant;
        try
        {
            Palette.Apply(dark, null);
            Look.SectionCards = cards;
            Application.Current.RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
            var window = Open(OneDecision(Decision("theme", "Risky choice?", breaks: true)));
            try
            {
                var card = Card(window, "Risky choice?");
                Assert.Equal(cards, card.IsCard);
                Assert.Same(Palette.Warn, card.BorderBrush);
                Assert.Same(Palette.WarnSoft, card.Background);
                Assert.Equal(new Thickness(1), card.BorderThickness);
                var cue = card.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "Could break something");
                Assert.Same(Palette.Danger, cue.Foreground);
                var strip = Assert.IsType<Border>(cue.Parent);
                Assert.Same(Palette.Danger, strip.BorderBrush);
                Assert.Same(Palette.DangerSoft, strip.Background);
                Assert.NotEqual(Palette.ColorOf(card.Background!), Palette.ColorOf(strip.Background!));
            }
            finally { window.Close(); }
        }
        finally
        {
            Look.SectionCards = previousCards;
            Application.Current.RequestedThemeVariant = previousTheme;
            Palette.Apply(previousDark, previousInk, previousAccent);
        }
    }

    [AvaloniaFact]
    public void Typing_and_unchanged_refresh_keep_the_same_focused_input_and_scroll_offset()
    {
        var state = OneDecision(Decision("typing", "Choose a format"));
        for (var i = 0; i < 12; i++)
            state["projects"]![0]!["openDecisions"]!.AsArray().Add(Decision($"padding-{i}", $"Padding decision {i}"));
        var service = new RecordingConnection { Snapshot = state };
        var window = Open(state);
        try
        {
            window.Connect(new PlanwharfApi(service));
            Dispatcher.UIThread.RunJobs();
            var card = Card(window, "Choose a format");
            var box = Assert.Single(card.GetVisualDescendants().OfType<TextBox>());
            Assert.True(box.Focus());
            var scroll = card.GetVisualAncestors().OfType<ScrollViewer>().First();
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height + 400);
            scroll.Offset = new Vector(0, 200);
            window.UpdateLayout();
            var offset = scroll.Offset;
            box.Text = "  A custom answer with spaces  ";
            Dispatcher.UIThread.RunJobs();
            window.Show(state.DeepClone());
            window.UpdateLayout();
            Assert.Same(card, Card(window, "Choose a format"));
            Assert.Same(box, window.FocusManager!.GetFocusedElement());
            Assert.Equal("  A custom answer with spaces  ", box.Text);
            Assert.InRange(Math.Abs(scroll.Offset.Y - offset.Y), 0, 1);
            Assert.DoesNotContain(service.Calls, call => call.Method == "POST");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Equal_length_question_changes_reconstruct_the_heading_and_automation_name()
    {
        var state = OneDecision(Decision("question-sig", "Choose format A"));
        var window = Open(state);
        try
        {
            var oldCard = Card(window, "Choose format A");
            state["projects"]![0]!["openDecisions"]![0]!["text"] = "Choose format B";
            window.Show(state);
            window.UpdateLayout();
            Assert.Null(FindCard(window, "Choose format A"));
            var current = Card(window, "Choose format B");
            Assert.NotSame(oldCard, current);
            Assert.Equal("Lead asks for your decision: Choose format B", AutomationProperties.GetName(current));
        }
        finally { window.Close(); }
    }
}
