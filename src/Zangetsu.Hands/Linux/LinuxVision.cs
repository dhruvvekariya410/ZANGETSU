#if !WINDOWS
using System.Diagnostics;
using System.Text.Json;
using Zangetsu.Core;
using Zangetsu.Core.Mind;

namespace Zangetsu.Hands;

public sealed record VisionWindowInfo(nint Handle, string App, string Title);

public sealed record VisionCapture(
    bool Ok,
    bool Protected,
    string? Error,
    double Ms,
    string Method,
    int ScreenW,
    int ScreenH,
    int CaptureW,
    int CaptureH,
    int ImageW,
    int ImageH,
    int CapX,
    int CapY,
    int WinX,
    int WinY,
    int WinW,
    int WinH,
    string ActiveApp,
    string ActiveTitle,
    string JpegBase64,
    int JpegBytes,
    string Sha1,
    List<VisionWindowInfo> Windows,
    List<A11yElement>? A11y = null)
{
    public VisionCoords.CaptureBox Box => new(CapX, CapY, CaptureW, CaptureH, ImageW, ImageH);
    public string DataUrl => JpegBase64.Length > 0 ? $"data:image/jpeg;base64,{JpegBase64}" : "";
    public byte[] JpegBytesRaw() => JpegBase64.Length > 0 ? Convert.FromBase64String(JpegBase64) : [];
}

public sealed record A11yElement(string App, string Kind, string Name, int X, int Y, int W, int H, bool IsPassword, bool Focused, int CyNorm = 0, int CxNorm = 0, string Value = "");

/// <summary>
/// Persistent client for scripts/zangetsu-vision.py (stdin/stdout JSON lines).
/// Keeps Python, libX11, mss, and AT-SPI warm so captures stay fast (<120 ms target) with zero per-turn cold starts.
/// </summary>
public static class LinuxVision
{
    static Process? _proc;
    static StreamWriter? _stdin;
    static StreamReader? _stdout;
    static readonly SemaphoreSlim Gate = new(1, 1);
    static VisionCapture? _lastCapture;

    public static VisionCapture? LastCapture => _lastCapture;
    public static double LastCaptureMs { get; private set; }

    static string? ScriptPath()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "scripts", "zangetsu-vision.py");
            if (File.Exists(p)) return p;
        }
        var cwd = Path.Combine(Environment.CurrentDirectory, "scripts", "zangetsu-vision.py");
        return File.Exists(cwd) ? cwd : null;
    }

    static bool EnsureRunningLocked()
    {
        if (_proc is { HasExited: false } && _stdin != null && _stdout != null) return true;
        StopLocked();
        if (!PlatformInfo.IsX11) return false;
        var script = ScriptPath();
        var py = PlatformInfo.FindTool("python3");
        if (script == null || py == null) return false;
        try
        {
            var psi = new ProcessStartInfo(py)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add(script);
            _proc = Process.Start(psi);
            if (_proc == null) return false;
            _stdin = _proc.StandardInput;
            _stdout = _proc.StandardOutput;
            return true;
        }
        catch (Exception)
        {
            StopLocked();
            return false;
        }
    }

    static void StopLocked()
    {
        try { _stdin?.WriteLine("{\"op\":\"quit\"}"); _stdin?.Flush(); } catch (Exception) { }
        try { _stdin?.Dispose(); } catch (Exception) { }
        try { _stdout?.Dispose(); } catch (Exception) { }
        try { if (_proc is { HasExited: false }) { _proc.Kill(true); _proc.WaitForExit(300); } } catch (Exception) { }
        try { _proc?.Dispose(); } catch (Exception) { }
        _stdin = null;
        _stdout = null;
        _proc = null;
    }

    public static void Shutdown()
    {
        if (Gate.Wait(250))
        {
            try { StopLocked(); }
            finally { Gate.Release(); }
        }
    }

    static async Task<JsonElement?> RequestAsync(object payload, int timeoutMs = 4500, CancellationToken c = default)
    {
        if (!PlatformInfo.IsX11) return null;
        await Gate.WaitAsync(c);
        try
        {
            if (!EnsureRunningLocked()) return null;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(c);
            cts.CancelAfter(timeoutMs);
            await _stdin!.WriteLineAsync(Json.Write(payload).AsMemory(), cts.Token);
            await _stdin.FlushAsync(cts.Token);
            var line = await _stdout!.ReadLineAsync(cts.Token);
            if (string.IsNullOrWhiteSpace(line))
            {
                StopLocked();
                return null;
            }
            return Json.Read<JsonElement>(line);
        }
        catch (Exception)
        {
            StopLocked();
            return null;
        }
        finally
        {
            Gate.Release();
        }
    }

    static List<A11yElement> ParseElements(JsonElement d)
    {
        var list = new List<A11yElement>();
        if (d.TryGetProperty("elements", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                list.Add(new(
                    item.Str("app") ?? "",
                    item.Str("kind") ?? "control",
                    item.Str("name") ?? "",
                    (int)(item.Num("x") ?? 0),
                    (int)(item.Num("y") ?? 0),
                    (int)(item.Num("w") ?? 0),
                    (int)(item.Num("h") ?? 0),
                    item.Bool("password") == true,
                    item.Bool("focused") == true,
                    (int)(item.Num("cyNorm") ?? 0),
                    (int)(item.Num("cxNorm") ?? 0),
                    item.Str("value") ?? ""));
            }
        }
        return list;
    }

    public static async Task<VisionCapture> CaptureAsync(int maxWidth = 1280, int quality = 70, bool shm = true, CancellationToken c = default, bool includeA11y = false, int a11yLimit = 40)
    {
        var sw = Stopwatch.StartNew();
        if (!PlatformInfo.IsX11)
        {
            return new(false, false, $"Fast screen capture requires X11 (current session: {PlatformInfo.Session}).", sw.Elapsed.TotalMilliseconds, "none", 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, "", "", "", 0, "", []);
        }
        var el = await RequestAsync(new { op = "capture", maxWidth, quality, shm, includeA11y, a11yLimit }, 5500, c);
        if (el is not { ValueKind: JsonValueKind.Object } d)
        {
            return new(false, false, "Persistent vision helper did not respond. Check python3-pil and X11 DISPLAY.", sw.Elapsed.TotalMilliseconds, "none", 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, "", "", "", 0, "", []);
        }

        var wins = new List<VisionWindowInfo>();
        if (d.TryGetProperty("windows", out var wa) && wa.ValueKind == JsonValueKind.Array)
        {
            foreach (var w in wa.EnumerateArray())
                wins.Add(new((nint)(long)(w.Num("handle") ?? 0), w.Str("app") ?? "", w.Str("title") ?? ""));
        }

        List<A11yElement>? a11y = includeA11y && d.TryGetProperty("elements", out _) ? ParseElements(d) : null;

        var cap = new VisionCapture(
            Ok: d.Bool("ok") == true,
            Protected: d.Bool("protected") == true,
            Error: d.Str("error"),
            Ms: d.Num("ms") ?? sw.Elapsed.TotalMilliseconds,
            Method: d.Str("method") ?? "unknown",
            ScreenW: (int)(d.Num("screenW") ?? 0),
            ScreenH: (int)(d.Num("screenH") ?? 0),
            CaptureW: (int)(d.Num("captureW") ?? 0),
            CaptureH: (int)(d.Num("captureH") ?? 0),
            ImageW: (int)(d.Num("imgW") ?? 0),
            ImageH: (int)(d.Num("imgH") ?? 0),
            CapX: (int)(d.Num("capX") ?? 0),
            CapY: (int)(d.Num("capY") ?? 0),
            WinX: (int)(d.Num("winX") ?? 0),
            WinY: (int)(d.Num("winY") ?? 0),
            WinW: (int)(d.Num("winW") ?? 0),
            WinH: (int)(d.Num("winH") ?? 0),
            ActiveApp: d.Str("activeApp") ?? "",
            ActiveTitle: d.Str("activeTitle") ?? "",
            JpegBase64: d.Str("jpegB64") ?? "",
            JpegBytes: (int)(d.Num("jpegBytes") ?? 0),
            Sha1: d.Str("sha1") ?? "",
            Windows: wins,
            A11y: a11y);

        LastCaptureMs = cap.Ms;
        if (cap.Ok) _lastCapture = cap;
        return cap;
    }

    public static async Task<List<A11yElement>> A11yTreeAsync(string appFilter = "", int limit = 80, CancellationToken c = default)
    {
        var el = await RequestAsync(new { op = "a11y_tree", app = appFilter, limit, screenW = _lastCapture?.ScreenW ?? 0, screenH = _lastCapture?.ScreenH ?? 0 }, 3500, c);
        if (el is not { ValueKind: JsonValueKind.Object } d || d.Bool("ok") != true) return [];
        return ParseElements(d);
    }

    public static bool IsFocusedPasswordSync()
    {
        if (!PlatformInfo.IsX11) return false;
        try
        {
            var t = RequestAsync(new { op = "focused_password" }, 800, default);
            if (!t.Wait(900)) return false;
            return t.Result is { ValueKind: JsonValueKind.Object } d && d.Bool("isPassword") == true;
        }
        catch (Exception) { return false; }
    }

    public static async Task<JsonElement?> PingAsync(CancellationToken c = default) =>
        await RequestAsync(new { op = "ping" }, 2500, c);
}
#endif
