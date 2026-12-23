using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Planwharf.Engine;

public enum PrerequisiteToolKind
{
    Dotnet,
    Node,
    Npm,
    Python3,
    Cargo,
    Go,
    Unknown
}

public enum DiscoveryIssueKind
{
    InvalidWorkspace,
    UnreadableDirectory,
    UnreadableManifest,
    MalformedManifest,
    UnsupportedConstraint,
    UnsupportedPackageManager,
    DepthBudgetExceeded,
    EntryBudgetExceeded
}

public sealed record DiscoveryIssue(
    DiscoveryIssueKind Kind,
    string RelativePath,
    string Detail);

public sealed record GlobalJsonSdkPolicy(
    string? Version,
    string? RollForward,
    bool? AllowPrerelease,
    string ManifestRelativePath);

public sealed record ToolConstraint(
    string ManifestRelativePath,
    string Stack,
    string? VersionConstraint,
    string? SecondaryConstraint = null,
    GlobalJsonSdkPolicy? GlobalJson = null,
    string? TargetFramework = null,
    string? ExplicitUnknownTool = null);

public sealed record ToolRequirement(
    PrerequisiteToolKind Tool,
    string ToolKey,
    IReadOnlyList<string> ManifestRelativePaths,
    IReadOnlyList<ToolConstraint> Constraints);

public sealed class PrerequisiteDiscoveryOptions
{
    public int MaxDepth { get; init; } = ProjectPrerequisiteDiscovery.DefaultMaxDepth;
    public int MaxEntries { get; init; } = ProjectPrerequisiteDiscovery.DefaultMaxEntries;
    public IPrerequisiteFileSystem? FileSystem { get; init; }
    // Folders that are not part of the project, relative to it, with forward slashes.
    public IReadOnlySet<string>? IgnoredFolders { get; init; }
}

public readonly record struct PrerequisiteEntry(
    string Name,
    string FullPath,
    bool IsDirectory,
    bool IsReparsePoint);

public interface IPrerequisiteFileSystem
{
    bool DirectoryExists(string path);
    IReadOnlyList<PrerequisiteEntry> EnumerateEntries(string directoryPath);
    byte[] ReadAllBytes(string filePath);
    bool IsReparsePoint(string path);
    string? CanonicalPath(string path);
}

public sealed class DefaultPrerequisiteFileSystem : IPrerequisiteFileSystem
{
    public static DefaultPrerequisiteFileSystem Instance { get; } = new();

    DefaultPrerequisiteFileSystem() { }

    public bool DirectoryExists(string path)
    {
        try { return Directory.Exists(path); }
        catch (Exception error) when (IsFileSystemError(error)) { return false; }
    }

    public IReadOnlyList<PrerequisiteEntry> EnumerateEntries(string directoryPath)
    {
        var list = new List<PrerequisiteEntry>();
        foreach (var entry in new DirectoryInfo(directoryPath).EnumerateFileSystemInfos())
        {
            var isReparse = (entry.Attributes & FileAttributes.ReparsePoint) != 0 || entry.LinkTarget is not null;
            var isDir = (entry.Attributes & FileAttributes.Directory) != 0;
            list.Add(new PrerequisiteEntry(entry.Name, entry.FullName, isDir, isReparse));
        }
        return list;
    }

    public byte[] ReadAllBytes(string filePath) => File.ReadAllBytes(filePath);

    public bool IsReparsePoint(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReparsePoint) != 0) return true;
            FileSystemInfo info = (attrs & FileAttributes.Directory) != 0
                ? new DirectoryInfo(path)
                : new FileInfo(path);
            return info.LinkTarget is not null;
        }
        catch (Exception error) when (IsFileSystemError(error))
        {
            return false;
        }
    }

    public string? CanonicalPath(string path)
    {
        try
        {
            if (Directory.Exists(path)) return ProjectWorkspace.LinkedWorkspace(path);
            if (!File.Exists(path)) return null;
            var info = new FileInfo(path);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget is not null) return null;
            var parent = Path.GetDirectoryName(path);
            var canonicalParent = ProjectWorkspace.LinkedWorkspace(parent);
            return canonicalParent is null ? null : Path.Combine(canonicalParent, info.Name);
        }
        catch (Exception error) when (IsFileSystemError(error))
        {
            return null;
        }
    }

    internal static bool IsFileSystemError(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or NotSupportedException or ArgumentException;
}

public sealed record PrerequisiteDiscoveryResult(
    string? WorkspaceRoot,
    IReadOnlyList<ToolRequirement> Requirements,
    IReadOnlyList<DiscoveryIssue> Issues,
    bool HasRecognizedJsTestScript,
    bool TruncatedByDepth,
    bool TruncatedByEntries,
    int EntriesVisited)
{
    public bool IsTruncated => TruncatedByDepth || TruncatedByEntries;
    public bool HasIssues => Issues.Count > 0;
}

public static partial class ProjectPrerequisiteDiscovery
{
    public const int DefaultMaxDepth = 6;
    public const int DefaultMaxEntries = 20000;

    static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    static readonly HashSet<string> ExcludedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        ".planwharf",
        "node_modules",
        "bin",
        "obj",
        "target",
        "venv",
        ".venv",
        "__pycache__",
        ".tox",
        ".nox",
        ".pytest_cache",
        ".mypy_cache",
        ".ruff_cache",
        "dist",
        "build",
        "out",
        ".next",
        ".nuxt",
        ".cargo",
        "TestResults"
    };

    public static string GetToolKey(PrerequisiteToolKind kind) => kind switch
    {
        PrerequisiteToolKind.Dotnet => "dotnet",
        PrerequisiteToolKind.Node => "node",
        PrerequisiteToolKind.Npm => "npm",
        PrerequisiteToolKind.Python3 => "python3",
        PrerequisiteToolKind.Cargo => "cargo",
        PrerequisiteToolKind.Go => "go",
        _ => "unknown"
    };

    public static PrerequisiteDiscoveryResult Discover(string? workspaceFolder, PrerequisiteDiscoveryOptions? options = null)
    {
        var opts = options ?? new PrerequisiteDiscoveryOptions();
        var fs = opts.FileSystem ?? DefaultPrerequisiteFileSystem.Instance;
        var maxDepth = opts.MaxDepth < 0 ? 0 : opts.MaxDepth;
        var maxEntries = opts.MaxEntries < 1 ? 1 : opts.MaxEntries;

        var issues = new List<DiscoveryIssue>();
        var root = ResolveWorkspaceRoot(workspaceFolder, opts.FileSystem is not null, fs);
        if (root is null || !fs.DirectoryExists(root))
        {
            issues.Add(new DiscoveryIssue(DiscoveryIssueKind.InvalidWorkspace, ".", "workspace_unavailable"));
            return new PrerequisiteDiscoveryResult(null, [], issues, false, false, false, 0);
        }

        var collector = new DiscoveryCollector(root, fs, maxDepth, maxEntries, issues, opts.IgnoredFolders);
        collector.Walk(root, 0);
        return collector.BuildResult();
    }

    static string? ResolveWorkspaceRoot(string? workspaceFolder, bool hasCustomFs, IPrerequisiteFileSystem fs)
    {
        if (string.IsNullOrWhiteSpace(workspaceFolder)) return null;
        var linked = ProjectWorkspace.LinkedWorkspace(workspaceFolder);
        if (linked is not null) return linked;
        if (!hasCustomFs) return null;
        var canonical = fs.CanonicalPath(workspaceFolder);
        return canonical is not null && fs.DirectoryExists(canonical) ? canonical : null;
    }

    static bool ShouldSkipDirectory(string name) =>
        name.StartsWith('.') || ExcludedDirectories.Contains(name);

    sealed class DiscoveryCollector(
        string root,
        IPrerequisiteFileSystem fs,
        int maxDepth,
        int maxEntries,
        List<DiscoveryIssue> issues,
        IReadOnlySet<string>? ignoredFolders)
    {
        readonly Dictionary<PrerequisiteToolKind, List<ToolConstraint>> _constraints = new();
        readonly Dictionary<string, GlobalJsonEntry> _globalJsonByDir = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        readonly List<CsprojPending> _pendingCsprojs = new();
        bool _hasRecognizedJsTestScript;
        bool _truncatedByDepth;
        bool _truncatedByEntries;
        int _entriesVisited;

        internal void Walk(string currentDir, int depth)
        {
            if (_truncatedByEntries) return;

            var canonicalDir = fs.CanonicalPath(currentDir);
            if (canonicalDir is null || !ProjectWorkspace.Within(root, canonicalDir))
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.UnreadableDirectory, Relative(currentDir), "outside_workspace"));
                return;
            }

            IReadOnlyList<PrerequisiteEntry> rawEntries;
            try
            {
                rawEntries = fs.EnumerateEntries(canonicalDir);
            }
            catch (Exception error) when (DefaultPrerequisiteFileSystem.IsFileSystemError(error))
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.UnreadableDirectory, Relative(canonicalDir), error.GetType().Name));
                return;
            }

            var entries = rawEntries.ToArray();
            Array.Sort(entries, static (a, b) => string.CompareOrdinal(a.Name, b.Name));

            var siblingFiles = new Dictionary<string, PrerequisiteEntry>(StringComparer.OrdinalIgnoreCase);
            var subdirs = new List<PrerequisiteEntry>();
            var files = new List<PrerequisiteEntry>();

            foreach (var entry in entries)
            {
                if (_entriesVisited >= maxEntries)
                {
                    MarkEntryBudgetExceeded(Relative(canonicalDir));
                    return;
                }
                _entriesVisited++;

                if (entry.IsReparsePoint || fs.IsReparsePoint(entry.FullPath))
                    continue;

                if (entry.IsDirectory)
                {
                    if (!ShouldSkipDirectory(entry.Name) && ignoredFolders?.Contains(Relative(entry.FullPath).Replace('\\', '/')) != true)
                        subdirs.Add(entry);
                }
                else
                {
                    files.Add(entry);
                    siblingFiles.TryAdd(entry.Name, entry);
                }
            }

            ProcessDirectoryFiles(canonicalDir, files, siblingFiles);

            foreach (var subdir in subdirs)
            {
                if (_truncatedByEntries) return;
                if (depth >= maxDepth)
                {
                    if (!_truncatedByDepth)
                    {
                        _truncatedByDepth = true;
                        issues.Add(new DiscoveryIssue(DiscoveryIssueKind.DepthBudgetExceeded, Relative(subdir.FullPath), $"max_depth={maxDepth}"));
                    }
                    continue;
                }
                Walk(subdir.FullPath, depth + 1);
            }
        }

        void ProcessDirectoryFiles(
            string dir,
            List<PrerequisiteEntry> files,
            Dictionary<string, PrerequisiteEntry> siblingFiles)
        {
            var hasPackageLock = siblingFiles.ContainsKey("package-lock.json");

            foreach (var file in files)
            {
                if (!VerifyReadableFilePath(file)) continue;

                if (string.Equals(file.Name, "global.json", StringComparison.OrdinalIgnoreCase))
                {
                    ParseGlobalJson(dir, file);
                }
                else if (file.Name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                {
                    ParseCsproj(dir, file);
                }
                else if (string.Equals(file.Name, "package.json", StringComparison.OrdinalIgnoreCase))
                {
                    ParsePackageJson(file, hasPackageLock);
                }
                else if (string.Equals(file.Name, "go.mod", StringComparison.OrdinalIgnoreCase))
                {
                    ParseGoMod(file);
                }
                else if (string.Equals(file.Name, "pyproject.toml", StringComparison.OrdinalIgnoreCase))
                {
                    ParsePyprojectToml(file);
                }
                else if (string.Equals(file.Name, "requirements.txt", StringComparison.OrdinalIgnoreCase))
                {
                    ParseRequirementsTxt(file);
                }
                else if (string.Equals(file.Name, "Cargo.toml", StringComparison.OrdinalIgnoreCase))
                {
                    ParseCargoToml(file, siblingFiles);
                }
            }
        }

        bool VerifyReadableFilePath(PrerequisiteEntry file)
        {
            if (file.IsReparsePoint || fs.IsReparsePoint(file.FullPath)) return false;
            if (!ProjectWorkspace.Within(root, file.FullPath))
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.UnreadableManifest, Relative(file.FullPath), "outside_workspace"));
                return false;
            }
            return true;
        }

        byte[]? TryReadManifestBytes(PrerequisiteEntry file)
        {
            var rel = Relative(file.FullPath);
            var canonical = fs.CanonicalPath(file.FullPath);
            if (canonical is null || !ProjectWorkspace.Within(root, canonical))
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.UnreadableManifest, rel, "outside_workspace"));
                return null;
            }
            try
            {
                return fs.ReadAllBytes(canonical);
            }
            catch (Exception error) when (DefaultPrerequisiteFileSystem.IsFileSystemError(error))
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.UnreadableManifest, rel, error.GetType().Name));
                return null;
            }
        }

        static bool TryDecodeStrictUtf8(byte[] bytes, bool rejectBom, out string text, out string reason)
        {
            if (rejectBom && bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                text = "";
                reason = "utf8_bom";
                return false;
            }
            try
            {
                text = StrictUtf8.GetString(bytes);
                if (rejectBom && text.Length > 0 && text[0] == '\uFEFF')
                {
                    text = "";
                    reason = "utf8_bom";
                    return false;
                }
                reason = "";
                return true;
            }
            catch (DecoderFallbackException)
            {
                text = "";
                reason = "invalid_utf8";
                return false;
            }
        }

        void ParseGlobalJson(string dir, PrerequisiteEntry file)
        {
            var rel = Relative(file.FullPath);
            // Record entry even if unreadable/malformed so child *.csproj does not fall back past a broken global.json.
            _globalJsonByDir[dir] = new GlobalJsonEntry(null);

            var bytes = TryReadManifestBytes(file);
            if (bytes is null) return;
            if (!TryDecodeStrictUtf8(bytes, rejectBom: true, out var text, out var decodeReason))
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, decodeReason));
                return;
            }

            JsonNode? node;
            try
            {
                node = JsonNode.Parse(text);
            }
            catch (JsonException)
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, "invalid_json"));
                return;
            }

            if (node is not JsonObject obj)
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, "expected_json_object"));
                return;
            }

            string? sdkVersion = null;
            string? rollForward = null;
            bool? allowPrerelease = null;

            if (obj.TryGetPropertyValue("sdk", out var sdkNode) && sdkNode is not null)
            {
                if (sdkNode is not JsonObject sdkObj)
                {
                    issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, "invalid_sdk_object"));
                    return;
                }

                if (sdkObj.TryGetPropertyValue("version", out var verNode) && verNode is not null)
                {
                    sdkVersion = verNode.Str()?.Trim();
                    if (string.IsNullOrEmpty(sdkVersion) || !IsValidDotnetSdkVersion(sdkVersion))
                    {
                        issues.Add(new DiscoveryIssue(DiscoveryIssueKind.UnsupportedConstraint, rel, "invalid_global_json_sdk_version"));
                        return;
                    }
                }

                if (sdkObj.TryGetPropertyValue("rollForward", out var rfNode) && rfNode is not null)
                {
                    rollForward = rfNode.Str()?.Trim();
                    if (string.IsNullOrEmpty(rollForward) || !ValidRollForwardModes.Contains(rollForward))
                    {
                        issues.Add(new DiscoveryIssue(DiscoveryIssueKind.UnsupportedConstraint, rel, "invalid_global_json_roll_forward"));
                        return;
                    }
                }

                if (sdkObj.TryGetPropertyValue("allowPrerelease", out var preNode) && preNode is not null)
                {
                    allowPrerelease = preNode.Bool();
                    if (allowPrerelease is null)
                    {
                        issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, "invalid_global_json_allow_prerelease"));
                        return;
                    }
                }
            }

            var policy = new GlobalJsonSdkPolicy(sdkVersion, rollForward, allowPrerelease, rel);
            _globalJsonByDir[dir] = new GlobalJsonEntry(policy);
            AddConstraint(PrerequisiteToolKind.Dotnet, new ToolConstraint(
                rel,
                "dotnet",
                sdkVersion,
                SecondaryConstraint: rollForward,
                GlobalJson: policy));
        }

        void ParseCsproj(string dir, PrerequisiteEntry file)
        {
            var rel = Relative(file.FullPath);
            var bytes = TryReadManifestBytes(file);
            if (bytes is null) return;

            XDocument doc;
            try
            {
                using var stream = new MemoryStream(bytes, writable: false);
                var settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null
                };
                using var reader = XmlReader.Create(stream, settings);
                doc = XDocument.Load(reader);
            }
            catch (Exception error) when (error is XmlException or InvalidOperationException or DecoderFallbackException)
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, "invalid_xml"));
                return;
            }

            var rootElement = doc.Root;
            if (rootElement is null || !string.Equals(rootElement.Name.LocalName, "Project", StringComparison.Ordinal))
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, "missing_project_element"));
                return;
            }

            var sdk = rootElement.Attribute("Sdk")?.Value.Trim();
            if (string.IsNullOrEmpty(sdk))
            {
                var sdkElem = rootElement.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, "Sdk", StringComparison.Ordinal));
                sdk = sdkElem?.Attribute("Name")?.Value.Trim();
            }

            var tfmStrings = new List<string>();
            foreach (var propGroup in rootElement.Elements().Where(e => string.Equals(e.Name.LocalName, "PropertyGroup", StringComparison.Ordinal)))
            {
                foreach (var child in propGroup.Elements())
                {
                    var local = child.Name.LocalName;
                    if (string.Equals(local, "TargetFramework", StringComparison.Ordinal) ||
                        string.Equals(local, "TargetFrameworks", StringComparison.Ordinal))
                    {
                        var parts = child.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                        tfmStrings.AddRange(parts);
                    }
                }
            }

            var parsedFrameworks = new List<CsprojTfm>();
            foreach (var raw in tfmStrings)
            {
                if (raw.Contains("$(", StringComparison.Ordinal))
                {
                    issues.Add(new DiscoveryIssue(DiscoveryIssueKind.UnsupportedConstraint, rel, $"msbuild_property_tfm:{raw}"));
                    continue;
                }
                if (TryParseTargetFramework(raw, out var minSdk))
                {
                    parsedFrameworks.Add(new CsprojTfm(raw, minSdk));
                }
                else
                {
                    issues.Add(new DiscoveryIssue(DiscoveryIssueKind.UnsupportedConstraint, rel, $"unsupported_tfm:{raw}"));
                }
            }

            _pendingCsprojs.Add(new CsprojPending(dir, rel, string.IsNullOrEmpty(sdk) ? null : sdk, parsedFrameworks));
        }

        void ParsePackageJson(PrerequisiteEntry file, bool hasPackageLock)
        {
            var rel = Relative(file.FullPath);
            var bytes = TryReadManifestBytes(file);
            if (bytes is null) return;
            if (!TryDecodeStrictUtf8(bytes, rejectBom: true, out var text, out var decodeReason))
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, decodeReason));
                return;
            }

            JsonNode? node;
            try
            {
                node = JsonNode.Parse(text);
            }
            catch (JsonException)
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, "invalid_json"));
                return;
            }

            if (node is not JsonObject pkg)
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, "expected_json_object"));
                return;
            }

            string? nodeEngine = null;
            string? npmEngine = null;
            if (pkg.TryGetPropertyValue("engines", out var enginesNode) && enginesNode is not null)
            {
                if (enginesNode is not JsonObject enginesObj)
                {
                    issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, "invalid_engines_object"));
                }
                else
                {
                    if (enginesObj.TryGetPropertyValue("node", out var nNode) && nNode is not null)
                    {
                        nodeEngine = nNode.Str()?.Trim();
                        if (nodeEngine is null)
                            issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, "invalid_engines_node"));
                        else if (nodeEngine.Length == 0)
                            nodeEngine = null;
                    }
                    if (enginesObj.TryGetPropertyValue("npm", out var npmNode) && npmNode is not null)
                    {
                        npmEngine = npmNode.Str()?.Trim();
                        if (npmEngine is null)
                            issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, "invalid_engines_npm"));
                        else if (npmEngine.Length == 0)
                            npmEngine = null;
                    }
                }
            }

            AddConstraint(PrerequisiteToolKind.Node, new ToolConstraint(rel, "node", nodeEngine));

            var npmRequired = false;
            string? pmNpmVersion = null;
            if (pkg.TryGetPropertyValue("packageManager", out var pmNode) && pmNode is not null)
            {
                var pm = pmNode.Str()?.Trim();
                if (pm is null)
                {
                    issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, "invalid_package_manager"));
                }
                else if (pm.Length > 0)
                {
                    if (pm.StartsWith("npm@", StringComparison.Ordinal))
                    {
                        var rawVer = pm[4..];
                        var plusIdx = rawVer.IndexOf('+');
                        var cleanVer = plusIdx >= 0 ? rawVer[..plusIdx] : rawVer;
                        if (string.IsNullOrWhiteSpace(cleanVer) || !IsSimpleSemverToken(cleanVer))
                        {
                            issues.Add(new DiscoveryIssue(DiscoveryIssueKind.UnsupportedPackageManager, rel, pm));
                            AddConstraint(PrerequisiteToolKind.Unknown, new ToolConstraint(rel, "node", pm, ExplicitUnknownTool: "npm"));
                        }
                        else
                        {
                            npmRequired = true;
                            pmNpmVersion = cleanVer;
                        }
                    }
                    else
                    {
                        var atIdx = pm.IndexOf('@');
                        var managerName = atIdx > 0 ? pm[..atIdx] : pm;
                        issues.Add(new DiscoveryIssue(DiscoveryIssueKind.UnsupportedPackageManager, rel, pm));
                        AddConstraint(PrerequisiteToolKind.Unknown, new ToolConstraint(rel, "node", pm, ExplicitUnknownTool: managerName));
                    }
                }
            }

            var scriptsInvokeNpm = false;
            if (pkg.TryGetPropertyValue("scripts", out var scriptsNode) && scriptsNode is not null)
            {
                if (scriptsNode is not JsonObject scriptsObj)
                {
                    issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, "invalid_scripts_object"));
                }
                else
                {
                    foreach (var pair in scriptsObj)
                    {
                        if (pair.Value is null) continue;
                        var script = pair.Value.Str();
                        if (script is null) continue;
                        if (string.Equals(pair.Key, "test", StringComparison.Ordinal)
                            && script.Trim().Length > 0
                            && !NoTestSpecified.IsMatch(script))
                        {
                            _hasRecognizedJsTestScript = true;
                        }
                        if (NpmInvocation.IsMatch(script))
                            scriptsInvokeNpm = true;
                    }
                }
            }

            if (npmRequired || npmEngine is not null || hasPackageLock || scriptsInvokeNpm)
            {
                if (pmNpmVersion is not null)
                    AddConstraint(PrerequisiteToolKind.Npm, new ToolConstraint(rel, "npm", pmNpmVersion, SecondaryConstraint: "packageManager"));
                if (npmEngine is not null)
                    AddConstraint(PrerequisiteToolKind.Npm, new ToolConstraint(rel, "npm", npmEngine, SecondaryConstraint: "engines.npm"));
                if (pmNpmVersion is null && npmEngine is null)
                    AddConstraint(PrerequisiteToolKind.Npm, new ToolConstraint(rel, "npm", null, SecondaryConstraint: hasPackageLock ? "package-lock.json" : "scripts"));
            }
        }

        void ParseGoMod(PrerequisiteEntry file)
        {
            var rel = Relative(file.FullPath);
            var bytes = TryReadManifestBytes(file);
            if (bytes is null) return;
            if (!TryDecodeStrictUtf8(bytes, rejectBom: true, out var text, out var decodeReason))
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, decodeReason));
                return;
            }

            if (!TryParseGoModText(text, out var goVersion, out var toolchain, out var errorReason))
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, errorReason));
                return;
            }

            AddConstraint(PrerequisiteToolKind.Go, new ToolConstraint(rel, "go", goVersion, SecondaryConstraint: toolchain));
        }

        void ParsePyprojectToml(PrerequisiteEntry file)
        {
            var rel = Relative(file.FullPath);
            var bytes = TryReadManifestBytes(file);
            if (bytes is null) return;
            if (!TryDecodeStrictUtf8(bytes, rejectBom: true, out var text, out var decodeReason))
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, decodeReason));
                return;
            }

            if (!TomlParser.TryParse(text, out var rootTable, out var tomlError))
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, tomlError));
                return;
            }

            var addedAnyConstraint = false;

            if (TryGetTomlTable(rootTable, "project", out var projectTable))
            {
                if (projectTable.TryGetValue("requires-python", out var reqNode))
                {
                    if (reqNode is not string reqStr || string.IsNullOrWhiteSpace(reqStr) || !IsValidPep440SpecifierList(reqStr))
                    {
                        issues.Add(new DiscoveryIssue(DiscoveryIssueKind.UnsupportedConstraint, rel, "invalid_requires_python"));
                    }
                    else
                    {
                        AddConstraint(PrerequisiteToolKind.Python3, new ToolConstraint(rel, "python", reqStr.Trim(), SecondaryConstraint: "project.requires-python"));
                        addedAnyConstraint = true;
                    }
                }
            }

            if (TryGetTomlTable(rootTable, "tool", out var toolTable)
                && TryGetTomlTable(toolTable, "poetry", out var poetryTable)
                && TryGetTomlTable(poetryTable, "dependencies", out var depsTable)
                && depsTable.TryGetValue("python", out var poetryPythonNode))
            {
                string? poetrySpec = poetryPythonNode as string;
                if (poetryPythonNode is Dictionary<string, object?> inlineDep
                    && inlineDep.TryGetValue("version", out var inlineVer))
                {
                    poetrySpec = inlineVer as string;
                }

                if (string.IsNullOrWhiteSpace(poetrySpec) || !IsValidPoetryOrPep440PythonConstraint(poetrySpec))
                {
                    issues.Add(new DiscoveryIssue(DiscoveryIssueKind.UnsupportedConstraint, rel, "invalid_poetry_python"));
                }
                else
                {
                    AddConstraint(PrerequisiteToolKind.Python3, new ToolConstraint(rel, "python", poetrySpec.Trim(), SecondaryConstraint: "tool.poetry.dependencies.python"));
                    addedAnyConstraint = true;
                }
            }

            if (!addedAnyConstraint)
            {
                AddConstraint(PrerequisiteToolKind.Python3, new ToolConstraint(rel, "python", null));
            }
        }

        void ParseRequirementsTxt(PrerequisiteEntry file)
        {
            var rel = Relative(file.FullPath);
            var bytes = TryReadManifestBytes(file);
            if (bytes is null) return;
            if (!TryDecodeStrictUtf8(bytes, rejectBom: false, out _, out var decodeReason))
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, decodeReason));
                return;
            }
            AddConstraint(PrerequisiteToolKind.Python3, new ToolConstraint(rel, "python", null));
        }

        void ParseCargoToml(PrerequisiteEntry file, Dictionary<string, PrerequisiteEntry> siblingFiles)
        {
            var rel = Relative(file.FullPath);
            var bytes = TryReadManifestBytes(file);
            if (bytes is null) return;
            if (!TryDecodeStrictUtf8(bytes, rejectBom: true, out var text, out var decodeReason))
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, decodeReason));
                return;
            }

            if (!TomlParser.TryParse(text, out var rootTable, out var tomlError))
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, tomlError));
                return;
            }

            string? rustVersion = null;
            if (TryGetTomlTable(rootTable, "package", out var pkgTable) && pkgTable.TryGetValue("rust-version", out var rvNode))
            {
                if (rvNode is not string rvStr || !RustVersionPattern.IsMatch(rvStr.Trim()))
                {
                    issues.Add(new DiscoveryIssue(DiscoveryIssueKind.UnsupportedConstraint, rel, "invalid_rust_version"));
                }
                else
                {
                    rustVersion = rvStr.Trim();
                }
            }

            string? toolchainChannel = null;
            if (siblingFiles.TryGetValue("rust-toolchain.toml", out var toolchainToml) && VerifyReadableFilePath(toolchainToml))
            {
                toolchainChannel = ParseRustToolchainFile(toolchainToml, allowPlainText: false);
            }
            else if (siblingFiles.TryGetValue("rust-toolchain", out var toolchainPlain) && VerifyReadableFilePath(toolchainPlain))
            {
                toolchainChannel = ParseRustToolchainFile(toolchainPlain, allowPlainText: true);
            }

            AddConstraint(PrerequisiteToolKind.Cargo, new ToolConstraint(rel, "rust", rustVersion, SecondaryConstraint: toolchainChannel));
        }

        string? ParseRustToolchainFile(PrerequisiteEntry toolchainFile, bool allowPlainText)
        {
            var rel = Relative(toolchainFile.FullPath);
            var bytes = TryReadManifestBytes(toolchainFile);
            if (bytes is null) return null;
            if (!TryDecodeStrictUtf8(bytes, rejectBom: true, out var text, out var decodeReason))
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, decodeReason));
                return null;
            }

            var trimmed = text.Trim();
            if (allowPlainText && !trimmed.StartsWith('[') && !trimmed.Contains('='))
            {
                if (trimmed.Length == 0 || trimmed.IndexOfAny(['\r', '\n', ' ', '\t']) >= 0 || !RustToolchainChannelPattern.IsMatch(trimmed))
                {
                    issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, "invalid_rust_toolchain"));
                    return null;
                }
                return trimmed;
            }

            if (!TomlParser.TryParse(text, out var table, out var tomlError))
            {
                issues.Add(new DiscoveryIssue(DiscoveryIssueKind.MalformedManifest, rel, tomlError));
                return null;
            }

            if (TryGetTomlTable(table, "toolchain", out var tcTable) && tcTable.TryGetValue("channel", out var channelNode))
            {
                if (channelNode is not string channelStr || !RustToolchainChannelPattern.IsMatch(channelStr.Trim()))
                {
                    issues.Add(new DiscoveryIssue(DiscoveryIssueKind.UnsupportedConstraint, rel, "invalid_rust_toolchain_channel"));
                    return null;
                }
                return channelStr.Trim();
            }

            return null;
        }

        internal PrerequisiteDiscoveryResult BuildResult()
        {
            ResolvePendingCsprojs();
            var requirements = new List<ToolRequirement>();
            foreach (var kind in Enum.GetValues<PrerequisiteToolKind>())
            {
                if (!_constraints.TryGetValue(kind, out var list) || list.Count == 0) continue;
                var paths = list.Select(c => c.ManifestRelativePath).Distinct(StringComparer.Ordinal).ToArray();
                requirements.Add(new ToolRequirement(kind, GetToolKey(kind), paths, list));
            }
            return new PrerequisiteDiscoveryResult(
                root,
                requirements,
                issues,
                _hasRecognizedJsTestScript,
                _truncatedByDepth,
                _truncatedByEntries,
                _entriesVisited);
        }

        void ResolvePendingCsprojs()
        {
            foreach (var item in _pendingCsprojs)
            {
                var policy = FindNearestGlobalJson(item.Directory);
                if (item.Frameworks.Count == 0)
                {
                    AddConstraint(PrerequisiteToolKind.Dotnet, new ToolConstraint(
                        item.RelativePath,
                        "dotnet",
                        null,
                        item.Sdk,
                        policy,
                        null));
                    continue;
                }
                foreach (var tfm in item.Frameworks)
                {
                    AddConstraint(PrerequisiteToolKind.Dotnet, new ToolConstraint(
                        item.RelativePath,
                        "dotnet",
                        tfm.MinimumSdkVersion,
                        item.Sdk,
                        policy,
                        tfm.RawTfm));
                }
            }
        }

        GlobalJsonSdkPolicy? FindNearestGlobalJson(string startDir)
        {
            var current = startDir;
            while (true)
            {
                if (_globalJsonByDir.TryGetValue(current, out var entry))
                    return entry.Policy;
                if (string.Equals(current, root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    break;
                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || !ProjectWorkspace.Within(root, parent))
                    break;
                current = parent;
            }
            return null;
        }

        void AddConstraint(PrerequisiteToolKind kind, ToolConstraint constraint)
        {
            if (!_constraints.TryGetValue(kind, out var list))
            {
                list = new List<ToolConstraint>();
                _constraints[kind] = list;
            }
            list.Add(constraint);
        }

        void MarkEntryBudgetExceeded(string relativeDir)
        {
            if (_truncatedByEntries) return;
            _truncatedByEntries = true;
            issues.Add(new DiscoveryIssue(DiscoveryIssueKind.EntryBudgetExceeded, relativeDir, $"max_entries={maxEntries}"));
        }

        string Relative(string path)
        {
            var rel = Path.GetRelativePath(root, path);
            return rel == "." ? "." : rel;
        }

        readonly record struct GlobalJsonEntry(GlobalJsonSdkPolicy? Policy);
        readonly record struct CsprojTfm(string RawTfm, string? MinimumSdkVersion);
        sealed record CsprojPending(string Directory, string RelativePath, string? Sdk, List<CsprojTfm> Frameworks);
    }

    static readonly HashSet<string> ValidRollForwardModes = new(StringComparer.Ordinal)
    {
        "patch",
        "feature",
        "minor",
        "major",
        "latestPatch",
        "latestFeature",
        "latestMinor",
        "latestMajor",
        "disable"
    };

    static readonly Regex DotnetSdkVersionPattern = new(
        @"^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$",
        RegexOptions.CultureInvariant);

    static readonly Regex NetTfmPattern = new(
        @"^net(?<major>\d+)\.(?<minor>\d+)(?:-[A-Za-z0-9._-]+)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex NetCoreAppTfmPattern = new(
        @"^netcoreapp(?<major>\d+)\.(?<minor>\d+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex NetStandardTfmPattern = new(
        @"^netstandard(?<major>\d+)\.(?<minor>\d+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex NetFrameworkTfmPattern = new(
        @"^net\d{2,3}$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex SimpleSemverPattern = new(
        @"^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$",
        RegexOptions.CultureInvariant);

    static readonly Regex NoTestSpecified = new(
        "no test specified",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex NpmInvocation = new(
        @"(?:^|[\s;&|(""'`])npm(?:\.cmd)?(?=$|[\s;&|)""'`])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex GoVersionPattern = new(
        @"^\d+\.\d+(?:\.\d+)?$",
        RegexOptions.CultureInvariant);

    static readonly Regex GoToolchainPattern = new(
        @"^(?:default|go\d+\.\d+(?:\.\d+)?(?:rc\d+|beta\d+)?)$",
        RegexOptions.CultureInvariant);

    static readonly HashSet<string> GoModKeywords = new(StringComparer.Ordinal)
    {
        "module",
        "go",
        "toolchain",
        "require",
        "exclude",
        "replace",
        "retract",
        "ignore"
    };

    static bool IsValidDotnetSdkVersion(string version) => DotnetSdkVersionPattern.IsMatch(version);

    static bool IsSimpleSemverToken(string version) => SimpleSemverPattern.IsMatch(version);

    static bool TryParseTargetFramework(string raw, out string? minimumSdkVersion)
    {
        minimumSdkVersion = null;
        var netMatch = NetTfmPattern.Match(raw);
        if (netMatch.Success)
        {
            minimumSdkVersion = $"{netMatch.Groups["major"].Value}.{netMatch.Groups["minor"].Value}";
            return true;
        }
        var coreMatch = NetCoreAppTfmPattern.Match(raw);
        if (coreMatch.Success)
        {
            minimumSdkVersion = $"{coreMatch.Groups["major"].Value}.{coreMatch.Groups["minor"].Value}";
            return true;
        }
        if (NetStandardTfmPattern.IsMatch(raw) || NetFrameworkTfmPattern.IsMatch(raw))
        {
            return true;
        }
        return false;
    }

    static bool TryParseGoModText(string text, out string? goVersion, out string? toolchain, out string errorReason)
    {
        goVersion = null;
        toolchain = null;
        errorReason = "";

        var hasModule = false;
        var hasGo = false;
        var inBlock = false;
        var blockKeyword = "";

        using var reader = new StringReader(text);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            var line = StripGoModComment(rawLine, out var quoteError);
            if (quoteError)
            {
                errorReason = "unterminated_quote";
                return false;
            }
            var trimmed = line.Trim();
            if (trimmed.Length == 0) continue;

            if (inBlock)
            {
                if (trimmed == ")")
                {
                    inBlock = false;
                    blockKeyword = "";
                    continue;
                }
                if (trimmed.Contains('(') || trimmed.Contains(')'))
                {
                    errorReason = $"invalid_{blockKeyword}_block";
                    return false;
                }
                continue;
            }

            if (trimmed == ")")
            {
                errorReason = "unexpected_closing_paren";
                return false;
            }

            var tokens = SplitGoModTokens(trimmed, out var tokenError);
            if (tokenError)
            {
                errorReason = "unterminated_quote";
                return false;
            }
            if (tokens.Count == 0) continue;

            var keyword = tokens[0];
            if (!GoModKeywords.Contains(keyword))
            {
                errorReason = $"unknown_directive:{keyword}";
                return false;
            }

            if (tokens.Count == 2 && tokens[1] == "(")
            {
                if (keyword is "module" or "go" or "toolchain")
                {
                    errorReason = $"unexpected_block:{keyword}";
                    return false;
                }
                inBlock = true;
                blockKeyword = keyword;
                continue;
            }

            if (keyword == "module")
            {
                if (tokens.Count != 2)
                {
                    errorReason = "invalid_module_directive";
                    return false;
                }
                hasModule = true;
            }
            else if (keyword == "go")
            {
                if (tokens.Count != 2 || !GoVersionPattern.IsMatch(tokens[1]))
                {
                    errorReason = "invalid_go_directive";
                    return false;
                }
                goVersion = tokens[1];
                hasGo = true;
            }
            else if (keyword == "toolchain")
            {
                if (tokens.Count != 2 || !GoToolchainPattern.IsMatch(tokens[1]))
                {
                    errorReason = "invalid_toolchain_directive";
                    return false;
                }
                toolchain = tokens[1];
            }
        }

        if (inBlock)
        {
            errorReason = "unclosed_block";
            return false;
        }
        if (!hasModule && !hasGo)
        {
            errorReason = "missing_module_directive";
            return false;
        }
        return true;
    }

    static string StripGoModComment(string line, out bool quoteError)
    {
        quoteError = false;
        var inQuote = false;
        var inRawQuote = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inRawQuote)
            {
                if (c == '`') inRawQuote = false;
                continue;
            }
            if (inQuote)
            {
                if (c == '\\' && i + 1 < line.Length) { i++; continue; }
                if (c == '"') inQuote = false;
                continue;
            }
            if (c == '"') { inQuote = true; continue; }
            if (c == '`') { inRawQuote = true; continue; }
            if (c == '/' && i + 1 < line.Length && line[i + 1] == '/')
                return line[..i];
        }
        if (inQuote || inRawQuote) quoteError = true;
        return line;
    }

    static List<string> SplitGoModTokens(string line, out bool quoteError)
    {
        quoteError = false;
        var tokens = new List<string>();
        var i = 0;
        while (i < line.Length)
        {
            while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
            if (i >= line.Length) break;
            if (line[i] == '"')
            {
                i++;
                var sb = new StringBuilder();
                var closed = false;
                while (i < line.Length)
                {
                    var c = line[i++];
                    if (c == '\\' && i < line.Length) { sb.Append(line[i++]); continue; }
                    if (c == '"') { closed = true; break; }
                    sb.Append(c);
                }
                if (!closed) { quoteError = true; return tokens; }
                tokens.Add(sb.ToString());
            }
            else if (line[i] == '`')
            {
                i++;
                var start = i;
                while (i < line.Length && line[i] != '`') i++;
                if (i >= line.Length) { quoteError = true; return tokens; }
                tokens.Add(line[start..i]);
                i++;
            }
            else
            {
                var start = i;
                while (i < line.Length && !char.IsWhiteSpace(line[i])) i++;
                tokens.Add(line[start..i]);
            }
        }
        return tokens;
    }

    static bool TryGetTomlTable(Dictionary<string, object?> parent, string key, out Dictionary<string, object?> table)
    {
        if (parent.TryGetValue(key, out var obj) && obj is Dictionary<string, object?> dict)
        {
            table = dict;
            return true;
        }
        table = null!;
        return false;
    }

    static readonly Regex Pep440ClausePattern = new(
        @"^(?:===|==|!=|<=|>=|~=|<|>)\s*\d+(?:\.\d+)*(?:\.\*)?(?:(?:a|b|rc)\d+|\.post\d+|\.dev\d+)?(?:\+[0-9A-Za-z._-]+)?$",
        RegexOptions.CultureInvariant);

    static readonly Regex PoetryCaretTildePattern = new(
        @"^(?:[\^~]?\d+(?:\.\d+){0,2}(?:\.\*)?|\*)$",
        RegexOptions.CultureInvariant);

    static readonly Regex RustVersionPattern = new(
        @"^\d+\.\d+(?:\.\d+)?$",
        RegexOptions.CultureInvariant);

    static readonly Regex RustToolchainChannelPattern = new(
        @"^(?:stable|beta|nightly|\d+\.\d+(?:\.\d+)?)(?:-[0-9A-Za-z._-]+)?$",
        RegexOptions.CultureInvariant);

    static bool IsValidPep440SpecifierList(string raw)
    {
        var parts = raw.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;
        foreach (var part in parts)
        {
            if (part.Length == 0 || !Pep440ClausePattern.IsMatch(part)) return false;
        }
        return true;
    }

    static bool IsValidPoetryOrPep440PythonConstraint(string raw)
    {
        var parts = raw.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;
        foreach (var part in parts)
        {
            if (part.Length == 0) return false;
            if (!Pep440ClausePattern.IsMatch(part) && !PoetryCaretTildePattern.IsMatch(part))
                return false;
        }
        return true;
    }

    static class TomlParser
    {
        public static bool TryParse(string text, out Dictionary<string, object?> root, out string error)
        {
            var reader = new Reader(text);
            return reader.ParseDocument(out root, out error);
        }

        sealed class Reader(string text)
        {
            int _pos;

            public bool ParseDocument(out Dictionary<string, object?> root, out string error)
            {
                root = new Dictionary<string, object?>(StringComparer.Ordinal);
                error = "";
                var currentTable = root;
                var definedTables = new HashSet<object>(ReferenceEqualityComparer.Instance);

                while (true)
                {
                    SkipWhitespaceAndComments(skipNewlines: true);
                    if (_pos >= text.Length) break;

                    if (Peek() == '[')
                    {
                        _pos++;
                        var isArrayOfTables = Peek() == '[';
                        if (isArrayOfTables) _pos++;

                        if (!TryReadKeyPath(out var keyPath, out error)) return false;

                        SkipHorizontalWhitespace();
                        if (Peek() != ']') { error = "expected_closing_bracket"; return false; }
                        _pos++;
                        if (isArrayOfTables)
                        {
                            if (Peek() != ']') { error = "expected_double_closing_bracket"; return false; }
                            _pos++;
                        }

                        SkipHorizontalWhitespace();
                        if (!ConsumeEndOfLineOrEof()) { error = "unexpected_trailing_after_header"; return false; }

                        if (!NavigateTableHeader(root, keyPath, isArrayOfTables, definedTables, out currentTable, out error))
                            return false;
                        continue;
                    }

                    if (!TryReadKeyPath(out var assignPath, out error)) return false;
                    SkipHorizontalWhitespace();
                    if (Peek() != '=') { error = "expected_equals"; return false; }
                    _pos++;
                    SkipHorizontalWhitespace();
                    if (!TryReadValue(out var value, out error)) return false;
                    SkipHorizontalWhitespace();
                    if (!ConsumeEndOfLineOrEof()) { error = "unexpected_trailing_after_value"; return false; }

                    if (!AssignDottedKey(currentTable, assignPath, value, out error))
                        return false;
                }

                return true;
            }

            static bool NavigateTableHeader(
                Dictionary<string, object?> root,
                List<string> path,
                bool isArrayOfTables,
                HashSet<object> definedTables,
                out Dictionary<string, object?> target,
                out string error)
            {
                target = root;
                error = "";
                var current = root;
                for (var i = 0; i < path.Count; i++)
                {
                    var key = path[i];
                    var isLast = i == path.Count - 1;
                    if (isLast && isArrayOfTables)
                    {
                        if (!current.TryGetValue(key, out var existing))
                        {
                            var list = new List<object?>();
                            current[key] = list;
                            existing = list;
                        }
                        if (existing is not List<object?> arr)
                        {
                            error = "table_array_conflict";
                            return false;
                        }
                        var elem = new Dictionary<string, object?>(StringComparer.Ordinal);
                        arr.Add(elem);
                        definedTables.Add(elem);
                        target = elem;
                        return true;
                    }

                    if (!current.TryGetValue(key, out var next))
                    {
                        var created = new Dictionary<string, object?>(StringComparer.Ordinal);
                        current[key] = created;
                        current = created;
                    }
                    else if (next is Dictionary<string, object?> dict)
                    {
                        if (isLast && !definedTables.Add(dict))
                        {
                            error = "duplicate_table";
                            return false;
                        }
                        current = dict;
                    }
                    else if (next is List<object?> arr && !isLast && arr.Count > 0 && arr[^1] is Dictionary<string, object?> lastElem)
                    {
                        current = lastElem;
                    }
                    else
                    {
                        error = "key_table_conflict";
                        return false;
                    }
                }
                definedTables.Add(current);
                target = current;
                return true;
            }

            static bool AssignDottedKey(
                Dictionary<string, object?> table,
                List<string> path,
                object? value,
                out string error)
            {
                error = "";
                var current = table;
                for (var i = 0; i < path.Count - 1; i++)
                {
                    var seg = path[i];
                    if (!current.TryGetValue(seg, out var next))
                    {
                        var sub = new Dictionary<string, object?>(StringComparer.Ordinal);
                        current[seg] = sub;
                        current = sub;
                    }
                    else if (next is Dictionary<string, object?> subDict)
                    {
                        current = subDict;
                    }
                    else
                    {
                        error = "dotted_key_conflict";
                        return false;
                    }
                }
                var leaf = path[^1];
                if (current.ContainsKey(leaf))
                {
                    error = "duplicate_key";
                    return false;
                }
                current[leaf] = value;
                return true;
            }

            bool TryReadKeyPath(out List<string> path, out string error)
            {
                path = new List<string>();
                error = "";
                while (true)
                {
                    SkipHorizontalWhitespace();
                    if (!TryReadKeySegment(out var seg, out error)) return false;
                    path.Add(seg);
                    SkipHorizontalWhitespace();
                    if (Peek() == '.')
                    {
                        _pos++;
                        continue;
                    }
                    break;
                }
                return true;
            }

            bool TryReadKeySegment(out string key, out string error)
            {
                key = "";
                error = "";
                var c = Peek();
                if (c == '"') return TryReadBasicString(allowMultiline: false, out key, out error);
                if (c == '\'') return TryReadLiteralString(allowMultiline: false, out key, out error);
                var start = _pos;
                while (_pos < text.Length && IsBareKeyChar(text[_pos])) _pos++;
                if (_pos == start) { error = "invalid_key"; return false; }
                key = text[start.._pos];
                return true;
            }

            bool TryReadValue(out object? value, out string error)
            {
                value = null;
                error = "";
                var c = Peek();
                if (c == '\0' || c == '\r' || c == '\n' || c == '#')
                {
                    error = "missing_value";
                    return false;
                }
                if (c == '"')
                {
                    var ok = TryReadBasicString(allowMultiline: true, out var s, out error);
                    value = s;
                    return ok;
                }
                if (c == '\'')
                {
                    var ok = TryReadLiteralString(allowMultiline: true, out var s, out error);
                    value = s;
                    return ok;
                }
                if (c == '[')
                {
                    var ok = TryReadArray(out var arr, out error);
                    value = arr;
                    return ok;
                }
                if (c == '{')
                {
                    var ok = TryReadInlineTable(out var dict, out error);
                    value = dict;
                    return ok;
                }

                var start = _pos;
                while (_pos < text.Length)
                {
                    var ch = text[_pos];
                    if (ch is '\r' or '\n' or '#' or ',' or ']' or '}' or ' ' or '\t') break;
                    _pos++;
                }
                if (_pos == start) { error = "invalid_value"; return false; }
                var token = text[start.._pos];
                if (token == "true") { value = true; return true; }
                if (token == "false") { value = false; return true; }
                if (!IsValidBareScalar(token)) { error = "invalid_bare_value"; return false; }
                value = token;
                return true;
            }

            bool TryReadArray(out List<object?> items, out string error)
            {
                items = new List<object?>();
                error = "";
                _pos++; // '['
                while (true)
                {
                    SkipWhitespaceAndComments(skipNewlines: true);
                    if (_pos >= text.Length) { error = "unclosed_array"; return false; }
                    if (Peek() == ']') { _pos++; return true; }

                    if (!TryReadValue(out var item, out error)) return false;
                    items.Add(item);

                    SkipWhitespaceAndComments(skipNewlines: true);
                    if (Peek() == ',')
                    {
                        _pos++;
                        continue;
                    }
                    if (Peek() == ']')
                    {
                        _pos++;
                        return true;
                    }
                    error = "expected_comma_or_closing_bracket";
                    return false;
                }
            }

            bool TryReadInlineTable(out Dictionary<string, object?> dict, out string error)
            {
                dict = new Dictionary<string, object?>(StringComparer.Ordinal);
                error = "";
                _pos++; // '{'
                SkipHorizontalWhitespace();
                if (Peek() == '}') { _pos++; return true; }

                while (true)
                {
                    SkipHorizontalWhitespace();
                    if (!TryReadKeyPath(out var keyPath, out error)) return false;
                    SkipHorizontalWhitespace();
                    if (Peek() != '=') { error = "expected_equals_in_inline_table"; return false; }
                    _pos++;
                    SkipHorizontalWhitespace();
                    if (!TryReadValue(out var val, out error)) return false;
                    if (!AssignDottedKey(dict, keyPath, val, out error)) return false;

                    SkipHorizontalWhitespace();
                    if (Peek() == ',')
                    {
                        _pos++;
                        continue;
                    }
                    if (Peek() == '}')
                    {
                        _pos++;
                        return true;
                    }
                    error = "unclosed_inline_table";
                    return false;
                }
            }

            bool TryReadBasicString(bool allowMultiline, out string result, out string error)
            {
                result = "";
                error = "";
                _pos++; // '"'
                if (allowMultiline && Peek() == '"' && Peek(1) == '"')
                {
                    _pos += 2;
                    if (Peek() == '\r' && Peek(1) == '\n') _pos += 2;
                    else if (Peek() == '\n') _pos++;
                    var sbMulti = new StringBuilder();
                    while (_pos < text.Length)
                    {
                        if (Peek() == '"' && Peek(1) == '"' && Peek(2) == '"')
                        {
                            _pos += 3;
                            var extra = 0;
                            while (extra < 2 && Peek() == '"')
                            {
                                sbMulti.Append('"');
                                _pos++;
                                extra++;
                            }
                            result = sbMulti.ToString();
                            return true;
                        }
                        var ch = text[_pos++];
                        if (ch == '\\')
                        {
                            if (_pos < text.Length && text[_pos] is '\r' or '\n' or ' ' or '\t')
                            {
                                var saved = _pos;
                                SkipHorizontalWhitespace();
                                if (Peek() is '\r' or '\n')
                                {
                                    SkipWhitespaceAndComments(skipNewlines: true);
                                    continue;
                                }
                                _pos = saved;
                            }
                            if (!TryReadEscape(sbMulti, out error)) return false;
                        }
                        else
                        {
                            sbMulti.Append(ch);
                        }
                    }
                    error = "unclosed_multiline_string";
                    return false;
                }

                var sb = new StringBuilder();
                while (_pos < text.Length)
                {
                    var ch = text[_pos++];
                    if (ch == '"') { result = sb.ToString(); return true; }
                    if (ch is '\r' or '\n') { error = "newline_in_basic_string"; return false; }
                    if (ch == '\\')
                    {
                        if (!TryReadEscape(sb, out error)) return false;
                    }
                    else
                    {
                        sb.Append(ch);
                    }
                }
                error = "unclosed_string";
                return false;
            }

            bool TryReadLiteralString(bool allowMultiline, out string result, out string error)
            {
                result = "";
                error = "";
                _pos++; // '\''
                if (allowMultiline && Peek() == '\'' && Peek(1) == '\'')
                {
                    _pos += 2;
                    if (Peek() == '\r' && Peek(1) == '\n') _pos += 2;
                    else if (Peek() == '\n') _pos++;
                    var startMulti = _pos;
                    while (_pos < text.Length)
                    {
                        if (Peek() == '\'' && Peek(1) == '\'' && Peek(2) == '\'')
                        {
                            var end = _pos;
                            _pos += 3;
                            var extra = 0;
                            while (extra < 2 && Peek() == '\'')
                            {
                                end++;
                                _pos++;
                                extra++;
                            }
                            result = text[startMulti..end];
                            return true;
                        }
                        _pos++;
                    }
                    error = "unclosed_multiline_literal_string";
                    return false;
                }

                var start = _pos;
                while (_pos < text.Length)
                {
                    var ch = text[_pos++];
                    if (ch == '\'') { result = text[start..(_pos - 1)]; return true; }
                    if (ch is '\r' or '\n') { error = "newline_in_literal_string"; return false; }
                }
                error = "unclosed_literal_string";
                return false;
            }

            bool TryReadEscape(StringBuilder sb, out string error)
            {
                error = "";
                if (_pos >= text.Length) { error = "incomplete_escape"; return false; }
                var esc = text[_pos++];
                switch (esc)
                {
                    case 'b': sb.Append('\b'); return true;
                    case 't': sb.Append('\t'); return true;
                    case 'n': sb.Append('\n'); return true;
                    case 'f': sb.Append('\f'); return true;
                    case 'r': sb.Append('\r'); return true;
                    case '"': sb.Append('"'); return true;
                    case '\\': sb.Append('\\'); return true;
                    case 'u': return TryReadUnicodeEscape(4, sb, out error);
                    case 'U': return TryReadUnicodeEscape(8, sb, out error);
                    default: error = "invalid_escape"; return false;
                }
            }

            bool TryReadUnicodeEscape(int hexLen, StringBuilder sb, out string error)
            {
                error = "";
                if (_pos + hexLen > text.Length) { error = "incomplete_unicode_escape"; return false; }
                var slice = text.AsSpan(_pos, hexLen);
                if (!int.TryParse(slice, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var codePoint)
                    || !System.Text.Rune.TryCreate(codePoint, out var rune))
                {
                    error = "invalid_unicode_escape";
                    return false;
                }
                _pos += hexLen;
                sb.Append(rune.ToString());
                return true;
            }

            bool ConsumeEndOfLineOrEof()
            {
                if (Peek() == '#')
                {
                    while (_pos < text.Length && text[_pos] is not ('\r' or '\n')) _pos++;
                }
                if (_pos >= text.Length) return true;
                if (text[_pos] == '\r')
                {
                    _pos++;
                    if (_pos < text.Length && text[_pos] == '\n') _pos++;
                    return true;
                }
                if (text[_pos] == '\n')
                {
                    _pos++;
                    return true;
                }
                return false;
            }

            void SkipHorizontalWhitespace()
            {
                while (_pos < text.Length && text[_pos] is ' ' or '\t') _pos++;
            }

            void SkipWhitespaceAndComments(bool skipNewlines)
            {
                while (_pos < text.Length)
                {
                    var ch = text[_pos];
                    if (ch is ' ' or '\t' || (skipNewlines && ch is '\r' or '\n'))
                    {
                        _pos++;
                        continue;
                    }
                    if (ch == '#')
                    {
                        while (_pos < text.Length && text[_pos] is not ('\r' or '\n')) _pos++;
                        continue;
                    }
                    break;
                }
            }

            char Peek(int offset = 0) => _pos + offset < text.Length ? text[_pos + offset] : '\0';

            static bool IsBareKeyChar(char c) =>
                c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '-';

            static bool IsValidBareScalar(string token)
            {
                if (token is "inf" or "+inf" or "-inf" or "nan" or "+nan" or "-nan") return true;
                var first = token[0];
                return first is (>= '0' and <= '9') or '+' or '-';
            }
        }
    }
}
