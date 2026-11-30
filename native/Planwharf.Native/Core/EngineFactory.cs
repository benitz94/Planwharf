namespace Planwharf.Native.Core;

// Resolves the shared data folder and creates exactly one engine connection from the saved
// preference. "csharp" selects the C# side; anything else - missing, invalid or unreadable -
// selects Node, which stays the default. There is no fallback to Node when the selected side
// fails: the factory only creates the connection, and a start failure from StartAsync is left to
// surface to the caller (App.cs), so a failed C# test is visible and the owner can choose Node next.
public static class EngineFactory
{
    public const string Node = "node";
    public const string CSharp = "csharp";

    // How the C# connection is wired without a compile-time dependency on CSharpEngineConnection,
    // which another worker adds later in this same run: the integration part sets this delegate to
    //     EngineFactory.CSharpConnectionFactory = folder => new CSharpEngineConnection(folder);
    // Until it is set, selecting the C# side throws a clear error rather than silently using Node.
    public static Func<string, IEngineConnection>? CSharpConnectionFactory { get; set; }

    // Normalise a stored preference to "csharp" or "node". Only an explicit "csharp" (any case,
    // trimmed) selects C#; null, whitespace and every other value fall back to "node".
    public static string Normalize(string? preference) =>
        string.Equals(preference?.Trim(), CSharp, StringComparison.OrdinalIgnoreCase) ? CSharp : Node;

    // Create the selected connection. dataFolder is an explicit test folder; null resolves the shared
    // folder through ServerHost (explicit folder, then PLANWHARF_DATA, then the per-OS default).
    public static IEngineConnection Create(string? preference, string? dataFolder = null)
    {
        var folder = ServerHost.ResolveDataFolder(dataFolder);
        if (Normalize(preference) == CSharp)
            return (CSharpConnectionFactory
                    ?? throw new InvalidOperationException(Planwharf.Engine.Strings.T("Planwharf could not start")))(folder);
        return new NodeEngineConnection(folder);
    }
}
