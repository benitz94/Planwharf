using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Planwharf.Engine;

// The models Ollama serves on this computer (owner, 23 December 2026: a small one that stays whole in the graphics card
// and leaves the memory to the crew; Magnitude cannot run it). Ollama gives a model only 4,096 tokens of context on such
// a card, so Planwharf works with a copy of its own, "planwharf-<name>", with room to build. The copy takes no space.
public static class Ollama
{
    public const string ProviderId = "ollama", Label = "Ollama", DefaultAddress = "http://127.0.0.1:11434";
    const string OwnName = "planwharf-";
    const int Context = 65536;
    const string NotAnswering = "Ollama does not answer at {0}. Open it, or restart the computer, then try again.";
    // The first load reads the whole model from the disk.
    static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(5) };

    // Tests set this: another address.
    public static readonly AsyncLocal<string?> TestAddress = new();
    public static string HomeAddress => TestAddress.Value ?? DefaultAddress;

    static string S(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
    static long N(JsonNode? node) => node is JsonValue value && value.TryGetValue<long>(out var number) ? number : 0;

    public static string OwnCopy(string name) => OwnName + name.Replace('/', '-');

    static async Task<JsonObject> CallAsync(string address, string path, JsonObject? body, TimeSpan longest, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(longest);
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, LocalModels.CheckedAddress(address) + path);
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var reply = await Http.SendAsync(request, limit.Token).ConfigureAwait(false);
        var text = await reply.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
        JsonObject? read = null;
        try { read = JsonNode.Parse(text) as JsonObject; } catch (JsonException) { }
        if (!reply.IsSuccessStatusCode || read is null)
            throw new InvalidOperationException(S(read?["error"]) is { Length: > 0 } said ? said : "HTTP " + (int)reply.StatusCode);
        return read;
    }

    static readonly TimeSpan Quick = TimeSpan.FromSeconds(5), Long = TimeSpan.FromMinutes(5);

    public static async Task<bool> AnswersAsync(CancellationToken cancellationToken = default)
    {
        try { await CallAsync(HomeAddress, "/api/version", null, TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false); return true; }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is HttpRequestException or OperationCanceledException or InvalidOperationException) { return false; }
    }

    /// <summary>The models in memory now. None when Ollama is not open.</summary>
    public static async Task<IReadOnlyList<LoadedModel>> LoadedAsync(CancellationToken cancellationToken)
    {
        try
        {
            return ((await CallAsync(HomeAddress, "/api/ps", null, TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false))["models"] as JsonArray ?? []).OfType<JsonObject>()
                .Select(row => new LoadedModel(S(row["name"]).StartsWith(OwnName, StringComparison.Ordinal) ? S(row["name"])[OwnName.Length..] : S(row["name"]), N(row["size"]), N(row["size_vram"]))).ToList();
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return [];
        }
    }

    static async Task<List<JsonObject>> InstalledAsync(string address, CancellationToken cancellationToken) =>
        ((await CallAsync(address, "/api/tags", null, Quick, cancellationToken).ConfigureAwait(false))["models"] as JsonArray ?? []).OfType<JsonObject>().ToList();

    // Ollama also lists models that run on its own servers: those would send the project away from this computer.
    static bool Elsewhere(JsonObject row) => S(row["remote_host"]).Length > 0 || S(row["remote_model"]).Length > 0 || S(row["name"]).EndsWith("cloud", StringComparison.OrdinalIgnoreCase);

    static IEnumerable<JsonObject> Originals(IEnumerable<JsonObject> rows) => rows.Where(row => !Elsewhere(row)
        && S(row["name"]) is { Length: > 0 } name && !name.StartsWith(OwnName, StringComparison.Ordinal) && !name.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)));

    // How much text the model can hold, or 0 when it cannot use tools and so cannot work.
    static async Task<long> RoomAsync(string address, string name, CancellationToken cancellationToken)
    {
        var shown = await CallAsync(address, "/api/show", new JsonObject { ["model"] = name }, Quick, cancellationToken).ConfigureAwait(false);
        if (shown["capabilities"] is not JsonArray can || !can.Any(item => S(item) == "tools")) return 0;
        return shown["model_info"] is JsonObject info ? info.Where(pair => pair.Key.EndsWith(".context_length", StringComparison.Ordinal)).Select(pair => N(pair.Value)).FirstOrDefault() : 0;
    }

    // The installed models that can work: they use tools and hold enough text.
    public static async Task<JsonObject> DiscoverAsync(string address, CancellationToken cancellationToken)
    {
        try
        {
            var models = new JsonArray();
            foreach (var row in Originals(await InstalledAsync(address, cancellationToken).ConfigureAwait(false)))
            {
                var name = S(row["name"]);
                try { if (await RoomAsync(address, name, cancellationToken).ConfigureAwait(false) < LocalModels.SmallestContext) continue; }
                catch (InvalidOperationException) { continue; } // One damaged model does not hide the others.
                models.Add((JsonNode)LocalModels.Found(OwnCopy(name), name));
            }
            return models.Count > 0 ? new JsonObject { ["ok"] = true, ["models"] = models }
                : new JsonObject { ["ok"] = false, ["offline"] = true, ["reason"] = Strings.T("Ollama has no model that can work here. Download one that can use tools, such as qwen3.5:9b.") };
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            if (cancellationToken.IsCancellationRequested) throw;
            return new JsonObject { ["ok"] = false, ["offline"] = true, ["reason"] = Strings.Format(NotAnswering, address) };
        }
    }

    // Just before a step: the copy with enough context exists, and the model is loaded whole in the graphics card. One
    // that ran over into the computer's memory filled it, and Linux closed Planwharf (owner, 23 December 2026).
    public static async Task<(string? Problem, int? Context)> ReadyAsync(string address, string id, CancellationToken cancellationToken)
    {
        try
        {
            var rows = await InstalledAsync(address, cancellationToken).ConfigureAwait(false);
            if (Originals(rows).FirstOrDefault(row => OwnCopy(S(row["name"])) == id) is not { } original)
                return (Strings.Format("Ollama no longer has the model {0}. Look for models again in Team.", id), null);
            var name = S(original["name"]);
            var room = await RoomAsync(address, name, cancellationToken).ConfigureAwait(false);
            if (room < LocalModels.SmallestContext) return (Strings.Format("Ollama's model {0} cannot use tools or holds too little text to build.", name), null);
            var context = (int)Math.Min(room, Context);
            var own = rows.FirstOrDefault(row => S(row["name"]) == id);
            // Made again when the model itself was updated.
            if (own is null || !DateTimeOffset.TryParse(S(own["modified_at"]), out var made) || !DateTimeOffset.TryParse(S(original["modified_at"]), out var changed) || changed > made)
                await CallAsync(address, "/api/create", new JsonObject { ["model"] = id, ["from"] = name, ["parameters"] = new JsonObject { ["num_ctx"] = context }, ["stream"] = false }, Long, cancellationToken).ConfigureAwait(false);
            await CallAsync(address, "/api/generate", new JsonObject { ["model"] = id, ["stream"] = false }, Long, cancellationToken).ConfigureAwait(false);
            var loaded = ((await CallAsync(address, "/api/ps", null, Quick, cancellationToken).ConfigureAwait(false))["models"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(row => S(row["name"]) == id);
            if (loaded is not null && N(loaded["size_vram"]) < N(loaded["size"]))
            {
                await CallAsync(address, "/api/generate", new JsonObject { ["model"] = id, ["keep_alive"] = 0, ["stream"] = false }, Quick, cancellationToken).ConfigureAwait(false);
                return (Strings.Format("Ollama's model {0} does not fit in the free memory of the graphics card and would slow down the whole computer. Turn off Magnitude and the programs that use the card, or choose a smaller model.", name), null);
            }
            return (null, loaded is not null && N(loaded["context_length"]) is > 0 and < int.MaxValue and var served ? (int)served : context);
        }
        catch (InvalidOperationException error) { return (Strings.Format("Ollama could not start the model {0}: {1}", id, error.Message), null); }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested) throw;
            return (Strings.Format(NotAnswering, address), null);
        }
    }
}
