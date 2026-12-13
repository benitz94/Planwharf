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
}
