using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Planwharf.Engine;

// Models that run on the owner's own computer, served by Magnitude (owner, 21 December 2026: the local Qwen4 as a
// worker). The worker is the Claude Code CLI pointed at the local server, so its log and its result are read as any
// Claude worker's. There is no company behind it: no quota, no sign-in, and nothing is sent to one.
public static class LocalModels
{
    public const string ProviderId = "local";
    public const string Label = "Local";
    public const string DefaultAddress = "http://127.0.0.1:10100";
    // With less, Claude Code spends its turns compacting the conversation (owner's trial, 20 December 2026).
    public const int SmallestContext = 49152;
    const int OutputTokens = 16000;
    const string NotAnswering = "The local models do not answer at {0}. Turn them on in Team, under Models on this computer.";
    static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) };

    static string S(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    // The two programs that serve models here: Magnitude and Ollama.
    public static bool IsProvider(string? id) => id is ProviderId or Ollama.ProviderId;

    // A provider or one of its models.
    public static bool Is(JsonObject? item) => item is not null
        && (IsProvider(S(item["providerId"])) || IsProvider(S(item["provider"])) || (IsProvider(S(item["id"])) && S(item["adapter"]) == "claude"));

    static bool IsOllama(JsonObject? item) => item is not null
        && (S(item["providerId"]) == Ollama.ProviderId || S(item["provider"]) == Ollama.ProviderId || S(item["id"]) == Ollama.ProviderId);

    // A lead that runs low hands over to any model that may lead. A local one takes over only when the owner gave it
    // the Lead role: being connected is not enough.
    public static bool MayTakeOver(JsonObject? model) => !Is(model)
        || model!["roles"]?["orchestrator"] is JsonValue role && role.TryGetValue<bool>(out var on) && on;

    // How hard the parts are that this model gets right, learned by using it (owner, 22 December 2026): it starts with
    // light parts, goes up after three good ones in a row and down after two bad ones in its last five. After a fall it
    // needs twice as many, so it does not go up and down all the time. First is false when even light parts go wrong.
    public static (string Tier, bool First) Learned(IEnumerable<JsonObject> outcomes, string modelId)
    {
        int level = 0, inARow = 0, needed = 3;
        var last = new Queue<bool>();
        foreach (var row in outcomes)
        {
            // A change of model or a refusal says nothing about the quality of the work.
            if (S(row["model"]) != modelId || S(row["role"]) != "Build" || row["switch"]?.GetValue<bool>() == true || row["refusal"] is not null) continue;
            var good = row["ownFixed"] is JsonValue own && own.TryGetValue<int>(out var touched) ? touched == 0 : row["accepted"]?.GetValue<bool>() == true;
            var size = S(row["size"]) switch { "light" => 0, "heavy" => 2, _ => 1 };
            // An easier part done well does not show that harder ones would be; a harder one gone wrong was not its job.
            if (good ? size < level : size > Math.Max(level, 0)) continue;
            last.Enqueue(good);
            if (last.Count > 5) last.Dequeue();
            inARow = good ? inARow + 1 : 0;
            if (inARow >= needed && level < 2) { level++; inARow = 0; last.Clear(); }
            else if (last.Count(ok => !ok) >= 2 && level > -1) { level--; inARow = 0; needed = 6; last.Clear(); }
        }
        return (level switch { 2 => "premium", 1 => "default", _ => "light" }, level >= 0);
    }

    public static string Address(JsonObject? item)
    {
        var address = S(item?["baseUrl"]) is { Length: > 0 } own ? own : S(item?["providerConfig"]?["baseUrl"]);
        return address.Length > 0 ? address : IsOllama(item) ? Ollama.HomeAddress : DefaultAddress;
    }

    // Only this computer: a "local" model must never send the project somewhere else.
    public static string CheckedAddress(string? address)
    {
        var text = string.IsNullOrWhiteSpace(address) ? DefaultAddress : address.Trim().TrimEnd('/');
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != "http" || !uri.IsLoopback || uri.UserInfo.Length > 0
            || uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            throw new InvalidOperationException(Strings.Format("A local model must be on this computer, such as {0}.", DefaultAddress));
        return text;
    }

    public static JsonObject Provider(string? address, string id = ProviderId) => new()
    {
        ["id"] = id, ["label"] = id == Ollama.ProviderId ? Ollama.Label : Label, ["adapter"] = "claude", ["quotaPoolId"] = id == Ollama.ProviderId ? Ollama.Label : Label, ["enabled"] = true,
        ["baseUrl"] = CheckedAddress(string.IsNullOrWhiteSpace(address) && id == Ollama.ProviderId ? Ollama.HomeAddress : address), ["policy"] = new JsonObject { ["alwaysApprove"] = false }, ["models"] = new JsonArray()
    };

    // No company: never a limit, and never "not signed in" read from the owner's Claude account.
    public static JsonObject Quota() => new() { ["readable"] = false, ["exhausted"] = false, ["leftPct"] = null, ["reason"] = "Runs on this computer: no quota." };

    // Every role, as any other model: the owner of the computer knows what it can carry (22 December 2026).
    public static JsonObject Found(string cli, string label) => new()
    {
        ["cli"] = cli, ["label"] = label, ["orchestratorEligible"] = true, ["workerEligible"] = true,
        ["capabilities"] = new JsonObject { ["canCode"] = true, ["canUseTools"] = true, ["canOrchestrate"] = true, ["canResearch"] = false }
    };

    // The models the local server offers now. They start on the bench: the owner gives them a role.
    public static async Task<JsonObject> DiscoverAsync(JsonObject provider, CancellationToken cancellationToken = default)
    {
        if (IsOllama(provider)) return await Ollama.DiscoverAsync(Address(provider), cancellationToken).ConfigureAwait(false);
        try
        {
            var models = new JsonArray();
            foreach (var row in await ListAsync(Address(provider), cancellationToken).ConfigureAwait(false))
                models.Add((JsonNode)Found(S(row["id"]), S(row["name"]) is { Length: > 0 } name ? name : S(row["id"])));
            // Just turned on, the server answers before it has read its models. Taken as its real list, that made the
            // local models disappear from Team until the next look (owner, 22 December 2026).
            if (models.Count == 0)
                return new JsonObject { ["ok"] = false, ["offline"] = true, ["reason"] = Strings.T("The local models are not ready yet. If they were just turned on, wait a moment.") };
            return new JsonObject { ["ok"] = true, ["models"] = models };
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            if (cancellationToken.IsCancellationRequested) throw;
            return new JsonObject { ["ok"] = false, ["offline"] = true, ["reason"] = Strings.Format(NotAnswering, Address(provider)) };
        }
    }

    static async Task<List<JsonObject>> ListAsync(string address, CancellationToken cancellationToken)
    {
        var text = await Http.GetStringAsync(CheckedAddress(address) + "/inference/v1/models", cancellationToken).ConfigureAwait(false);
        if (JsonNode.Parse(text) is not JsonObject body || body["data"] is not JsonArray data)
            throw new InvalidOperationException(Strings.T("The local server returned no model list."));
        return data.OfType<JsonObject>().Where(row => S(row["id"]) is { Length: > 0 } id && !id.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))).ToList();
    }

    static int? Context(JsonObject row)
    {
        static int? Read(JsonNode? node) => node is JsonValue value && value.TryGetValue<int>(out var number) && number > 0 ? number : null;
        var whole = Read(row["context_length"]);
        var served = Read(row["top_provider"]?["context_length"]);
        return whole is { } a && served is { } b ? Math.Min(a, b) : served ?? whole;
    }

    // Just before a step: the server answers, still has the model, and gives it enough room. Null means ready.
    // The context is read here each time, because the owner can change it while Planwharf is open.
    public static async Task<(string? Problem, int? Context)> ReadyAsync(JsonObject model, CancellationToken cancellationToken = default)
    {
        var id = S(model["cli"]);
        if (IsOllama(model)) return await Ollama.ReadyAsync(Address(model), id, cancellationToken).ConfigureAwait(false);
        List<JsonObject> rows;
        try { rows = await ListAsync(Address(model), cancellationToken).ConfigureAwait(false); }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            return (Strings.Format(NotAnswering, Address(model)), null);
        }
        var row = rows.FirstOrDefault(item => S(item["id"]) == id);
        if (row is null) return (Strings.Format("The local server no longer has the model {0}. Look for models again in Team.", id), null);
        var context = Context(row);
        return context < SmallestContext
            ? (Strings.Format("The local model {0} has a context of {1} tokens, too small to build. Raise it with: magnitude models context {0} 65536", id, context), context)
            : (null, context);
    }

    // What the Claude Code CLI needs to talk only to the local server. Every value is set, never removed: the child
    // process starts from Planwharf's own environment, where a variable taken out of this list would still be there.
    public static void Apply(IDictionary<string, string> env, JsonObject model, int? context)
    {
        var id = S(model["cli"]);
        env["ANTHROPIC_BASE_URL"] = CheckedAddress(Address(model)) + (IsOllama(model) ? "" : "/inference/anthropic");
        env["ANTHROPIC_AUTH_TOKEN"] = "local";
        foreach (var name in new[] { "ANTHROPIC_API_KEY", "CLAUDE_CODE_OAUTH_TOKEN", "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CODE_USE_VERTEX", "CLAUDE_CODE_USE_FOUNDRY", "ANTHROPIC_CUSTOM_HEADERS" })
            env[name] = "";
        // Its small side calls would ask for a Claude model, which is not there.
        foreach (var name in new[] { "ANTHROPIC_MODEL", "ANTHROPIC_SMALL_FAST_MODEL", "ANTHROPIC_DEFAULT_HAIKU_MODEL", "ANTHROPIC_DEFAULT_SONNET_MODEL", "ANTHROPIC_DEFAULT_OPUS_MODEL" })
            env[name] = id;
        env["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1";
        env["CLAUDE_CODE_MAX_OUTPUT_TOKENS"] = OutputTokens.ToString(CultureInfo.InvariantCulture);
        // The first answer waits for the model to be loaded on the graphics card.
        env["API_TIMEOUT_MS"] = "1800000";
        // Without it Claude Code takes 200,000 tokens for granted and overruns the real window.
        if (context is { } size) env["CLAUDE_CODE_MAX_CONTEXT_TOKENS"] = size.ToString(CultureInfo.InvariantCulture);
        // Its own settings folder: the owner's Claude settings can name another address, and win over these variables.
        env["CLAUDE_CONFIG_DIR"] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "Planwharf", "local-claude");
    }
}
