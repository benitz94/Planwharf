using System.Net;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Planwharf.Native.Core;
using Xunit;

namespace Planwharf.Native.Tests;

public class RefusedMessageTests
{
    const string Reason = "Message names a different project from the selected recipient. Select the intended project before sending.";

    // Owner, 20 December 2026: a message naming another project was refused and simply vanished from the box.
    [AvaloniaFact]
    public async Task A_refused_message_stays_in_the_box_and_says_why()
    {
        using var server = new RefusingServer(SampleState.Working().ToJsonString());
        var window = new MainWindow("test") { Height = 900 };
        window.Show();
        try
        {
            window.Connect(new PlanwharfApi(server.Address));
            window.Show(SampleState.Working());
            var box = window.GetVisualDescendants().OfType<TextBox>().First(item => item.Watermark == "Write to the lead…");
            box.Focus();
            window.KeyTextInput("The card still shows the old failure.");
            window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Enter, Avalonia.Input.RawInputModifiers.None);
            var until = DateTime.UtcNow.AddSeconds(5);
            bool Shown() => window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == Reason);
            while ((!server.Asked || !Shown()) && DateTime.UtcNow < until) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); await Task.Delay(30); }
            Assert.True(server.Asked);
            Assert.Equal("The card still shows the old failure.", box.Text);
            Assert.True(Shown());
        }
        finally { window.Close(); }
    }

    sealed class RefusingServer : IDisposable
    {
        readonly HttpListener listener = new();
        readonly string snapshot;
        volatile bool asked;

        public RefusingServer(string snapshot)
        {
            this.snapshot = snapshot;
            var tcp = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            tcp.Start();
            var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
            tcp.Stop();
            Address = "http://127.0.0.1:" + port;
            listener.Prefixes.Add(Address + "/");
            listener.Start();
            _ = Serve();
        }

        public string Address { get; }
        public bool Asked => asked;

        async Task Serve()
        {
            while (listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await listener.GetContextAsync(); }
                catch { break; }
                var refuse = context.Request.HttpMethod == "POST" && context.Request.Url!.AbsolutePath == "/api/orchestrator/ask";
                if (refuse) asked = true;
                var json = refuse ? "{\"ok\":false,\"error\":\"" + Reason + "\"}" : snapshot;
                var bytes = Encoding.UTF8.GetBytes(json);
                context.Response.StatusCode = refuse ? 400 : 200;
                context.Response.ContentType = "application/json";
                context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
        }

        public void Dispose() { listener.Stop(); listener.Close(); }
    }
}
