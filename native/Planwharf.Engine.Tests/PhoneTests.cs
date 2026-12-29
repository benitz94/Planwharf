using System.Text.Json.Nodes;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class PhoneTests
{
    [Fact]
    public void SanitizeText_strips_paths_files_secrets_and_controls()
    {
        Assert.Equal("Fix [path] [path] [file] [redacted]", Phone.SanitizeText("Fix C:\\private\\file /home/owner app.cs token=synthetic\n"));
        Assert.Equal("Work", Phone.SanitizeGoalTitle("\nsecret"));
        Assert.Equal(80, Phone.SanitizeGoalTitle(new string('a', 90)).Length);
        Assert.Equal("&lt;&amp;&gt;", Phone.EscapeHtml("<&>"));
    }
    [Fact]
    public void Progress_zero_rounding_and_bounds_match_source()
    {
        Assert.Equal("□□□ 0/3", Phone.FormatProgressBar(JsonValue.Create("0/3")));
        Assert.Equal("■■■■■■■■■■ 20/12", Phone.FormatProgressBar(JsonValue.Create("20/12")));
        Assert.Equal("", Phone.FormatProgressBar(JsonValue.Create("1/0")));
        Assert.Equal("1h 1m", Phone.FormatDuration(60.5));
        Assert.Null(Phone.FormatDuration(-1));
        Assert.Equal("pw-100000", Phone.GenerateStartCode((min, max) => { Assert.Equal(999999, max); return min; }));
        Assert.Equal("synt...oken", Phone.MaskToken("synthetic-token"));
    }
    [Fact]
    public void Ambiguous_or_duplicate_project_names_do_not_select_a_crew()
    {
        var projects = JsonNode.Parse("""[{"id":"a","name":"Harbor"},{"id":"b","name":"Harbor"}]""");
        Assert.Null(Phone.MatchProject(projects));
        Assert.Null(Phone.MatchProject(projects, "Harbor"));
        Assert.Equal("a", Phone.MatchProject(projects, "a")!["id"]!.GetValue<string>());
        Assert.Null(Phone.AlertForStatus(null, "complete"));
        Assert.Equal("resumed", Phone.AlertForStatus("failed", "watching"));
        Assert.Null(Phone.AlertForStatus("watching", "watching"));
    }

    [Fact]
    public void Running_step_identifies_handover_switch_and_restart_transitions()
    {
        JsonObject ProjectStep(string subTaskId, string model, string attempt, string role = "Build") => new()
        {
            ["dispatch"] = new JsonArray
            {
                new JsonObject
                {
                    ["subTaskId"] = subTaskId,
                    ["recordedSubTaskStatus"] = "RUNNING",
                    ["slice"] = role,
                    ["label"] = model,
                    ["attemptId"] = attempt
                }
            }
        };

        var first = Phone.RunningStep(ProjectStep("ST-1", "Builder", "attempt-1"));
        var next = Phone.RunningStep(ProjectStep("ST-2", "Verifier", "attempt-2", "Verify"));
        var switched = Phone.RunningStep(ProjectStep("ST-1", "Reviewer", "attempt-3"));
        var restarted = Phone.RunningStep(ProjectStep("ST-1", "Reviewer", "attempt-4"));

        Assert.Equal("ST-1", first?["subTaskId"]?.GetValue<string>());
        Assert.Equal("handover", Phone.AlertForStep(first, next));
        Assert.Equal("switched", Phone.AlertForStep(first, switched));
        Assert.Equal("restarted", Phone.AlertForStep(switched, restarted));
        Assert.Null(Phone.AlertForStep(
            new JsonObject { ["model"] = "Builder", ["attempt"] = "attempt-1" },
            new JsonObject { ["model"] = "Reviewer", ["attempt"] = "attempt-2" }));
    }

    [Fact]
    public void Parallel_build_finishing_does_not_look_like_a_model_switch()
    {
        var before = Phone.RunningStep(new JsonObject
        {
            ["dispatch"] = new JsonArray
            {
                new JsonObject
                {
                    ["subTaskId"] = "ST-build-1", ["recordedSubTaskStatus"] = "RUNNING",
                    ["slice"] = "Build one", ["label"] = "Builder one", ["attemptId"] = "attempt-1"
                },
                new JsonObject
                {
                    ["subTaskId"] = "ST-build-2", ["recordedSubTaskStatus"] = "RUNNING",
                    ["slice"] = "Build two", ["label"] = "Builder two", ["attemptId"] = "attempt-2"
                }
            }
        });
        var after = Phone.RunningStep(new JsonObject
        {
            ["dispatch"] = new JsonArray
            {
                new JsonObject
                {
                    ["subTaskId"] = "ST-build-1", ["recordedSubTaskStatus"] = "COMPLETE",
                    ["slice"] = "Build one", ["label"] = "Builder one", ["attemptId"] = "attempt-1"
                },
                new JsonObject
                {
                    ["subTaskId"] = "ST-build-2", ["recordedSubTaskStatus"] = "RUNNING",
                    ["slice"] = "Build two", ["label"] = "Builder two", ["attemptId"] = "attempt-2"
                }
            }
        });

        Assert.Equal("ST-build-1", before?["subTaskId"]?.GetValue<string>());
        Assert.Equal("ST-build-2", after?["subTaskId"]?.GetValue<string>());
        Assert.Equal("handover", Phone.AlertForStep(before, after));
        Assert.NotEqual("switched", Phone.AlertForStep(before, after));
    }

    [Fact]
    public void Handover_alert_is_written_in_english_and_italian()
    {
        var english = Phone.FormatAlertMessage(new JsonObject
        {
            ["type"] = "handover", ["projectName"] = "Harbor", ["goalTitle"] = "Build a harbor",
            ["savingMode"] = "normal", ["language"] = "en"
        });
        var italian = Phone.FormatAlertMessage(new JsonObject
        {
            ["type"] = "handover", ["projectName"] = "Porto", ["goalTitle"] = "Costruire un porto",
            ["savingMode"] = "normal", ["language"] = "it"
        });

        Assert.Contains("Step handed over 🏃", english);
        Assert.Contains("The work moved to the next step.", english);
        Assert.Contains("Passaggio di consegne 🏃", italian);
        Assert.Contains("Il lavoro è passato al passo successivo.", italian);
    }

    [Fact]
    public async Task Notifier_alerts_when_the_running_sub_task_changes_in_both_languages()
    {
        using var store = new TempStore();
        Phone.SavePhoneSettings(store.Path, new JsonObject
        {
            ["telegram"] = new JsonObject { ["enabled"] = true, ["pairedChatId"] = "owner-chat" },
            ["ntfy"] = new JsonObject { ["enabled"] = true, ["topic"] = "alerts" },
            ["language"] = "en"
        }, newToken: "fake-token");

        var sentTelegram = new List<string>();
        var sentNtfy = new List<string>();
        Task<HttpResponseMessage> FakeHttp(HttpRequestMessage req, CancellationToken ct)
        {
            var body = req.Content?.ReadAsStringAsync(ct).GetAwaiter().GetResult() ?? "";
            if (req.RequestUri!.AbsolutePath.Contains("sendMessage"))
                sentTelegram.Add(JsonNode.Parse(body)!["text"]!.GetValue<string>());
            else if (req.RequestUri.Host == "ntfy.sh")
                sentNtfy.Add(body);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"result":{}}""", System.Text.Encoding.UTF8, "application/json")
            });
        }

        JsonArray Dispatch(string subTaskId, string model, string attempt) => new()
        {
            new JsonObject
            {
                ["subTaskId"] = subTaskId, ["recordedSubTaskStatus"] = "RUNNING",
                ["slice"] = "Build", ["label"] = model, ["attemptId"] = attempt
            }
        };
        var project = new JsonObject
        {
            ["id"] = "proj-handover", ["name"] = "Harbor", ["status"] = "idle",
            ["goal"] = "Build a harbor", ["dispatch"] = Dispatch("ST-1", "Builder one", "attempt-1")
        };
        var notifier = Phone.CreatePhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store.Path,
            Fetch = FakeHttp,
            GetSnapshot = () => Task.FromResult<JsonObject?>(new JsonObject { ["projects"] = new JsonArray { project.DeepClone() } })
        });

        await notifier.CheckTransitionsAsync();
        project["status"] = "watching";
        await notifier.CheckTransitionsAsync();
        sentTelegram.Clear();
        sentNtfy.Clear();
        project["dispatch"] = Dispatch("ST-2", "Builder two", "attempt-2");
        await notifier.CheckTransitionsAsync();

        Assert.Single(sentTelegram);
        Assert.Single(sentNtfy);
        Assert.Contains("Step handed over 🏃", sentTelegram[0]);
        Assert.Contains("The work moved to the next step.", sentNtfy[0]);

        sentTelegram.Clear();
        sentNtfy.Clear();
        Phone.SavePhoneSettings(store.Path, new JsonObject { ["language"] = "it" });
        project["dispatch"] = Dispatch("ST-3", "Builder three", "attempt-3");
        await notifier.CheckTransitionsAsync();

        Assert.Single(sentTelegram);
        Assert.Single(sentNtfy);
        Assert.Contains("Passaggio di consegne 🏃", sentTelegram[0]);
        Assert.Contains("Il lavoro è passato al passo successivo.", sentNtfy[0]);
    }

    [Fact]
    public void Step_identity_edges_keep_handover_switch_and_restart_apart()
    {
        JsonObject Step(string? subTaskId, string model, string attempt, string role) => new()
        {
            ["subTaskId"] = subTaskId, ["role"] = role, ["model"] = model, ["attempt"] = attempt
        };
        JsonObject Part(string subTaskId, string status, string model, string attempt, bool alive = false) => new()
        {
            ["subTaskId"] = subTaskId, ["recordedSubTaskStatus"] = status, ["slice"] = "Build",
            ["label"] = model, ["attemptId"] = attempt, ["alive"] = alive
        };

        Assert.Null(Phone.RunningStep(null));
        Assert.Null(Phone.RunningStep(new JsonObject()));
        Assert.Null(Phone.RunningStep(new JsonObject { ["dispatch"] = new JsonArray() }));
        Assert.Null(Phone.RunningStep(new JsonObject { ["dispatch"] = new JsonArray(Part("ST-done", "COMPLETE", "Old", "a1")) }));

        var same = Step("ST-1", "Builder", "attempt-1", "Build");
        Assert.Null(Phone.AlertForStep(same, Step("ST-1", "Builder", "attempt-1", "Build")));
        Assert.Equal("handover", Phone.AlertForStep(same, Step("ST-2", "Builder", "attempt-1", "Build")));
        Assert.Equal("handover", Phone.AlertForStep(same, Step("ST-2", "Verifier", "attempt-2", "Verify")));
        Assert.Equal("switched", Phone.AlertForStep(same, Step("ST-1", "Reviewer", "attempt-2", "Build")));
        Assert.Equal("verify", Phone.AlertForStep(same, Step("ST-1", "Reviewer", "attempt-2", "Verify")));
        Assert.Equal("switched", Phone.AlertForStep(
            Step("ST-1", "Reviewer", "attempt-2", "Verify"), Step("ST-1", "Builder", "attempt-2", "Verify")));
        Assert.Equal("restarted", Phone.AlertForStep(
            Step("ST-1", "", "attempt-1", "Build"), Step("ST-1", "", "attempt-2", "Build")));
        Assert.Equal("switched", Phone.AlertForStep(
            Step("ST-1", "Builder", "", "Build"), Step("ST-1", "Reviewer", "", "Build")));
        Assert.Null(Phone.AlertForStep(same, new JsonObject { ["role"] = "Build", ["model"] = "Reviewer", ["attempt"] = "attempt-9" }));
        Assert.Null(Phone.AlertForStep(new JsonObject { ["role"] = "Verify", ["model"] = "Builder", ["attempt"] = "attempt-1" }, same));
        Assert.Null(Phone.AlertForStep(
            Step("  ", "Builder", "attempt-1", "Build"), Step("  ", "Reviewer", "attempt-2", "Build")));
        Assert.Null(Phone.AlertForStep(
            Step(" ", "Builder", "attempt-1", "Build"), Step("ST-2", "Reviewer", "attempt-2", "Verify")));
        Assert.Equal("handover", Phone.AlertForStep(
            Step("0", "Builder", "attempt-1", "Build"), Step("1", "Reviewer", "attempt-9", "Build")));
        Assert.Equal("handover", Phone.AlertForStep(same, Step("st-1", "Builder", "attempt-1", "Build")));

        var tracked = Phone.RunningStep(new JsonObject
        {
            ["dispatch"] = new JsonArray(Part("ST-build-1", "RUNNING", "Builder", "attempt-1", true), Part("ST-build-2", "RUNNING", "Builder", "attempt-2"))
        });
        var siblingEnded = Phone.RunningStep(new JsonObject
        {
            ["dispatch"] = new JsonArray(Part("ST-build-1", "RUNNING", "Builder", "attempt-1", true), Part("ST-build-2", "COMPLETE", "Builder", "attempt-2"))
        });
        var finishedFirst = Phone.RunningStep(new JsonObject
        {
            ["dispatch"] = new JsonArray(
                Part("ST-build-1", "COMPLETE", "Old", "attempt-1"),
                new JsonObject
                {
                    ["subTaskId"] = "ST-build-2", ["recordedSubTaskStatus"] = "RUNNING", ["slice"] = "Build",
                    ["modelId"] = "model-two", ["attemptId"] = "attempt-2", ["alive"] = "false"
                })
        });
        Assert.Equal("ST-build-1", tracked?["subTaskId"]?.GetValue<string>());
        Assert.Equal("ST-build-1", siblingEnded?["subTaskId"]?.GetValue<string>());
        Assert.Null(Phone.AlertForStep(tracked, siblingEnded));
        Assert.Equal("ST-build-2", finishedFirst?["subTaskId"]?.GetValue<string>());
        Assert.Equal("model-two", finishedFirst?["model"]?.GetValue<string>());
        Assert.Equal("handover", Phone.AlertForStep(tracked, finishedFirst));

        var blank = Phone.RunningStep(new JsonObject
        {
            ["dispatch"] = new JsonArray(new JsonObject
            {
                ["subTaskId"] = "  ", ["recordedSubTaskStatus"] = "RUNNING", ["slice"] = "Build",
                ["label"] = "Builder", ["attemptId"] = "attempt-1"
            })
        });
        Assert.Equal("", blank?["subTaskId"]?.GetValue<string>());
    }

    [Fact]
    public async Task Step_change_survives_first_sighting_a_gap_and_a_failed_poll()
    {
        using var store = new TempStore();
        Phone.SavePhoneSettings(store.Path, new JsonObject
        {
            ["telegram"] = new JsonObject { ["enabled"] = true, ["pairedChatId"] = "owner-chat" },
            ["ntfy"] = new JsonObject { ["enabled"] = true, ["topic"] = "alerts" },
            ["language"] = "en"
        }, newToken: "fake-token");

        var sentTelegram = new List<string>();
        var sentNtfy = new List<string>();
        var failSnapshot = false;
        JsonObject Part(string subTaskId, string status, string model, string attempt) => new()
        {
            ["subTaskId"] = subTaskId, ["recordedSubTaskStatus"] = status, ["slice"] = "Build",
            ["label"] = model, ["attemptId"] = attempt
        };
        var harbor = new JsonObject
        {
            ["id"] = "harbor", ["name"] = "Harbor", ["status"] = "watching",
            ["goal"] = "Build a harbor", ["dispatch"] = new JsonArray(Part("ST-1", "RUNNING", "Builder", "attempt-1"))
        };
        var dock = new JsonObject
        {
            ["id"] = "dock", ["name"] = "Dock", ["status"] = "watching",
            ["goal"] = "Build a dock", ["dispatch"] = new JsonArray(Part("ST-dock", "RUNNING", "Builder", "attempt-1"))
        };
        var projects = new JsonArray { harbor, dock };
        Task<HttpResponseMessage> FakeHttp(HttpRequestMessage req, CancellationToken ct)
        {
            var body = req.Content?.ReadAsStringAsync(ct).GetAwaiter().GetResult() ?? "";
            if (req.RequestUri!.AbsolutePath.Contains("sendMessage"))
                sentTelegram.Add(JsonNode.Parse(body)!["text"]!.GetValue<string>());
            else if (req.RequestUri.Host == "ntfy.sh")
                sentNtfy.Add(body);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"result":{}}""", System.Text.Encoding.UTF8, "application/json")
            });
        }
        var notifier = Phone.CreatePhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store.Path,
            Fetch = FakeHttp,
            GetSnapshot = () =>
            {
                if (failSnapshot) { failSnapshot = false; throw new IOException("snapshot unavailable"); }
                return Task.FromResult<JsonObject?>(new JsonObject { ["projects"] = projects.DeepClone().AsArray() });
            }
        });

        await notifier.CheckTransitionsAsync();
        Assert.Empty(sentTelegram);
        harbor["dispatch"] = new JsonArray(Part("ST-2", "RUNNING", "Reviewer", "attempt-2"));
        await notifier.CheckTransitionsAsync();
        Assert.Single(sentTelegram);
        Assert.Single(sentNtfy);
        Assert.Contains("Step handed over 🏃", sentTelegram[0]);
        Assert.DoesNotContain("Switched model", sentTelegram[0]);
        Assert.Contains("Harbor", sentTelegram[0]);
        Assert.DoesNotContain("Dock", sentTelegram[0]);

        sentTelegram.Clear();
        sentNtfy.Clear();
        harbor["dispatch"] = new JsonArray();
        await notifier.CheckTransitionsAsync();
        Assert.Empty(sentTelegram);
        Phone.SavePhoneSettings(store.Path, new JsonObject { ["language"] = "it" });
        harbor["dispatch"] = new JsonArray(Part("ST-3", "RUNNING", "Builder", "attempt-3"));
        await notifier.CheckTransitionsAsync();
        Assert.Single(sentTelegram);
        Assert.Contains("Passaggio di consegne 🏃", sentTelegram[0]);
        Assert.Contains("Il lavoro è passato al passo successivo.", sentNtfy[0]);

        sentTelegram.Clear();
        sentNtfy.Clear();
        failSnapshot = true;
        harbor["dispatch"] = new JsonArray(Part("ST-4", "RUNNING", "Builder", "attempt-4"));
        await notifier.CheckTransitionsAsync();
        Assert.Empty(sentTelegram);
        await notifier.CheckTransitionsAsync();
        Assert.Single(sentTelegram);
        Assert.Contains("Passaggio di consegne 🏃", sentTelegram[0]);
        await notifier.CheckTransitionsAsync();
        Assert.Single(sentTelegram);

        sentTelegram.Clear();
        sentNtfy.Clear();
        harbor["dispatch"] = new JsonArray();
        await notifier.CheckTransitionsAsync();
        harbor["dispatch"] = new JsonArray(Part("ST-4", "RUNNING", "Builder", "attempt-5"));
        await notifier.CheckTransitionsAsync();
        Assert.Single(sentTelegram);
        Assert.Contains("Passo riavviato 🔁", sentTelegram[0]);
        Assert.Equal(1, sentNtfy[0].Split("Lo stesso passo è ricominciato.").Length - 1);
        Assert.DoesNotContain("The same step started again.", sentTelegram[0]);
        Assert.DoesNotContain("The same step started again.", sentNtfy[0]);
        Assert.DoesNotContain("Passaggio di consegne", sentTelegram[0]);
    }

    [Fact]
    public async Task Parallel_same_model_and_language_switches_stay_on_the_same_step()
    {
        using var store = new TempStore();
        Phone.SavePhoneSettings(store.Path, new JsonObject
        {
            ["telegram"] = new JsonObject { ["enabled"] = true, ["pairedChatId"] = "owner-chat" },
            ["ntfy"] = new JsonObject { ["enabled"] = true, ["topic"] = "alerts" },
            ["language"] = "en"
        }, newToken: "fake-token");
        var sentTelegram = new List<string>();
        var sentNtfy = new List<string>();
        Task<HttpResponseMessage> FakeHttp(HttpRequestMessage req, CancellationToken ct)
        {
            var body = req.Content?.ReadAsStringAsync(ct).GetAwaiter().GetResult() ?? "";
            if (req.RequestUri!.AbsolutePath.Contains("sendMessage"))
                sentTelegram.Add(JsonNode.Parse(body)!["text"]!.GetValue<string>());
            else if (req.RequestUri.Host == "ntfy.sh")
                sentNtfy.Add(body);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"result":{}}""", System.Text.Encoding.UTF8, "application/json")
            });
        }
        JsonObject Part(string subTaskId, string status, string attempt) => new()
        {
            ["subTaskId"] = subTaskId, ["recordedSubTaskStatus"] = status, ["slice"] = "Build the part",
            ["label"] = "Builder", ["attemptId"] = attempt
        };
        var project = new JsonObject
        {
            ["id"] = "harbor", ["name"] = "Harbor", ["status"] = "idle", ["goal"] = "Build a harbor",
            ["dispatch"] = new JsonArray(Part("ST-1", "RUNNING", "attempt-1"), Part("ST-2", "RUNNING", "attempt-2"))
        };
        var notifier = Phone.CreatePhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store.Path, Fetch = FakeHttp,
            GetSnapshot = () => Task.FromResult<JsonObject?>(new JsonObject { ["projects"] = new JsonArray { project.DeepClone() } })
        });

        await notifier.CheckTransitionsAsync();
        project["status"] = "watching";
        await notifier.CheckTransitionsAsync();
        sentTelegram.Clear();
        sentNtfy.Clear();
        project["dispatch"] = new JsonArray(Part("ST-1", "COMPLETE", "attempt-1"), Part("ST-2", "RUNNING", "attempt-2"));
        await notifier.CheckTransitionsAsync();
        Assert.Single(sentTelegram);
        Assert.Contains("Step handed over 🏃", sentTelegram[0]);
        Assert.DoesNotContain("Switched model", sentTelegram[0]);
        Assert.DoesNotContain("Step restarted", sentTelegram[0]);

        sentTelegram.Clear();
        sentNtfy.Clear();
        project["dispatch"] = new JsonArray(Part("ST-2", "RUNNING", "attempt-2"));
        ((JsonObject)project["dispatch"]![0]!)["label"] = "Reviewer";
        await notifier.CheckTransitionsAsync();
        Assert.Single(sentTelegram);
        Assert.Contains("Switched model 🔁", sentTelegram[0]);
        Assert.Contains("The crew changed who is doing this step.", sentNtfy[0]);
        Assert.DoesNotContain("Step handed over", sentTelegram[0]);

        sentTelegram.Clear();
        sentNtfy.Clear();
        Phone.SavePhoneSettings(store.Path, new JsonObject { ["language"] = "it" });
        ((JsonObject)project["dispatch"]![0]!)["attemptId"] = "attempt-3";
        await notifier.CheckTransitionsAsync();
        Assert.Single(sentTelegram);
        Assert.Contains("Passo riavviato 🔁", sentTelegram[0]);
        Assert.Equal(1, sentNtfy[0].Split("Lo stesso passo è ricominciato.").Length - 1);
        Assert.DoesNotContain("The same step started again.", sentTelegram[0]);
        Assert.DoesNotContain("The same step started again.", sentNtfy[0]);
        Assert.DoesNotContain("Modello cambiato", sentTelegram[0]);
        Assert.DoesNotContain("Passaggio di consegne", sentTelegram[0]);
    }

    [Fact]
    public async Task Overlapping_step_checks_keep_both_handovers()
    {
        using var store = new TempStore();
        Phone.SavePhoneSettings(store.Path, new JsonObject
        {
            ["telegram"] = new JsonObject { ["enabled"] = true, ["pairedChatId"] = "owner-chat" },
            ["ntfy"] = new JsonObject { ["enabled"] = true, ["topic"] = "alerts" },
            ["language"] = "en"
        }, newToken: "fake-token");
        var sentTelegram = new List<string>();
        Task<HttpResponseMessage> FakeHttp(HttpRequestMessage req, CancellationToken ct)
        {
            var body = req.Content?.ReadAsStringAsync(ct).GetAwaiter().GetResult() ?? "";
            if (req.RequestUri!.AbsolutePath.Contains("sendMessage"))
                sentTelegram.Add(JsonNode.Parse(body)!["text"]!.GetValue<string>());
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"result":{}}""", System.Text.Encoding.UTF8, "application/json")
            });
        }
        var project = new JsonObject
        {
            ["id"] = "harbor", ["name"] = "Harbor", ["status"] = "idle", ["goal"] = "Build a harbor",
            ["dispatch"] = new JsonArray(new JsonObject
            {
                ["subTaskId"] = "ST-1", ["recordedSubTaskStatus"] = "RUNNING", ["slice"] = "Build",
                ["label"] = "Builder", ["attemptId"] = "attempt-1"
            })
        };
        var holdNext = false;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var notifier = Phone.CreatePhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store.Path,
            Fetch = FakeHttp,
            GetSnapshot = async () =>
            {
                var snap = new JsonObject { ["projects"] = new JsonArray { project.DeepClone() } };
                if (holdNext)
                {
                    holdNext = false;
                    entered.TrySetResult();
                    await release.Task;
                }
                return snap;
            }
        });

        await notifier.CheckTransitionsAsync();
        project["status"] = "watching";
        await notifier.CheckTransitionsAsync();
        sentTelegram.Clear();
        project["dispatch"] = new JsonArray(new JsonObject
        {
            ["subTaskId"] = "ST-2", ["recordedSubTaskStatus"] = "RUNNING", ["slice"] = "Build",
            ["label"] = "Builder", ["attemptId"] = "attempt-2"
        });
        holdNext = true;
        var first = notifier.CheckTransitionsAsync();
        await entered.Task;
        project["dispatch"] = new JsonArray(new JsonObject
        {
            ["subTaskId"] = "ST-3", ["recordedSubTaskStatus"] = "RUNNING", ["slice"] = "Build",
            ["label"] = "Reviewer", ["attemptId"] = "attempt-3"
        });
        var second = notifier.CheckTransitionsAsync();
        release.TrySetResult();
        await first;
        await second;

        Assert.Equal(2, sentTelegram.Count);
        Assert.All(sentTelegram, text => Assert.Contains("Step handed over 🏃", text));
        Assert.DoesNotContain(sentTelegram, text => text.Contains("Switched model", StringComparison.Ordinal));
    }

    [Fact]
    public void Numeric_zero_is_a_real_sub_task_id()
    {
        JsonObject? Step(int id, string model) => Phone.RunningStep(new JsonObject
        {
            ["dispatch"] = new JsonArray(new JsonObject
            {
                ["subTaskId"] = id, ["alive"] = true, ["slice"] = "Build", ["label"] = model, ["attemptId"] = "attempt-1"
            })
        });

        Assert.Equal("0", Step(0, "Builder")?["subTaskId"]?.GetValue<string>());
        Assert.Equal("switched", Phone.AlertForStep(Step(0, "Builder"), Step(0, "Reviewer")));
        Assert.Equal("handover", Phone.AlertForStep(Step(0, "Builder"), Step(1, "Builder")));
    }

    // A new attempt of a sub-task is appended at the end of dispatch (Execution launches it that way),
    // so a parallel sibling becomes the first live part.
    [Theory]
    [InlineData("Builder", "Step restarted 🔁")]
    [InlineData("Reviewer", "Switched model 🔁")]
    public async Task Relaunched_parallel_step_moved_to_the_end_is_not_a_handover(string model, string expected)
    {
        using var store = new TempStore();
        Phone.SavePhoneSettings(store.Path, new JsonObject
        {
            ["telegram"] = new JsonObject { ["enabled"] = true, ["pairedChatId"] = "owner-chat" },
            ["language"] = "en"
        }, newToken: "fake-token");
        var sent = new List<string>();
        async Task<HttpResponseMessage> FakeHttp(HttpRequestMessage req, CancellationToken ct)
        {
            var body = req.Content is null ? "" : await req.Content.ReadAsStringAsync(ct);
            if (req.RequestUri!.AbsolutePath.Contains("sendMessage"))
                sent.Add(JsonNode.Parse(body)!["text"]!.GetValue<string>());
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"result":{}}""", System.Text.Encoding.UTF8, "application/json")
            };
        }
        JsonObject Part(string subTaskId, string label, string attempt) => new()
        {
            ["subTaskId"] = subTaskId, ["alive"] = true, ["slice"] = "Build the part",
            ["label"] = label, ["attemptId"] = attempt
        };
        var project = new JsonObject
        {
            ["id"] = "harbor", ["name"] = "Harbor", ["status"] = "watching", ["goal"] = "Build a harbor",
            ["dispatch"] = new JsonArray(Part("ST-1", "Builder", "attempt-1"), Part("ST-2", "Other", "attempt-2"))
        };
        var notifier = Phone.CreatePhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store.Path, Fetch = FakeHttp,
            GetSnapshot = () => Task.FromResult<JsonObject?>(new JsonObject { ["projects"] = new JsonArray { project.DeepClone() } })
        });

        await notifier.CheckTransitionsAsync();
        project["dispatch"] = new JsonArray(Part("ST-2", "Other", "attempt-2"), Part("ST-1", model, "attempt-3"));
        await notifier.CheckTransitionsAsync();

        Assert.Contains(expected, Assert.Single(sent));

        // The relaunched step stays the tracked one, and its end is still a handover.
        sent.Clear();
        await notifier.CheckTransitionsAsync();
        Assert.Empty(sent);
        project["dispatch"] = new JsonArray(Part("ST-2", "Other", "attempt-2"));
        await notifier.CheckTransitionsAsync();
        Assert.Contains("Step handed over 🏃", Assert.Single(sent));
    }

    private sealed class TempStore : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pw-phone-test-" + Guid.NewGuid().ToString("N"));
        public TempStore() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            try { Directory.Delete(Path, true); } catch { }
        }
    }

    [Fact]
    public void Settings_lifecycle_private_token_and_unknown_fields_gated()
    {
        using var store = new TempStore();
        var defaults = Phone.LoadPhoneSettings(store.Path, (min, max) => 123456);
        Assert.Equal("pw-123456", defaults["telegram"]!["startCode"]!.GetValue<string>());
        Assert.Equal(0, defaults["telegram"]!["updateOffset"]!.GetValue<int>());
        Assert.False(defaults["telegram"]!["enabled"]!.GetValue<bool>());
        Assert.Null(defaults["telegramToken"]);
        Assert.False(defaults["corrupt"]!.GetValue<bool>());

        // Save new settings and separate token
        var saved = Phone.SavePhoneSettings(store.Path, new JsonObject
        {
            ["ntfy"] = new JsonObject { ["enabled"] = true, ["topic"] = "my-topic" },
            ["telegram"] = new JsonObject { ["enabled"] = true }
        }, newToken: "synthetic-bot-token-1234");

        Assert.True(saved["ntfy"]!["enabled"]!.GetValue<bool>());
        Assert.Equal("my-topic", saved["ntfy"]!["topic"]!.GetValue<string>());
        Assert.Equal("synthetic-bot-token-1234", saved["telegramToken"]!.GetValue<string>());
        Assert.True(File.Exists(Path.Combine(store.Path, "telegram-bot.token")));
        Assert.Equal("synthetic-bot-token-1234", File.ReadAllText(Path.Combine(store.Path, "telegram-bot.token")).Trim());

        // Replace token with empty deletes the token file
        var cleared = Phone.SavePhoneSettings(store.Path, new JsonObject(), newToken: "", replaceToken: true);
        Assert.Null(cleared["telegramToken"]);
        Assert.False(File.Exists(Path.Combine(store.Path, "telegram-bot.token")));

        // Corrupt file recovery
        File.WriteAllText(Path.Combine(store.Path, "phone-settings.json"), "{ broken json");
        var corrupt = Phone.LoadPhoneSettings(store.Path);
        Assert.True(corrupt["corrupt"]!.GetValue<bool>());
        var repaired = Phone.SavePhoneSettings(store.Path, new JsonObject());
        Assert.False(repaired["corrupt"]!.GetValue<bool>());

        // Unknown fields decision: throwing InvalidOperationException with UnknownSettingsDecision
        File.WriteAllText(Path.Combine(store.Path, "phone-settings.json"), """{"customField":"extra","telegram":{"enabled":true}}""");
        var ex = Assert.Throws<InvalidOperationException>(() => Phone.SavePhoneSettings(store.Path, new JsonObject()));
        Assert.Equal(Phone.UnknownSettingsDecision, ex.Message);
    }

    [Fact]
    public void Alert_formatting_and_voice_in_both_languages()
    {
        // Plain alert message
        var plainEn = Phone.FormatAlertMessage(new JsonObject
        {
            ["type"] = "done",
            ["projectName"] = "Dock file.cs & Two",
            ["goalTitle"] = "Ship cargo\nsecond line",
            ["durationMinutes"] = 65,
            ["savingMode"] = "safe"
        });
        Assert.Contains("Planwharf: Dock [file] & Two", plainEn);
        Assert.Contains("Duration: 1h 5m", plainEn);
        Assert.Contains("Saving: Safe", plainEn);

        var plainIt = Phone.FormatAlertMessage(new JsonObject
        {
            ["type"] = "needs_owner",
            ["projectName"] = "Porto",
            ["goalTitle"] = "Fissare i cavi",
            ["timeLeft"] = new JsonObject { ["minutes"] = 12, ["longerThanUsual"] = true },
            ["detail"] = "Controllare D:\\secret\\file.txt",
            ["language"] = "it"
        });
        Assert.Contains("Obiettivo: Fissare i cavi", plainIt);
        Assert.Contains("Stato: Serve il tuo intervento 🔔", plainIt);
        Assert.Contains("Stima: Circa 12m rimasti (più del solito)", plainIt);
        Assert.Contains("Controllare [path]", plainIt);
        Assert.DoesNotContain("secret", plainIt);

        // Telegram HTML alert message with companion voice
        var tgEn = Phone.FormatTelegramAlertMessage(new JsonObject
        {
            ["type"] = "started",
            ["projectName"] = "Ship <Great>",
            ["goalTitle"] = "Fix `main` branch",
            ["step"] = new JsonObject { ["step"] = 2, ["total"] = 5 },
            ["savingMode"] = "ultra-safe",
            ["crew"] = new JsonObject
            {
                ["lead"] = "Grok 4.7",
                ["leadFrom"] = "GPT-5",
                ["build"] = new JsonArray
                {
                    new JsonObject { ["name"] = "Claude 3.7", ["from"] = "Gemini", ["state"] = "⚙️" }
                },
                ["verify"] = new JsonArray()
            }
        });
        Assert.StartsWith("🏴‍☠️ <b>AHOY, CAPTAIN!</b>", tgEn);
        Assert.Contains("🚢 <b>Ship &lt;Great&gt;</b>", tgEn);
        Assert.Contains("🎯 Fix <code>main</code> branch", tgEn);
        Assert.Contains("■■□□□ 2/5", tgEn);
        Assert.Contains("<b>Saving:</b> Ultra safe", tgEn);
        Assert.Contains("👑 <b>Lead</b> GPT-5 → Grok 4.7", tgEn);
        Assert.Contains("🔨 <b>Build</b> Gemini → Claude 3.7 ⚙️", tgEn);

        // Italian voice with duration
        var tgIt = Phone.FormatTelegramAlertMessage(new JsonObject
        {
            ["type"] = "done",
            ["projectName"] = "Nave",
            ["goalTitle"] = "Lavoro finito",
            ["durationMinutes"] = 30,
            ["language"] = "it"
        });
        Assert.StartsWith("🏴‍☠️ <b>AHOY, CAPITANO!</b>", tgIt);
        Assert.Contains("🏆 Missione compiuta!", tgIt);
        Assert.Contains("🧭 Fatto ✅", tgIt);
        Assert.Contains("⏱️ 30m", tgIt);
    }

    [Fact]
    public async Task Http_isolation_ntfy_and_telegram_transport()
    {
        var sentRequests = new List<HttpRequestMessage>();
        HttpResponseMessage FakeHandler(HttpRequestMessage req)
        {
            sentRequests.Add(req);
            if (req.RequestUri!.ToString().Contains("fail"))
                return new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"ok":false,"description":"Bad Request"}""", System.Text.Encoding.UTF8, "application/json")
                };
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"result":[{"update_id":42,"message":{"text":"hi"}}]}""", System.Text.Encoding.UTF8, "application/json")
            };
        }

        // SendNtfyAlertAsync
        var ntfyRes = await Phone.SendNtfyAlertAsync(
            topic: "alerts-topic",
            serverUrl: "https://ntfy.test",
            message: "Hello Captain",
            title: "Planwharf Title",
            priority: "high",
            tags: ["warning", "bell"],
            fetch: (req, ct) => Task.FromResult(FakeHandler(req)));

        Assert.True(ntfyRes["ok"]!.GetValue<bool>());
        var ntfyReq = sentRequests.First(r => r.RequestUri!.Host == "ntfy.test");
        Assert.Equal("/alerts-topic", ntfyReq.RequestUri!.AbsolutePath);
        Assert.Equal("Planwharf Title", ntfyReq.Headers.GetValues("Title").First());
        Assert.Equal("high", ntfyReq.Headers.GetValues("Priority").First());
        Assert.Equal("warning,bell", ntfyReq.Headers.GetValues("Tags").First());

        // SendTelegramMessageAsync
        var tgRes = await Phone.SendTelegramMessageAsync(
            token: "tok-123",
            chatId: "chat-456",
            text: "<b>Test</b>",
            apiBaseUrl: "https://tg.test",
            fetch: (req, ct) => Task.FromResult(FakeHandler(req)));

        Assert.True(tgRes["ok"]!.GetValue<bool>());
        var tgReq = sentRequests.First(r => r.RequestUri!.Host == "tg.test" && r.RequestUri.AbsolutePath.Contains("sendMessage"));
        Assert.Equal("/bottok-123/sendMessage", tgReq.RequestUri!.AbsolutePath);

        // PollTelegramUpdatesAsync
        var pollRes = await Phone.PollTelegramUpdatesAsync(
            token: "tok-123",
            offset: 10,
            apiBaseUrl: "https://tg.test",
            fetch: (req, ct) => Task.FromResult(FakeHandler(req)));

        Assert.True(pollRes["ok"]!.GetValue<bool>());
        Assert.Single(pollRes["updates"]!.AsArray());
        Assert.Equal(42, pollRes["updates"]![0]!["update_id"]!.GetValue<double>());
    }

    [Fact]
    public async Task Telegram_pairing_lifecycle_and_ignoring_foreign_chats()
    {
        using var store = new TempStore();
        Phone.SavePhoneSettings(store.Path, new JsonObject
        {
            ["telegram"] = new JsonObject { ["enabled"] = true, ["startCode"] = "pw-999888" }
        }, newToken: "fake-bot-token");

        var sentMessages = new List<(string ChatId, string Text)>();
        Task<HttpResponseMessage> FakeHttp(HttpRequestMessage req, CancellationToken ct)
        {
            if (req.RequestUri!.AbsolutePath.Contains("sendMessage"))
            {
                var body = req.Content!.ReadAsStringAsync(ct).GetAwaiter().GetResult();
                var node = JsonNode.Parse(body)!;
                sentMessages.Add((node["chat_id"]!.GetValue<string>(), node["text"]!.GetValue<string>()));
            }
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"result":{}}""", System.Text.Encoding.UTF8, "application/json")
            });
        }

        var notifier = Phone.CreatePhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store.Path,
            Fetch = FakeHttp
        });

        // 1. Message with invalid start code is ignored
        await notifier.ProcessTelegramMessageAsync(new JsonObject
        {
            ["chat"] = new JsonObject { ["id"] = "chat-1" },
            ["text"] = "wrong-code"
        });
        Assert.Empty(sentMessages);
        Assert.False(notifier.GetSettings()["telegram"]!["paired"]!.GetValue<bool>());

        // 2. Message with valid start code pairs successfully
        await notifier.ProcessTelegramMessageAsync(new JsonObject
        {
            ["chat"] = new JsonObject { ["id"] = "-1001234567890", ["username"] = "captain" },
            ["text"] = "/start pw-999888"
        });
        Assert.Single(sentMessages);
        Assert.Equal("-1001234567890", sentMessages[0].ChatId);
        Assert.Contains("Planwharf connected and standing by", sentMessages[0].Text);
        Assert.True(notifier.GetSettings()["telegram"]!["paired"]!.GetValue<bool>());
        Assert.Equal("-1001234567890", notifier.GetSettings()["telegram"]!["pairedChatId"]!.GetValue<string>());

        // 3. Message from another chat is ignored
        sentMessages.Clear();
        await notifier.ProcessTelegramMessageAsync(new JsonObject
        {
            ["chat"] = new JsonObject { ["id"] = "foreign-chat" },
            ["text"] = "/status"
        });
        Assert.Empty(sentMessages);

        // 4. Message from paired chat is answered
        await notifier.ProcessTelegramMessageAsync(new JsonObject
        {
            ["chat"] = new JsonObject { ["id"] = "-1001234567890" },
            ["text"] = "/status"
        });
        Assert.Single(sentMessages);
        Assert.Contains("No projects in port.", sentMessages[0].Text);
    }

    [Fact]
    public async Task Stop_confirmation_expiry_and_cancellation()
    {
        using var store = new TempStore();
        Phone.SavePhoneSettings(store.Path, new JsonObject
        {
            ["telegram"] = new JsonObject
            {
                ["enabled"] = true,
                ["pairedChatId"] = "owner-chat"
            }
        }, newToken: "fake-token");

        var sentMessages = new List<string>();
        Task<HttpResponseMessage> FakeHttp(HttpRequestMessage req, CancellationToken ct)
        {
            if (req.RequestUri!.AbsolutePath.Contains("sendMessage"))
            {
                var body = req.Content!.ReadAsStringAsync(ct).GetAwaiter().GetResult();
                var node = JsonNode.Parse(body)!;
                sentMessages.Add(node["text"]!.GetValue<string>());
            }
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"result":{}}""", System.Text.Encoding.UTF8, "application/json")
            });
        }

        var stoppedProjects = new List<string>();
        long simulatedTime = 10000;
        var projects = new JsonArray
        {
            new JsonObject { ["id"] = "proj-1", ["name"] = "Harbor Project", ["status"] = "watching" }
        };

        var notifier = Phone.CreatePhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store.Path,
            Fetch = FakeHttp,
            Clock = () => simulatedTime,
            ConfirmWindowMs = 5000,
            GetSnapshot = () => Task.FromResult<JsonObject?>(new JsonObject { ["projects"] = projects.DeepClone() }),
            OnStopProject = id => { stoppedProjects.Add(id); return Task.CompletedTask; }
        });

        // Request stop -> asks confirmation
        await notifier.ProcessTelegramMessageAsync(new JsonObject
        {
            ["chat"] = new JsonObject { ["id"] = "owner-chat" },
            ["text"] = "/stop Harbor"
        });
        Assert.Single(sentMessages);
        Assert.Contains("Stop the crew for \"Harbor Project\"?", sentMessages[0]);

        // Non-confirmation message cancels confirmation
        sentMessages.Clear();
        await notifier.ProcessTelegramMessageAsync(new JsonObject
        {
            ["chat"] = new JsonObject { ["id"] = "owner-chat" },
            ["text"] = "nevermind"
        });
        Assert.Single(sentMessages);
        Assert.Contains("Stop cancelled. Crew will continue work.", sentMessages[0]);
        Assert.Empty(stoppedProjects);

        // Request stop again
        sentMessages.Clear();
        await notifier.ProcessTelegramMessageAsync(new JsonObject
        {
            ["chat"] = new JsonObject { ["id"] = "owner-chat" },
            ["text"] = "/stop Harbor"
        });
        Assert.Single(sentMessages);

        // Confirmation expires after 5000ms
        simulatedTime += 6000;
        sentMessages.Clear();
        await notifier.ProcessTelegramMessageAsync(new JsonObject
        {
            ["chat"] = new JsonObject { ["id"] = "owner-chat" },
            ["text"] = "yes"
        });
        Assert.Empty(stoppedProjects);
        Assert.Contains("Unrecognized command", sentMessages[0]);

        // Request stop third time and confirm within window
        sentMessages.Clear();
        await notifier.ProcessTelegramMessageAsync(new JsonObject
        {
            ["chat"] = new JsonObject { ["id"] = "owner-chat" },
            ["text"] = "/stop Harbor"
        });
        sentMessages.Clear();
        await notifier.ProcessTelegramMessageAsync(new JsonObject
        {
            ["chat"] = new JsonObject { ["id"] = "owner-chat" },
            ["text"] = "yes"
        });
        Assert.Single(stoppedProjects);
        Assert.Equal("proj-1", stoppedProjects[0]);
        Assert.Contains("The crew for \"Harbor Project\" has been stopped.", sentMessages[0]);
    }

    [Theory]
    [InlineData("GOAL_REACHED", "Done ✅", "Planwharf's final check passed.")]
    [InlineData("CHECKS_UNMET", "Final check not passed ⏹", "The final check did not pass.")]
    public async Task With_autonomy_done_waits_for_Planwharfs_final_check(string reason, string label, string text)
    {
        // Owner, 21 December 2026: the phone said the work was finished while Planwharf was still running its final
        // check, which then sent the crew back.
        using var store = new TempStore();
        Phone.SavePhoneSettings(store.Path, new JsonObject
        {
            ["telegram"] = new JsonObject { ["enabled"] = true, ["pairedChatId"] = "owner-chat" }
        }, newToken: "fake-token");
        var sent = new List<string>();
        Task<HttpResponseMessage> FakeHttp(HttpRequestMessage req, CancellationToken ct)
        {
            var body = req.Content?.ReadAsStringAsync(ct).GetAwaiter().GetResult() ?? "";
            if (req.RequestUri!.AbsolutePath.Contains("sendMessage")) sent.Add(JsonNode.Parse(body)!["text"]!.GetValue<string>());
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"result":{}}""", System.Text.Encoding.UTF8, "application/json")
            });
        }
        var project = new JsonObject
        {
            ["id"] = "proj-alpha", ["name"] = "Alpha", ["status"] = "watching", ["goal"] = "Build engine", ["leadLabel"] = "Lead A",
            ["autonomy"] = new JsonObject { ["enabled"] = true, ["stopReason"] = null },
            ["subTasks"] = new JsonArray { new JsonObject { ["id"] = "s1", ["title"] = "Build core", ["assignedModelId"] = "m1", ["status"] = "RUNNING" } }
        };
        var snapshot = new JsonObject { ["projects"] = new JsonArray { project }, ["models"] = new JsonArray { new JsonObject { ["id"] = "m1", ["label"] = "Model 1" } } };
        var notifier = Phone.CreatePhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store.Path,
            Fetch = FakeHttp,
            GetSnapshot = () => Task.FromResult<JsonObject?>(snapshot.DeepClone().AsObject())
        });
        await notifier.CheckTransitionsAsync();
        await notifier.CheckTransitionsAsync();
        Assert.Empty(sent);

        project["status"] = "complete";
        await notifier.CheckTransitionsAsync();
        var verified = Assert.Single(sent);
        Assert.Contains("Verify complete", verified);
        Assert.DoesNotContain("Done ✅", verified);

        sent.Clear();
        project["autonomy"]!["stopReason"] = reason;
        await notifier.CheckTransitionsAsync();
        var final = Assert.Single(sent);
        Assert.Contains(label, final);
        Assert.Contains(text, final);

        sent.Clear();
        await notifier.CheckTransitionsAsync();
        Assert.Empty(sent);
    }

    // Owner, 29 December 2026: the bot said "Stopped" at each blocked step, and the crew then went on by itself.
    [Theory]
    [InlineData("checkpointed", "blocked worker", true, "Snag: fixing it 🔧")]
    [InlineData("failed", "worker failure", true, "Snag: fixing it 🔧")]
    [InlineData("checkpointed", "stop", true, "Stopped ⏹")]
    [InlineData("checkpointed", "blocked worker", false, "Stopped ⏹")]
    public async Task Stopped_is_said_only_when_Planwharf_gave_up(string status, string checkpoint, bool active, string label)
    {
        using var store = new TempStore();
        Phone.SavePhoneSettings(store.Path, new JsonObject
        {
            ["telegram"] = new JsonObject { ["enabled"] = true, ["pairedChatId"] = "owner-chat" }
        }, newToken: "fake-token");
        var sent = new List<string>();
        Task<HttpResponseMessage> FakeHttp(HttpRequestMessage req, CancellationToken ct)
        {
            var body = req.Content?.ReadAsStringAsync(ct).GetAwaiter().GetResult() ?? "";
            if (req.RequestUri!.AbsolutePath.Contains("sendMessage")) sent.Add(JsonNode.Parse(body)!["text"]!.GetValue<string>());
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"result":{}}""", System.Text.Encoding.UTF8, "application/json")
            });
        }
        var project = new JsonObject
        {
            ["id"] = "proj-alpha", ["name"] = "Alpha", ["status"] = "watching", ["goal"] = "Build engine",
            ["autonomy"] = new JsonObject { ["enabled"] = true, ["active"] = active, ["stopReason"] = null }
        };
        var now = 1_000_000L;
        var notifier = Phone.CreatePhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store.Path, Fetch = FakeHttp, Clock = () => now,
            GetSnapshot = () => Task.FromResult<JsonObject?>(new JsonObject { ["projects"] = new JsonArray(project.DeepClone()) })
        });
        async Task<string[]> Next()
        {
            sent.Clear();
            await notifier.CheckTransitionsAsync();
            await notifier.CheckTransitionsAsync();
            return [.. sent];
        }
        void Snag()
        {
            project["status"] = status;
            project["checkpoint"] = new JsonObject { ["reason"] = checkpoint };
            project["autonomy"]!["stopReason"] = null;
        }
        Assert.Empty(await Next());

        Snag();
        Assert.Contains(label, Assert.Single(await Next()));
        var snag = label.StartsWith("Snag", StringComparison.Ordinal);
        Assert.Equal(snag, Phone.FormatStatusMessage(new JsonArray(project.DeepClone())).Contains("Fixing a snag"));
        Assert.Equal(!snag, Phone.StatusKeyboard(new JsonArray(project.DeepClone())).ToJsonString().Contains("resume:proj-alpha"));
        if (!snag) return;

        // The lead names the rest and the crew goes on.
        project["status"] = "needs_approval";
        Assert.Empty(await Next());
        project["status"] = "watching";
        Assert.Contains("Resumed ▶️", Assert.Single(await Next()));

        // Planwharf gives up while the status stays the same: now it is a real stop.
        Snag();
        Assert.Contains("Snag: fixing it", Assert.Single(await Next()));
        project["autonomy"]!["stopReason"] = "NO_PROGRESS";
        Assert.Contains(status == "failed" ? "Failed ❌" : "Stopped ⏹", Assert.Single(await Next()));

        // With a question for the owner, the question is what the phone shows.
        project["status"] = "watching";
        Assert.Single(await Next());
        Snag();
        Assert.Contains("Snag: fixing it", Assert.Single(await Next()));
        project["openDecisions"] = new JsonArray(new JsonObject { ["id"] = "d1", ["text"] = "Install cmake and answer." });
        project["autonomy"]!["stopReason"] = "NEEDS_OWNER";
        var question = Assert.Single(await Next());
        Assert.Contains("Install cmake and answer.", question);
        Assert.DoesNotContain("Stopped", question);
        project.Remove("openDecisions");

        // The lead can also find that the goal was reached all the same.
        project["status"] = "watching";
        Assert.Single(await Next());
        Snag();
        Assert.Contains("Snag: fixing it", Assert.Single(await Next()));
        project["autonomy"]!["stopReason"] = "GOAL_REACHED";
        Assert.Contains("Done ✅", Assert.Single(await Next()));

        // An hour without a new start is told, once.
        project["status"] = "watching";
        Assert.Single(await Next());
        Snag();
        Assert.Single(await Next());
        now += 59 * 60 * 1000;
        Assert.Empty(await Next());
        now += 60 * 1000;
        Assert.Contains("has tried for an hour", Assert.Single(await Next()));
        Assert.Empty(await Next());
    }

    [Fact]
    public async Task Transitions_deduplication_and_lead_change_with_arrow()
    {
        using var store = new TempStore();
        Phone.SavePhoneSettings(store.Path, new JsonObject
        {
            ["telegram"] = new JsonObject { ["enabled"] = true, ["pairedChatId"] = "owner-chat" },
            ["ntfy"] = new JsonObject { ["enabled"] = true, ["topic"] = "alerts" }
        }, newToken: "fake-token");

        var sentNtfy = new List<string>();
        var sentTelegram = new List<string>();
        Task<HttpResponseMessage> FakeHttp(HttpRequestMessage req, CancellationToken ct)
        {
            var body = req.Content?.ReadAsStringAsync(ct).GetAwaiter().GetResult() ?? "";
            if (req.RequestUri!.AbsolutePath.Contains("sendMessage"))
            {
                var node = JsonNode.Parse(body)!;
                sentTelegram.Add(node["text"]!.GetValue<string>());
            }
            else if (req.RequestUri.Host == "ntfy.sh")
            {
                sentNtfy.Add(body);
            }
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"result":{}}""", System.Text.Encoding.UTF8, "application/json")
            });
        }

        var project = new JsonObject
        {
            ["id"] = "proj-alpha",
            ["name"] = "Alpha",
            ["status"] = "watching",
            ["goal"] = "Build engine",
            ["leadLabel"] = "Lead A",
            ["subTasks"] = new JsonArray
            {
                new JsonObject { ["id"] = "s1", ["title"] = "Build core", ["assignedModelId"] = "m1", ["status"] = "RUNNING" }
            }
        };

        var models = new JsonArray
        {
            new JsonObject { ["id"] = "m1", ["label"] = "Model 1" },
            new JsonObject { ["id"] = "m2", ["label"] = "Model 2" }
        };

        JsonObject? snapshot = new JsonObject { ["projects"] = new JsonArray { project }, ["models"] = models };

        var notifier = Phone.CreatePhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store.Path,
            Fetch = FakeHttp,
            GetSnapshot = () => Task.FromResult(snapshot?.DeepClone()!.AsObject())
        });

        // 1. Initial check establishes baseline; second check records crew; no alert sent
        await notifier.CheckTransitionsAsync();
        await notifier.CheckTransitionsAsync();
        Assert.Empty(sentTelegram);
        Assert.Empty(sentNtfy);

        // 2. New lead change sends lead alert with arrow
        project["leadLabel"] = "Lead B";
        await notifier.CheckTransitionsAsync();
        Assert.Single(sentTelegram);
        Assert.Contains("👑 <b>Lead</b> Lead A → Lead B", sentTelegram[0]);
        Assert.Contains("New lead 👑", sentTelegram[0]);

        // 3. Status changes to complete -> sends done alert
        sentTelegram.Clear();
        sentNtfy.Clear();
        project["status"] = "complete";
        await notifier.CheckTransitionsAsync();
        Assert.Single(sentTelegram);
        Assert.Contains("Done ✅", sentTelegram[0]);
        Assert.Single(sentNtfy);
        Assert.Contains("Status: Done ✅", sentNtfy[0]);
    }

    [Fact]
    public async Task Decisions_command_and_callback_queries()
    {
        using var store = new TempStore();
        Phone.SavePhoneSettings(store.Path, new JsonObject
        {
            ["telegram"] = new JsonObject { ["enabled"] = true, ["pairedChatId"] = "owner-chat" }
        }, newToken: "fake-token");

        var sentMessages = new List<(string Text, JsonNode? ReplyMarkup)>();
        Task<HttpResponseMessage> FakeHttp(HttpRequestMessage req, CancellationToken ct)
        {
            var body = req.Content?.ReadAsStringAsync(ct).GetAwaiter().GetResult() ?? "";
            if (req.RequestUri!.AbsolutePath.Contains("sendMessage"))
            {
                var node = JsonNode.Parse(body)!;
                sentMessages.Add((node["text"]!.GetValue<string>(), node["reply_markup"]?.DeepClone()));
            }
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"result":{}}""", System.Text.Encoding.UTF8, "application/json")
            });
        }

        var openDecisions = new JsonArray();
        string? answeredDecision = null;
        string? delegatedDecision = null;

        var notifier = Phone.CreatePhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store.Path,
            Fetch = FakeHttp,
            GetDecisions = () => Task.FromResult<JsonObject?>(new JsonObject { ["open"] = openDecisions.DeepClone() }),
            OnAnswerDecision = (proj, dec, choice) => { answeredDecision = $"{proj}:{dec}:{choice}"; return Task.FromResult<JsonObject?>(new JsonObject { ["ok"] = true }); },
            OnDelegateDecision = (proj, dec) => { delegatedDecision = $"{proj}:{dec}"; return Task.FromResult<JsonObject?>(new JsonObject { ["ok"] = true }); }
        });

        // 1. None waiting
        await notifier.ProcessTelegramMessageAsync(new JsonObject
        {
            ["chat"] = new JsonObject { ["id"] = "owner-chat" },
            ["text"] = "/decisions"
        });
        Assert.Single(sentMessages);
        Assert.Contains("No decisions waiting.", sentMessages[0].Text);

        // 2. Open decisions with suggestion and break warning
        sentMessages.Clear();
        openDecisions.Add(new JsonObject
        {
            ["id"] = "dec-1",
            ["projectId"] = "proj-1",
            ["projectName"] = "Harbor",
            ["workTitle"] = "Engine Refit",
            ["text"] = "Replace boiler?",
            ["suggestion"] = "Keep original boiler",
            ["breaks"] = true
        });

        await notifier.ProcessTelegramMessageAsync(new JsonObject
        {
            ["chat"] = new JsonObject { ["id"] = "owner-chat" },
            ["text"] = "/decisions"
        });
        Assert.Single(sentMessages);
        Assert.Contains("<b>Harbor</b> · Engine Refit", sentMessages[0].Text);
        Assert.Contains("❓ Replace boiler? ⚠️ <b>Could break something</b>", sentMessages[0].Text);
        Assert.Contains("💡 <i>Suggestion: Keep original boiler</i>", sentMessages[0].Text);
        var markup = sentMessages[0].ReplyMarkup!;
        var inline = markup["inline_keyboard"]!.AsArray()[0]!.AsArray();
        Assert.Contains("Accept: Keep original boiler", inline[0]!["text"]!.GetValue<string>());
        Assert.Contains("Let the lead decide", inline[1]!["text"]!.GetValue<string>());

        // 3. Callback query for accept suggestion
        sentMessages.Clear();
        await notifier.ProcessTelegramMessageAsync(new JsonObject
        {
            ["callback_query"] = new JsonObject
            {
                ["id"] = "cb-1",
                ["data"] = "decide_suggest:proj-1:dec-1",
                ["message"] = new JsonObject { ["chat"] = new JsonObject { ["id"] = "owner-chat" } }
            }
        });
        Assert.Equal("proj-1:dec-1:accepted", answeredDecision);
        Assert.Single(sentMessages);
        Assert.Contains("Decision accepted with suggestion.", sentMessages[0].Text);

        // 4. Callback query for let lead decide
        sentMessages.Clear();
        await notifier.ProcessTelegramMessageAsync(new JsonObject
        {
            ["callback_query"] = new JsonObject
            {
                ["id"] = "cb-2",
                ["data"] = "decide_lead:proj-1:dec-1",
                ["message"] = new JsonObject { ["chat"] = new JsonObject { ["id"] = "owner-chat" } }
            }
        });
        Assert.Equal("proj-1:dec-1", delegatedDecision);
        Assert.Single(sentMessages);
        Assert.Contains("Let the lead decide.", sentMessages[0].Text);
    }

    [Fact]
    public async Task Concurrent_polling_and_persisted_offset_before_handler()
    {
        using var store = new TempStore();
        Phone.SavePhoneSettings(store.Path, new JsonObject
        {
            ["telegram"] = new JsonObject
            {
                ["enabled"] = true,
                ["pairedChatId"] = "owner-chat",
                ["updateOffset"] = 100
            }
        }, newToken: "fake-token");

        var handlerExecuted = false;
        Task<HttpResponseMessage> FakeHttp(HttpRequestMessage req, CancellationToken ct)
        {
            if (req.RequestUri!.AbsolutePath.Contains("getUpdates"))
            {
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"ok":true,"result":[{"update_id":100,"message":{"chat":{"id":"owner-chat"},"text":"crash-test"}}]}""", System.Text.Encoding.UTF8, "application/json")
                });
            }
            if (req.RequestUri.AbsolutePath.Contains("sendMessage"))
            {
                handlerExecuted = true;
                throw new InvalidOperationException("Simulated handler crash during processing");
            }
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"result":{}}""", System.Text.Encoding.UTF8, "application/json")
            });
        }

        var notifier = Phone.CreatePhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store.Path,
            Fetch = FakeHttp
        });

        // Even if sending the reply throws, offset was persisted before handler execution!
        try { await notifier.PollUpdatesAsync(); } catch { }

        Assert.True(handlerExecuted);
        var freshSettings = Phone.LoadPhoneSettings(store.Path);
        Assert.Equal(101.0, freshSettings["telegram"]!["updateOffset"]!.GetValue<double>());

        // Concurrent polling and transitions execute without deadlock or corrupted state
        var t1 = Task.Run(() => notifier.PollUpdatesAsync());
        var t2 = Task.Run(() => notifier.CheckTransitionsAsync());
        await Task.WhenAll(t1, t2);
    }

    [Fact]
    public async Task Split_chain_alerts_deliver_once_to_telegram_and_ntfy_without_startup_replay()
    {
        using var store = new TempStore();
        Phone.SavePhoneSettings(store.Path, new JsonObject
        {
            ["telegram"] = new JsonObject { ["enabled"] = true, ["pairedChatId"] = "owner-chat" },
            ["ntfy"] = new JsonObject { ["enabled"] = true, ["topic"] = "alerts" }
        }, newToken: "fake-token");

        var sentNtfy = new List<string>();
        var sentTelegram = new List<string>();
        Task<HttpResponseMessage> FakeHttp(HttpRequestMessage req, CancellationToken ct)
        {
            var body = req.Content?.ReadAsStringAsync(ct).GetAwaiter().GetResult() ?? "";
            if (req.RequestUri!.AbsolutePath.Contains("sendMessage"))
            {
                var node = JsonNode.Parse(body)!;
                sentTelegram.Add(node["text"]!.GetValue<string>());
            }
            else if (req.RequestUri.Host == "ntfy.sh")
            {
                sentNtfy.Add(body);
            }
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"result":{}}""", System.Text.Encoding.UTF8, "application/json")
            });
        }

        var project = new JsonObject
        {
            ["id"] = "proj-split",
            ["name"] = "Harbor Split",
            ["status"] = "complete",
            ["goal"] = "Split big feature",
            ["goalSplit"] = new JsonObject
            {
                ["chainAlert"] = new JsonObject
                {
                    ["key"] = "baseline-key",
                    ["type"] = "started",
                    ["text"] = "Old startup alert that must not replay.",
                    ["done"] = false
                }
            }
        };
        var snapshot = new JsonObject { ["projects"] = new JsonArray { project } };

        var notifier = Phone.CreatePhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store.Path,
            Fetch = FakeHttp,
            GetSnapshot = () => Task.FromResult<JsonObject?>(snapshot.DeepClone()!.AsObject())
        });

        // 1. Startup baseline records existing chainAlert key without replaying it.
        await notifier.CheckTransitionsAsync();
        await notifier.CheckTransitionsAsync();
        Assert.Empty(sentTelegram);
        Assert.Empty(sentNtfy);

        // 2. Continuation alert + status transition -> delivers once without duplicate AlertForStatus alert.
        project["status"] = "watching";
        project["goalSplit"]!["chainAlert"] = new JsonObject
        {
            ["key"] = "part-started:g-1-p2",
            ["type"] = "started",
            ["text"] = "Part 1 of 3 was merged: Planwharf started part 2, Build UI.",
            ["done"] = false
        };
        await notifier.CheckTransitionsAsync();
        Assert.Single(sentTelegram);
        Assert.Single(sentNtfy);
        Assert.Contains("Started ▶️", sentTelegram[0]);
        Assert.Contains("Part 1 of 3 was merged: Planwharf started part 2, Build UI.", sentTelegram[0]);
        Assert.Contains("Status: Started ▶️", sentNtfy[0]);
        Assert.Contains("Part 1 of 3 was merged: Planwharf started part 2, Build UI.", sentNtfy[0]);

        // Repeated poll with same key sends nothing.
        sentTelegram.Clear();
        sentNtfy.Clear();
        await notifier.CheckTransitionsAsync();
        Assert.Empty(sentTelegram);
        Assert.Empty(sentNtfy);

        // 3. Chain paused alert -> needs_owner delivered once without duplicate generic alert.
        project["status"] = "waiting_on_you";
        project["goalSplit"]!["chainAlert"] = new JsonObject
        {
            ["key"] = "pr-closed:g-1-p2",
            ["type"] = "needs_owner",
            ["text"] = "Pull request for part 2 was closed without merging.",
            ["done"] = false
        };
        await notifier.CheckTransitionsAsync();
        Assert.Single(sentTelegram);
        Assert.Single(sentNtfy);
        Assert.Contains("Needs your attention 🔔", sentTelegram[0]);
        Assert.Contains("Pull request for part 2 was closed without merging.", sentTelegram[0]);
        Assert.Contains("Status: Needs your attention 🔔", sentNtfy[0]);
        Assert.Contains("Pull request for part 2 was closed without merging.", sentNtfy[0]);

        // 4. All parts merged alert -> done delivered once without duplicate generic alert.
        sentTelegram.Clear();
        sentNtfy.Clear();
        project["status"] = "complete";
        project["goalSplit"]!["chainAlert"] = new JsonObject
        {
            ["key"] = "goal-merged:g-1",
            ["type"] = "done",
            ["text"] = "All 3 parts merged.",
            ["done"] = true
        };
        await notifier.CheckTransitionsAsync();
        Assert.Single(sentTelegram);
        Assert.Single(sentNtfy);
        Assert.Contains("Done ✅", sentTelegram[0]);
        Assert.Contains("All 3 parts merged.", sentTelegram[0]);
        Assert.Contains("Status: Done ✅", sentNtfy[0]);
        Assert.Contains("All 3 parts merged.", sentNtfy[0]);
    }

    [Fact]
    public async Task Split_chain_alert_is_not_replayed_after_restart()
    {
        using var store = new TempStore();
        Phone.SavePhoneSettings(store.Path, new JsonObject
        {
            ["ntfy"] = new JsonObject { ["enabled"] = true, ["topic"] = "alerts" }
        }, newToken: "fake-token");
        var sent = 0;
        Task<HttpResponseMessage> FakeHttp(HttpRequestMessage req, CancellationToken ct)
        {
            if (req.RequestUri!.Host == "ntfy.sh") sent++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"result":{}}""", System.Text.Encoding.UTF8, "application/json")
            });
        }
        var project = new JsonObject
        {
            ["id"] = "proj-r",
            ["name"] = "Restart",
            ["status"] = "watching",
            ["goalSplit"] = new JsonObject { ["chainAlert"] = new JsonObject { ["key"] = "part-started:p2", ["type"] = "started", ["text"] = "Part 1 of 2 was merged.", ["done"] = false } }
        };
        PhoneNotifier Make() => Phone.CreatePhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store.Path,
            Fetch = FakeHttp,
            GetSnapshot = () => Task.FromResult<JsonObject?>(new JsonObject { ["projects"] = new JsonArray { project.DeepClone() } })
        });
        var first = Make();
        await first.CheckTransitionsAsync();
        await first.CheckTransitionsAsync();
        var second = Make(); // simulated restart
        await second.CheckTransitionsAsync();
        await second.CheckTransitionsAsync();
        Assert.Equal(0, sent);
        project["goalSplit"]!["chainAlert"] = new JsonObject { ["key"] = "part-started:p3", ["type"] = "started", ["text"] = "Part 2 of 3 was merged.", ["done"] = false };
        await second.CheckTransitionsAsync();
        await second.CheckTransitionsAsync();
        Assert.Equal(1, sent);
    }

    [Fact]
    public async Task Split_chain_alerts_handle_stopped_paused_text_changes_and_multi_part_progression()
    {
        using var store = new TempStore();
        Phone.SavePhoneSettings(store.Path, new JsonObject
        {
            ["telegram"] = new JsonObject { ["enabled"] = true, ["pairedChatId"] = "owner-chat" },
            ["ntfy"] = new JsonObject { ["enabled"] = true, ["topic"] = "alerts" }
        }, newToken: "fake-token");

        var sentTelegram = new List<string>();
        var sentNtfy = new List<string>();
        Task<HttpResponseMessage> FakeHttp(HttpRequestMessage req, CancellationToken ct)
        {
            var body = req.Content?.ReadAsStringAsync(ct).GetAwaiter().GetResult() ?? "";
            if (req.RequestUri!.AbsolutePath.Contains("sendMessage"))
                sentTelegram.Add(JsonNode.Parse(body)!["text"]!.GetValue<string>());
            else if (req.RequestUri.Host == "ntfy.sh")
                sentNtfy.Add(body);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"result":{}}""", System.Text.Encoding.UTF8, "application/json")
            });
        }

        var project = new JsonObject
        {
            ["id"] = "proj-multi",
            ["name"] = "Harbor Multi",
            ["status"] = "watching",
            ["goal"] = "Large multi-part goal"
        };

        PhoneNotifier Make() => Phone.CreatePhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store.Path,
            Fetch = FakeHttp,
            GetSnapshot = () => Task.FromResult<JsonObject?>(new JsonObject { ["projects"] = new JsonArray { project.DeepClone() } })
        });

        var notifier = Make();
        await notifier.CheckTransitionsAsync(); // baseline with no chainAlert

        // 1. Part 1 merged -> Part 2 started
        project["goalSplit"] = new JsonObject
        {
            ["chainAlert"] = new JsonObject
            {
                ["key"] = "part-started:g-2-p2",
                ["type"] = "started",
                ["text"] = "Part 1 of 3 was merged: Planwharf started part 2, Engine.",
                ["done"] = false
            }
        };
        await notifier.CheckTransitionsAsync();
        Assert.Single(sentTelegram);
        Assert.Single(sentNtfy);
        Assert.Contains("Started ▶️", sentTelegram[0]);
        Assert.Contains("Part 1 of 3 was merged: Planwharf started part 2, Engine.", sentNtfy[0]);

        // 2. Same key with changed text -> delivers updated text once, then deduplicates
        sentTelegram.Clear();
        sentNtfy.Clear();
        project["goalSplit"]!["chainAlert"] = new JsonObject
        {
            ["key"] = "part-started:g-2-p2",
            ["type"] = "started",
            ["text"] = "Part 1 of 3 was merged: Planwharf started part 2, Engine core.",
            ["done"] = false
        };
        await notifier.CheckTransitionsAsync();
        await notifier.CheckTransitionsAsync();
        Assert.Single(sentTelegram);
        Assert.Single(sentNtfy);
        Assert.Contains("Engine core.", sentTelegram[0]);

        // 3. Paused / stopped alert with status transition -> maps paused to stopped without duplicate status alert
        sentTelegram.Clear();
        sentNtfy.Clear();
        project["status"] = "checkpointed";
        project["goalSplit"]!["chainAlert"] = new JsonObject
        {
            ["key"] = "part-paused:g-2-p2:OWNER_STOPPED",
            ["type"] = "paused",
            ["text"] = "Chain paused after owner stop.",
            ["done"] = false
        };
        await notifier.CheckTransitionsAsync();
        await notifier.CheckTransitionsAsync();
        Assert.Single(sentTelegram);
        Assert.Single(sentNtfy);
        Assert.Contains("Stopped ⏹", sentTelegram[0]);
        Assert.Contains("Chain paused after owner stop.", sentTelegram[0]);
        Assert.Contains("Status: Stopped ⏹", sentNtfy[0]);
        Assert.Contains("Chain paused after owner stop.", sentNtfy[0]);

        // 4. Restart while paused does not replay the paused alert
        sentTelegram.Clear();
        sentNtfy.Clear();
        var restarted = Make();
        await restarted.CheckTransitionsAsync();
        await restarted.CheckTransitionsAsync();
        Assert.Empty(sentTelegram);
        Assert.Empty(sentNtfy);

        // 5. Multi-part progression resumes: part 3 started (done=false fallback), then all parts merged (done=true fallback)
        project["status"] = "watching";
        project["goalSplit"]!["chainAlert"] = new JsonObject
        {
            ["key"] = "part-started:g-2-p3",
            ["text"] = "Part 2 of 3 was merged: Planwharf started part 3, UI.",
            ["done"] = false
        };
        await restarted.CheckTransitionsAsync();
        Assert.Single(sentTelegram);
        Assert.Single(sentNtfy);
        Assert.Contains("Started ▶️", sentTelegram[0]);
        Assert.Contains("Part 2 of 3 was merged: Planwharf started part 3, UI.", sentNtfy[0]);

        sentTelegram.Clear();
        sentNtfy.Clear();
        project["status"] = "complete";
        project["goalSplit"]!["chainAlert"] = new JsonObject
        {
            ["key"] = "goal-merged:g-2",
            ["text"] = "All 3 parts merged.",
            ["done"] = true
        };
        await restarted.CheckTransitionsAsync();
        Assert.Single(sentTelegram);
        Assert.Single(sentNtfy);
        Assert.Contains("Done ✅", sentTelegram[0]);
        Assert.Contains("All 3 parts merged.", sentNtfy[0]);

        // 6. Later status transition without a new chainAlert still sends normal status alert
        sentTelegram.Clear();
        sentNtfy.Clear();
        project["status"] = "failed";
        await restarted.CheckTransitionsAsync();
        Assert.Single(sentTelegram);
        Assert.Single(sentNtfy);
        Assert.Contains("Failed ❌", sentTelegram[0]);
    }
}
