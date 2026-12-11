using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

// Owner, 11 December 2026: the crew committed job 74a, yet the finished card showed no Push button.
// The card read the folder with a cached answer from before the commits and kept it.
public class FinishedWorkRepoTests
{
    [AvaloniaFact]
    public async Task A_finished_work_reads_the_folder_afresh_and_offers_its_new_commits()
    {
        using var server = new RepoServer();
        var window = new MainWindow("test") { Height = 1000, Width = 1200 };
        window.Show();
        try
        {
            window.Connect(new PlanwharfApi(server.Address));
            var until = DateTime.UtcNow.AddSeconds(8);
            while (DateTime.UtcNow < until && server.RepositoryQueries.IsEmpty) { window.UpdateLayout(); await Task.Delay(40); }
            Assert.NotEmpty(server.RepositoryQueries);
            Assert.All(server.RepositoryQueries, query => Assert.Contains("refresh=1", query, StringComparison.Ordinal));
            until = DateTime.UtcNow.AddSeconds(8);
            while (DateTime.UtcNow < until && !HasButton(window, "Push 2 commits to GitHub")) { window.UpdateLayout(); await Task.Delay(40); }
            Assert.True(HasButton(window, "Push 2 commits to GitHub"));
        }
        finally { window.Close(); }
    }

    [Fact]
    public void Without_a_github_comparison_the_commits_on_no_remote_count_for_push()
    {
        var local = JsonNode.Parse("""{ "local": { "git": true, "uncommitted": 0, "changes": [], "unpushed": 2 }, "remote": { "error": "No repository linked." }, "comparison": { "status": "unknown" } }""");
        Assert.Equal(2, WorkDetails.Repo(local).Ahead);
        var compared = JsonNode.Parse("""{ "local": { "git": true, "uncommitted": 0, "changes": [], "unpushed": 3 }, "comparison": { "ahead": 1 } }""");
        Assert.Equal(1, WorkDetails.Repo(compared).Ahead);
    }

    static bool HasButton(Window window, string text) =>
        window.GetVisualDescendants().OfType<Button>().Any(button => button.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == text));

    sealed class RepoServer : IDisposable
    {
        readonly HttpListener listener = new();
        readonly CancellationTokenSource stop = new();
        readonly string state;
        public ConcurrentQueue<string> RepositoryQueries { get; } = new();
        public string Address { get; }

        public RepoServer()
        {
            var finished = SampleState.Finished();
            finished["projects"]![0]!["folder"] = Path.Combine(Path.GetTempPath(), "weather");
            state = finished.ToJsonString();
            var tcp = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            tcp.Start();
            var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
            tcp.Stop();
            Address = "http://127.0.0.1:" + port;
            listener.Prefixes.Add(Address + "/");
            listener.Start();
            _ = Serve();
        }

        async Task Serve()
        {
            while (!stop.IsCancellationRequested)
            {
                HttpListenerContext context;
                try { context = await listener.GetContextAsync(); }
                catch { break; }
                _ = Answer(context);
            }
        }

        async Task Answer(HttpListenerContext context)
        {
            try
            {
                string json;
                if (context.Request.Url?.AbsolutePath == "/api/repository")
                {
                    RepositoryQueries.Enqueue(context.Request.Url.Query);
                    json = """{"ok":true,"repository":{"local":{"exists":true,"git":true,"branch":"planwharf/job","uncommitted":0,"changes":[]},"comparison":{"ahead":2}}}""";
                }
                else json = state;
                var bytes = Encoding.UTF8.GetBytes(json);
                context.Response.StatusCode = 200;
                context.Response.ContentType = "application/json";
                context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
            catch { try { context.Response.Abort(); } catch { } }
        }

        public void Dispose()
        {
            stop.Cancel();
            listener.Stop();
            listener.Close();
        }
    }
}
