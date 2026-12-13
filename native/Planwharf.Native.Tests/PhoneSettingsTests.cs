using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public class PhoneSettingsTests
{
    [AvaloniaFact]
    public void Phone_keeps_notification_controls_without_local_model_controls()
    {
        var window = new MainWindow("Job 77 setup sample") { Width = 1280, Height = 1100 };
        window.Show();
        try
        {
            window.Show(SampleState.Working());
            window.OpenSide("settings");
            window.ShowSettings(new JsonObject(), new JsonArray(), new JsonObject(), JsonNode.Parse("""
                {"ntfy":{"topic":"sample-alerts"},"telegram":{"startCode":"pw-test"},
                 "ollama":{"enabled":true,"model":"legacy-local-model"}}
                """));
            window.UpdateLayout();
            var controls = window.GetVisualDescendants().ToList();
            Assert.Contains(controls.OfType<ToggleSwitch>(), c => Equals(c.OnContent, Strings.T("Telegram bot")));
            Assert.Contains(controls.OfType<TextBlock>(), c => c.Text == "Save and check connection");
            var texts = controls.OfType<TextBlock>().Select(c => c.Text).ToList();
            Assert.True(texts.IndexOf("1. Paste the bot token") < texts.IndexOf("2. Turn Telegram on"));
            Assert.True(texts.IndexOf("2. Turn Telegram on") < texts.IndexOf("3. Send this code"));
            Assert.Contains("1. Paste the bot token", texts);
            Assert.Contains("3. Send this code", texts);
            Assert.Contains(controls.OfType<TextBox>(), c => c.PasswordChar == '●' && c.Text is null or "");
            Assert.Contains(controls.OfType<TextBlock>(), c => c.Text == Strings.T("Send test alert"));
            Assert.DoesNotContain(controls.OfType<ToggleSwitch>(), c => Equals(c.OnContent, "Local replies"));
            Assert.DoesNotContain(controls.OfType<TextBox>(), c => c.Text == "legacy-local-model" || c.Watermark == "qwen2.5:3b");
            Assert.DoesNotContain(controls.OfType<TextBlock>(), c => c.Text == "Test local model");
            // Scroll the actual Settings panel to Phone so the screenshot records the setup.
            var heading = controls.OfType<TextBlock>().Last(c => c.Text == "Phone");
            var scroll = heading.GetVisualAncestors().OfType<ScrollViewer>().First();
            var point = heading.TranslatePoint(new Point(), (Visual)scroll.Content!)!.Value;
            scroll.Offset = new Vector(0, point.Y - 16);
            window.UpdateLayout();
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var output = Path.Combine(AppContext.BaseDirectory, "phone-settings.png");
            frame.Save(output);
            Assert.True(new FileInfo(output).Length > 10_000);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("wrong_token", "Wrong bot token. Copy the token from @BotFather and save again.", "Token del bot errato. Copia il token da @BotFather e salva di nuovo.")]
    [InlineData("conflict", "Telegram Conflict: another app, computer or webhook is using this bot. Stop the other listener and try again.", "Conflitto Telegram: un’altra app, un altro computer o un webhook sta usando questo bot. Ferma l’altro servizio e riprova.")]
    [InlineData("no_message", "No message yet. Send this code to your bot, then check again.", "Ancora nessun messaggio. Invia questo codice al tuo bot, poi verifica di nuovo.")]
    [InlineData("connected", "Telegram is connected.", "Telegram è connesso.")]
    [InlineData("disabled", "Turn Telegram on, then save and check the connection.", "Attiva Telegram, poi salva e verifica la connessione.")]
    [InlineData("missing_token", "Paste the bot token, then save and check the connection.", "Incolla il token del bot, poi salva e verifica la connessione.")]
    [InlineData("not_checked", "Save and check the connection to see whether Telegram is ready.", "Salva e verifica la connessione per sapere se Telegram è pronto.")]
    [InlineData("unavailable", "Could not reach Telegram. Check your connection and try again.", "Impossibile raggiungere Telegram. Controlla la connessione e riprova.")]
    [InlineData("weird", "Could not reach Telegram. Check your connection and try again.", "Impossibile raggiungere Telegram. Controlla la connessione e riprova.")]
    [InlineData("", "Could not reach Telegram. Check your connection and try again.", "Impossibile raggiungere Telegram. Controlla la connessione e riprova.")]
    public void Every_setup_message_is_visible_in_English_and_Italian(string state, string english, string italian)
    {
        var window = new MainWindow("test");
        window.Show();
        try
        {
            window.Show(SampleState.Working());
            window.OpenSide("settings");
            foreach (var (language, expected) in new[] { ("en", english), ("it", italian) })
            {
                window.ShowSettings(new JsonObject(), new JsonArray(), new JsonObject(), new JsonObject
                {
                    ["language"] = language,
                    ["telegram"] = new JsonObject { ["enabled"] = true, ["startCode"] = "pw-sample" }
                }, telegramPollState: state);
                window.UpdateLayout();
                var text = window.GetVisualDescendants().OfType<TextBlock>().Select(c => c.Text).ToArray();
                Assert.Contains(expected, text);
                Assert.Contains(language == "it" ? "1. Incolla il token del bot" : "1. Paste the bot token", text);
                Assert.Contains(language == "it" ? "2. Attiva Telegram" : "2. Turn Telegram on", text);
                Assert.Contains(language == "it" ? "3. Invia questo codice" : "3. Send this code", text);
                Assert.Contains(language == "it" ? "Salva e verifica la connessione" : "Save and check connection", text);
            }
        }
        finally { window.Close(); }
    }
}
