using System.Net;
using System.Text.Json.Nodes;
using Xunit;

namespace Planwharf.Engine.Tests;

public sealed class PhoneSetupTests : IDisposable
{
    readonly string store = Path.Combine(Path.GetTempPath(), "pw-phone-setup-" + Guid.NewGuid().ToString("N"));

    public PhoneSetupTests() => Directory.CreateDirectory(store);
    public void Dispose() => Directory.Delete(store, true);

    [Theory]
    [InlineData(401, "wrong_token")]
    [InlineData(404, "wrong_token")]
    [InlineData(409, "conflict")]
    [InlineData(500, "unavailable")]
    [InlineData(200, "no_message")]
    public async Task Poll_reports_a_safe_reason_and_recovers(int status, string expected)
    {
        Phone.SavePhoneSettings(store, new JsonObject { ["telegram"] = new JsonObject { ["enabled"] = true } }, "synthetic-token");
        var responseStatus = status;
        var notifier = new PhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store,
            Fetch = (_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)responseStatus)
            {
                Content = new StringContent(responseStatus == 200 ? """{"ok":true,"result":[]}"""
                    : """{"ok":false,"description":"synthetic-token secret error"}""")
            })
        });
        Assert.Equal("not_checked", notifier.PollState);
        await notifier.PollUpdatesAsync();
        Assert.Equal(expected, notifier.PollState);
        Assert.DoesNotContain("synthetic-token", notifier.GetSettings().ToJsonString());
        responseStatus = 200;
        await notifier.PollUpdatesAsync();
        Assert.Equal("no_message", notifier.PollState);
        Phone.SavePhoneSettings(store, new JsonObject(), "replacement-token");
        Assert.Equal("not_checked", notifier.PollState);
    }

    [Fact]
    public async Task Disabled_and_missing_token_do_not_contact_Telegram()
    {
        var notifier = new PhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store,
            Fetch = (_, _) => throw new InvalidOperationException("Must not contact Telegram")
        });
        await notifier.PollUpdatesAsync();
        Assert.Equal("disabled", notifier.PollState);
        notifier.UpdateSettings(new JsonObject { ["telegram"] = new JsonObject { ["enabled"] = true } });
        await notifier.PollUpdatesAsync();
        Assert.Equal("missing_token", notifier.PollState);
    }

    [Fact]
    public async Task Pairing_succeeds_and_a_later_poll_failure_is_still_reported()
    {
        var saved = Phone.SavePhoneSettings(store, new JsonObject { ["telegram"] = new JsonObject { ["enabled"] = true } }, "synthetic-token");
        var code = saved["telegram"]!["startCode"]!.GetValue<string>();
        var status = 200;
        var notifier = new PhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store,
            Fetch = (req, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent(req.RequestUri!.AbsolutePath.EndsWith("/getUpdates", StringComparison.Ordinal)
                    ? new JsonObject
                    {
                        ["ok"] = status == 200,
                        ["result"] = new JsonArray(new JsonObject
                        {
                            ["update_id"] = 1,
                            ["message"] = new JsonObject { ["chat"] = new JsonObject { ["id"] = "sample-owner" }, ["text"] = code }
                        })
                    }.ToJsonString() : """{"ok":true,"result":{}}""")
            })
        });
        await notifier.PollUpdatesAsync();
        Assert.Equal("connected", notifier.PollState);
        Assert.True(notifier.GetSettings()["telegram"]!["paired"]!.GetValue<bool>());
        status = 409;
        await notifier.PollUpdatesAsync();
        Assert.Equal("conflict", notifier.PollState);
        status = 200;
        await notifier.PollUpdatesAsync();
        Assert.Equal("connected", notifier.PollState);
    }

    [Fact]
    public async Task A_result_for_a_replaced_token_cannot_change_the_new_setup_status()
    {
        Phone.SavePhoneSettings(store, new JsonObject { ["telegram"] = new JsonObject { ["enabled"] = true } }, "old-token");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var notifier = new PhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store,
            Fetch = async (_, _) =>
            {
                entered.SetResult();
                await release.Task;
                return new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{}") };
            }
        });
        var poll = notifier.PollUpdatesAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Phone.SavePhoneSettings(store, new JsonObject(), "new-token");
        release.SetResult();
        await poll.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("not_checked", notifier.PollState);
    }

    [Fact]
    public async Task Manual_and_background_polls_share_one_gate()
    {
        Phone.SavePhoneSettings(store, new JsonObject { ["telegram"] = new JsonObject { ["enabled"] = true } }, "synthetic-token");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var notifier = new PhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store,
            Fetch = async (_, _) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    entered.SetResult();
                    await release.Task;
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"ok":true,"result":[]}""") };
            }
        });
        var background = notifier.PollUpdatesAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var manual = notifier.PollUpdatesAsync();
        Assert.Equal(1, calls);
        Assert.False(manual.IsCompleted);
        release.SetResult();
        await Task.WhenAll(background, manual).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, calls);
        Assert.Equal("no_message", notifier.PollState);
    }

    [Theory]
    [InlineData(401, "wrong_token")]
    [InlineData(404, "wrong_token")]
    [InlineData(409, "conflict")]
    [InlineData(200, "unavailable")]
    public async Task An_unreadable_response_keeps_its_status_and_hides_the_token(int status, string expected)
    {
        Phone.SavePhoneSettings(store, new JsonObject { ["telegram"] = new JsonObject { ["enabled"] = true } }, "synthetic-token");
        var notifier = new PhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store,
            Fetch = (_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new BrokenBody() })
        });
        await notifier.PollUpdatesAsync();
        Assert.Equal(expected, notifier.PollState);
        Assert.Equal("synthetic-token", File.ReadAllText(Path.Combine(store, "telegram-bot.token")).Trim());
        Assert.DoesNotContain("synthetic-token", notifier.GetSettings().ToJsonString());
        Assert.DoesNotContain("synthetic-token", File.ReadAllText(Path.Combine(store, "phone-settings.json")));
    }

    [Theory]
    [InlineData(401, "wrong_token")]
    [InlineData(404, "wrong_token")]
    [InlineData(409, "conflict")]
    public async Task A_status_without_a_body_keeps_its_reason(int status, string expected)
    {
        Phone.SavePhoneSettings(store, new JsonObject { ["telegram"] = new JsonObject { ["enabled"] = true } }, "synthetic-token");
        var notifier = new PhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store,
            Fetch = (_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status))
        });
        await notifier.PollUpdatesAsync();
        Assert.Equal(expected, notifier.PollState);
        Assert.DoesNotContain("synthetic-token", notifier.GetSettings().ToJsonString());
    }

    [Fact]
    public async Task A_transport_failure_is_unavailable_and_the_next_poll_recovers()
    {
        Phone.SavePhoneSettings(store, new JsonObject { ["telegram"] = new JsonObject { ["enabled"] = true } }, "synthetic-token");
        var fail = true;
        var notifier = new PhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store,
            Fetch = (_, _) => fail
                ? Task.FromException<HttpResponseMessage>(new HttpRequestException("synthetic-token connection reset"))
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"ok":true,"result":[]}""") })
        });
        await notifier.PollUpdatesAsync();
        Assert.Equal("unavailable", notifier.PollState);
        Assert.DoesNotContain("synthetic-token", notifier.GetSettings().ToJsonString());
        Assert.DoesNotContain("connection reset", File.ReadAllText(Path.Combine(store, "phone-settings.json")));
        fail = false;
        await notifier.PollUpdatesAsync();
        Assert.Equal("no_message", notifier.PollState);
    }

    [Fact]
    public async Task A_successful_http_response_that_rejects_the_call_is_unavailable()
    {
        Phone.SavePhoneSettings(store, new JsonObject { ["telegram"] = new JsonObject { ["enabled"] = true } }, "synthetic-token");
        var notifier = new PhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store,
            Fetch = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":false,"description":"synthetic-token secret"}""")
            })
        });
        await notifier.PollUpdatesAsync();
        Assert.Equal("unavailable", notifier.PollState);
        Assert.DoesNotContain("synthetic-token", notifier.GetSettings().ToJsonString());
    }

    [Fact]
    public async Task A_poll_that_started_before_a_new_code_cannot_pair()
    {
        var saved = Phone.SavePhoneSettings(store, new JsonObject { ["telegram"] = new JsonObject { ["enabled"] = true } }, "synthetic-token");
        var oldCode = saved["telegram"]!["startCode"]!.GetValue<string>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var notifier = new PhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store,
            Fetch = async (_, _) =>
            {
                entered.TrySetResult();
                await release.Task;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(new JsonObject
                    {
                        ["ok"] = true,
                        ["result"] = new JsonArray(new JsonObject
                        {
                            ["update_id"] = 4,
                            ["message"] = new JsonObject
                            {
                                ["chat"] = new JsonObject { ["id"] = "sample-owner", ["username"] = "owner" },
                                ["text"] = oldCode
                            }
                        })
                    }.ToJsonString())
                };
            }
        });
        var poll = notifier.PollUpdatesAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var reset = notifier.UpdateSettings(new JsonObject { ["telegram"] = new JsonObject { ["resetStartCode"] = true } });
        Assert.NotEqual(oldCode, reset["telegram"]!["startCode"]!.GetValue<string>());
        release.SetResult();
        await poll.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("not_checked", notifier.PollState);
        Assert.False(notifier.GetSettings()["telegram"]!["paired"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Turning_Telegram_off_or_clearing_the_token_discards_the_poll_in_flight()
    {
        Phone.SavePhoneSettings(store, new JsonObject { ["telegram"] = new JsonObject { ["enabled"] = true } }, "synthetic-token");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var notifier = new PhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store,
            Fetch = async (_, _) =>
            {
                Interlocked.Increment(ref calls);
                entered.TrySetResult();
                await release.Task;
                return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Content = new StringContent("""{"ok":false,"description":"synthetic-token unauthorized"}""")
                };
            }
        });
        var poll = notifier.PollUpdatesAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        notifier.UpdateSettings(new JsonObject { ["telegram"] = new JsonObject { ["enabled"] = false } });
        release.SetResult();
        await poll.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("disabled", notifier.PollState);
        await notifier.PollUpdatesAsync();
        Assert.Equal(1, calls);

        notifier.UpdateSettings(new JsonObject { ["telegram"] = new JsonObject { ["enabled"] = true } });
        entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        poll = notifier.PollUpdatesAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        notifier.UpdateSettings(new JsonObject { ["telegram"] = new JsonObject { ["enabled"] = true } }, "");
        release.SetResult();
        await poll.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("missing_token", notifier.PollState);
        Assert.False(File.Exists(Path.Combine(store, "telegram-bot.token")));
    }

    [Fact]
    public async Task A_failed_poll_releases_the_gate_for_the_poll_already_waiting()
    {
        Phone.SavePhoneSettings(store, new JsonObject { ["telegram"] = new JsonObject { ["enabled"] = true } }, "synthetic-token");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var notifier = new PhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store,
            Fetch = async (_, _) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    entered.SetResult();
                    await release.Task;
                    throw new HttpRequestException("synthetic-token connection reset");
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"ok":true,"result":[]}""") };
            }
        });
        var first = notifier.PollUpdatesAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = notifier.PollUpdatesAsync();
        Assert.Equal(1, calls);
        Assert.False(second.IsCompleted);
        release.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, calls);
        Assert.Equal("no_message", notifier.PollState);
        Assert.DoesNotContain("synthetic-token", notifier.GetSettings().ToJsonString());
    }

    [Theory]
    [InlineData(404, "wrong_token", """{"ok":"false","description":"synthetic-token not found"}""")]
    [InlineData(401, "wrong_token", """{"ok":false,"description":{"error":"synthetic-token"}}""")]
    [InlineData(409, "conflict", """{"ok":false,"description":["synthetic-token conflict"]}""")]
    [InlineData(404, "wrong_token", "   ")]
    [InlineData(401, "wrong_token", "<html>synthetic-token</html>")]
    [InlineData(429, "unavailable", """{"ok":false,"description":"synthetic-token flood"}""")]
    [InlineData(500, "unavailable", "")]
    public async Task A_malformed_error_keeps_its_status_hides_the_token_and_recovers(int status, string expected, string body)
    {
        Phone.SavePhoneSettings(store, new JsonObject { ["telegram"] = new JsonObject { ["enabled"] = true } }, "synthetic-token");
        var failed = true;
        var notifier = new PhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store,
            Fetch = (_, _) =>
            {
                if (!failed)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"ok":true,"result":[]}""") });
                failed = false;
                return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) });
            }
        });
        await notifier.PollUpdatesAsync();
        Assert.Equal(expected, notifier.PollState);
        Assert.False(notifier.GetSettings()["telegram"]!["paired"]!.GetValue<bool>());
        Assert.Equal(0, Phone.LoadPhoneSettings(store)["telegram"]!["updateOffset"]!.GetValue<double>());
        Assert.Equal("synthetic-token", File.ReadAllText(Path.Combine(store, "telegram-bot.token")).Trim());
        Assert.DoesNotContain("synthetic-token", notifier.GetSettings().ToJsonString());
        Assert.DoesNotContain("synthetic-token", File.ReadAllText(Path.Combine(store, "phone-settings.json")));
        await notifier.PollUpdatesAsync();
        Assert.Equal("no_message", notifier.PollState);
        Assert.Equal(0, Phone.LoadPhoneSettings(store)["telegram"]!["updateOffset"]!.GetValue<double>());
    }

    [Fact]
    public async Task A_not_found_body_that_looks_paired_does_not_pair_and_the_next_poll_recovers()
    {
        var saved = Phone.SavePhoneSettings(store, new JsonObject { ["telegram"] = new JsonObject { ["enabled"] = true } }, "synthetic-token");
        var code = saved["telegram"]!["startCode"]!.GetValue<string>();
        var trap = true;
        var notifier = new PhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store,
            Fetch = (_, _) =>
            {
                if (!trap)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"ok":true,"result":[]}""") });
                trap = false;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
                {
                    Content = new StringContent(new JsonObject
                    {
                        ["ok"] = true,
                        ["result"] = new JsonArray(new JsonObject
                        {
                            ["update_id"] = 3,
                            ["message"] = new JsonObject
                            {
                                ["chat"] = new JsonObject { ["id"] = "sample-owner", ["username"] = "owner" },
                                ["text"] = code + " synthetic-token"
                            }
                        })
                    }.ToJsonString())
                });
            }
        });
        await notifier.PollUpdatesAsync();
        Assert.Equal("wrong_token", notifier.PollState);
        Assert.False(notifier.GetSettings()["telegram"]!["paired"]!.GetValue<bool>());
        Assert.Equal(0, Phone.LoadPhoneSettings(store)["telegram"]!["updateOffset"]!.GetValue<double>());
        Assert.DoesNotContain("synthetic-token", notifier.GetSettings().ToJsonString());
        Assert.DoesNotContain("synthetic-token", File.ReadAllText(Path.Combine(store, "phone-settings.json")));
        await notifier.PollUpdatesAsync();
        Assert.Equal("no_message", notifier.PollState);
        Assert.False(notifier.GetSettings()["telegram"]!["paired"]!.GetValue<bool>());
    }

    [Fact]
    public async Task An_unreadable_not_found_releases_the_gate_for_the_poll_already_waiting()
    {
        Phone.SavePhoneSettings(store, new JsonObject { ["telegram"] = new JsonObject { ["enabled"] = true } }, "synthetic-token");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var notifier = new PhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store,
            Fetch = async (_, _) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    entered.SetResult();
                    await release.Task;
                    return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new BrokenBody() };
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"ok":true,"result":[]}""") };
            }
        });
        var first = notifier.PollUpdatesAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = notifier.PollUpdatesAsync();
        Assert.Equal(1, calls);
        Assert.False(second.IsCompleted);
        release.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, calls);
        Assert.Equal("no_message", notifier.PollState);
        Assert.Equal("synthetic-token", File.ReadAllText(Path.Combine(store, "telegram-bot.token")).Trim());
        Assert.DoesNotContain("synthetic-token", notifier.GetSettings().ToJsonString());
        Assert.Equal(0, Phone.LoadPhoneSettings(store)["telegram"]!["updateOffset"]!.GetValue<double>());
    }

    [Fact]
    public async Task Corrupt_settings_do_not_call_Telegram_or_drop_the_saved_token()
    {
        Phone.SavePhoneSettings(store, new JsonObject { ["telegram"] = new JsonObject { ["enabled"] = true } }, "synthetic-token");
        File.WriteAllText(Path.Combine(store, "phone-settings.json"), "{");
        var calls = 0;
        var notifier = new PhoneNotifier(new PhoneNotifierOptions
        {
            StoreDir = store,
            Fetch = (_, _) =>
            {
                Interlocked.Increment(ref calls);
                throw new InvalidOperationException("synthetic-token must not be sent");
            }
        });
        await notifier.PollUpdatesAsync();
        Assert.Equal(0, calls);
        Assert.Equal("disabled", notifier.PollState);
        Assert.Equal("synthetic-token", File.ReadAllText(Path.Combine(store, "telegram-bot.token")).Trim());
        Assert.DoesNotContain("synthetic-token", File.ReadAllText(Path.Combine(store, "phone-settings.json")));
    }

    sealed class BrokenBody : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => throw new IOException("synthetic-token body unreadable");
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }
}
