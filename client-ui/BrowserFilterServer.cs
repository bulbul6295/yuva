using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Yuva;

internal sealed class BrowserFilterServer : IDisposable
{
    private static readonly byte[] BlockPage = Encoding.UTF8.GetBytes("""
        <!doctype html><html lang="tr"><meta charset="utf-8"><title>Yuva site filtresi</title>
        <h1>Bu site engellendi.</h1><p>Bu Windows hesabında Yuva site filtresi açık.</p></html>
        """);
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task listening;
    private readonly string path = $"/yuva-filter/{Guid.NewGuid():N}/";
    private byte[] script = [];
    private int version;
    private int requests;

    public BrowserFilterServer()
    {
        listener.Start(16);
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listening = ListenAsync(lifetime.Token);
    }

    public int Port { get; }
    public bool IsRunning => !listening.IsCompleted;
    public string UrlPrefix => $"http://127.0.0.1:{Port}{path}";

    public string Publish(string[] blocked, string[] allowed)
    {
        Volatile.Write(ref script, Encoding.UTF8.GetBytes(CreateScript(blocked, allowed, Port)));
        return $"{UrlPrefix}{++version}.pac";
    }

    internal static string CreateScript(string[] blocked, string[] allowed, int port) => $$"""
        function FindProxyForURL(url, host) {
          host = host.toLowerCase().replace(/\.$/, "");
          var allowed = {{JsonSerializer.Serialize(allowed)}};
          for (var i = 0; i < allowed.length; i++) {
            if (host === allowed[i]) return "DIRECT";
          }
          var blocked = {{JsonSerializer.Serialize(blocked)}};
          for (var i = 0; i < blocked.length; i++) {
            var domain = blocked[i];
            if (host === domain || host.slice(-(domain.length + 1)) === "." + domain) {
              return "PROXY 127.0.0.1:{{port}}";
            }
          }
          return "DIRECT";
        }
        """;

    private async Task ListenAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var connection = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                if (Interlocked.Increment(ref requests) <= 16)
                    _ = RespondAsync(connection, ct);
                else
                {
                    connection.Dispose();
                    Interlocked.Decrement(ref requests);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
    }

    private async Task RespondAsync(TcpClient connection, CancellationToken ct)
    {
        using (connection)
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            deadline.CancelAfter(TimeSpan.FromSeconds(3));
            var token = deadline.Token;
            try
            {
                var stream = connection.GetStream();
                var buffer = new byte[16 * 1024];
                var length = 0;
                while (length < buffer.Length)
                {
                    var count = await stream.ReadAsync(buffer.AsMemory(length), token).ConfigureAwait(false);
                    if (count == 0)
                        return;
                    length += count;
                    if (buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8) < 0)
                        continue;

                    var lineEnd = buffer.AsSpan(0, length).IndexOf("\r\n"u8);
                    var line = Encoding.ASCII.GetString(buffer, 0, lineEnd);
                    var targetEnd = line.Length > 4 ? line.IndexOf(' ', 4) : -1;
                    var currentScript = Volatile.Read(ref script);
                    if (line.StartsWith("GET " + path, StringComparison.Ordinal) && targetEnd > 4 + path.Length &&
                        line.AsSpan(4, targetEnd - 4).EndsWith(".pac", StringComparison.Ordinal) && currentScript.Length > 0)
                    {
                        await WriteAsync(stream, "200 OK", "application/x-ns-proxy-autoconfig", currentScript, token).ConfigureAwait(false);
                    }
                    else if (line.StartsWith("CONNECT ", StringComparison.Ordinal))
                    {
                        await WriteAsync(stream, "403 Forbidden", "text/plain", [], token).ConfigureAwait(false);
                    }
                    else
                    {
                        await WriteAsync(stream, "403 Forbidden", "text/html; charset=utf-8", BlockPage, token).ConfigureAwait(false);
                    }
                    return;
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
            finally { Interlocked.Decrement(ref requests); }
        }
    }

    private static async Task WriteAsync(NetworkStream stream, string status, string type, byte[] body, CancellationToken ct)
    {
        var headers = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(headers, ct).ConfigureAwait(false);
        if (body.Length != 0)
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        lifetime.Cancel();
        listener.Stop();
        lifetime.Dispose();
    }
}
