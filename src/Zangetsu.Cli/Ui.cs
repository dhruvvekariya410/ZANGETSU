using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Zangetsu.Core;
using Zangetsu.Core.Wire;

/// <summary>
/// Loopback-only local web cockpit for Linux / Zorin OS (and headless debugging).
/// Binds strictly to 127.0.0.1 with an ephemeral per-launch token, strict Host/Origin checks,
/// and an explicit IPC method allowlist. Secrets go straight to ZangetsuCore's OS-protected store
/// and are never logged or returned.
/// </summary>
static class UiServer
{
    static readonly HashSet<string> AllowedMethods = new(StringComparer.Ordinal)
    {
        "status", "ask", "brief", "listen", "stop", "resume", "halt.toggle", "dismissed",
        "approve", "decline", "sharingan", "guide",
        "history", "events", "memory", "memory.correct", "memory.forget",
        "settings", "settings.set",
        "ai", "ai.models", "ai.try",
        "secret.set",
        "connectors", "connectors.sync",
        "google.signin", "google.signout",
        "phone.pair", "phone.unpair",
        "grants", "grants.set", "capabilities", "usage",
        "workflows", "workflows.forget",
        "chats", "chats.forget",
        "audio", "quit",
    };

    static readonly Dictionary<string, string> MediaTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp",
        [".gif"] = "image/gif",
    };

    static readonly ConcurrentDictionary<Guid, StreamWriter> SseClients = new();
    static volatile string? LastSceneJson;
    static volatile string? LastGuideAtJson;
    static volatile int LastHalted = -1;

    public static async Task<int> Serve(string[] args)
    {
        var port = 3737;
        var openBrowser = false;
        var autoCore = true;
        foreach (var a in args)
        {
            if (a.StartsWith("port=", StringComparison.OrdinalIgnoreCase) && int.TryParse(a[5..], out var p) && p is >= 1024 and <= 65535) port = p;
            else if (a is "--open" or "-o") openBrowser = true;
            else if (a == "--no-core") autoCore = false;
        }

        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var html = LoadIndexHtml().Replace("__ZANGETSU_UI_TOKEN__", token, StringComparison.Ordinal);
        var htmlBytes = Encoding.UTF8.GetBytes(html);

        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };

        // Start ZangetsuCore alongside the UI if it lives in the same folder and isn't already running.
        using var pipe = new PipeClient();
        var connected = await TryConnect(pipe, 800);
        if (!connected && autoCore)
        {
            var coreExe = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "ZangetsuCore.exe" : "ZangetsuCore");
            if (File.Exists(coreExe))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(coreExe) { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
                    for (var i = 0; i < 20 && !connected; i++)
                    {
                        await Task.Delay(250, stop.Token);
                        connected = await TryConnect(pipe, 600);
                    }
                }
                catch (Exception e) { Console.Error.WriteLine($"Could not start ZANGETSU core automatically: {e.Message}"); }
            }
        }

        pipe.Event += (name, data) =>
        {
            var el = data.ValueKind == JsonValueKind.Undefined ? Json.Element(new { }) : data;
            if (name == "scene") { LastSceneJson = el.GetRawText(); LastGuideAtJson = null; }
            else if (name == "guide.at") LastGuideAtJson = el.GetRawText();
            else if (name == "guide.rest") LastGuideAtJson = null;
            else if (name == "halted" && el.Bool("halted") is { } h) LastHalted = h ? 1 : 0;
            BroadcastSse(name, el);
        };
        pipe.Connected += ok => BroadcastSse("core.link", Json.Element(new { connected = ok }));
        _ = Task.Run(() => pipe.Stay());

        using var listener = new HttpListener();
        var prefix = $"http://127.0.0.1:{port}/";
        listener.Prefixes.Add(prefix);
        try { listener.Start(); }
        catch (HttpListenerException e)
        {
            Console.Error.WriteLine($"Cannot listen on {prefix}: {e.Message}");
            Console.Error.WriteLine("Try another port, e.g. zangetsu-cli ui port=3738");
            return 1;
        }

        Console.WriteLine($"ZANGETSU Cockpit running at {prefix}");
        Console.WriteLine($"Core link: {(pipe.IsConnected ? "connected" : "waiting for ZangetsuCore")} (pipe: {Peer.Name})");
        Console.WriteLine("Bound strictly to 127.0.0.1. Press Ctrl+C to stop.");

        if (openBrowser) TryOpenBrowser(prefix);

        _ = Task.Run(() =>
        {
            stop.Token.WaitHandle.WaitOne();
            try { listener.Stop(); } catch (ObjectDisposedException) { }
        });

        try
        {
            while (!stop.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync(); }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { break; }
                _ = Task.Run(() => Handle(ctx, port, token, htmlBytes, pipe, stop.Token));
            }
        }
        finally
        {
            foreach (var w in SseClients.Values) { try { w.Dispose(); } catch (Exception) { } }
            SseClients.Clear();
        }
        return 0;
    }

    static async Task<bool> TryConnect(PipeClient pipe, int ms)
    {
        try { await pipe.Connect(ms); return true; }
        catch (Exception e) when (e is TimeoutException or IOException) { return false; }
    }

    static string LoadIndexHtml()
    {
        var asm = Assembly.GetExecutingAssembly();
        var resName = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("ui.index.html", StringComparison.OrdinalIgnoreCase) || n.EndsWith("index.html", StringComparison.OrdinalIgnoreCase));
        if (resName != null)
        {
            using var s = asm.GetManifestResourceStream(resName)!;
            using var r = new StreamReader(s, Encoding.UTF8);
            return r.ReadToEnd();
        }
        var disk = Path.Combine(AppContext.BaseDirectory, "ui", "index.html");
        if (File.Exists(disk)) return File.ReadAllText(disk, Encoding.UTF8);
        throw new FileNotFoundException("Embedded UI asset ui/index.html was not found.");
    }

    static bool ValidHost(HttpListenerRequest req, int port)
    {
        var host = req.Headers["Host"] ?? "";
        return host.Equals($"127.0.0.1:{port}", StringComparison.OrdinalIgnoreCase)
            || host.Equals($"localhost:{port}", StringComparison.OrdinalIgnoreCase);
    }

    static bool ValidOrigin(HttpListenerRequest req, int port)
    {
        var origin = req.Headers["Origin"];
        if (string.IsNullOrEmpty(origin)) return true; // non-browser local clients still must pass token check
        return origin.Equals($"http://127.0.0.1:{port}", StringComparison.OrdinalIgnoreCase)
            || origin.Equals($"http://localhost:{port}", StringComparison.OrdinalIgnoreCase);
    }

    static bool TokenMatches(string? supplied, string expected)
    {
        if (string.IsNullOrEmpty(supplied)) return false;
        var a = Encoding.UTF8.GetBytes(supplied);
        var b = Encoding.UTF8.GetBytes(expected);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    static void AddSecurityHeaders(HttpListenerResponse res)
    {
        res.Headers["X-Content-Type-Options"] = "nosniff";
        res.Headers["X-Frame-Options"] = "DENY";
        res.Headers["Referrer-Policy"] = "no-referrer";
        res.Headers["Cache-Control"] = "no-store";
        res.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; font-src 'self'; frame-ancestors 'none'";
    }

    static async Task Handle(HttpListenerContext ctx, int port, string token, byte[] htmlBytes, PipeClient pipe, CancellationToken stop)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        try
        {
            if (!ValidHost(req, port) || !ValidOrigin(req, port))
            {
                await WriteJson(res, 403, new { error = "Forbidden host or origin." });
                return;
            }

            var path = req.Url?.AbsolutePath ?? "/";
            if (req.HttpMethod == "GET" && (path == "/" || path == "/index.html" || path == "/viz" || path == "/viz/"))
            {
                AddSecurityHeaders(res);
                res.StatusCode = 200;
                res.ContentType = "text/html; charset=utf-8";
                res.ContentLength64 = htmlBytes.Length;
                await res.OutputStream.WriteAsync(htmlBytes, stop);
                res.Close();
                return;
            }

            if (req.HttpMethod == "GET" && path == "/api/events")
            {
                if (!TokenMatches(req.QueryString["token"], token))
                {
                    await WriteJson(res, 403, new { error = "Invalid session token." });
                    return;
                }
                await ServeSse(res, pipe, stop);
                return;
            }

            if (req.HttpMethod == "GET" && path == "/api/ping")
            {
                if (!TokenMatches(req.Headers["X-Zangetsu-Token"], token))
                {
                    await WriteJson(res, 403, new { error = "Invalid session token." });
                    return;
                }
                await WriteJson(res, 200, new { ok = true, coreConnected = pipe.IsConnected, pipe = Peer.Name });
                return;
            }

            if (req.HttpMethod == "GET" && path == "/api/scene")
            {
                if (!TokenMatches(req.Headers["X-Zangetsu-Token"], token))
                {
                    await WriteJson(res, 403, new { error = "Invalid session token." });
                    return;
                }
                var sceneRaw = LastSceneJson;
                var guideAtRaw = LastGuideAtJson;
                var sceneObj = sceneRaw != null ? Json.Read<JsonElement>(sceneRaw) : (JsonElement?)null;
                var guideAtObj = guideAtRaw != null ? Json.Read<JsonElement>(guideAtRaw) : (JsonElement?)null;
                await WriteJson(res, 200, new { ok = true, scene = sceneObj, guideAt = guideAtObj });
                return;
            }

            if (req.HttpMethod == "GET" && path == "/api/media")
            {
                if (!TokenMatches(req.QueryString["token"], token))
                {
                    await WriteJson(res, 403, new { error = "Invalid session token." });
                    return;
                }
                await ServeMedia(req, res, stop);
                return;
            }

            if (req.HttpMethod == "POST" && path == "/api/call")
            {
                if (!TokenMatches(req.Headers["X-Zangetsu-Token"], token))
                {
                    await WriteJson(res, 403, new { error = "Invalid session token." });
                    return;
                }
                if (req.ContentLength64 > 262_144)
                {
                    await WriteJson(res, 413, new { error = "Request too large." });
                    return;
                }
                using var reader = new StreamReader(req.InputStream, Encoding.UTF8);
                var body = await reader.ReadToEndAsync(stop);
                JsonElement payload;
                try { payload = Json.Read<JsonElement>(body); }
                catch (JsonException) { await WriteJson(res, 400, new { error = "Invalid JSON." }); return; }

                var method = payload.Str("method");
                if (string.IsNullOrEmpty(method) || !AllowedMethods.Contains(method))
                {
                    await WriteJson(res, 403, new { error = $"Method '{method}' is not exposed to the UI." });
                    return;
                }
                if (!pipe.IsConnected)
                {
                    await WriteJson(res, 503, new { error = "ZANGETSU's core isn't connected yet." });
                    return;
                }
                var args = payload.TryGetProperty("args", out var a) ? a : Json.Element(new { });
                var timeout = method == "google.signin" ? 320_000 : method is "ask" or "ai.try" or "ai.models" or "connectors.sync" ? 180_000 : 30_000;
                try
                {
                    var result = await pipe.Call(method, args, timeout);
                    await WriteJson(res, 200, new { ok = true, result });
                }
                catch (Exception e) when (e is InvalidOperationException or IOException or TimeoutException or KeyNotFoundException)
                {
                    await WriteJson(res, 400, new { ok = false, error = e.Message });
                }
                return;
            }

            await WriteJson(res, 404, new { error = "Not found." });
        }
        catch (Exception) when (stop.IsCancellationRequested) { }
        catch (Exception e)
        {
            try { await WriteJson(res, 500, new { error = e.Message }); } catch (Exception) { }
        }
    }

    static async Task ServeMedia(HttpListenerRequest req, HttpListenerResponse res, CancellationToken stop)
    {
        var raw = req.QueryString["path"];
        if (string.IsNullOrWhiteSpace(raw) || raw.Contains('\0'))
        {
            await WriteJson(res, 400, new { error = "Missing media path." });
            return;
        }
        var mediaRoot = Path.GetFullPath(Paths.In("media")) + Path.DirectorySeparatorChar;
        string full;
        try { full = Path.GetFullPath(raw); }
        catch (Exception) { await WriteJson(res, 400, new { error = "Invalid media path." }); return; }

        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!full.StartsWith(mediaRoot, cmp))
        {
            await WriteJson(res, 403, new { error = "Media path outside allowed cache." });
            return;
        }
        var ext = Path.GetExtension(full);
        if (!MediaTypes.TryGetValue(ext, out var mime))
        {
            await WriteJson(res, 403, new { error = "Unsupported media type." });
            return;
        }
        if (!File.Exists(full))
        {
            await WriteJson(res, 404, new { error = "Media file not found." });
            return;
        }
        try
        {
            var resolved = File.ResolveLinkTarget(full, true)?.FullName ?? full;
            if (!resolved.StartsWith(mediaRoot, cmp))
            {
                await WriteJson(res, 403, new { error = "Media symlink outside allowed cache." });
                return;
            }
            var bytes = await File.ReadAllBytesAsync(resolved, stop);
            AddSecurityHeaders(res);
            res.StatusCode = 200;
            res.ContentType = mime;
            res.ContentLength64 = bytes.Length;
            await res.OutputStream.WriteAsync(bytes, stop);
            res.Close();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await WriteJson(res, 404, new { error = "Media unavailable." });
        }
    }

    static async Task ServeSse(HttpListenerResponse res, PipeClient pipe, CancellationToken stop)
    {
        AddSecurityHeaders(res);
        res.StatusCode = 200;
        res.ContentType = "text/event-stream; charset=utf-8";
        res.SendChunked = true;
        var writer = new StreamWriter(res.OutputStream, new UTF8Encoding(false)) { AutoFlush = true };
        var id = Guid.NewGuid();
        SseClients[id] = writer;
        try
        {
            await writer.WriteAsync($"event: core.link\ndata: {Json.Write(new { connected = pipe.IsConnected })}\n\n");
            if (LastHalted is >= 0) await writer.WriteAsync($"event: halted\ndata: {Json.Write(new { halted = LastHalted == 1 })}\n\n");
            if (LastSceneJson is { } sc) await writer.WriteAsync($"event: scene\ndata: {sc}\n\n");
            if (LastGuideAtJson is { } ga) await writer.WriteAsync($"event: guide.at\ndata: {ga}\n\n");
            while (!stop.IsCancellationRequested)
            {
                await Task.Delay(15_000, stop);
                await writer.WriteAsync(": ping\n\n");
            }
        }
        catch (Exception) { }
        finally
        {
            SseClients.TryRemove(id, out _);
            try { writer.Dispose(); } catch (Exception) { }
            try { res.Close(); } catch (Exception) { }
        }
    }

    static void BroadcastSse(string name, JsonElement data)
    {
        if (SseClients.IsEmpty) return;
        var frame = $"event: {name}\ndata: {data.GetRawText()}\n\n";
        foreach (var (id, w) in SseClients)
        {
            try { lock (w) { w.Write(frame); } }
            catch (Exception) { SseClients.TryRemove(id, out _); try { w.Dispose(); } catch (Exception) { } }
        }
    }

    static async Task WriteJson(HttpListenerResponse res, int status, object value)
    {
        AddSecurityHeaders(res);
        var bytes = Encoding.UTF8.GetBytes(Json.Write(value));
        res.StatusCode = status;
        res.ContentType = "application/json; charset=utf-8";
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes);
        res.Close();
    }

    static void TryOpenBrowser(string url)
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                var psi = new ProcessStartInfo("xdg-open") { UseShellExecute = false, RedirectStandardError = true };
                psi.ArgumentList.Add(url);
                Process.Start(psi)?.Dispose();
            }
            else if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception) { }
    }
}
