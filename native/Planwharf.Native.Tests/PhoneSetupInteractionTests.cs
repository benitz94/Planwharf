using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public sealed class PhoneSetupInteractionTests
{
    sealed class Connection : IEngineConnection
    {
        public readonly List<JsonNode> Saves = [];
        public readonly TaskCompletionSource CheckStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource ReleaseCheck = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Checks;
        public string PollState = "not_checked";
        JsonNode phone = JsonNode.Parse("""{"language":"en","ntfy":{"enabled":false,"topic":"sample-alerts"},"telegram":{"enabled":false,"startCode":"pw-sample"}}""")!;

        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public async Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
        {
            if (path == "/api/settings/phone")
            {
                if (method == "POST")
                {
                    var patch = JsonNode.Parse(jsonBody!)!;
                    Saves.Add(patch);
                    phone["telegram"]!["enabled"] = patch["telegram"]!["enabled"]!.DeepClone();
                    phone["telegram"]!["tokenConfigured"] = true;
                    phone["telegram"]!["tokenPreview"] = "synt...oken";
                }
                return new EngineReply(200, phone.ToJsonString());
            }
            if (path == "/api/settings/phone/poll")
            {
                if (method == "POST")
                {
                    Checks++;
                    CheckStarted.TrySetResult();
                    await ReleaseCheck.Task;
                    PollState = "no_message";
                }
                return new EngineReply(200, new JsonObject { ["state"] = PollState }.ToJsonString());
            }
            return new EngineReply(200, SampleState.Working().ToJsonString());
        }
    }

    [AvaloniaFact]
    public async Task One_button_saves_token_and_switch_before_checking_and_does_not_repeat_a_pending_save()
    {
        var connection = new Connection();
        var window = new MainWindow("test");
        window.Show();
        try
        {
            window.Connect(new PlanwharfApi(connection));
            window.OpenSide("settings");
            window.UpdateLayout();
            var token = window.GetVisualDescendants().OfType<TextBox>().Single(c => c.PasswordChar == '●');
            token.Text = "  synthetic-token  ";
            var toggle = window.GetVisualDescendants().OfType<ToggleSwitch>().Single(c => Equals(c.OnContent, "Telegram bot"));
            toggle.IsChecked = true;
            Button Save() => window.GetVisualDescendants().OfType<Button>().Single(c =>
                c.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Save and check connection"));
            var save = Save();
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await connection.CheckStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(save.IsEnabled);
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var patch = Assert.Single(connection.Saves);
            Assert.Equal("synthetic-token", patch["telegramToken"]!.GetValue<string>());
            Assert.True(patch["telegram"]!["enabled"]!.GetValue<bool>());
            Assert.Equal("sample-alerts", patch["ntfy"]!["topic"]!.GetValue<string>());
            Assert.Equal(1, connection.Checks);
            Assert.True(string.IsNullOrEmpty(token.Text));
            connection.ReleaseCheck.SetResult();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && (!save.IsEnabled || !window.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text == "No message yet. Send this code to your bot, then check again."))) await Task.Delay(20);
            Assert.True(save.IsEnabled);
            window.UpdateLayout();
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text == "No message yet. Send this code to your bot, then check again.");
            Save().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, connection.Saves.Count);
            Assert.Null(connection.Saves[1]["telegramToken"]);
        }
        finally { connection.ReleaseCheck.TrySetResult(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task Background_poll_status_appears_without_discarding_an_unsaved_token()
    {
        var connection = new Connection();
        var window = new MainWindow("test");
        window.Show();
        try
        {
            window.Connect(new PlanwharfApi(connection));
            window.OpenSide("settings");
            window.UpdateLayout();
            var token = window.GetVisualDescendants().OfType<TextBox>().Single(c => c.PasswordChar == '●');
            token.Text = "unsaved-token";
            connection.PollState = "conflict";
            var deadline = DateTime.UtcNow.AddSeconds(6);
            while (DateTime.UtcNow < deadline && !window.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => (t.Text ?? "").StartsWith("Telegram Conflict:", StringComparison.Ordinal))) await Task.Delay(20);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                t => (t.Text ?? "").StartsWith("Telegram Conflict:", StringComparison.Ordinal));
            Assert.Same(token, window.GetVisualDescendants().OfType<TextBox>().Single(c => c.PasswordChar == '●'));
            Assert.Equal("unsaved-token", token.Text);
            Assert.Empty(connection.Saves);
            Assert.Equal(0, connection.Checks);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task A_background_refresh_does_not_replace_a_newer_connection_check()
    {
        var connection = new RefreshConnection();
        var window = await OpenPhone(connection);
        try
        {
            connection.HoldGets = true;
            await connection.GetHeld.Task.WaitAsync(TimeSpan.FromSeconds(5));
            TypeToken(window, "synthetic-token");
            ClickSave(window);
            await WaitFor(window, "Telegram Conflict:", TimeSpan.FromSeconds(5));
            connection.ReleaseGet.SetResult();
            await Task.Delay(250);
            window.UpdateLayout();
            Assert.True(HasPrefix(window, "Telegram Conflict:"));
            Assert.False(HasPrefix(window, "No message yet."));
        }
        finally { connection.ReleaseGet.TrySetResult(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task A_failed_check_shows_why_and_a_late_refresh_keeps_that_reason()
    {
        var connection = new RefreshConnection { FailCheck = true };
        var window = await OpenPhone(connection);
        try
        {
            connection.HoldGets = true;
            await connection.GetHeld.Task.WaitAsync(TimeSpan.FromSeconds(5));
            TypeToken(window, "synthetic-token");
            ClickSave(window);
            await WaitFor(window, "Could not reach Telegram.", TimeSpan.FromSeconds(5));
            Assert.True(SaveButton(window).IsEnabled);
            Assert.True(string.IsNullOrEmpty(TokenBox(window).Text));
            Assert.Single(connection.Saves);
            connection.ReleaseGet.SetResult();
            await Task.Delay(250);
            window.UpdateLayout();
            Assert.True(HasPrefix(window, "Could not reach Telegram."));
            Assert.False(HasPrefix(window, "No message yet."));
            Assert.False(HasPrefix(window, "Save and check the connection to see whether"));
        }
        finally { connection.ReleaseGet.TrySetResult(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task An_empty_check_result_is_shown_as_unreachable()
    {
        var connection = new RefreshConnection { CheckBody = "{}" };
        var window = await OpenPhone(connection);
        try
        {
            TypeToken(window, "synthetic-token");
            ClickSave(window);
            await WaitFor(window, "Could not reach Telegram.", TimeSpan.FromSeconds(5));
            Assert.True(SaveButton(window).IsEnabled);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task A_blank_token_is_not_sent_and_a_failed_save_keeps_what_was_typed()
    {
        var connection = new RefreshConnection();
        var window = await OpenPhone(connection);
        try
        {
            TypeToken(window, "   \t  ");
            ClickSave(window);
            await WaitSaveEnabled(window, TimeSpan.FromSeconds(5));
            Assert.Null(Assert.Single(connection.Saves)["telegramToken"]);

            connection.FailSave = true;
            TypeToken(window, "keep-this-token");
            ClickSave(window);
            await WaitFor(window, "Phone settings could not be saved.", TimeSpan.FromSeconds(5));
            Assert.Equal("keep-this-token", TokenBox(window).Text);
            Assert.True(SaveButton(window).IsEnabled);
            Assert.Single(connection.Saves);
        }
        finally { window.Close(); }
    }

    sealed class RefreshConnection : IEngineConnection
    {
        public readonly List<JsonNode> Saves = [];
        public int PhoneReads;
        public int PollInFlight;
        public bool HoldGets;
        public bool FailCheck;
        public bool FailSave;
        public string? CheckBody;
        public readonly TaskCompletionSource GetHeld = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource ReleaseGet = new(TaskCreationOptions.RunContinuationsAsynchronously);
        JsonNode phone = JsonNode.Parse("""{"language":"en","ntfy":{"enabled":false,"topic":"sample-alerts"},"telegram":{"enabled":false,"startCode":"pw-sample"}}""")!;

        public Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public async Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default)
        {
            if (path == "/api/settings/phone")
            {
                if (method == "GET") PhoneReads++;
                if (method == "POST")
                {
                    if (FailSave) throw new InvalidOperationException("Phone settings could not be saved.");
                    var patch = JsonNode.Parse(jsonBody!)!;
                    Saves.Add(patch);
                    phone["ntfy"]!["enabled"] = patch["ntfy"]!["enabled"]!.DeepClone();
                    phone["ntfy"]!["topic"] = patch["ntfy"]!["topic"]!.DeepClone();
                    phone["telegram"]!["enabled"] = patch["telegram"]!["enabled"]!.DeepClone();
                    if (patch["telegramToken"] is JsonValue token && token.GetValue<string>().Length > 0)
                    {
                        phone["telegram"]!["tokenConfigured"] = true;
                        phone["telegram"]!["tokenPreview"] = "synt...oken";
                    }
                }
                return new EngineReply(200, phone.ToJsonString());
            }
            if (path == "/api/settings/phone/poll" && method == "GET")
            {
                PollInFlight++;
                try
                {
                    if (HoldGets)
                    {
                        GetHeld.TrySetResult();
                        await ReleaseGet.Task;
                        return new EngineReply(200, """{"state":"no_message"}""");
                    }
                    return new EngineReply(200, """{"state":"not_checked"}""");
                }
                finally { PollInFlight--; }
            }
            if (path == "/api/settings/phone/poll")
            {
                if (FailCheck) throw new InvalidOperationException("synthetic-token connection reset");
                return new EngineReply(200, CheckBody ?? """{"state":"conflict"}""");
            }
            return new EngineReply(200, SampleState.Working().ToJsonString());
        }
    }

    static async Task<MainWindow> OpenPhone(RefreshConnection connection)
    {
        var window = new MainWindow("test");
        window.Show();
        window.Connect(new PlanwharfApi(connection));
        window.OpenSide("settings");
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !(connection.PhoneReads >= 1 && connection.PollInFlight == 0
            && Has(window, "Save and check the connection to see whether Telegram is ready.")))
            await Task.Delay(20);
        Assert.True(connection.PhoneReads >= 1);
        Assert.Equal(0, connection.PollInFlight);
        Assert.True(Has(window, "Save and check the connection to see whether Telegram is ready."));
        return window;
    }

    static void TypeToken(MainWindow window, string token)
    {
        TokenBox(window).Text = token;
        window.GetVisualDescendants().OfType<ToggleSwitch>().Single(c => Equals(c.OnContent, "Telegram bot")).IsChecked = true;
    }

    static TextBox TokenBox(MainWindow window) => window.GetVisualDescendants().OfType<TextBox>().Single(c => c.PasswordChar == '●');
    static Button SaveButton(MainWindow window) => window.GetVisualDescendants().OfType<Button>().Single(c =>
        c.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Save and check connection"));
    static void ClickSave(MainWindow window) => SaveButton(window).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    static async Task WaitSaveEnabled(MainWindow window, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var button = window.GetVisualDescendants().OfType<Button>().SingleOrDefault(c =>
                c.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Save and check connection"));
            if (button is { IsEnabled: true }) return;
            await Task.Delay(20);
        }
        Assert.Fail("Save and check connection did not become ready.");
    }
    static bool Has(MainWindow window, string text) => window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text);
    static bool HasPrefix(MainWindow window, string prefix) => window.GetVisualDescendants().OfType<TextBlock>().Any(t =>
        (t.Text ?? "").StartsWith(prefix, StringComparison.Ordinal));

    static async Task WaitFor(MainWindow window, string prefix, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline && !HasPrefix(window, prefix)) await Task.Delay(20);
        window.UpdateLayout();
        Assert.True(HasPrefix(window, prefix));
    }
}
