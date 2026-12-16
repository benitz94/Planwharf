using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Planwharf.Engine;

namespace Planwharf.Native.Core;

// The boundary between the screen-facing PlanwharfApi facade and the engine.
//
// PlanwharfApi keeps every named helper and its exact path, body, serialization, status handling
// and return type; only its transport moves here. The seam is HTTP-shaped (method, path, JSON body,
// status and raw body) so that paths composed outside the facade cross it without a screen-specific
// method each, but it is an in-process request contract, not an HTTP server on the C# side.
//
// Two sides implement IEngineConnection:
//   NodeEngineConnection  - owns a ServerHost and an HttpClient; today's behaviour, unchanged.
//   CSharpEngineConnection - owns an in-process orchestrator; dispatches to C# handlers (sheet part 5).
// EngineFactory creates exactly one of them at startup from the saved preference.

// An engine answer. StatusCode is the HTTP-equivalent status (200-299 success, 409 the resume
// confirmation, etc.); Body is the response text exactly as produced, never reshaped or re-encoded;
// Headers carries optional HTTP response headers (Location, Content-Type, Cache-Control) for static/redirect routes.
public sealed record EngineReply(int StatusCode, string Body, IReadOnlyDictionary<string, string>? Headers = null);

// The request and lifetime contract. SendAsync carries GetAsync, PostAsync, ResumeOrAskAsync,
// ExportProjectAsync and every other public helper composed from them.
public interface IEngineConnection : IAsyncDisposable
{
    // Bring the engine up for this app version, failing if it is not ready within the timeout.
    // There is no fallback to another side here: a start failure is surfaced to the caller.
    Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default);

    // method is "GET" or "POST"; path includes any query string; jsonBody is null for a bodyless GET,
    // otherwise a JSON document sent as "application/json" with no charset. A caller cancellation
    // cancels its own wait; it must not silently roll back a mutation that already committed.
    Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default);
}

// ---------------------------------------------------------------------------------------------
// The in-process request contract the C# side (sheet parts 4, 5 and 6) code against. These types
// are stable: the route dispatcher (EngineRoutes) and the C# connection (CSharpEngineConnection)
// are written by other workers in this same run and cannot change them.
// ---------------------------------------------------------------------------------------------

// One decoded request inside the C# engine. Method is "GET" or "POST"; Path includes the query
// string, parsed by the dispatcher exactly as server.cjs parses it; JsonBody is the raw request
// body text, or null when there is none.
public sealed record EngineRequest(string Method, string Path, string? JsonBody);

// What the in-process route handlers are given. The C# connection implements this; the dispatcher
// reads it. It exposes the engine itself, the resolved data-folder paths, a clock, the optional
// provider-model cache, the single-writer queue, and the standard reply for routes not yet ported.
public interface IEngineServices
{
    // The in-process engine. Handlers call its members directly (SnapshotAsync, TickAsync, ...).
    Orchestrator Orchestrator { get; }

    // The resolved shared data folder (same path both sides resolve through ServerHost.ResolveDataFolder).
    string DataFolder { get; }

    // The notebook file inside the data folder (plan.json), as PLANWHARF_PLAN points the Node side.
    string PlanFile { get; }

    // The attempts/state folder inside the data folder (.attempts-plan).
    string AttemptsFolder { get; }

    // The same listener handles background polls and the Phone setup check; its gate prevents overlap.
    PhoneNotifier? PhoneNotifier => null;

    // The clock, injectable so tests are deterministic. Returns the current time as the engine formats it.
    Func<string> Now { get; }

    // The local time zone used to interpret offset-less diary timestamps; tests may inject a fixed zone.
    TimeZoneInfo LocalZone => TimeZoneInfo.Local;

    // The provider/model catalog instance, or null when the engine has none wired.
    ProviderModels.IProviderModelsInstance? ProviderModels { get; }

    // Runs notebook mutations through the FIFO single-writer queue: one writer at a time, in order,
    // re-entrant for nested work (a handler already inside the queue may await more queued work
    // without deadlocking), recovering after a failing write. Long reads and git work stay outside it.
    Task<T> InWriteQueueAsync<T>(Func<Task<T>> work, CancellationToken ct = default);

    Task SaveNotebookAsync(System.Text.Json.Nodes.JsonObject notebook, CancellationToken ct = default)
        => NotebookFile.WritePlanAsync(PlanFile, notebook, ct);

    // The standard answer for a route sheet parts 2 and 3 will fill. It never fakes success and never
    // guesses a response; it returns a reply naming the route so the facade and the owner see the gap.
    EngineReply NotPorted(string method, string path);

    // The resolved app folder containing models.json and fixtures, or null if unavailable.
    string? AppRoot => null;

    // The app version passed to StartAsync, or null when unavailable.
    string? AppVersion => null;

    // Whether startup models discovery is currently in flight.
    bool ModelsChecking => false;

    // Whether background models refresh is active.
    bool RefreshModelsEnabled => false;

    // Awaits initialModelsSync and/or legacyClosed startup tasks.
    Task WaitStartupAsync(bool waitModels, bool waitLegacy, CancellationToken ct = default) => Task.CompletedTask;

    // Synchronizes account folders and credentials with the live provider catalog.
    Task SyncAccountsAsync(CancellationToken ct = default) => Task.CompletedTask;

    // Attaches a new provider account folder for the given base provider ID.
    Task<JsonObject> AddAccountAsync(string providerId, CancellationToken ct = default)
        => Task.FromException<JsonObject>(new NotSupportedException());

    // Validates and persists a new provider connection and updates the live catalog.
    Task<JsonObject> AddConnectionAsync(JsonObject input, CancellationToken ct = default)
        => Task.FromException<JsonObject>(new NotSupportedException());

    // The live model catalog array exposed for /models.json and route handlers.
    JsonArray LiveModels => Orchestrator.ModelCatalog;

    // Returns a thread-safe clone of the live model catalog array for route serialization.
    JsonArray SnapshotLiveModels() => (JsonArray)LiveModels.DeepClone();
}

// ---------------------------------------------------------------------------------------------
// Shared HTTP transport, used by the Node side and by the address-based PlanwharfApi constructor.
// Kept here, in the seam file, so both send bytes the same way: the exact "application/json"
// content type with no charset, the raw status and the raw response text.
// ---------------------------------------------------------------------------------------------
internal static class HttpEngineTransport
{
    public static async Task<EngineReply> SendAsync(HttpClient http, string method, string path, string? jsonBody, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (jsonBody != null)
        {
            // Exactly "application/json", without a charset, as the server accepts it.
            var content = new StringContent(jsonBody);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            request.Content = content;
        }
        using var response = await http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        return new EngineReply((int)response.StatusCode, text);
    }
}
