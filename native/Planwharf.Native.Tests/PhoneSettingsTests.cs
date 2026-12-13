using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Native.Tests;

public class PhoneSettingsTests
{
    [AvaloniaFact]
    public void Phone_keeps_notification_controls_without_local_model_controls()
    {
        var window = new MainWindow("test") { Height = 1700 };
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
            Assert.Contains(controls.OfType<TextBlock>(), c => c.Text == Strings.T("Save Phone settings"));
            Assert.Contains(controls.OfType<TextBlock>(), c => c.Text == Strings.T("Send test alert"));
            Assert.DoesNotContain(controls.OfType<ToggleSwitch>(), c => Equals(c.OnContent, "Local replies"));
            Assert.DoesNotContain(controls.OfType<TextBox>(), c => c.Text == "legacy-local-model" || c.Watermark == "qwen2.5:3b");
            Assert.DoesNotContain(controls.OfType<TextBlock>(), c => c.Text == "Test local model");
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var output = Path.Combine(AppContext.BaseDirectory, "phone-settings.png");
            frame.Save(output);
            Assert.True(new FileInfo(output).Length > 10_000);
        }
        finally { window.Close(); }
    }
}
