using System.Text.Json;
using System.Text.Json.Nodes;
using Planwharf.Native.Core;

namespace Planwharf.Native.Tests;

// Only external inputs are fixed. Both transports dispatch the unchanged production route handlers.
internal static class ComparisonFixture
{
    public static string CreateStartupApp(string root)
    {
        var source = ServerHost.FindAppFolder(AppContext.BaseDirectory)!;
        var app = Path.Combine(root, "startup-app");
        Directory.CreateDirectory(app);
        File.WriteAllText(Path.Combine(app, "models.json"), "[]");
        File.WriteAllText(Path.Combine(app, "planwharf.cjs"), "const launcher = require(" + JsonSerializer.Serialize(Path.Combine(source, "planwharf.cjs")) + ");\n" + """
            const opts = launcher.parseArgs(process.argv);
            opts.models = []; opts.fetchPlans = async () => [];
            opts.updateManager = { busy: false, snapshot: () => ({}), check: async () => ({}) };
            launcher.runApp(opts).catch(error => { console.error(error); process.exitCode = 1; });
            """);
        return app;
    }

    public static string CreateApp(string root, bool readAccounts = false)
    {
        var source = ServerHost.FindAppFolder(AppContext.BaseDirectory)!;
        var app = Path.Combine(root, "fixture-app");
        Directory.CreateDirectory(app);
        File.Copy(Path.Combine(source, "models.json"), Path.Combine(app, "models.json"), true);
        var serverModule = JsonSerializer.Serialize(Path.Combine(source, "server.cjs"));
        var repositoryModule = JsonSerializer.Serialize(Path.Combine(source, "engine", "repository.cjs"));
        var workspaceModule = JsonSerializer.Serialize(Path.Combine(source, "engine", "project-workspace.cjs"));
        var accountsModule = JsonSerializer.Serialize(Path.Combine(source, "engine", "provider-accounts.cjs"));
        File.WriteAllText(Path.Combine(app, "planwharf.cjs"), "const { createServer, writePlan } = require(" + serverModule + ");\n"
            + "const repository = require(" + repositoryModule + ");\nconst { gitEnvironment } = require(" + workspaceModule + ");\n"
            + "const readAccount = " + (readAccounts ? "() => require(" + accountsModule + ").unknownAccount()" : "undefined") + ";\n" + """
            const fs = require('node:fs');
            const path = require('node:path');
            const planFile = process.env.PLANWHARF_PLAN;
            const data = path.dirname(planFile);
            const live = new Set(); let nextPid = 700000;
            globalThis.fetch = async url => {
              if (String(url).startsWith('https://status.')) return new Response('All systems operational');
              if (String(url).endsWith('/api/tags')) return Response.json({ models: [{ name: 'qwen2.5:3b' }] });
              if (String(url).includes('api.github.com/repos/benitz94/Planwharf/releases/latest'))
                return Response.json({ tag_name: 'v9.9.9', html_url: 'https://github.com/benitz94/Planwharf/releases/tag/v9.9.9', assets: [] });
              throw Error('fixture offline');
            };
            const server = createServer({
              planFile, readAccount, providers: require('./models.json').providers, monitorIntervalMs: 3600000,
              readRepository: repository.createRepositoryInspector({ execute: (command, args) => {
                if (command === 'gh') return Promise.resolve({ ok: false, stdout: '', error: 'fixture offline' });
                return new Promise(resolve => require('node:child_process').execFile(command, args,
                  { env: gitEnvironment(), windowsHide: true }, (error, stdout, stderr) => resolve({
                    ok: !error, stdout: stdout.trim(), error: error ? stderr.trim() : null
                  })));
              } }),
              save: async (file, notebook) => {
                if (fs.existsSync(path.join(data, 'hold-save'))) {
                  fs.writeFileSync(path.join(data, 'save-entered'), 'entered');
                  while (!fs.existsSync(path.join(data, 'release-save'))) await new Promise(resolve => setTimeout(resolve, 10));
                }
                if (fs.existsSync(path.join(data, 'fail-save'))) throw Error('fixture write failed');
                return writePlan(file, notebook);
              },
              discoverModels: async provider => ({ ok: true, models: [
                ...provider.models.map(m => ({ cli: m.cli, label: m.label })),
                { cli: 'fixture-discovered', label: 'Fixture discovered' }
              ] }),
              fetchPlans: async () => JSON.parse(fs.readFileSync(path.join(__dirname, 'quota.json'), 'utf8')),
              askModel: async () => ({ answer: 'Fixture reply.\n\nSuggested next goal: Build the fixture.', ms: 1 }),
              spawnWorker: () => { const pid = ++nextPid; live.add(pid); return { pid }; },
              isProcessAlive: pid => live.has(pid), killWorker: pid => live.delete(pid),
              quitApp: () => { server.close(() => process.exit(0)); }
            });
            server.listen(0, '127.0.0.1', () => console.log(`http://127.0.0.1:${server.address().port}`));
            """);
        File.WriteAllText(Path.Combine(app, "quota.json"), Quota().ToJsonString());
        return app;
    }

    public static NodeEngineConnection Node(string data, string app)
    {
        SeedPhone(data);
        return new(data, app);
    }

    public static CSharpEngineConnection CSharp(string data, string app)
    {
        SeedPhone(data);
        UseExternalServices();
        return CreateCSharp(data, app);
    }

    public static void UseExternalServices()
    {
        EngineRoutes.StatusPages.Value = _ => Planwharf.Engine.ProviderStatus.GetProviderStatusAsync(
            _ => Task.FromResult((true, "All systems operational")));
        EngineRoutes.PhoneFetch.Value = (_, _) => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent("""{"models":[{"name":"qwen2.5:3b"}]}""")
        });
        EngineRoutes.UpdateCheck.Value = _ => Task.FromResult<NativeRelease?>(new NativeRelease("v9.9.9",
            "https://github.com/benitz94/Planwharf/releases/tag/v9.9.9", "unused.zip", "https://example.invalid/unused.zip", new string('0', 64)));
    }

    static CSharpEngineConnection CreateCSharp(string data, string app)
    {
        var live = new HashSet<int>();
        var nextPid = 700000;
        return new(data)
        {
            AppRootOverride = app,
            MonitorIntervalMs = 0,
            DiscoverModels = provider => Task.FromResult(Discover(provider!)),
            FetchPlansOverride = _ => Task.FromResult(JsonNode.Parse(File.ReadAllText(Path.Combine(app, "quota.json")))!.AsArray()),
            AskModelOverride = new FixtureLead(),
            SpawnWorkerOverride = _ => { var pid = ++nextPid; live.Add(pid); return new JsonObject { ["pid"] = pid }; },
            IsProcessAliveOverride = live.Contains,
            KillWorkerOverride = live.Remove,
            RepositoryInspectorOverride = Planwharf.Engine.Repository.CreateRepositoryInspector(execute: (command, args, options) =>
                command == "gh" ? Task.FromResult(new Planwharf.Engine.RepoExecResult(false, "", "fixture offline"))
                    : Planwharf.Engine.Repository.DefaultExecuteAsync(command, args, options)),
            BeforeNotebookSave = async _ =>
            {
                if (File.Exists(Path.Combine(data, "hold-save")))
                {
                    File.WriteAllText(Path.Combine(data, "save-entered"), "entered");
                    while (!File.Exists(Path.Combine(data, "release-save"))) await Task.Delay(10);
                }
                if (File.Exists(Path.Combine(data, "fail-save"))) throw new IOException("fixture write failed");
            }
        };
    }

    static void SeedPhone(string data)
    {
        var attempts = Path.Combine(data, ".attempts-plan");
        Directory.CreateDirectory(attempts);
        var file = Path.Combine(attempts, "phone-settings.json");
        if (!File.Exists(file)) File.WriteAllText(file, """{"telegram":{"startCode":"pw-123456"}}""");
    }

    sealed class FixtureLead : Planwharf.Engine.OrchestratorLeadQuestions.ILeadModelAdapter
    {
        public ValueTask<Planwharf.Engine.OrchestratorLeadQuestions.LeadSpokenResponse> AskModelAsync(
            Planwharf.Engine.OrchestratorLeadQuestions.LeadAskInvocation invocation, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new Planwharf.Engine.OrchestratorLeadQuestions.LeadSpokenResponse(
                (invocation.AskKey ?? "").StartsWith("size:", StringComparison.Ordinal)
                    ? """{"verdict":"fits","why":"Isolated fixture fits one pull request.","areas":1,"files":1,"steps":1,"cases":0,"parts":[]}"""
                    : "Fixture reply.\n\nSuggested next goal: Build the fixture.",
                Ms: 1));
    }

    static JsonObject Discover(JsonObject provider)
    {
        var entries = new JsonArray();
        foreach (var model in (provider["models"] as JsonArray ?? []).OfType<JsonObject>())
            entries.Add(new JsonObject { ["cli"] = model["cli"]?.DeepClone(), ["label"] = model["label"]?.DeepClone() });
        entries.Add(new JsonObject { ["cli"] = "fixture-discovered", ["label"] = "Fixture discovered" });
        return new JsonObject { ["ok"] = true, ["models"] = entries };
    }

    public static JsonArray Quota() => JsonNode.Parse("""
        [{"id":"ChatGPT","label":"ChatGPT","readable":true,"exhausted":false,"leftPct":63,
          "resetAt":"2026-12-03T00:00:00.000Z","fiveHour":{"leftPct":63},"weekly":{"leftPct":81}},
         {"id":"Grok","label":"Grok","readable":false,"exhausted":false,"leftPct":null},
         {"id":"Gemini","label":"Gemini","readable":true,"exhausted":false,"leftPct":49},
         {"id":"Claude","label":"Claude","readable":true,"exhausted":false,"leftPct":57}]
        """)!.AsArray();

    public static async Task SeedStoppedWork(string data, string repo, string app, bool stopped = true)
    {
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(repo);
        var notebook = JsonNode.Parse(EngineComparisonTests.BuildNotebookJson(repo))!.AsObject();
        var item = notebook["projects"]![0]!.AsObject();
        var job = JsonNode.Parse("""
            {"id":"fixture-job","projectId":"alpha","title":"Build fixture","detail":"Implement the isolated fixture",
             "revision_id":1,"status":"running","kind":"implementation","executionVersion":2}
            """)!.AsObject();
        item["tasks"] = new JsonArray(job.DeepClone());
        File.WriteAllText(Path.Combine(data, "plan.json"), notebook.ToJsonString());
        await using var engine = CSharp(data, app);
        await engine.StartAsync("v9.9.9", TimeSpan.FromSeconds(60));
        await engine.WaitStartupAsync(true, true);
        await engine.Orchestrator.SetOrchestratorAsync("luna");
        await engine.Orchestrator.SnapshotAsync("alpha");
        var mega = engine.Orchestrator.Bridge.Propose(item, job,
            [new JsonObject { ["slice"] = "Build fixture", ["modelId"] = "luna" }]);
        if (stopped)
        {
            engine.Orchestrator.Bridge.Approve("alpha", mega["id"]!.GetValue<string>());
            engine.Orchestrator.Bridge.Stop(item, job, mega["id"]!.GetValue<string>());
        }
        engine.Orchestrator.Persist();
    }
}
