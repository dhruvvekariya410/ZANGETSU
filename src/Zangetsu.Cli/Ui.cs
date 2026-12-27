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
        "screen.info", "screen.ocr", "pointer.test",
        "shortcuts.info", "shortcuts.apply", "shortcuts.test",
        "own.register", "audio", "quit",
    };

    static readonly Dictionary<string, string> MediaTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp",
        [".gif"] = "image/gif",
    };

    static readonly Dictionary<string, string[]> SoundCandidates = new(StringComparer.OrdinalIgnoreCase)
    {
        ["shikai"] = ["zangetsu.mp3", "shikai.mp3", "zangetsu.wav", "shikai.wav"],
        ["bankai"] = ["ichigo-bankai.mp3", "bankai.mp3", "ichigo-bankai.wav", "bankai.wav"],
    };

    static readonly string[] SwordSlots = ["sealed", "shikai", "bankai"];
    static readonly string[] SwordExts = [".glb", ".webm", ".webp", ".png", ".gif"];
    static readonly Dictionary<string, (string LogicalName, string ContentType)> VendorAssets = new(StringComparer.Ordinal)
    {
        ["three.core.js"] = ("ui.vendor.three.core.js", "application/javascript; charset=utf-8"),
        ["three.module.js"] = ("ui.vendor.three.module.js", "application/javascript; charset=utf-8"),
        ["GLTFLoader.js"] = ("ui.vendor.GLTFLoader.js", "application/javascript; charset=utf-8"),
        ["BufferGeometryUtils.js"] = ("ui.vendor.BufferGeometryUtils.js", "application/javascript; charset=utf-8"),
        ["SkeletonUtils.js"] = ("ui.vendor.SkeletonUtils.js", "application/javascript; charset=utf-8"),
        ["THREE.LICENSE"] = ("ui.vendor.THREE.LICENSE", "text/plain; charset=utf-8"),
    };

    static readonly ConcurrentDictionary<Guid, StreamWriter> SseClients = new();
    static volatile string? LastSceneJson;
    static volatile string? LastGuideAtJson;
    static volatile int LastHalted = -1;
    static volatile bool HadSseClient;
    static long SseEmptySinceTicks;

    public static async Task<int> Serve(string[] args)
    {
        var port = 3737;
        var openBrowser = false;
        var autoCore = true;
        var forceStandby = false;
        foreach (var a in args)
        {
            if (a.StartsWith("port=", StringComparison.OrdinalIgnoreCase) && int.TryParse(a[5..], out var p) && p is >= 1024 and <= 65535) port = p;
            else if (a is "--open" or "-o") openBrowser = true;
            else if (a == "--no-core") autoCore = false;
            else if (a == "--standby") forceStandby = true;
        }

        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var html = LoadIndexHtml().Replace("__ZANGETSU_UI_TOKEN__", token, StringComparison.Ordinal);
        var htmlBytes = Encoding.UTF8.GetBytes(html);

        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };

        // Start ZangetsuCore alongside the UI if it lives in the same folder and isn't already running.
        using var pipe = new PipeClient();
        Process? coreProc = null;
        var connected = await TryConnect(pipe, 800);
        if (!connected && autoCore)
        {
            var coreExe = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "ZangetsuCore.exe" : "ZangetsuCore");
            if (File.Exists(coreExe))
            {
                try
                {
                    coreProc = Process.Start(new ProcessStartInfo(coreExe) { UseShellExecute = false, CreateNoWindow = true });
                    for (var i = 0; i < 20 && !connected; i++)
                    {
                        await Task.Delay(250, stop.Token);
                        connected = await TryConnect(pipe, 600);
                    }
                }
                catch (Exception e) { Console.Error.WriteLine($"Could not start ZANGETSU core automatically: {e.Message}"); }
            }
        }
        if (connected)
        {
            try
            {
                var st = await pipe.Call("status", new { }, 2000);
                LastHalted = st.Bool("halted") == true ? 1 : 0;
            }
            catch (Exception) { }
        }
        // Mode stays strictly owned by ZangetsuCore; never reset mode on UI/SSE reconnect.
        _ = forceStandby;
        HadSseClient = false;
        Interlocked.Exchange(ref SseEmptySinceTicks, 0);
        var autoQuitTriggered = false;

        pipe.Event += (name, data) =>
        {
            var el = data.ValueKind == JsonValueKind.Undefined ? Json.Element(new { }) : data;
            if (name == "scene") { LastSceneJson = el.GetRawText(); LastGuideAtJson = null; }
            else if (name == "guide.at") LastGuideAtJson = el.GetRawText();
            else if (name == "guide.rest") LastGuideAtJson = null;
            else if (name == "halted" && el.Bool("halted") is { } h) LastHalted = h ? 1 : 0;
            BroadcastSse(name, el);
            if (name == "quit") _ = Task.Delay(300).ContinueWith(_ => { try { stop.Cancel(); } catch (ObjectDisposedException) { } });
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

        // If the cockpit window closes (native GTK, WebView2, or --app browser fallback) and no SSE client reconnects within 3.5s,
        // stop ZangetsuCore and exit unless ui.keepBackground is explicitly enabled.
        _ = Task.Run(async () =>
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    await Task.Delay(500, stop.Token);
                    if (!HadSseClient || !SseClients.IsEmpty) continue;
                    var emptySince = Interlocked.Read(ref SseEmptySinceTicks);
                    if (emptySince == 0 || Environment.TickCount64 - emptySince < 3500) continue;
                    if (Environment.GetEnvironmentVariable("ZANGETSU_KEEP_BACKGROUND") == "1")
                    {
                        Interlocked.Exchange(ref SseEmptySinceTicks, 0);
                        HadSseClient = false;
                        continue;
                    }
                    var keepBg = false;
                    if (pipe.IsConnected)
                    {
                        try
                        {
                            var settings = await pipe.Call("settings", new { }, 1500);
                            keepBg = string.Equals(settings.Str("ui.keepBackground"), "true", StringComparison.OrdinalIgnoreCase);
                        }
                        catch (Exception) { }
                    }
                    if (keepBg)
                    {
                        Interlocked.Exchange(ref SseEmptySinceTicks, 0);
                        HadSseClient = false;
                        continue;
                    }
                    // Double-check nobody reconnected during settings query.
                    if (!SseClients.IsEmpty) continue;
                    autoQuitTriggered = true;
                    if (pipe.IsConnected)
                    {
                        try { await pipe.Call("quit", new { reason = "ui_closed" }, 2000); } catch (Exception) { }
                    }
                    stop.Cancel();
                    break;
                }
            }
            catch (OperationCanceledException) { }
        });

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
            if (autoQuitTriggered && coreProc != null)
            {
                try
                {
                    if (!coreProc.HasExited && !coreProc.WaitForExit(1500))
                        coreProc.Kill(true);
                }
                catch (Exception) { }
            }
            coreProc?.Dispose();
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
        res.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; media-src 'self' blob:; connect-src 'self' blob:; font-src 'self'; frame-ancestors 'none'";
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
            if (req.HttpMethod == "GET" && (path == "/favicon.ico" || path == "/favicon.png"))
            {
                var iconPath = FindAppIcon();
                if (iconPath != null)
                {
                    var ib = await File.ReadAllBytesAsync(iconPath, stop);
                    AddSecurityHeaders(res);
                    res.StatusCode = 200;
                    res.ContentType = "image/png";
                    res.ContentLength64 = ib.Length;
                    await res.OutputStream.WriteAsync(ib, stop);
                }
                else
                {
                    res.StatusCode = 204;
                }
                res.Close();
                return;
            }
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

            if (req.HttpMethod == "GET" && path.StartsWith("/vendor/", StringComparison.Ordinal))
            {
                await ServeVendor(path["/vendor/".Length..], res, stop);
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

            if (req.HttpMethod == "GET" && path == "/api/sound/status")
            {
                if (!TokenMatches(req.Headers["X-Zangetsu-Token"], token))
                {
                    await WriteJson(res, 403, new { error = "Invalid session token." });
                    return;
                }
                var dir = Paths.In("sounds");
                await WriteJson(res, 200, new
                {
                    ok = true,
                    shikai = FindSoundFile("shikai") != null,
                    bankai = FindSoundFile("bankai") != null,
                    dir,
                });
                return;
            }

            if (req.HttpMethod == "GET" && path == "/api/sound")
            {
                if (!TokenMatches(req.QueryString["token"], token))
                {
                    await WriteJson(res, 403, new { error = "Invalid session token." });
                    return;
                }
                await ServeSound(req, res, stop);
                return;
            }

            if (req.HttpMethod == "POST" && path == "/api/sound")
            {
                if (!TokenMatches(req.Headers["X-Zangetsu-Token"], token))
                {
                    await WriteJson(res, 403, new { error = "Invalid session token." });
                    return;
                }
                await SaveSound(req, res, stop);
                return;
            }

            if (req.HttpMethod == "GET" && path == "/api/sword/status")
            {
                if (!TokenMatches(req.Headers["X-Zangetsu-Token"], token))
                {
                    await WriteJson(res, 403, new { error = "Invalid session token." });
                    return;
                }
                var dir = Paths.In("swords");
                await WriteJson(res, 200, new
                {
                    ok = true,
                    dir,
                    sealedArt = FindSwordMeta("sealed"),
                    shikaiArt = FindSwordMeta("shikai"),
                    bankaiArt = FindSwordMeta("bankai"),
                    sealedStatic = FindSwordMeta("sealed", "static"),
                    shikaiStatic = FindSwordMeta("shikai", "static"),
                    bankaiStatic = FindSwordMeta("bankai", "static"),
                    sealedModel = FindSwordMeta("sealed", "model"),
                    shikaiModel = FindSwordMeta("shikai", "model"),
                    bankaiModel = FindSwordMeta("bankai", "model"),
                });
                return;
            }

            if (req.HttpMethod == "GET" && path == "/api/sword")
            {
                if (!TokenMatches(req.QueryString["token"], token))
                {
                    await WriteJson(res, 403, new { error = "Invalid session token." });
                    return;
                }
                await ServeSword(req, res, stop);
                return;
            }

            if (req.HttpMethod == "POST" && path == "/api/sword")
            {
                if (!TokenMatches(req.Headers["X-Zangetsu-Token"], token))
                {
                    await WriteJson(res, 403, new { error = "Invalid session token." });
                    return;
                }
                await SaveSword(req, res, stop);
                return;
            }

            if (req.HttpMethod == "DELETE" && path == "/api/sword")
            {
                if (!TokenMatches(req.Headers["X-Zangetsu-Token"], token))
                {
                    await WriteJson(res, 403, new { error = "Invalid session token." });
                    return;
                }
                var slot = (req.QueryString["slot"] ?? "").Trim().ToLowerInvariant();
                if (!SwordSlots.Contains(slot))
                {
                    await WriteJson(res, 400, new { error = "Use slot=sealed, shikai, or bankai." });
                    return;
                }
                ClearSwordSlot(slot);
                await WriteJson(res, 200, new { ok = true, slot });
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

    static string? FindAppIcon()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "assets", "zangetsu.png");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    static string? FindSoundFile(string slot)
    {
        if (!SoundCandidates.TryGetValue(slot, out var names)) return null;
        var dir = Path.GetFullPath(Paths.In("sounds"));
        foreach (var name in names)
        {
            var full = Path.Combine(dir, name);
            if (File.Exists(full)) return full;
        }
        return null;
    }

    static async Task ServeSound(HttpListenerRequest req, HttpListenerResponse res, CancellationToken stop)
    {
        var slot = req.QueryString["name"] ?? "";
        var file = FindSoundFile(slot);
        if (file == null)
        {
            await WriteJson(res, 404, new { error = "Sound clip not installed." });
            return;
        }
        try
        {
            var bytes = await File.ReadAllBytesAsync(file, stop);
            AddSecurityHeaders(res);
            res.StatusCode = 200;
            res.ContentType = Path.GetExtension(file).Equals(".wav", StringComparison.OrdinalIgnoreCase) ? "audio/wav" : "audio/mpeg";
            res.ContentLength64 = bytes.Length;
            await res.OutputStream.WriteAsync(bytes, stop);
            res.Close();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await WriteJson(res, 404, new { error = "Sound clip unavailable." });
        }
    }

    static bool LooksLikeAudio(byte[] b, out string ext)
    {
        ext = "";
        if (b.Length < 12) return false;
        if (b[0] == (byte)'R' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'F'
            && b[8] == (byte)'W' && b[9] == (byte)'A' && b[10] == (byte)'V' && b[11] == (byte)'E')
        { ext = ".wav"; return true; }
        if ((b[0] == (byte)'I' && b[1] == (byte)'D' && b[2] == (byte)'3')
            || (b[0] == 0xFF && (b[1] & 0xE0) == 0xE0))
        { ext = ".mp3"; return true; }
        return false;
    }

    static async Task SaveSound(HttpListenerRequest req, HttpListenerResponse res, CancellationToken stop)
    {
        var slot = (req.QueryString["name"] ?? "").Trim().ToLowerInvariant();
        if (slot is not ("shikai" or "bankai"))
        {
            await WriteJson(res, 400, new { error = "Use name=shikai or name=bankai." });
            return;
        }
        const int maxBytes = 3 * 1024 * 1024;
        if (req.ContentLength64 > maxBytes)
        {
            await WriteJson(res, 413, new { error = "Sound clip must be under 3 MB." });
            return;
        }
        using var ms = new MemoryStream();
        var buf = new byte[16_384];
        int read;
        while ((read = await req.InputStream.ReadAsync(buf, stop)) > 0)
        {
            if (ms.Length + read > maxBytes)
            {
                await WriteJson(res, 413, new { error = "Sound clip must be under 3 MB." });
                return;
            }
            ms.Write(buf, 0, read);
        }
        var data = ms.ToArray();
        if (!LooksLikeAudio(data, out var ext))
        {
            await WriteJson(res, 400, new { error = "Only valid MP3 or WAV audio files are accepted." });
            return;
        }
        var dir = Path.GetFullPath(Paths.In("sounds"));
        Directory.CreateDirectory(dir);
        // Remove previous clip variants for this slot so the newly uploaded clip wins.
        foreach (var old in SoundCandidates[slot])
        {
            var p = Path.Combine(dir, old);
            if (File.Exists(p)) File.Delete(p);
        }
        var targetName = (slot == "shikai" ? "zangetsu" : "ichigo-bankai") + ext;
        var targetPath = Path.Combine(dir, targetName);
        await File.WriteAllBytesAsync(targetPath, data, stop);
        await WriteJson(res, 200, new { ok = true, slot, file = targetName, bytes = data.Length });
    }

    static async Task ServeVendor(string name, HttpListenerResponse res, CancellationToken stop)
    {
        if (!VendorAssets.TryGetValue(name, out var asset))
        {
            await WriteJson(res, 404, new { error = "Vendor asset not found." });
            return;
        }
        var asm = Assembly.GetExecutingAssembly();
        byte[]? bytes = null;
        using (var s = asm.GetManifestResourceStream(asset.LogicalName))
        {
            if (s != null)
            {
                using var ms = new MemoryStream();
                await s.CopyToAsync(ms, stop);
                bytes = ms.ToArray();
            }
        }
        if (bytes == null)
        {
            var disk = Path.Combine(AppContext.BaseDirectory, "ui", "vendor", name);
            if (File.Exists(disk)) bytes = await File.ReadAllBytesAsync(disk, stop);
        }
        if (bytes == null)
        {
            await WriteJson(res, 404, new { error = "Embedded vendor asset unavailable." });
            return;
        }
        AddSecurityHeaders(res);
        res.Headers["Cache-Control"] = "public, max-age=86400";
        res.StatusCode = 200;
        res.ContentType = asset.ContentType;
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes, stop);
        res.Close();
    }

    static string SwordKind(string ext) => ext switch
    {
        ".glb" => "model",
        ".webm" => "video",
        _ => "image",
    };

    static (string Path, string Ext, string Mime)? FindSwordFile(string slot, string? preferKind = null)
    {
        if (!SwordSlots.Contains(slot)) return null;
        var dir = Path.GetFullPath(Paths.In("swords"));
        var exts = preferKind switch
        {
            "static" => new[] { ".webp", ".png", ".gif" },
            "model" => new[] { ".glb" },
            "image" => new[] { ".webp", ".png", ".gif" },
            _ => SwordExts,
        };
        foreach (var ext in exts)
        {
            var p = Path.Combine(dir, slot + ext);
            if (!File.Exists(p)) continue;
            var mime = ext switch
            {
                ".glb" => "model/gltf-binary",
                ".webm" => "video/webm",
                ".webp" => "image/webp",
                ".gif" => "image/gif",
                _ => "image/png",
            };
            return (p, ext, mime);
        }
        return null;
    }

    static object? FindSwordMeta(string slot, string? preferKind = null) => FindSwordFile(slot, preferKind) is { } f
        ? new { file = Path.GetFileName(f.Path), kind = SwordKind(f.Ext), mime = f.Mime }
        : null;

    static void ClearSwordSlot(string slot, bool keepGlb = false)
    {
        var dir = Path.GetFullPath(Paths.In("swords"));
        foreach (var ext in SwordExts)
        {
            if (keepGlb && ext == ".glb") continue;
            var p = Path.Combine(dir, slot + ext);
            if (File.Exists(p)) File.Delete(p);
        }
    }

    static bool LooksLikeSwordMedia(byte[] b, out string ext)
    {
        ext = "";
        if (b.Length < 12) return false;
        // GLB v2 binary glTF ("glTF" magic + uint32 version 2)
        if (b[0] == (byte)'g' && b[1] == (byte)'l' && b[2] == (byte)'T' && b[3] == (byte)'F'
            && b[4] == 2 && b[5] == 0 && b[6] == 0 && b[7] == 0) { ext = ".glb"; return true; }
        // PNG
        if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) { ext = ".png"; return true; }
        // GIF
        if (b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'8') { ext = ".gif"; return true; }
        // WEBP (RIFF....WEBP)
        if (b[0] == (byte)'R' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'F'
            && b[8] == (byte)'W' && b[9] == (byte)'E' && b[10] == (byte)'B' && b[11] == (byte)'P') { ext = ".webp"; return true; }
        // WEBM / Matroska EBML header (1A 45 DF A3)
        if (b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3) { ext = ".webm"; return true; }
        return false;
    }

    static async Task ServeSword(HttpListenerRequest req, HttpListenerResponse res, CancellationToken stop)
    {
        var slot = (req.QueryString["slot"] ?? "").Trim().ToLowerInvariant();
        var prefer = (req.QueryString["kind"] ?? "").Trim().ToLowerInvariant();
        if (FindSwordFile(slot, string.IsNullOrEmpty(prefer) ? null : prefer) is not { } f)
        {
            await WriteJson(res, 404, new { error = "Custom sword media not installed." });
            return;
        }
        try
        {
            var bytes = await File.ReadAllBytesAsync(f.Path, stop);
            AddSecurityHeaders(res);
            res.StatusCode = 200;
            res.ContentType = f.Mime;
            res.ContentLength64 = bytes.Length;
            await res.OutputStream.WriteAsync(bytes, stop);
            res.Close();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await WriteJson(res, 404, new { error = "Custom sword media unavailable." });
        }
    }

    static async Task SaveSword(HttpListenerRequest req, HttpListenerResponse res, CancellationToken stop)
    {
        var slot = (req.QueryString["slot"] ?? "").Trim().ToLowerInvariant();
        var keepGlb = req.QueryString["keepGlb"] == "1";
        if (!SwordSlots.Contains(slot))
        {
            await WriteJson(res, 400, new { error = "Use slot=sealed, shikai, or bankai." });
            return;
        }
        const int maxBytes = 25 * 1024 * 1024;
        if (req.ContentLength64 > maxBytes)
        {
            await WriteJson(res, 413, new { error = "Sword model/artwork/video must be under 25 MB." });
            return;
        }
        using var ms = new MemoryStream();
        var buf = new byte[32_768];
        int read;
        while ((read = await req.InputStream.ReadAsync(buf, stop)) > 0)
        {
            if (ms.Length + read > maxBytes)
            {
                await WriteJson(res, 413, new { error = "Sword model/artwork/video must be under 25 MB." });
                return;
            }
            ms.Write(buf, 0, read);
        }
        var data = ms.ToArray();
        if (!LooksLikeSwordMedia(data, out var ext))
        {
            await WriteJson(res, 400, new { error = "Only GLB (v2), PNG, WebP, GIF, or WebM files are accepted." });
            return;
        }
        var dir = Path.GetFullPath(Paths.In("swords"));
        Directory.CreateDirectory(dir);
        ClearSwordSlot(slot, keepGlb: keepGlb && ext != ".glb");
        var targetName = slot + ext;
        await File.WriteAllBytesAsync(Path.Combine(dir, targetName), data, stop);
        await WriteJson(res, 200, new { ok = true, slot, file = targetName, kind = SwordKind(ext), bytes = data.Length });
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
        HadSseClient = true;
        Interlocked.Exchange(ref SseEmptySinceTicks, 0);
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
            if (SseClients.IsEmpty) Interlocked.Exchange(ref SseEmptySinceTicks, Environment.TickCount64);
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
