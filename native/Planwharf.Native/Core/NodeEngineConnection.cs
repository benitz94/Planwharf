namespace Planwharf.Native.Core;

// The Node side of the engine seam. It wraps ServerHost without changing it, so today's behaviour
// is kept exactly: the 15-minute request timeout, "application/json" with no charset, PLANWHARF_PLAN
// and the desktop environment flags, the starter-notebook copy on a first start, bundled-or-installed
// Node, address discovery from stdout, native.log, the already-running-Node message, and quit-on-dispose.
// All of that lives in ServerHost; this class only owns the HttpClient and routes SendAsync over it.
public sealed class NodeEngineConnection : IEngineConnection
{
    readonly ServerHost host;
    HttpClient? http;

    public NodeEngineConnection(string dataFolder) => host = new ServerHost(dataFolder);
    internal NodeEngineConnection(string dataFolder, string appRoot) => host = new ServerHost(dataFolder) { AppRootOverride = appRoot };

    // The resolved data folder, for the factory and startup wiring.
    public string DataFolder => host.DataFolder;
    internal string? Address => host.Address;

    public async Task StartAsync(string version, TimeSpan timeout, CancellationToken ct = default)
    {
        // ServerHost starts (or attaches to) the Node engine and returns its discovered address.
        var address = await host.StartAsync(version, timeout, ct);
        // Same client as the facade used before: base address and the 15-minute request timeout.
        http = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromMinutes(15) };
    }

    public Task<EngineReply> SendAsync(string method, string path, string? jsonBody, CancellationToken ct = default) =>
        HttpEngineTransport.SendAsync(
            http ?? throw new InvalidOperationException(Planwharf.Engine.Strings.T("Planwharf is not answering: ")),
            method, path, jsonBody, ct);

    // Keep accepted requests connected while ServerHost drains shutdown. Closing their sockets first
    // lets Node finish closing the listener before their pending notebook writes finish.
    public async ValueTask DisposeAsync()
    {
        await host.DisposeAsync();
        http?.Dispose();
        http = null;
    }
}
