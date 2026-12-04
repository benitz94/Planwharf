// Port of engine/provider-status.cjs.
using System.Text.RegularExpressions;

namespace Planwharf.Engine;

public record StatusPageRecord(string Id, string Name, string Url, bool Up, string Note);

public static class ProviderStatus
{
    public static readonly IReadOnlyList<(string Id, string Name, string Url)> Pages =
    [
        ("openai", "OpenAI", "https://status.openai.com"),
        ("anthropic", "Anthropic", "https://status.claude.com"),
        ("xai", "xAI", "https://status.x.ai"),
        ("google", "Google", "https://status.cloud.google.com")
    ];

    private static readonly Regex IncidentRegex = new(@"major outage|partial outage|investigating|degraded performance", RegexOptions.IgnoreCase | RegexOptions.ECMAScript);
    private static readonly Regex OperationalRegex = new(@"no incidents|all systems operational|operational", RegexOptions.IgnoreCase | RegexOptions.ECMAScript);

    public static async Task<StatusPageRecord> ReadStatusAsync(
        string id, string name, string url,
        Func<string, Task<(bool Ok, string Body)>> fetchImpl)
    {
        try
        {
            var (ok, body) = await fetchImpl(url);
            if (!ok)
                return new StatusPageRecord(id, name, url, false, "Status page did not answer.");

            var text = body.ToLowerInvariant();
            bool incident = IncidentRegex.IsMatch(text) && !OperationalRegex.IsMatch(text);
            return new StatusPageRecord(id, name, url, !incident, incident ? "An incident is open." : "Operational.");
        }
        catch (Exception error)
        {
            // The C# engine could not reach any status page on the owner's computer while Node could: say why.
            Diary.Log($"status: {id} {url}: {error.GetType().Name}: {error.GetBaseException().Message}");
            return new StatusPageRecord(id, name, url, false, "Could not reach the status page.");
        }
    }

    public static async Task<IReadOnlyList<StatusPageRecord>> GetProviderStatusAsync(
        Func<string, Task<(bool Ok, string Body)>>? fetchImpl = null)
    {
        if (fetchImpl != null) return await ReadAllAsync(fetchImpl);
        using var handler = new HttpClientHandler();
        return await GetProviderStatusAsync(handler);
    }

    // The client lives until every page is read. It used to be disposed at the end of the block that made it,
    // before any request, so every page read failed with ObjectDisposedException (owner, 4 December 2026).
    public static async Task<IReadOnlyList<StatusPageRecord>> GetProviderStatusAsync(HttpMessageHandler handler)
    {
        using var client = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Planwharf");
        return await ReadAllAsync(async u =>
        {
            using var res = await client.GetAsync(u);
            var content = await res.Content.ReadAsStringAsync();
            return (res.IsSuccessStatusCode, content);
        });
    }

    private static async Task<IReadOnlyList<StatusPageRecord>> ReadAllAsync(Func<string, Task<(bool Ok, string Body)>> fetchImpl) =>
        await Task.WhenAll(Pages.Select(p => ReadStatusAsync(p.Id, p.Name, p.Url, fetchImpl)));
}
