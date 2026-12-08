using System.Net.WebSockets;
using System.Text.Json;

namespace RacingTrader.Web.Services;

internal static class SportingLifeFullBrowser
{
    private const string Label = "SPORTING LIFE - GREYHOUND FULL RESULT";
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static string? _pageId;
    private static DateTime _lastNavigationUtc;

    public static async Task<string?> ReadAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var requested) || requested.Scheme != "https" ||
            requested.Host != "www.sportinglife.com" || !requested.AbsolutePath.StartsWith("/greyhounds/racecards/", StringComparison.Ordinal) ||
            !requested.AbsolutePath.Contains("/racecard/", StringComparison.Ordinal)) return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        var held = false;
        try
        {
            await Gate.WaitAsync(deadline.Token); held = true;
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            using var pages = JsonDocument.Parse(await http.GetStringAsync("http://127.0.0.1:5098/json/list", deadline.Token));
            var page = pages.RootElement.EnumerateArray().FirstOrDefault(item =>
                item.TryGetProperty("type", out var type) && type.GetString() == "page" &&
                (item.GetProperty("id").GetString() == _pageId ||
                 item.TryGetProperty("title", out var title) && title.GetString() == Label));
            if (page.ValueKind == JsonValueKind.Undefined)
            {
                using var version = JsonDocument.Parse(await http.GetStringAsync("http://127.0.0.1:5098/json/version", deadline.Token));
                using var root = new ClientWebSocket();
                await root.ConnectAsync(new Uri(version.RootElement.GetProperty("webSocketDebuggerUrl").GetString()!), deadline.Token);
                using var created = await SportingLifeFastBrowser.CommandAsync(root, 1, "Target.createTarget", new { url, background = true }, deadline.Token);
                _pageId = created.RootElement.GetProperty("result").GetProperty("targetId").GetString();
                _lastNavigationUtc = DateTime.UtcNow;
                return null;
            }
            _pageId = page.GetProperty("id").GetString();
            using var socket = new ClientWebSocket();
            await socket.ConnectAsync(new Uri(page.GetProperty("webSocketDebuggerUrl").GetString()!), deadline.Token);
            var sequence = 1;
            if (page.GetProperty("url").GetString() != url || DateTime.UtcNow - _lastNavigationUtc > TimeSpan.FromSeconds(30))
            {
                using var navigation = await SportingLifeFastBrowser.CommandAsync(socket, sequence++, "Page.navigate", new { url }, deadline.Token);
                _lastNavigationUtc = DateTime.UtcNow;
            }
            while (!deadline.IsCancellationRequested)
            {
                using var response = await SportingLifeFastBrowser.CommandAsync(socket, sequence++, "Runtime.evaluate", new {
                    expression = "(()=>{document.title='" + Label + "';return location.href===" + JsonSerializer.Serialize(url) +
                        "&&document.readyState==='complete'&&document.querySelector('script#__NEXT_DATA__')?document.documentElement.outerHTML:null})()",
                    returnByValue = true }, deadline.Token);
                if (response.RootElement.TryGetProperty("result", out var outer) && outer.TryGetProperty("result", out var inner) &&
                    inner.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String) return value.GetString();
                await Task.Delay(500, deadline.Token);
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested) { }
        finally { if (held) Gate.Release(); }
        return null;
    }
}
