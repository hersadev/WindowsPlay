using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace WindowsPlay;

public sealed class LocalAppServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly string _webRoot;
    private readonly LandscapeService _landscapeService;
    private readonly CancellationTokenSource _cts = new();
    private Task? _acceptLoop;

    public int Port { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}/";

    public LocalAppServer(string webRoot, LandscapeService landscapeService)
    {
        _webRoot = Path.GetFullPath(webRoot);
        _landscapeService = landscapeService;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
    }

    public void Start()
    {
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient? client = null;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException)
            {
                client?.Dispose();
                break;
            }
            catch (ObjectDisposedException)
            {
                client?.Dispose();
                break;
            }
            catch
            {
                client?.Dispose();
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 10000;
                client.SendTimeout = 10000;
                using var stream = client.GetStream();
                var req = await ReadHttpRequestAsync(stream, ct);
                if (req is null)
                    return;

                var (method, rawTarget, body) = req.Value;
                var qIndex = rawTarget.IndexOf('?');
                var path = qIndex >= 0 ? rawTarget[..qIndex] : rawTarget;
                var query = qIndex >= 0 ? ParseQuery(rawTarget[(qIndex + 1)..]) : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
                {
                    await HandleApiAsync(stream, method, path, query, body, ct);
                }
                else
                {
                    await HandleStaticAsync(stream, path, ct);
                }
            }
            catch
            {
                // Ignore disconnected client sockets cleanly.
            }
        }
    }

    private async Task HandleApiAsync(
        NetworkStream stream,
        string method,
        string path,
        Dictionary<string, string> query,
        string body,
        CancellationToken ct)
    {
        if (method == "GET" && path.Equals("/api/catalog", StringComparison.OrdinalIgnoreCase))
        {
            var data = _landscapeService.GetCatalog();
            await SendJsonAsync(stream, 200, data, ct);
            return;
        }

        if (method == "GET" && path.Equals("/api/next", StringComparison.OrdinalIgnoreCase))
        {
            query.TryGetValue("category", out var category);
            query.TryGetValue("exclude", out var excludeRaw);
            query.TryGetValue("verify", out var verifyRaw);
            var exclude = string.IsNullOrWhiteSpace(excludeRaw)
                ? []
                : excludeRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var verify = !string.Equals(verifyRaw, "0", StringComparison.OrdinalIgnoreCase) &&
                         !string.Equals(verifyRaw, "false", StringComparison.OrdinalIgnoreCase);

            var data = await _landscapeService.GetNextRandomAsync(category ?? "all", exclude, verify, ct);
            await SendJsonAsync(stream, 200, data, ct);
            return;
        }

        if (method == "GET" && path.Equals("/api/discover", StringComparison.OrdinalIgnoreCase))
        {
            query.TryGetValue("category", out var category);
            query.TryGetValue("count", out var countRaw);
            var count = int.TryParse(countRaw, out var parsed) ? Math.Clamp(parsed, 1, 8) : 3;
            var data = await _landscapeService.DiscoverMoreAsync(category ?? "all", count, ct);
            await SendJsonAsync(stream, 200, data, ct);
            return;
        }

        if (method == "POST" && path.Equals("/api/report-dead", StringComparison.OrdinalIgnoreCase))
        {
            var req = TryDeserialize<ReportDeadRequest>(body);
            if (req is not null && !string.IsNullOrWhiteSpace(req.Id))
            {
                _landscapeService.ReportDead(req.Id, req.VideoId);
            }
            await SendJsonAsync(stream, 200, new { ok = true }, ct);
            return;
        }

        if (method == "POST" && path.Equals("/api/favorite", StringComparison.OrdinalIgnoreCase))
        {
            var req = TryDeserialize<FavoriteRequest>(body);
            if (req is null)
            {
                await SendJsonAsync(stream, 400, new { error = "Invalid payload" }, ct);
                return;
            }
            var result = _landscapeService.ToggleFavorite(req.Id, req.Item);
            await SendJsonAsync(stream, 200, result, ct);
            return;
        }

        await SendJsonAsync(stream, 404, new { error = "Not found" }, ct);
    }

    private async Task HandleStaticAsync(NetworkStream stream, string path, CancellationToken ct)
    {
        var relative = path == "/" ? "index.html" : path.TrimStart('/');
        relative = Uri.UnescapeDataString(relative).Replace('/', Path.DirectorySeparatorChar);
        var fullPath = Path.GetFullPath(Path.Combine(_webRoot, relative));

        if (!fullPath.StartsWith(_webRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
        {
            await SendBytesAsync(stream, 404, "Not Found", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not Found"), false, ct);
            return;
        }

        var bytes = await File.ReadAllBytesAsync(fullPath, ct);
        var contentType = GetMimeType(Path.GetExtension(fullPath));
        await SendBytesAsync(stream, 200, "OK", contentType, bytes, true, ct);
    }

    private static async Task<(string Method, string Target, string Body)?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[4096];
        int headerEnd = -1;

        while (headerEnd < 0 && ms.Length < 65536)
        {
            var read = await stream.ReadAsync(buffer, ct);
            if (read <= 0)
                return null;
            ms.Write(buffer, 0, read);
            headerEnd = FindHeaderEnd(ms.GetBuffer(), (int)ms.Length);
        }

        if (headerEnd < 0)
            return null;

        var rawBytes = ms.ToArray();
        var headerText = Encoding.ASCII.GetString(rawBytes, 0, headerEnd);
        var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
            return null;

        var parts = lines[0].Split(' ');
        if (parts.Length < 2)
            return null;

        var method = parts[0].ToUpperInvariant();
        var target = parts[1];

        int contentLength = 0;
        for (int i = 1; i < lines.Length; i++)
        {
            if (lines[i].StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
            {
                var val = lines[i]["Content-Length:".Length..].Trim();
                int.TryParse(val, out contentLength);
            }
        }

        var bodyStart = headerEnd + 4;
        var alreadyReadBody = rawBytes.Length - bodyStart;
        using var bodyMs = new MemoryStream();
        if (alreadyReadBody > 0)
        {
            bodyMs.Write(rawBytes, bodyStart, Math.Min(alreadyReadBody, contentLength > 0 ? contentLength : alreadyReadBody));
        }

        while (bodyMs.Length < contentLength)
        {
            var toRead = Math.Min(buffer.Length, contentLength - (int)bodyMs.Length);
            var read = await stream.ReadAsync(buffer.AsMemory(0, toRead), ct);
            if (read <= 0)
                break;
            bodyMs.Write(buffer, 0, read);
        }

        var body = bodyMs.Length > 0 ? Encoding.UTF8.GetString(bodyMs.ToArray()) : string.Empty;
        return (method, target, body);
    }

    private static int FindHeaderEnd(byte[] buffer, int length)
    {
        for (int i = 0; i <= length - 4; i++)
        {
            if (buffer[i] == '\r' && buffer[i + 1] == '\n' && buffer[i + 2] == '\r' && buffer[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    private static Dictionary<string, string> ParseQuery(string qs)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in qs.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            if (idx < 0)
            {
                dict[Uri.UnescapeDataString(pair)] = string.Empty;
            }
            else
            {
                var key = Uri.UnescapeDataString(pair[..idx].Replace('+', ' '));
                var value = Uri.UnescapeDataString(pair[(idx + 1)..].Replace('+', ' '));
                dict[key] = value;
            }
        }
        return dict;
    }

    private static T? TryDeserialize<T>(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json);
        }
        catch
        {
            return default;
        }
    }

    private static async Task SendJsonAsync<T>(NetworkStream stream, int statusCode, T payload, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(payload);
        var bytes = Encoding.UTF8.GetBytes(json);
        var reason = statusCode == 200 ? "OK" : statusCode == 400 ? "Bad Request" : "Not Found";
        await SendBytesAsync(stream, statusCode, reason, "application/json; charset=utf-8", bytes, false, ct);
    }

    private static async Task SendBytesAsync(
        NetworkStream stream,
        int statusCode,
        string reason,
        string contentType,
        byte[] body,
        bool allowReferrer,
        CancellationToken ct)
    {
        var headers = new StringBuilder();
        headers.Append($"HTTP/1.1 {statusCode} {reason}\r\n");
        headers.Append($"Content-Type: {contentType}\r\n");
        headers.Append($"Content-Length: {body.Length}\r\n");
        headers.Append("Cache-Control: no-store\r\n");
        if (allowReferrer)
        {
            headers.Append("Referrer-Policy: strict-origin-when-cross-origin\r\n");
        }
        headers.Append("Connection: close\r\n\r\n");

        var headerBytes = Encoding.ASCII.GetBytes(headers.ToString());
        await stream.WriteAsync(headerBytes, ct);
        if (body.Length > 0)
        {
            await stream.WriteAsync(body, ct);
        }
        await stream.FlushAsync(ct);
    }

    private static string GetMimeType(string ext) => ext.ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".js" => "application/javascript; charset=utf-8",
        ".json" => "application/json; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        ".ico" => "image/x-icon",
        _ => "application/octet-stream"
    };

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        _cts.Dispose();
    }
}
