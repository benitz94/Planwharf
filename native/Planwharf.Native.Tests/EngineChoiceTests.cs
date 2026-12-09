using System.Text.Json.Nodes;
using Planwharf.Engine;
using Planwharf.Native;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

// Temporary preferences file only — never the owner's native-window.json.
public sealed class EngineChoiceTests : IDisposable
{
    readonly string previousFile = Prefs.File;
    readonly string previousTheme = Prefs.Theme, previousInk = Prefs.Ink, previousAccent = Prefs.Accent;
    readonly AlertOptions previousAlerts = Prefs.Alerts;
    readonly string previousEngine = Prefs.Engine;
    readonly string directory = Path.Combine(AppContext.BaseDirectory, "engine-choice-" + Guid.NewGuid().ToString("N"));

    public EngineChoiceTests()
    {
        Directory.CreateDirectory(directory);
        Prefs.File = Path.Combine(directory, "native-window.json");
        Prefs.Load();
    }

    public void Dispose()
    {
        Prefs.File = previousFile;
        Prefs.Load();
        // Restore the process-wide prefs that other tests may rely on.
        Prefs.Save(theme: previousTheme, ink: previousInk, accent: previousAccent, alerts: previousAlerts, engine: previousEngine);
        try { Directory.Delete(directory, true); } catch { /* temp cleanup */ }
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void Settings_says_a_restart_is_needed_and_offers_it_when_the_next_engine_differs()
    {
        // Owner, 3 December 2026: chose C# (test), "and nothing happens" — the restart sentence went to the chat hint.
        Assert.True(Prefs.Save(engine: "csharp"));
        var window = new MainWindow("v0.2.24");
        window.Show();
        try
        {
            window.Show(SampleState.Working());
            window.OpenSide("settings");
            window.UpdateLayout();
            var advanced = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window)
                .First(c => c.GetType().Name == "FoldBox" && Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(c)
                    .OfType<Avalonia.Controls.TextBlock>().Any(tb => tb.Text == Strings.T("Advanced settings")));
            advanced.GetType().GetProperty("IsExpanded")!.SetValue(advanced, true);
            window.UpdateLayout();
            var texts = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<Avalonia.Controls.TextBlock>().Select(tb => tb.Text).ToList();
            Assert.Contains("Running now: Node (default)", texts);
            Assert.Contains("Next start: C# (test)", texts);
            Assert.Contains("Restart Planwharf to use this choice.", texts);
            Assert.Contains("Restart Planwharf now", texts);
        }
        finally { window.Close(); }
    }

    [Theory]
    [InlineData(null, "node")]
    [InlineData("", "node")]
    [InlineData("   ", "node")]
    [InlineData("node", "node")]
    [InlineData("NODE", "node")]
    [InlineData("csharp", "csharp")]
    [InlineData("CSharp", "csharp")]
    [InlineData("C#", "node")]
    [InlineData("python", "node")]
    public void Normalize_defaults_missing_and_invalid_to_node(string? raw, string expected) =>
        Assert.Equal(expected, EngineChoice.Normalize(raw));

    [Fact]
    public void Exact_label_text_matches_the_owner_sheet()
    {
        Assert.Equal("Engine: Node (default) / C# (test)", EngineChoice.CombinedLabel());
        Assert.Equal("Engine", EngineChoice.LabelEngine());
        Assert.Equal("Node (default)", EngineChoice.LabelNode());
        Assert.Equal("C# (test)", EngineChoice.LabelCSharp());
        Assert.Equal("C# is being tested. Some things may not work as expected.", EngineChoice.TestWarning());
        Assert.Equal("Restart Planwharf to use this choice.", EngineChoice.RestartMessage());
        Assert.Equal(
            "Work or a reply is still running. Stop the work or wait for the reply, then change the engine.",
            EngineChoice.WorkRunningMessage());
    }

    [Fact]
    public void The_old_green_default_opens_in_the_new_purple_once_and_a_chosen_green_stays()
    {
        File.WriteAllText(Prefs.File, """{"theme":"dark","ink":"white","accent":"green"}""");
        Prefs.Load();
        Assert.Equal("purple", Prefs.Accent);

        Assert.True(Prefs.Save(accent: "green"));
        Assert.Equal(2, JsonNode.Parse(File.ReadAllText(Prefs.File))!["look"]!.GetValue<int>());
        Prefs.Load();
        Assert.Equal("green", Prefs.Accent);

        File.WriteAllText(Prefs.File, """{"accent":"blue"}""");
        Prefs.Load();
        Assert.Equal("blue", Prefs.Accent);
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void Each_main_colour_gives_its_own_accent_and_done_stays_green()
    {
        try
        {
            Palette.Apply(true, null, "purple");
            var purple = Palette.ColorOf(Palette.Accent);
            Assert.Equal(Avalonia.Media.Color.Parse("#b197fc"), purple);
            Palette.Apply(true, null, "green");
            Assert.Equal(Avalonia.Media.Color.Parse("#5fcf98"), Palette.ColorOf(Palette.Accent));
            Palette.Apply(false, null, "purple");
            Assert.Equal(Avalonia.Media.Color.Parse("#6d4fd8"), Palette.ColorOf(Palette.Accent));
            Assert.NotEqual(Palette.ColorOf(Palette.Accent), Palette.ColorOf(Palette.Good));
        }
        finally { Palette.Apply(true, null); }
    }

    [Fact]
    public void Preference_round_trip_keeps_other_preferences_and_unknown_fields()
    {
        File.WriteAllText(Prefs.File, """{"theme":"light","ink":"amber","accent":"blue","alertNotification":false,"alertFlash":true,"alertSound":false,"engine":"node","customField":"keep-me","nested":{"a":1}}""");
        Prefs.Load();
        Assert.Equal("light", Prefs.Theme);
        Assert.Equal("amber", Prefs.Ink);
        Assert.Equal("blue", Prefs.Accent);
        Assert.False(Prefs.Alerts.Notification);
        Assert.True(Prefs.Alerts.Flash);
        Assert.False(Prefs.Alerts.Sound);
        Assert.Equal("node", Prefs.Engine);

        Assert.True(Prefs.Save(engine: "csharp"));
        Assert.Equal("csharp", Prefs.Engine);
        Assert.Equal("light", Prefs.Theme);
        Assert.Equal("amber", Prefs.Ink);
        Assert.Equal("blue", Prefs.Accent);

        var saved = JsonNode.Parse(File.ReadAllText(Prefs.File))!;
        Assert.Equal("csharp", saved["engine"]!.GetValue<string>());
        Assert.Equal("light", saved["theme"]!.GetValue<string>());
        Assert.Equal("amber", saved["ink"]!.GetValue<string>());
        Assert.Equal("blue", saved["accent"]!.GetValue<string>());
        Assert.False(saved["alertNotification"]!.GetValue<bool>());
        Assert.Equal("keep-me", saved["customField"]!.GetValue<string>());
        Assert.Equal(1, saved["nested"]!["a"]!.GetValue<int>());
    }

    [Fact]
    public void Invalid_and_unreadable_engine_values_default_to_node()
    {
        File.WriteAllText(Prefs.File, """{"theme":"light","engine":"nope"}""");
        Prefs.Load();
        Assert.Equal("node", Prefs.Engine);
        Assert.Equal("light", Prefs.Theme);

        File.WriteAllText(Prefs.File, """{"theme":"dark","engine":42}""");
        Prefs.Load();
        Assert.Equal("node", Prefs.Engine);
        Assert.Equal("dark", Prefs.Theme);

        File.WriteAllText(Prefs.File, "{ not json");
        Prefs.Load();
        Assert.Equal("node", Prefs.Engine);

        File.Delete(Prefs.File);
        Prefs.Load();
        Assert.Equal("node", Prefs.Engine);
    }

    [Fact]
    public void Failed_save_is_reported_and_not_announced_as_saved()
    {
        Assert.True(Prefs.Save(engine: "node", theme: "dark"));
        Assert.Equal("node", Prefs.Engine);

        // Make the preferences file read-only so the replace cannot succeed.
        File.SetAttributes(Prefs.File, FileAttributes.ReadOnly);
        try
        {
            var ok = Prefs.Save(engine: "csharp");
            Assert.False(ok);
            Assert.Equal("node", Prefs.Engine);
            Prefs.Load();
            Assert.Equal("node", Prefs.Engine);
        }
        finally
        {
            File.SetAttributes(Prefs.File, FileAttributes.Normal);
        }
    }

    [Fact]
    public void Refusal_while_work_is_running_uses_the_exact_message()
    {
        var snapshot = new JsonObject
        {
            ["projects"] = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = "p1",
                    ["megaTask"] = new JsonObject { ["status"] = "RUNNING" },
                },
            },
        };
        var refused = EngineChoice.CanChange("csharp", snapshot);
        Assert.False(refused.Ok);
        Assert.Equal(EngineChoice.WorkRunningMessage(), refused.Message);
        Assert.Equal(
            "Work or a reply is still running. Stop the work or wait for the reply, then change the engine.",
            refused.Message);
    }

    [Fact]
    public void Refusal_while_chat_reply_or_research_is_running()
    {
        Assert.False(EngineChoice.CanChange("csharp", new JsonObject { ["projects"] = new JsonArray() }, chatReplyInFlight: true).Ok);

        var research = new JsonObject
        {
            ["projects"] = new JsonArray(),
            ["researches"] = new JsonArray
            {
                new JsonObject { ["status"] = "watching", ["pid"] = 1234 },
            },
        };
        Assert.False(EngineChoice.CanChange("node", research).Ok);

        var checking = new JsonObject { ["projects"] = new JsonArray(), ["modelsChecking"] = true };
        Assert.False(EngineChoice.CanChange("csharp", checking).Ok);
    }

    [Fact]
    public void Allowed_when_idle()
    {
        var idle = new JsonObject
        {
            ["projects"] = new JsonArray
            {
                new JsonObject { ["id"] = "p1", ["megaTask"] = new JsonObject { ["status"] = "COMPLETE" } },
            },
        };
        var allowed = EngineChoice.CanChange("csharp", idle);
        Assert.True(allowed.Ok);
        Assert.Null(allowed.Message);
    }

    [Theory]
    [InlineData("running", 0, false)]
    [InlineData("needs_approval", 0, false)]
    [InlineData("watching", 0, false)]
    [InlineData("idle", 7, false)]
    [InlineData("idle", 0, true)]
    [InlineData("done", 0, false)]
    public void Each_live_research_signal_refuses(string status, int pid, bool alive)
    {
        var research = new JsonObject { ["status"] = status };
        if (pid > 0) research["pid"] = pid;
        if (alive) research["alive"] = true;
        var snapshot = new JsonObject
        {
            ["projects"] = new JsonArray(),
            ["researches"] = new JsonArray { research },
        };
        // "done" with no pid and no alive flag is the only idle row here: it alone allows the change.
        var expectRunning = status is "running" or "needs_approval" or "watching" || pid > 0 || alive;
        Assert.Equal(expectRunning, EngineChoice.IsWorkOrReplyRunning(snapshot));
        Assert.Equal(!expectRunning, EngineChoice.CanChange("csharp", snapshot).Ok);
    }

    [Fact]
    public void Other_background_work_refuses_even_with_no_snapshot()
    {
        // The flag short-circuits before the snapshot is read, so a null snapshot still refuses.
        Assert.False(EngineChoice.CanChange("csharp", null, otherBackgroundRunning: true).Ok);
        Assert.True(EngineChoice.IsWorkOrReplyRunning(null, otherBackgroundRunning: true));
    }

    [Fact]
    public void No_snapshot_and_no_background_work_allows_the_change()
    {
        // Nothing to go on and no running flag: the switch (next start only) is allowed.
        Assert.False(EngineChoice.IsWorkOrReplyRunning(null));
        Assert.True(EngineChoice.CanChange("node", null).Ok);
    }

    [Fact]
    public void Engine_preference_survives_a_theme_only_save()
    {
        Assert.True(Prefs.Save(engine: "csharp"));
        Assert.Equal("csharp", Prefs.Engine);

        // Saving only the theme must not reset the engine choice to node.
        Assert.True(Prefs.Save(theme: "light"));
        Assert.Equal("csharp", Prefs.Engine);
        Assert.Equal("light", Prefs.Theme);

        Prefs.Load();
        Assert.Equal("csharp", Prefs.Engine);
        var saved = JsonNode.Parse(File.ReadAllText(Prefs.File))!;
        Assert.Equal("csharp", saved["engine"]!.GetValue<string>());
    }

    // Snapshots arrive as parsed JSON from the engine, so the pid is JsonElement-backed there.
    [Theory]
    [InlineData("""{"status":"idle","pid":4876}""", true)]
    [InlineData("""{"status":"idle","pid":4876.0}""", true)]
    [InlineData("""{"status":"idle","pid":0}""", false)]
    [InlineData("""{"status":"idle","pid":-1}""", false)]
    [InlineData("""{"status":"idle","pid":"4876"}""", false)]
    [InlineData("""{"status":"idle","pid":null}""", false)]
    [InlineData("""{"status":"RUNNING"}""", true)]
    [InlineData("""{"status":"Needs_Approval"}""", true)]
    [InlineData("""{"status":"idle","alive":false}""", false)]
    [InlineData("""{"status":"idle","alive":1}""", true)]
    [InlineData("""{"status":7}""", false)]
    public void Parsed_research_rows_read_the_pid_and_status_safely(string row, bool running)
    {
        var snapshot = JsonNode.Parse($$"""{"projects":[],"researches":[{{row}}]}""");
        Assert.Equal(running, EngineChoice.IsWorkOrReplyRunning(snapshot));
        Assert.Equal(!running, EngineChoice.CanChange("csharp", snapshot).Ok);
    }

    [Fact]
    public void In_memory_long_pid_and_non_positive_pids()
    {
        JsonNode Snap(JsonNode? pid) => new JsonObject
        {
            ["researches"] = new JsonArray { new JsonObject { ["status"] = "idle", ["pid"] = pid } },
        };
        Assert.True(EngineChoice.IsWorkOrReplyRunning(Snap(JsonValue.Create(4876L))));
        Assert.True(EngineChoice.IsWorkOrReplyRunning(Snap(JsonValue.Create(4876.0))));
        Assert.False(EngineChoice.IsWorkOrReplyRunning(Snap(JsonValue.Create(0))));
        Assert.False(EngineChoice.IsWorkOrReplyRunning(Snap(JsonValue.Create(-5L))));
        Assert.False(EngineChoice.IsWorkOrReplyRunning(Snap(JsonValue.Create(double.NaN))));
        Assert.False(EngineChoice.IsWorkOrReplyRunning(Snap(new JsonObject { ["id"] = 7 })));
    }

    [Fact]
    public void Malformed_snapshot_shapes_do_not_throw()
    {
        // Wrong container types and non-object rows are skipped, never a crash in Settings.
        var odd = JsonNode.Parse("""{"projects":{"a":1},"researches":[null,3,"x",[]],"modelsChecking":0}""");
        Assert.False(EngineChoice.IsWorkOrReplyRunning(odd));
        Assert.True(EngineChoice.IsWorkOrReplyRunning(JsonNode.Parse("""{"modelsChecking":true}""")));
        // A snapshot that is not an object cannot prove the work is idle: refuse, do not throw.
        Assert.True(EngineChoice.IsWorkOrReplyRunning(JsonNode.Parse("[]")));
        Assert.False(EngineChoice.CanChange("csharp", JsonNode.Parse("\"oops\"")).Ok);
    }

    [Fact]
    public void Saved_versus_active_display()
    {
        Assert.False(EngineChoice.SavedDiffersFromActive("node", "node"));
        Assert.True(EngineChoice.SavedDiffersFromActive("csharp", "node"));
        Assert.True(EngineChoice.ShowTestWarning("csharp", "node"));
        Assert.True(EngineChoice.ShowTestWarning("node", "csharp"));
        Assert.False(EngineChoice.ShowTestWarning("node", "node"));
        Assert.Equal("Running now: Node (default)", EngineChoice.ActiveRunningLine("node"));
        Assert.Equal("Next start: C# (test)", EngineChoice.SavedNextStartLine("csharp"));
        Assert.Equal("Running now: C# (test)", EngineChoice.ActiveRunningLine("csharp"));
    }
}
