using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace RacingTrader.Web.Services;

// Reuse a separate background tab in the existing Chrome process. Never
// navigate, reload or close either bookmaker's OFF page/browser.
internal static class SportingLifeFastBrowser
{
    private const string Url = "https://www.sportinglife.com/greyhounds/fast-results";
    private static DateTime _lastReloadUtc = DateTime.UtcNow;

    public static async Task<string?> ReadAsync(CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            using var pages = JsonDocument.Parse(await http.GetStringAsync("http://127.0.0.1:5098/json/list", deadline.Token));
            var page = pages.RootElement.EnumerateArray().FirstOrDefault(item =>
                item.TryGetProperty("type", out var type) && type.GetString() == "page" &&
                item.TryGetProperty("url", out var url) && url.GetString()?.TrimEnd('/') == Url);
            if (page.ValueKind == JsonValueKind.Undefined)
            {
                using var version = JsonDocument.Parse(await http.GetStringAsync("http://127.0.0.1:5098/json/version", deadline.Token));
                using var browser = new ClientWebSocket();
                await browser.ConnectAsync(new Uri(version.RootElement.GetProperty("webSocketDebuggerUrl").GetString()!), deadline.Token);
                using var created = await CommandAsync(browser, 1, "Target.createTarget", new { url = Url, background = true }, deadline.Token);
                _lastReloadUtc = DateTime.UtcNow;
                return null;
            }
            using var socket = new ClientWebSocket();
            await socket.ConnectAsync(new Uri(page.GetProperty("webSocketDebuggerUrl").GetString()!), deadline.Token);
            using var response = await CommandAsync(socket, 1, "Runtime.evaluate", new {
                expression = "document.body?.innerText.toUpperCase().includes('FAST RESULTS') ? document.documentElement.outerHTML : null",
                returnByValue = true }, deadline.Token);
            string? html = null;
            if (response.RootElement.TryGetProperty("result", out var result) && result.TryGetProperty("result", out var value) &&
                value.TryGetProperty("value", out var text) && text.ValueKind == JsonValueKind.String) html = text.GetString();
            if (DateTime.UtcNow - _lastReloadUtc > TimeSpan.FromMinutes(1))
            {
                _lastReloadUtc = DateTime.UtcNow;
                using var reload = await CommandAsync(socket, 2, "Page.reload", new { }, deadline.Token);
            }
            return html;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return null; }
    }

    internal static async Task<JsonDocument> CommandAsync(ClientWebSocket socket, int id, string method, object parameters, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { id, method, @params = parameters }));
        await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);
        var buffer = new byte[65536];
        while (true)
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult chunk;
            do
            {
                chunk = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                if (chunk.MessageType == WebSocketMessageType.Close) throw new IOException("Sporting Life capture connection closed.");
                message.Write(buffer, 0, chunk.Count);
                if (message.Length > 4 * 1024 * 1024) throw new IOException("Sporting Life capture exceeded its size limit.");
            } while (!chunk.EndOfMessage);
            var json = JsonDocument.Parse(message.ToArray());
            if (json.RootElement.TryGetProperty("id", out var responseId) && responseId.GetInt32() == id) return json;
            json.Dispose();
        }
    }
}
