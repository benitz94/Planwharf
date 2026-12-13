using System.Net;
using System.Text.Json.Nodes;
using Xunit;

namespace Planwharf.Engine.Tests;

public class PhoneCrewTests
{
    sealed class World : IDisposable
    {
        public readonly string Dir = Directory.CreateTempSubdirectory("pw-phone-crew-").FullName;
        public readonly List<string> Sent = [];
        public readonly List<(string Project, string Question, string Language)> Calls = [];
        public readonly JsonArray Projects = new(new JsonObject { ["id"] = "alpha", ["name"] = "Alpha" });
        public string? Reply = "Crew <ready> & waiting";
        public bool Fail;
        public Func<Task>? BeforeAnswer;
        public PhoneNotifier Make(string language = "en")
        {
            Phone.SavePhoneSettings(Dir, new JsonObject
            {
                ["telegram"] = new JsonObject { ["enabled"] = true, ["pairedChatId"] = "owner" },
                ["language"] = language
            }, newToken: "synthetic-token");
            return Phone.CreatePhoneNotifier(new PhoneNotifierOptions
            {
                StoreDir = Dir,
                GetSnapshot = () => Task.FromResult<JsonObject?>(new JsonObject { ["projects"] = Projects.DeepClone() }),
                AskCrew = async (project, question, lang) =>
                {
                    Calls.Add((project, question, lang));
                    if (BeforeAnswer is not null) await BeforeAnswer();
                    if (Fail) throw new InvalidOperationException("synthetic-provider-secret");
                    return Reply;
                },
                Fetch = async (req, ct) =>
                {
                    Assert.Equal("api.telegram.org", req.RequestUri!.Host);
                    Assert.EndsWith("/sendMessage", req.RequestUri.AbsolutePath);
                    var body = JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct))!;
                    Sent.Add(body["text"]!.GetValue<string>());
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true}") };
                }
            });
        }
        public static JsonObject Message(string text, string chat = "owner")
            => new() { ["chat"] = new JsonObject { ["id"] = chat }, ["text"] = text };
        public void Dispose() => Directory.Delete(Dir, true);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("it")]
    public async Task Paired_owner_questions_reach_the_project_crew_and_escape_html(string language)
    {
        using var world = new World();
        var notifier = world.Make(language);
        await notifier.ProcessTelegramMessageAsync(World.Message("How is the crew?"));
        Assert.Equal(("alpha", "How is the crew?", language), Assert.Single(world.Calls));
        Assert.Equal("Crew &lt;ready&gt; &amp; waiting", Assert.Single(world.Sent));
        Assert.False(File.Exists(Path.Combine(world.Dir, "phone-chat-memory.json")));
    }

    [Fact]
    public async Task Multiple_projects_require_an_explicit_recipient_and_bot_suffix_is_supported()
    {
        using var world = new World();
        world.Projects.Add(new JsonObject { ["id"] = "beta", ["name"] = "Beta" });
        var notifier = world.Make();
        await notifier.ProcessTelegramMessageAsync(World.Message("How is it going?"));
        await notifier.ProcessTelegramMessageAsync(World.Message("/ask unknown: Ready?"));
        await notifier.ProcessTelegramMessageAsync(World.Message("/ask Alpha:"));
        Assert.Empty(world.Calls);
        Assert.All(world.Sent, message => Assert.Contains("/ask", message));
        await notifier.ProcessTelegramMessageAsync(World.Message("/ask@ShipBot Beta: Ready?"));
        Assert.Equal(("beta", "Ready?", "en"), Assert.Single(world.Calls));
    }

    [Theory]
    [InlineData("/status")]
    [InlineData("/help")]
    [InlineData("/clear")]
    [InlineData("/unknown")]
    [InlineData("yes!")]
    [InlineData("sì")]
    public async Task Commands_and_bare_confirmations_do_not_call_models(string command)
    {
        using var world = new World();
        var notifier = world.Make();
        await notifier.ProcessTelegramMessageAsync(World.Message(command));
        Assert.Empty(world.Calls);
        Assert.Single(world.Sent);
    }

    [Fact]
    public async Task Unpaired_chats_cannot_call_the_crew()
    {
        using var world = new World();
        var notifier = world.Make();
        await notifier.ProcessTelegramMessageAsync(World.Message("Ready?", "stranger"));
        Phone.SavePhoneSettings(world.Dir, new JsonObject { ["telegram"] = new JsonObject { ["unpair"] = true } });
        await notifier.ProcessTelegramMessageAsync(World.Message("Ready?"));
        Assert.Empty(world.Calls);
        Assert.Empty(world.Sent);
    }

    [Theory]
    [InlineData("en", "could not answer")]
    [InlineData("it", "non ha risposto")]
    public async Task Empty_and_failed_replies_stay_useful_without_disclosing_provider_errors(string language, string expected)
    {
        using var world = new World();
        var notifier = world.Make(language);
        world.Reply = " ";
        await notifier.ProcessTelegramMessageAsync(World.Message("Ready?"));
        world.Reply = "\0";
        await notifier.ProcessTelegramMessageAsync(World.Message("Ready?"));
        world.Fail = true;
        await notifier.ProcessTelegramMessageAsync(World.Message("Ready?"));
        Assert.Equal(3, world.Calls.Count);
        Assert.All(world.Sent, message =>
        {
            Assert.Contains(expected, message);
            Assert.DoesNotContain("synthetic-provider-secret", message);
        });
    }

    [Fact]
    public void Legacy_local_settings_are_inert_and_pairing_token_offset_language_and_history_survive_saves()
    {
        using var world = new World();
        var file = Path.Combine(world.Dir, "phone-settings.json");
        File.WriteAllText(file, """
            {"ntfy":{"enabled":true,"topic":"private-alerts","serverUrl":"https://ntfy.sh"},
             "telegram":{"enabled":true,"startCode":"pw-existing","pairedChatId":"owner","pairedUsername":"captain","updateOffset":42},
             "language":"it","ollama":{"enabled":true,"model":"legacy","future":"preserved"}}
            """);
        File.WriteAllText(Path.Combine(world.Dir, "telegram-bot.token"), "synthetic-token");
        var memory = Path.Combine(world.Dir, "phone-chat-memory.json");
        File.WriteAllText(memory, "historical bytes\r\n");
        var notifier = Phone.CreatePhoneNotifier(new PhoneNotifierOptions { StoreDir = world.Dir });
        Assert.False(notifier.GetSettings().ContainsKey("ollama"));
        var saved = notifier.UpdateSettings(JsonNode.Parse("""{"ollama":{"enabled":true,"model":"new-local"}}""")!.AsObject());
        Assert.False(saved.ContainsKey("ollama"));
        Assert.DoesNotContain("synthetic-token", saved.ToJsonString());
        var stored = Phone.LoadPhoneSettings(world.Dir);
        Assert.Equal("legacy", stored["ollama"]!["model"]!.GetValue<string>());
        Assert.Equal("preserved", stored["ollama"]!["future"]!.GetValue<string>());
        Assert.Equal("pw-existing", stored["telegram"]!["startCode"]!.GetValue<string>());
        Assert.Equal("owner", stored["telegram"]!["pairedChatId"]!.GetValue<string>());
        Assert.Equal(42, stored["telegram"]!["updateOffset"]!.GetValue<double>());
        Assert.Equal("it", stored["language"]!.GetValue<string>());
        Assert.Equal("private-alerts", stored["ntfy"]!["topic"]!.GetValue<string>());
        Assert.Equal("synthetic-token", stored["telegramToken"]!.GetValue<string>());
        Assert.Equal("historical bytes\r\n", File.ReadAllText(memory));
    }
    [Fact]
    public async Task Encoded_replies_fit_telegram_even_when_the_model_returns_many_entities()
    {
        using var world = new World();
        world.Reply = new string('&', 5000);
        var notifier = world.Make();
        await notifier.ProcessTelegramMessageAsync(World.Message("Ready?"));
        var sent = Assert.Single(world.Sent);
        Assert.InRange(sent.Length, 1, 4096);
        Assert.Equal(string.Concat(Enumerable.Repeat("&amp;", 700)), sent);
    }

    [Theory]
    [InlineData("unpair")]
    [InlineData("disable")]
    [InlineData("token")]
    public async Task Revoking_pairing_channel_or_token_during_a_reply_prevents_delivery(string revoke)
    {
        using var world = new World();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        world.BeforeAnswer = () => { entered.SetResult(); return release.Task; };
        var notifier = world.Make();
        var replying = notifier.ProcessTelegramMessageAsync(World.Message("Ready?"));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (revoke == "unpair") notifier.UpdateSettings(new JsonObject { ["telegram"] = new JsonObject { ["unpair"] = true } });
            else if (revoke == "disable") notifier.UpdateSettings(new JsonObject { ["telegram"] = new JsonObject { ["enabled"] = false } });
            else notifier.UpdateSettings(newToken: "replacement-token");
        }
        finally { release.SetResult(); await replying.WaitAsync(TimeSpan.FromSeconds(5)); }
        Assert.Single(world.Calls);
        Assert.Empty(world.Sent);
    }

}
