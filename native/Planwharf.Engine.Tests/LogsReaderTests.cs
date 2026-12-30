using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Planwharf.Engine;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class LogsReaderTests : IDisposable
{
    static readonly DateTimeOffset BaseNowUtc = new(2026, 12, 16, 18, 41, 21, TimeSpan.Zero);
    static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    readonly string _tempRoot;
    readonly string _dataDir;
    readonly string _attemptsDir;

    public LogsReaderTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "pw-logs-reader-" + Guid.NewGuid().ToString("N"));
        _dataDir = Path.Combine(_tempRoot, "data");
        _attemptsDir = Path.Combine(_dataDir, ".attempts-plan");
        Directory.CreateDirectory(Path.Combine(_attemptsDir, "logs"));
        Directory.CreateDirectory(Path.Combine(_attemptsDir, "results"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    NotebookPlan CreatePlan() => new([
        new NotebookProject("alpha", "Alpha App", Path.Combine(_tempRoot, "alpha-repo")),
        new NotebookProject("beta", "Beta Secret Project", Path.Combine(_tempRoot, "beta-repo"))
    ]);

    [Fact]
    public void Reads_engine_diary_timeline_and_notes_with_dedup_and_cross_project_exclusion()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("PlusTwo", TimeSpan.FromHours(2), "PlusTwo", "PlusTwo");
        var diaryPath = Path.Combine(_dataDir, "native-csharp.log");
        var diaryLines = new[]
        {
            "2026-12-16 20:30:00.100 Engine started with token=sk-secret1234567890",
            "  continuation line for startup",
            "2026-12-16 20:31:00.000 Snapshot for beta failed at " + Path.Combine(_tempRoot, "beta-repo"),
            "2026-12-16 20:32:00.000 Snapshot for Beta Secret Project queued",
            "2026-12-16 20:33:00.000 Snapshot for alpha ready",
            "2026-12-16 19:00:00.000 Older diary line outside 30m window"
        };
        File.WriteAllText(diaryPath, string.Join("\n", diaryLines) + "\n", Utf8);
        var originalHash = SHA256.HashData(File.ReadAllBytes(diaryPath));

        var noteTs = "2026-12-16T18:35:00.000Z";
        var projectLog = new JsonArray();
        // Include 15 retained notes (> 12-item preview) plus 1 duplicate NOTE in timeline
        projectLog.Add((JsonNode)new JsonObject { ["at"] = noteTs, ["text"] = "Shared note message" });
        for (var i = 1; i <= 14; i++)
        {
            projectLog.Add((JsonNode)new JsonObject
            {
                ["at"] = BaseNowUtc.AddMinutes(-i).ToString("O"),
                ["text"] = $"Retained project note {i}"
            });
        }

        var store = new JsonObject
        {
            ["execution"] = new JsonObject
            {
                ["timeline"] = new JsonArray(
                    new JsonObject
                    {
                        ["id"] = "ev-1",
                        ["projectId"] = "alpha",
                        ["type"] = "NOTE",
                        ["summary"] = "Shared note message",
                        ["createdAt"] = noteTs
                    },
                    new JsonObject
                    {
                        ["id"] = "ev-2",
                        ["projectId"] = "alpha",
                        ["type"] = "SUBTASK_STARTED",
                        ["summary"] = "Worker started slice",
                        ["createdAt"] = "2026-12-16T18:36:00.000Z"
                    },
                    new JsonObject
                    {
                        ["id"] = "ev-beta",
                        ["projectId"] = "beta",
                        ["type"] = "NOTE",
                        ["summary"] = "Beta secret note sk-betasecret999999",
                        ["createdAt"] = "2026-12-16T18:37:00.000Z"
                    })
            },
            ["projects"] = new JsonObject
            {
                ["alpha"] = new JsonObject { ["log"] = projectLog },
                ["beta"] = new JsonObject
                {
                    ["log"] = new JsonArray(new JsonObject { ["at"] = "2026-12-16T18:38:00.000Z", ["text"] = "Beta only log" })
                }
            }
        };

        var result = LogsReader.Read(
            new LogsQuery("alpha", 30, LogSourceKind.Engine, BaseNowUtc, zone),
            new LogsSourceContext(_dataDir, _attemptsDir, CreatePlan(), store));

        Assert.Null(result.Error);
        // 2 matching diary entries (20:30 + continuation, 20:33) + 2 timeline (ev-1, ev-2) + 14 non-duplicate notes = 18
        Assert.Equal(18, result.Entries.Count);
        var diaryStart = Assert.Single(result.Entries, e => e.Id == "eng-diary-1");
        Assert.Equal("engine", diaryStart.Scope);
        Assert.Null(diaryStart.ProjectId);
        Assert.Equal(TimestampProvenance.DiaryLocal, diaryStart.TimestampProvenance);
        Assert.Equal(new DateTimeOffset(2026, 12, 16, 18, 30, 0, 100, TimeSpan.Zero), diaryStart.TimestampUtc);
        Assert.Contains("[REDACTED]", diaryStart.Message);
        Assert.Contains("continuation line for startup", diaryStart.Message);
        Assert.DoesNotContain("sk-secret1234567890", diaryStart.Message);

        Assert.DoesNotContain(result.Entries, e => e.Message.Contains("beta", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, result.Entries.Count(e => e.Message.Contains("Shared note message", StringComparison.Ordinal)));
        Assert.Equal(originalHash, SHA256.HashData(File.ReadAllBytes(diaryPath)));
    }

    [Fact]
    public void A_result_or_error_written_as_plain_text_is_read_and_does_not_break_the_logs()
    {
        // Owner, 17 December 2026: "Could not load logs". Claude ends its stream with "result" as text, and other
        // tools write "error" as text; reading a field inside them stopped the whole page.
        var log = Path.Combine(_attemptsDir, "logs", "attempt-1.log");
        File.WriteAllText(log, string.Join("\n",
            new JsonObject { ["type"] = "result", ["timestamp"] = "2026-12-16T18:25:00.000Z", ["result"] = "All done, tests pass." }.ToJsonString(),
            new JsonObject { ["type"] = "error", ["timestamp"] = "2026-12-16T18:26:00.000Z", ["error"] = "Rate limit reached." }.ToJsonString()) + "\n", Utf8);
        File.WriteAllText(Path.Combine(_attemptsDir, "attempts.json"), new JsonObject
        {
            ["attempts"] = new JsonArray(new JsonObject { ["id"] = "attempt-1", ["projectId"] = "alpha", ["megaTaskId"] = "MT-1", ["subTaskId"] = "MT-1-ST-01", ["modelId"] = "opus" })
        }.ToJsonString(), Utf8);
        var store = new JsonObject
        {
            ["execution"] = new JsonObject
            {
                ["megaTasks"] = new JsonArray(new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha" }),
                ["subTasks"] = new JsonArray(new JsonObject { ["id"] = "MT-1-ST-01", ["megaTaskId"] = "MT-1", ["attemptIds"] = new JsonArray("attempt-1") })
            },
            ["asks"] = new JsonArray(new JsonObject { ["projectId"] = "alpha", ["createdAt"] = "2026-12-16T18:27:00.000Z", ["question"] = "Go on?", ["diagnostic"] = "plain text" })
        };

        var result = LogsReader.Read(new LogsQuery("alpha", 30, null, BaseNowUtc), new LogsSourceContext(_dataDir, _attemptsDir, CreatePlan(), store));

        Assert.Null(result.Error);
        Assert.DoesNotContain(result.Warnings, w => w.StartsWith("Could not read", StringComparison.Ordinal));
        Assert.Contains(result.Entries, e => e.Message.Contains("All done, tests pass.", StringComparison.Ordinal));
        Assert.Contains(result.Entries, e => e.Message.Contains("Rate limit reached.", StringComparison.Ordinal));
    }

    [Fact]
    public void Stream_rows_with_no_text_are_left_out_of_the_logs()
    {
        // Owner, 20 December 2026: copied logs were hundreds of bare "stream_event" lines around the tool calls.
        var log = Path.Combine(_attemptsDir, "logs", "attempt-1.log");
        var tool = new JsonObject
        {
            ["type"] = "assistant",
            ["timestamp"] = "2026-12-16T18:25:03.000Z",
            ["message"] = new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["name"] = "Bash", ["input"] = new JsonObject { ["command"] = "npm test" } })
            }
        };
        File.WriteAllText(log, string.Join("\n",
            new JsonObject { ["type"] = "system", ["timestamp"] = "2026-12-16T18:25:00.000Z" }.ToJsonString(),
            new JsonObject { ["type"] = "stream_event", ["timestamp"] = "2026-12-16T18:25:01.000Z", ["event"] = new JsonObject { ["type"] = "content_block_delta" } }.ToJsonString(),
            new JsonObject { ["type"] = "stream_event", ["timestamp"] = "2026-12-16T18:25:02.000Z", ["event"] = new JsonObject { ["type"] = "message_stop" } }.ToJsonString(),
            tool.ToJsonString(),
            new JsonObject { ["type"] = "rate_limit_event", ["timestamp"] = "2026-12-16T18:25:04.000Z" }.ToJsonString()) + "\n", Utf8);
        File.WriteAllText(Path.Combine(_attemptsDir, "attempts.json"), new JsonObject
        {
            ["attempts"] = new JsonArray(new JsonObject { ["id"] = "attempt-1", ["projectId"] = "alpha", ["megaTaskId"] = "MT-1", ["subTaskId"] = "MT-1-ST-01", ["modelId"] = "opus" })
        }.ToJsonString(), Utf8);
        var store = new JsonObject
        {
            ["execution"] = new JsonObject
            {
                ["megaTasks"] = new JsonArray(new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha" }),
                ["subTasks"] = new JsonArray(new JsonObject { ["id"] = "MT-1-ST-01", ["megaTaskId"] = "MT-1", ["attemptIds"] = new JsonArray("attempt-1") })
            }
        };

        var result = LogsReader.Read(new LogsQuery("alpha", 30, null, BaseNowUtc), new LogsSourceContext(_dataDir, _attemptsDir, CreatePlan(), store));

        Assert.Null(result.Error);
        Assert.Contains(result.Entries, e => e.Command == "npm test");
        Assert.DoesNotContain(result.Entries, e => e.Message.EndsWith("stream_event", StringComparison.Ordinal)
            || e.Message.EndsWith("system", StringComparison.Ordinal) || e.Message.EndsWith("rate_limit_event", StringComparison.Ordinal));
    }

    [Fact]
    public void Reads_worker_attempts_streams_exits_retries_and_check_outcomes_preserving_provenance()
    {
        var attempt1Log = Path.Combine(_attemptsDir, "logs", "attempt-1.log");
        var attempt1Rcpt = Path.Combine(_attemptsDir, "logs", "attempt-1.receipts.jsonl");
        var attempt1Exit = Path.Combine(_attemptsDir, "results", "attempt-1.exit.json");
        var attempt2Log = Path.Combine(_attemptsDir, "logs", "attempt-2.log");

        // Attempt 1: codex command failing with exit 127 + claude reported command (no exit) + grok timed_out,
        // where line 2 lacks upstream timestamp and gets CapturedReceipt while line 3 has no receipt -> Missing.
        var line1 = new JsonObject
        {
            ["type"] = "item.completed",
            ["timestamp"] = "2026-12-16T18:20:00.000Z",
            ["item"] = new JsonObject
            {
                ["type"] = "command_execution",
                ["command"] = "dotnet test --filter Foo --api-key supersecret123",
                ["exit_code"] = 127,
                ["aggregated_output"] = "sh: dotnet: command not found"
            }
        }.ToJsonString();
        var line2 = new JsonObject
        {
            ["type"] = "assistant",
            ["message"] = new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject
                {
                    ["type"] = "tool_use",
                    ["name"] = "Bash",
                    ["input"] = new JsonObject { ["command"] = "git status" }
                })
            }
        }.ToJsonString();
        var line3 = "historical plain line without timestamp";

        File.WriteAllText(attempt1Log, string.Join("\n", line1, line2, line3) + "\n", Utf8);
        var rcpt = new JsonObject
        {
            ["seq"] = 2,
            ["stream"] = "stdout",
            ["receivedAt"] = "2026-12-16T18:21:00.000Z",
            ["lineHash"] = LogsReader.ComputeLineHash(line2)
        }.ToJsonString();
        File.WriteAllText(attempt1Rcpt, rcpt + "\n", Utf8);

        File.WriteAllText(attempt1Exit, new JsonObject
        {
            ["attemptId"] = "attempt-1",
            ["exitCode"] = 1,
            ["provider"] = "codex",
            ["model"] = "gpt-6.1-sol",
            ["createdAt"] = "2026-12-16T18:22:00.000Z"
        }.ToJsonString() + "\n", Utf8);

        // Attempt 2 (retry): passing command
        File.WriteAllText(attempt2Log, new JsonObject
        {
            ["type"] = "item.completed",
            ["timestamp"] = "2026-12-16T18:25:00.000Z",
            ["item"] = new JsonObject
            {
                ["type"] = "command_execution",
                ["command"] = "dotnet test --filter LogsTests",
                ["exit_code"] = 0,
                ["aggregated_output"] = "Passed!"
            }
        }.ToJsonString() + "\n", Utf8);

        // Other project attempt must be excluded
        var betaLog = Path.Combine(_attemptsDir, "logs", "attempt-beta.log");
        File.WriteAllText(betaLog, new JsonObject
        {
            ["type"] = "item.completed",
            ["timestamp"] = "2026-12-16T18:26:00.000Z",
            ["item"] = new JsonObject
            {
                ["type"] = "command_execution",
                ["command"] = "echo beta-secret-cmd",
                ["exit_code"] = 0
            }
        }.ToJsonString() + "\n", Utf8);

        File.WriteAllText(Path.Combine(_attemptsDir, "attempts.json"), new JsonObject
        {
            ["nextId"] = 3,
            ["attempts"] = new JsonArray(
                new JsonObject { ["id"] = "attempt-1", ["projectId"] = "alpha", ["megaTaskId"] = "MT-1", ["subTaskId"] = "MT-1-ST-01", ["modelId"] = "gpt-6.1-sol" },
                new JsonObject { ["id"] = "attempt-2", ["projectId"] = "alpha", ["megaTaskId"] = "MT-1", ["subTaskId"] = "MT-1-ST-01", ["modelId"] = "gpt-6.1-sol" },
                new JsonObject { ["id"] = "attempt-beta", ["projectId"] = "beta", ["megaTaskId"] = "MT-B", ["subTaskId"] = "MT-B-ST-01", ["modelId"] = "gpt-6.1-sol" })
        }.ToJsonString(), Utf8);

        var store = new JsonObject
        {
            ["execution"] = new JsonObject
            {
                ["megaTasks"] = new JsonArray(new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha", ["taskId"] = "job-1" }),
                ["subTasks"] = new JsonArray(new JsonObject
                {
                    ["id"] = "MT-1-ST-01",
                    ["megaTaskId"] = "MT-1",
                    ["attemptIds"] = new JsonArray("attempt-1", "attempt-2")
                }),
                ["results"] = new JsonArray(new JsonObject
                {
                    ["megaTaskId"] = "MT-1",
                    ["subTaskId"] = "MT-1-ST-01",
                    ["attemptId"] = "attempt-2",
                    ["exitCode"] = 0,
                    ["createdAt"] = "2026-12-16T18:25:30.000Z",
                    ["logPath"] = attempt2Log
                })
            }
        };

        var result = LogsReader.Read(
            new LogsQuery("alpha", 30, LogSourceKind.Worker, BaseNowUtc),
            new LogsSourceContext(_dataDir, _attemptsDir, CreatePlan(), store));

        Assert.Null(result.Error);
        Assert.Equal(1, result.UntimestampedCount);
        Assert.DoesNotContain(result.Entries, e => e.AttemptId == "attempt-beta" || (e.Command?.Contains("beta-secret-cmd") ?? false));

        var failedCmd = Assert.Single(result.Entries, e => e.AttemptId == "attempt-1" && e.CommandExitCode == 127);
        Assert.Equal(EvidenceProvenance.Observed, failedCmd.EvidenceProvenance);
        Assert.Equal(CheckOutcomes.DidNotRun, failedCmd.CheckOutcome);
        Assert.Contains("[REDACTED]", failedCmd.Command);
        Assert.DoesNotContain("supersecret123", failedCmd.Command);

        var reportedCmd = Assert.Single(result.Entries, e => e.AttemptId == "attempt-1" && e.Command == "git status");
        Assert.Null(reportedCmd.CommandExitCode);
        Assert.Equal(EvidenceProvenance.Reported, reportedCmd.EvidenceProvenance);
        Assert.Equal(TimestampProvenance.CapturedReceipt, reportedCmd.TimestampProvenance);

        var exitEntry = Assert.Single(result.Entries, e => e.Id == "wrk-exit-attempt-1");
        Assert.Equal(1, exitEntry.ProviderExitCode);
        Assert.Null(exitEntry.CommandExitCode);
        Assert.Equal(EvidenceProvenance.Metadata, exitEntry.EvidenceProvenance);

        var retryCmd = Assert.Single(result.Entries, e => e.AttemptId == "attempt-2" && e.Command == "dotnet test --filter LogsTests");
        Assert.Equal(0, retryCmd.CommandExitCode);
        Assert.Equal(CheckOutcomes.Passed, retryCmd.CheckOutcome);
    }

    [Fact]
    public void Reads_lead_invocations_asks_and_receipts_excluding_other_projects_and_worker_rows()
    {
        var invPath = Path.Combine(_attemptsDir, "invocations.jsonl");
        var leadRcptPath = Path.Combine(_attemptsDir, "logs", "lead.receipts.jsonl");

        var invLines = new[]
        {
            new JsonObject
            {
                ["id"] = "inv-1", ["role"] = "orchestrator", ["projectId"] = "alpha",
                ["provider"] = "codex", ["model"] = "gpt-6-astra",
                ["startTime"] = "2026-12-16T18:30:00.000Z", ["status"] = "RUNNING"
            }.ToJsonString(),
            new JsonObject
            {
                ["id"] = "inv-1", ["role"] = "orchestrator", ["projectId"] = "alpha",
                ["provider"] = "codex", ["model"] = "gpt-6-astra",
                ["startTime"] = "2026-12-16T18:30:00.000Z", ["endTime"] = "2026-12-16T18:30:05.000Z",
                ["status"] = "COMPLETE", ["processExit"] = 0, ["reason"] = "user reasoning request"
            }.ToJsonString(),
            new JsonObject
            {
                ["id"] = "inv-sup", ["role"] = "supervisor", ["projectId"] = "alpha",
                ["provider"] = "api", ["model"] = "sup-model",
                ["endTime"] = "2026-12-16T18:32:00.000Z", ["status"] = "COMPLETE", ["processExit"] = 0
            }.ToJsonString(),
            new JsonObject
            {
                ["id"] = "inv-beta", ["role"] = "orchestrator", ["projectId"] = "beta",
                ["provider"] = "codex", ["model"] = "gpt-6-astra",
                ["endTime"] = "2026-12-16T18:33:00.000Z", ["status"] = "COMPLETE", ["processExit"] = 0
            }.ToJsonString(),
            new JsonObject
            {
                ["id"] = "inv-wrk", ["role"] = "worker", ["projectId"] = "alpha",
                ["attemptId"] = "attempt-1", ["endTime"] = "2026-12-16T18:34:00.000Z", ["status"] = "COMPLETE"
            }.ToJsonString()
        };
        File.WriteAllText(invPath, string.Join("\n", invLines) + "\n{\"truncated\": ", Utf8);

        File.WriteAllText(leadRcptPath, new JsonObject
        {
            ["receivedAt"] = "2026-12-16T18:31:00.000Z",
            ["projectId"] = "alpha",
            ["role"] = "orchestrator",
            ["provider"] = "claude",
            ["model"] = "claude-lead",
            ["message"] = "Lead tool call: Bash",
            ["command"] = "git log --oneline -n 5"
        }.ToJsonString() + "\n" + new JsonObject
        {
            ["receivedAt"] = "2026-12-16T18:31:30.000Z",
            ["projectId"] = "beta",
            ["role"] = "orchestrator",
            ["message"] = "Beta lead event"
        }.ToJsonString() + "\n", Utf8);

        var store = new JsonObject
        {
            ["asks"] = new JsonArray(
                new JsonObject
                {
                    ["at"] = "2026-12-16T18:35:00.000Z",
                    ["projectId"] = "alpha",
                    ["orchestratorId"] = "gpt-6-astra",
                    ["question"] = "Check status with Bearer topsecret999"
                },
                new JsonObject
                {
                    ["at"] = "2026-12-16T18:36:00.000Z",
                    ["projectId"] = "beta",
                    ["orchestratorId"] = "gpt-6-astra",
                    ["question"] = "Beta secret question"
                })
        };

        var result = LogsReader.Read(
            new LogsQuery("alpha", 30, LogSourceKind.Lead, BaseNowUtc),
            new LogsSourceContext(_dataDir, _attemptsDir, CreatePlan(), store));

        Assert.Null(result.Error);
        Assert.Equal(1, result.MalformedCount);
        Assert.Equal(4, result.Entries.Count); // inv-1 (deduped), inv-sup, lead-rcpt, ask-alpha
        Assert.DoesNotContain(result.Entries, e => e.Id.Contains("inv-beta") || e.Message.Contains("Beta", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(result.Entries, e => e.Id.Contains("inv-wrk"));
        var inv = Assert.Single(result.Entries, e => e.Id == "lead-inv-inv-1");
        Assert.Equal(0, inv.ProviderExitCode);
        Assert.Null(inv.CommandExitCode);
        var rcpt = Assert.Single(result.Entries, e => e.Command == "git log --oneline -n 5");
        Assert.Equal(TimestampProvenance.CapturedReceipt, rcpt.TimestampProvenance);
        Assert.Equal(EvidenceProvenance.Reported, rcpt.EvidenceProvenance);
        var ask = Assert.Single(result.Entries, e => e.Id.StartsWith("lead-ask-", StringComparison.Ordinal));
        Assert.Contains("[REDACTED]", ask.Message);
        Assert.DoesNotContain("topsecret999", ask.Message);
    }

    // Owner's attempt-547, 30 December 2026: "cat converter-process.json" lost its first line, four times.
    [Fact]
    public void Json_printed_by_a_command_is_shown_line_by_line()
    {
        string[] printed = ["{", "  \"pid\": 7,", "  \"parts\": [", "[", "  ]", "}", "{\"exit\":0}", "[1, 2]"];
        const string cut = "{\"type\":\"item.comp";
        const string message = "{\"type\":\"error\",\"message\":\"Reconnecting... 1/5\"}";
        var log = Path.Combine(_attemptsDir, "logs", "attempt-json.log");
        string[] lines = [.. printed, cut, message];
        File.WriteAllText(log, string.Join("\n", lines) + "\n", Utf8);
        File.WriteAllText(LogsReader.ReceiptPathForLog(log), string.Join("\n", lines.Select((line, i) => new JsonObject
        {
            ["seq"] = i + 1, ["receivedAt"] = $"2026-12-16T18:39:{i:00}.000Z", ["stream"] = i < printed.Length ? "stderr" : "stdout",
            ["lineHash"] = LogsReader.ComputeLineHash(line)
        }.ToJsonString())) + "\n", Utf8);
        var store = new JsonObject
        {
            ["execution"] = new JsonObject
            {
                ["megaTasks"] = new JsonArray(new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha" }),
                ["subTasks"] = new JsonArray(new JsonObject { ["id"] = "MT-1-ST-01", ["megaTaskId"] = "MT-1", ["attemptIds"] = new JsonArray("attempt-json") })
            },
            ["projects"] = new JsonObject { ["alpha"] = new JsonObject { ["dispatch"] = new JsonArray(new JsonObject
                { ["attemptId"] = "attempt-json", ["megaTaskId"] = "MT-1", ["subTaskId"] = "MT-1-ST-01", ["logPath"] = log }) } }
        };

        var result = LogsReader.Read(new LogsQuery("alpha", 30, LogSourceKind.Worker, BaseNowUtc),
            new LogsSourceContext(_dataDir, _attemptsDir, CreatePlan(), store));

        Assert.Equal([.. printed.Select(line => "[stderr] " + line), cut, "Reconnecting... 1/5"],
            result.Entries.Where(e => e.Id.StartsWith("wrk-stream-", StringComparison.Ordinal)).OrderBy(e => e.TimestampUtc).Select(e => e.Message));
        Assert.Equal(1, result.MalformedCount);
    }

    [Fact]
    public void Rejects_traversal_and_handles_missing_oversized_tailed_and_cancelled_reads()
    {
        var outsideFile = Path.Combine(_tempRoot, "outside-secret.log");
        File.WriteAllText(outsideFile, "2026-12-16T18:35:00.000Z secret outside\n", Utf8);

        var oversizedPath = Path.Combine(_attemptsDir, "logs", "attempt-big.log");
        var hugeLine = new string('x', LogsLimits.MaxLineBytes + 100);
        var validLine = new JsonObject
        {
            ["type"] = "item.completed",
            ["timestamp"] = "2026-12-16T18:39:00.000Z",
            ["item"] = new JsonObject { ["type"] = "command_execution", ["command"] = "dotnet --version", ["exit_code"] = 0 }
        }.ToJsonString();
        File.WriteAllText(oversizedPath, hugeLine + "\n" + validLine + "\n", Utf8);

        var store = new JsonObject
        {
            ["execution"] = new JsonObject
            {
                ["megaTasks"] = new JsonArray(new JsonObject { ["id"] = "MT-1", ["projectId"] = "alpha" }),
                ["subTasks"] = new JsonArray(new JsonObject
                {
                    ["id"] = "MT-1-ST-01",
                    ["megaTaskId"] = "MT-1",
                    ["attemptIds"] = new JsonArray("attempt-esc", "attempt-big")
                })
            },
            ["projects"] = new JsonObject
            {
                ["alpha"] = new JsonObject
                {
                    ["dispatch"] = new JsonArray(
                        new JsonObject
                        {
                            ["attemptId"] = "attempt-esc",
                            ["megaTaskId"] = "MT-1",
                            ["subTaskId"] = "MT-1-ST-01",
                            ["logPath"] = Path.Combine(_attemptsDir, "..", "..", "outside-secret.log"),
                            ["exitPath"] = Path.Combine(_attemptsDir, "..", "..", "outside-secret.log")
                        },
                        new JsonObject
                        {
                            ["attemptId"] = "attempt-big",
                            ["megaTaskId"] = "MT-1",
                            ["subTaskId"] = "MT-1-ST-01",
                            ["logPath"] = oversizedPath
                        })
                }
            }
        };

        var result = LogsReader.Read(
            new LogsQuery("alpha", 30, LogSourceKind.Worker, BaseNowUtc),
            new LogsSourceContext(_dataDir, _attemptsDir, CreatePlan(), store));

        Assert.DoesNotContain(result.Entries, e => e.Message.Contains("secret outside", StringComparison.Ordinal));
        Assert.Contains(result.MissingSources, m => m.Contains("attempt-esc", StringComparison.Ordinal));
        Assert.Equal(1, result.MalformedCount);
        Assert.Equal(1, result.UntimestampedCount);
        Assert.Single(result.Entries, e => e.Command == "dotnet --version" && e.CommandExitCode == 0);

        // Cancellation is honored immediately
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => LogsReader.Read(
            new LogsQuery("alpha", 30, null, BaseNowUtc),
            new LogsSourceContext(_dataDir, _attemptsDir, CreatePlan(), store),
            cts.Token));
    }

    [Fact]
    public void Non_existent_folders_yield_no_false_containment_warnings_while_invalid_roots_still_do()
    {
        var uninitializedData = Path.Combine(_tempRoot, "uninitialized-data");
        var uninitializedAttempts = Path.Combine(uninitializedData, ".attempts-plan");

        var clean = LogsReader.Read(
            new LogsQuery("alpha", 30, null, BaseNowUtc),
            new LogsSourceContext(uninitializedData, uninitializedAttempts, CreatePlan(), null));

        Assert.Null(clean.Error);
        Assert.Empty(clean.Entries);
        Assert.Empty(clean.MissingSources);

        var fileInsteadOfDir = Path.Combine(_tempRoot, "not-a-directory");
        File.WriteAllText(fileInsteadOfDir, "x", Utf8);

        var rejected = LogsReader.Read(
            new LogsQuery("alpha", 30, null, BaseNowUtc),
            new LogsSourceContext(fileInsteadOfDir, fileInsteadOfDir, CreatePlan(), null));

        Assert.Contains(rejected.MissingSources, m => m.Contains("containment check", StringComparison.Ordinal));
    }
}
