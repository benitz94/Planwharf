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
}
