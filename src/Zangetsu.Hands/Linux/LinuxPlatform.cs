using System.Diagnostics;
using System.Globalization;
using System.Text;
using Zangetsu.Core.Guardian;
using Zangetsu.Core.Mind;

namespace Zangetsu.Hands;

/// <summary>Honest runtime detection of the Linux / Zorin OS desktop session and installed helper binaries.</summary>
public static class PlatformInfo
{
    public static string Session
    {
        get
        {
            var type = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE")?.Trim().ToLowerInvariant();
            if (type is "x11" or "wayland") return type;
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))) return "wayland";
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) return "x11";
            return "headless";
        }
    }
    public static bool IsX11 => Session == "x11";
    public static bool IsWayland => Session == "wayland";

    public static string? FindTool(string name)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, name);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public static bool HasTool(string name) => FindTool(name) != null;

    public static (int Code, string Out, string Err) Run(string tool, IEnumerable<string> args, int timeoutMs = 4000)
    {
        var bin = FindTool(tool);
        if (bin == null) return (-1, "", $"{tool} is not installed.");
        var psi = new ProcessStartInfo(bin) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi);
            if (p == null) return (-1, "", $"Could not start {tool}.");
            var so = p.StandardOutput.ReadToEndAsync();
            var se = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch (Exception) { } return (-2, "", $"{tool} timed out."); }
            return (p.ExitCode, so.GetAwaiter().GetResult().Trim(), se.GetAwaiter().GetResult().Trim());
        }
        catch (Exception e) { return (-1, "", e.Message); }
    }
}

public struct Box
{
    public int Left, Top, Right, Bottom;
    public readonly int W => Right - Left;
    public readonly int H => Bottom - Top;
}

public sealed record Win32Window(nint Handle, string Title, string App, string? Path, uint Pid, bool Minimized);

public sealed record Target(string Name, string Kind, int X, int Y, int W, int H, double Score, string Method)
{
    public nint Window { get; init; }
    internal bool Frame { get; init; }
    public int Cx => X + W / 2;
    public int Cy => Y + H / 2;
}

public interface IPointer { int Move(int x, int y); void Press(); void Scroll(int x, int y, bool down); void Mark(string kind, Target t, string? label); void Clear(); }

public sealed record Sight(nint Window, string Title, List<Target> Things, DateTime At, long Ms)
{
    public List<Target> Texts { get; init; } = [];
    public List<Target> All { get; init; } = Things;
    public int Side { get; init; }
}

/// <summary>Compares what was said with what something is called. Shared behavior with Windows.</summary>
public static class Match
{
    public static string Norm(string s)
    {
        var b = new StringBuilder();
        foreach (var ch in s.ToLowerInvariant())
            b.Append(char.IsLetterOrDigit(ch) || ch is '+' or '#' || char.GetUnicodeCategory(ch) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark ? ch : ' ');
        return string.Join(' ', b.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    public static double Score(string said, string name)
    {
        var a = Norm(said); var b = Norm(name); if (a.Length == 0 || b.Length == 0) return 0;
        if (a == b) return 1;
        var x = a.Split(' '); var y = b.Split(' ');
        if (b.StartsWith(a + " ")) return .93;
        if (x.All(y.Contains)) return .80 + .12 * x.Length / y.Length;
        if (a.Replace(" ", "") == b.Replace(" ", "")) return .97;
        if (y.Length <= x.Length && y.All(x.Contains) && b.Length > 3) return .76;
        if (a.Length >= 4 && x.All(w => y.Any(v => v.StartsWith(w)))) return .74;
        if (a.Length >= 5 && Distance(a, b) is var d && d <= Math.Max(1, a.Length / 6)) return .78;
        return x.Count(y.Contains) / (double)Math.Max(x.Length, y.Length) * .7;
    }

    static int Distance(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 3) return 99;
        var p = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++) { var prev = p[0]; p[0] = i; for (int j = 1; j <= b.Length; j++) { var t = p[j]; p[j] = Math.Min(Math.Min(p[j] + 1, p[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1)); prev = t; } }
        return p[b.Length];
    }
}

/// <summary>Linux / Zorin OS window tracking. Real inspection runs on X11 via wmctrl/xdotool; Wayland/headless report honestly.</summary>
public static class Desk
{
    public static HashSet<uint> Own { get; } = [(uint)Environment.ProcessId];
    static nint _lastExternalHandle;
    static readonly object _focusGate = new();
    static readonly Dictionary<string, string> Pretty = new(StringComparer.OrdinalIgnoreCase)
    {
        ["google-chrome"] = "Google Chrome", ["chrome"] = "Google Chrome", ["firefox"] = "Firefox", ["brave-browser"] = "Brave",
        ["code"] = "Visual Studio Code", ["nautilus"] = "Files", ["gnome-terminal-server"] = "Terminal", ["kgx"] = "Console",
        ["vlc"] = "VLC", ["obs"] = "OBS Studio", ["blender"] = "Blender", ["spotify"] = "Spotify", ["discord"] = "Discord",
    };

    public static bool IsOwn(Win32Window? w)
    {
        if (w == null) return false;
        if (w.Pid != 0 && Own.Contains(w.Pid)) return true;
        if (w.App.Equals("zangetsu", StringComparison.OrdinalIgnoreCase) ||
            w.App.Equals("zangetsu-app", StringComparison.OrdinalIgnoreCase) ||
            w.App.Equals("zangetsu-pointer", StringComparison.OrdinalIgnoreCase))
            return true;
        if (w.Title.Equals("ZANGETSU", StringComparison.Ordinal) ||
            w.Title.Equals("ZANGETSU AI Cursor", StringComparison.Ordinal) ||
            w.Title.StartsWith("ZANGETSU —", StringComparison.Ordinal) ||
            w.Title.StartsWith("ZANGETSU ·", StringComparison.Ordinal))
            return true;
        return false;
    }

    public static void RememberFocus(Win32Window? w)
    {
        if (w == null || w.Handle == 0 || IsOwn(w)) return;
        lock (_focusGate) _lastExternalHandle = w.Handle;
    }

    public static nint LastExternalHandle { get { lock (_focusGate) return _lastExternalHandle; } }

    public static bool IsMinimized(nint h)
    {
        if (h == 0 || !PlatformInfo.IsX11 || !PlatformInfo.HasTool("xprop")) return false;
        var (code, output, _) = PlatformInfo.Run("xprop", ["-id", h.ToString(), "_NET_WM_STATE"], 1000);
        return code == 0 && output.Contains("_NET_WM_STATE_HIDDEN", StringComparison.Ordinal);
    }

    public static bool IsPointInOwnWindow(int x, int y)
    {
        if (!PlatformInfo.IsX11 || !PlatformInfo.HasTool("wmctrl")) return false;
        var (code, output, _) = PlatformInfo.Run("wmctrl", ["-lGpx"], 1500);
        if (code != 0 || output.Length == 0) return false;
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(' ', 9, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 9 || !long.TryParse(parts[0].Replace("0x", ""), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id)) continue;
            uint.TryParse(parts[2], out var pid);
            if (!int.TryParse(parts[3], out var wx) || !int.TryParse(parts[4], out var wy) || !int.TryParse(parts[5], out var ww) || !int.TryParse(parts[6], out var wh)) continue;
            var cls = parts[7].Split('.').FirstOrDefault() ?? "";
            var title = parts[8].Trim();
            var w = new Win32Window((nint)id, title, cls, ProcExe(pid), pid, false);
            if (!IsOwn(w)) continue;
            // A minimized or hidden ZANGETSU window never blocks clicks on apps behind it.
            if (IsMinimized((nint)id)) continue;
            if (x >= wx && x <= wx + ww && y >= wy && y <= wy + wh) return true;
        }
        return false;
    }

    public static List<Win32Window> All()
    {
        if (!PlatformInfo.IsX11 || !PlatformInfo.HasTool("wmctrl")) return [];
        var (code, output, _) = PlatformInfo.Run("wmctrl", ["-lpx"]);
        if (code != 0 || output.Length == 0) return [];
        var list = new List<Win32Window>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(' ', 5, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 5 || !long.TryParse(parts[0].Replace("0x", ""), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id)) continue;
            uint.TryParse(parts[2], out var pid);
            var cls = parts[3].Split('.').FirstOrDefault() ?? "";
            var title = parts[4].Trim();
            var exe = ProcExe(pid);
            var app = cls.Equals("Zangetsu", StringComparison.OrdinalIgnoreCase) ? "Zangetsu" : cls;
            list.Add(new((nint)id, title, app, exe, pid, IsMinimized((nint)id)));
        }
        return list;
    }

    static string? ProcExe(uint pid)
    {
        if (pid == 0) return null;
        try { return File.ResolveLinkTarget($"/proc/{pid}/exe", true)?.FullName; } catch (Exception) { return null; }
    }

    public static Win32Window Of(nint h)
    {
        if (h == 0 || !PlatformInfo.IsX11) return new(h, "", "", null, 0, false);
        var title = PlatformInfo.HasTool("xdotool") ? PlatformInfo.Run("xdotool", ["getwindowname", h.ToString()]).Out : "";
        uint pid = 0;
        if (PlatformInfo.HasTool("xdotool") && uint.TryParse(PlatformInfo.Run("xdotool", ["getwindowpid", h.ToString()]).Out, out var parsed)) pid = parsed;
        var exe = ProcExe(pid);
        var app = exe != null ? Path.GetFileNameWithoutExtension(exe) : "";
        if (PlatformInfo.HasTool("xprop"))
        {
            var cls = PlatformInfo.Run("xprop", ["-id", h.ToString(), "WM_CLASS"]).Out;
            var q = cls.Split('"');
            if (q.Length >= 2)
            {
                if (cls.Contains("Zangetsu", StringComparison.OrdinalIgnoreCase)) app = "Zangetsu";
                else if (app.Length == 0) app = q[1];
            }
        }
        return new(h, title, app, exe, pid, false);
    }

    public static Win32Window? Front()
    {
        if (!PlatformInfo.IsX11 || !PlatformInfo.HasTool("xdotool")) return null;
        var (code, outId, _) = PlatformInfo.Run("xdotool", ["getactivewindow"]);
        if (code != 0 || !long.TryParse(outId, out var id) || id == 0) return null;
        var w = Of((nint)id);
        RememberFocus(w);
        return w;
    }

    public static Win32Window? Working()
    {
        var front = Front();
        if (front != null && !IsOwn(front)) return front;
        var all = All().Where(w => !IsOwn(w) && w.Title.Length > 0).ToList();
        var last = LastExternalHandle;
        if (last != 0 && all.FirstOrDefault(w => w.Handle == last) is { } match) return match;
        return all.FirstOrDefault();
    }

    public static string Name(Win32Window w) =>
        Pretty.TryGetValue(w.App, out var p) ? p : w.App.Length > 0 ? char.ToUpper(w.App[0]) + w.App[1..] : w.Title;

    public static Win32Window? Find(string app)
    {
        var q = Match.Norm(app);
        return All().Where(w => !IsOwn(w)).Select(w => (w, s: Math.Max(Match.Score(q, Name(w)), Match.Score(q, w.Title)))).Where(x => x.s >= .72).OrderByDescending(x => x.s).FirstOrDefault().w;
    }

    public static async Task<bool> FocusWithTimeout(nint h, int timeoutMs = 2500, CancellationToken c = default)
    {
        if (!PlatformInfo.IsX11 || h == 0 || !PlatformInfo.HasTool("xdotool")) return false;
        c.ThrowIfCancellationRequested();
        var res = await Task.Run(() =>
        {
            var r = PlatformInfo.Run("xdotool", ["windowactivate", "--sync", h.ToString()], Math.Min(timeoutMs, 1500));
            if (r.Code == 0) return true;
            var r2 = PlatformInfo.Run("xdotool", ["windowfocus", "--sync", h.ToString()], Math.Min(timeoutMs, 1000));
            if (r2.Code == 0) return true;
            return PlatformInfo.Run("xdotool", ["windowfocus", h.ToString()], 1000).Code == 0;
        }, c);
        return res;
    }

    public static Task<bool> Focus(nint h, CancellationToken c = default) => FocusWithTimeout(h, 2500, c);

    public static Task<bool> Minimize(nint h, CancellationToken c = default) =>
        Task.FromResult(PlatformInfo.IsX11 && PlatformInfo.Run("xdotool", ["windowminimize", h.ToString()]).Code == 0);

    public static Task<bool> Restore(nint h, CancellationToken c = default) => Focus(h, c);

    public static Task<bool> Close(nint h, CancellationToken c = default) =>
        Task.FromResult(PlatformInfo.IsX11 && PlatformInfo.Run("xdotool", ["windowclose", h.ToString()]).Code == 0);
}

/// <summary>Notices Linux / Zorin OS activity without recording screenshots or keystrokes.</summary>
public sealed class Eyes
{
    static readonly string[] Recorders = ["obs", "obs64", "kooha", "simplescreenrecorder", "kazam"];
    static readonly string[] Renderers = ["ffmpeg", "handbrake", "handbrakecli", "ghb"];
    Doing _was = Doing.Unknown; DateTimeOffset _since = DateTimeOffset.Now; DateTimeOffset _heavy; bool _rendering, _downloading, _recording;

    public static double Idle
    {
        get
        {
            if (PlatformInfo.IsX11 && PlatformInfo.HasTool("xprintidle") && long.TryParse(PlatformInfo.Run("xprintidle", []).Out, out var ms))
                return ms / 1000.0;
            return 0;
        }
    }

    public Presence Look(IReadOnlyCollection<string> projectWords, DateTimeOffset now)
    {
        var f = Desk.Front();
        var w = f == null ? new Window("", "") : new Window(f.App, f.Title, f.Path);
        if (now - _heavy > TimeSpan.FromSeconds(20))
        {
            _heavy = now;
            _rendering = AnyProcess(Renderers);
            _recording = AnyProcess(Recorders);
            _downloading = Downloading();
        }
        var act = f != null && Desk.IsOwn(f)
            ? new Zangetsu.Core.Mind.Activity(_was, .3, "ZANGETSU is in front", w)
            : ActivityReader.Read(w, projectWords, Idle);
        if (act.Kind != _was) { _was = act.Kind; _since = now; }
        return new(now, act, now - _since, _recording, _rendering, _downloading, false, Idle);
    }

    static bool AnyProcess(string[] names)
    {
        foreach (var n in names)
        {
            var ps = Process.GetProcessesByName(n);
            try { if (ps.Length > 0) return true; }
            finally { foreach (var p in ps) p.Dispose(); }
        }
        return false;
    }

    static bool Downloading()
    {
        var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        try { return Directory.Exists(d) && Directory.EnumerateFiles(d).Any(f => Path.GetExtension(f) is ".crdownload" or ".part" or ".partial" && DateTime.Now - File.GetLastWriteTime(f) < TimeSpan.FromMinutes(2)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

public static class Ocr
{
    public sealed record Word(string Text, int X, int Y, int W, int H, int Line);

    public static Task Save(string path)
    {
        if (PlatformInfo.HasTool("gnome-screenshot") && PlatformInfo.Run("gnome-screenshot", ["-f", path], 8000).Code == 0) return Task.CompletedTask;
        if (PlatformInfo.IsWayland && PlatformInfo.HasTool("grim") && PlatformInfo.Run("grim", [path], 8000).Code == 0) return Task.CompletedTask;
        if (PlatformInfo.IsX11 && PlatformInfo.HasTool("scrot") && PlatformInfo.Run("scrot", [path], 8000).Code == 0) return Task.CompletedTask;
        if (PlatformInfo.IsX11 && PlatformInfo.HasTool("import") && PlatformInfo.Run("import", ["-window", "root", path], 8000).Code == 0) return Task.CompletedTask;
        throw new InvalidOperationException("No screenshot tool (gnome-screenshot/grim/scrot/import) is available in this session.");
    }

    public static Task<string> ReadFile(string path, CancellationToken c = default)
    {
        if (!PlatformInfo.HasTool("tesseract")) return Task.FromResult("");
        var (code, text, _) = PlatformInfo.Run("tesseract", [path, "stdout"], 12000);
        return Task.FromResult(code == 0 ? text : "");
    }

    public static object ScreenInfo()
    {
        var shotTool = PlatformInfo.HasTool("gnome-screenshot") ? "gnome-screenshot"
            : PlatformInfo.IsWayland && PlatformInfo.HasTool("grim") ? "grim"
            : PlatformInfo.IsX11 && PlatformInfo.HasTool("scrot") ? "scrot"
            : PlatformInfo.IsX11 && PlatformInfo.HasTool("import") ? "import"
            : null;
        var hasOcr = PlatformInfo.HasTool("tesseract");
        var canTrackWindows = PlatformInfo.IsX11 && (PlatformInfo.HasTool("wmctrl") || PlatformInfo.HasTool("xdotool"));
        var canCaptureBackground = PlatformInfo.IsX11 && shotTool != null;
        var note = PlatformInfo.IsX11
            ? (canCaptureBackground ? "X11 session detected: ZANGETSU can read active windows and capture snapshots locally even when minimized." : "X11 session detected: active windows work; install scrot or gnome-screenshot for local screen snapshots.")
            : PlatformInfo.IsWayland
                ? "GNOME Wayland blocks silent background screen capture while minimized. For full minimized awareness, choose 'Zorin Desktop on Xorg' at login. Manual Snap & Read uses the OS screenshot tool where permitted."
                : "Headless session detected (no desktop display attached).";
        return new { session = PlatformInfo.Session, canTrackWindows, canCaptureBackground, screenshotTool = shotTool, hasTesseract = hasOcr, note };
    }

    /// <summary>Parses tesseract TSV output into word bounding boxes, filtering low-confidence noise.</summary>
    public static List<Word> ParseTsv(string tsv, int offsetX = 0, int offsetY = 0, double minConf = 35)
    {
        var list = new List<Word>();
        if (string.IsNullOrWhiteSpace(tsv)) return list;
        var lineMap = new Dictionary<(int Block, int Par, int Line), int>();
        var nextLine = 0;
        foreach (var raw in tsv.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var cols = raw.Split('\t');
            if (cols.Length < 12 || cols[0] != "5") continue;
            if (!int.TryParse(cols[2], out var b) || !int.TryParse(cols[3], out var p) || !int.TryParse(cols[4], out var ln)) continue;
            if (!int.TryParse(cols[6], out var x) || !int.TryParse(cols[7], out var y) || !int.TryParse(cols[8], out var w) || !int.TryParse(cols[9], out var h)) continue;
            if (!double.TryParse(cols[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var conf) || conf < minConf) continue;
            var text = cols[11].Trim();
            if (text.Length == 0 || w <= 0 || h <= 0) continue;
            var key = (b, p, ln);
            if (!lineMap.TryGetValue(key, out var lineIdx)) lineMap[key] = lineIdx = nextLine++;
            list.Add(new(text, x + offsetX, y + offsetY, w, h, lineIdx));
        }
        return list;
    }

    public static List<Target> ToTargets(List<Word> words, nint window)
    {
        var targets = new List<Target>();
        foreach (var group in words.GroupBy(w => w.Line))
        {
            var ordered = group.OrderBy(w => w.X).ToList();
            if (ordered.Count == 0) continue;
            var text = string.Join(' ', ordered.Select(w => w.Text));
            int x1 = ordered.Min(w => w.X), y1 = ordered.Min(w => w.Y);
            int x2 = ordered.Max(w => w.X + w.W), y2 = ordered.Max(w => w.Y + w.H);
            targets.Add(new(text, "text", x1, y1, x2 - x1, y2 - y1, 1, "ocr") { Window = window });
            if (ordered.Count > 1)
                foreach (var w in ordered.Where(w => w.Text.Length >= 2))
                    targets.Add(new(w.Text, "word", w.X, w.Y, w.W, w.H, .9, "ocr") { Window = window });
        }
        return targets;
    }

    static (int X, int Y) WindowOrigin(nint window)
    {
        if (window == 0 || !PlatformInfo.IsX11 || !PlatformInfo.HasTool("xdotool")) return (0, 0);
        var (code, outText, _) = PlatformInfo.Run("xdotool", ["getwindowgeometry", "--shell", window.ToString()], 3000);
        if (code != 0) return (0, 0);
        int x = 0, y = 0;
        foreach (var line in outText.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("X=")) int.TryParse(line[2..], out x);
            else if (line.StartsWith("Y=")) int.TryParse(line[2..], out y);
        }
        return (x, y);
    }

    public static async Task<List<Word>> Read(nint window)
    {
        if (!PlatformInfo.IsX11 || !PlatformInfo.HasTool("tesseract")) return [];
        var tmp = Path.Combine(Path.GetTempPath(), $"zangetsu-ocr-{Guid.NewGuid():n}.png");
        try
        {
            var (ox, oy) = (0, 0);
            var captured = false;
            if (window != 0 && PlatformInfo.HasTool("import"))
            {
                captured = PlatformInfo.Run("import", ["-window", window.ToString(), tmp], 8000).Code == 0;
                if (captured) (ox, oy) = WindowOrigin(window);
            }
            if (!captured)
            {
                await Save(tmp);
                captured = File.Exists(tmp);
            }
            if (!captured) return [];
            var (code, tsv, _) = PlatformInfo.Run("tesseract", [tmp, "stdout", "--psm", "6", "tsv"], 12000);
            return code == 0 ? ParseTsv(tsv, ox, oy) : [];
        }
        catch (Exception) { return []; }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } }
    }
    public static Task<string> FirstPage(string path, CancellationToken c = default)
    {
        if (Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase) && PlatformInfo.HasTool("pdftotext"))
        {
            var (pc, pdfText, _) = PlatformInfo.Run("pdftotext", ["-l", "1", path, "-"], 8000);
            if (pc == 0 && pdfText.Length > 0) return Task.FromResult(pdfText);
        }
        if (!PlatformInfo.HasTool("tesseract")) return Task.FromResult("");
        var (code, text, _) = PlatformInfo.Run("tesseract", [path, "stdout"], 10000);
        return Task.FromResult(code == 0 ? text : "");
    }
    public static Task<List<Word>> Read(Box b, byte[]? picture = null) => Task.FromResult<List<Word>>([]);
}

/// <summary>System volume through PipeWire (wpctl, Zorin OS default) or PulseAudio (pactl).</summary>
public static class Sound
{
    public static (int Level, bool Muted) Read()
    {
        if (PlatformInfo.HasTool("wpctl"))
        {
            var (code, s, _) = PlatformInfo.Run("wpctl", ["get-volume", "@DEFAULT_AUDIO_SINK@"]);
            if (code == 0 && s.StartsWith("Volume:"))
            {
                var muted = s.Contains("MUTED", StringComparison.OrdinalIgnoreCase);
                var num = s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).FirstOrDefault();
                if (double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                    return ((int)Math.Round(v * 100), muted);
            }
        }
        if (PlatformInfo.HasTool("pactl"))
        {
            var (vc, vs, _) = PlatformInfo.Run("pactl", ["get-sink-volume", "@DEFAULT_SINK@"]);
            var (_, ms, _) = PlatformInfo.Run("pactl", ["get-sink-mute", "@DEFAULT_SINK@"]);
            if (vc == 0)
            {
                var pct = System.Text.RegularExpressions.Regex.Match(vs, @"(\d+)%");
                if (pct.Success) return (int.Parse(pct.Groups[1].Value), ms.Contains("yes", StringComparison.OrdinalIgnoreCase));
            }
        }
        throw new InvalidOperationException("No PipeWire (wpctl) or PulseAudio (pactl) mixer is available.");
    }

    public static Outcome Set(int? level = null, bool? mute = null)
    {
        if (PlatformInfo.HasTool("wpctl"))
        {
            if (level is { } l)
            {
                var clamped = Math.Clamp(l, 0, 100);
                var (c, _, e) = PlatformInfo.Run("wpctl", ["set-volume", "@DEFAULT_AUDIO_SINK@", (clamped / 100.0).ToString("0.00", CultureInfo.InvariantCulture)]);
                if (c != 0) return new(false, "Volume change failed: " + e);
                if (clamped > 0 && mute == null) PlatformInfo.Run("wpctl", ["set-mute", "@DEFAULT_AUDIO_SINK@", "0"]);
            }
            if (mute is { } m) PlatformInfo.Run("wpctl", ["set-mute", "@DEFAULT_AUDIO_SINK@", m ? "1" : "0"]);
        }
        else if (PlatformInfo.HasTool("pactl"))
        {
            if (level is { } l)
            {
                var clamped = Math.Clamp(l, 0, 100);
                var (c, _, e) = PlatformInfo.Run("pactl", ["set-sink-volume", "@DEFAULT_SINK@", $"{clamped}%"]);
                if (c != 0) return new(false, "Volume change failed: " + e);
                if (clamped > 0 && mute == null) PlatformInfo.Run("pactl", ["set-sink-mute", "@DEFAULT_SINK@", "0"]);
            }
            if (mute is { } m) PlatformInfo.Run("pactl", ["set-sink-mute", "@DEFAULT_SINK@", m ? "1" : "0"]);
        }
        else return new(false, "No PipeWire (wpctl) or PulseAudio (pactl) mixer is available.");

        var (now, off) = Read();
        var ok = (level == null || Math.Abs(now - Math.Clamp(level.Value, 0, 100)) <= 2) && (mute == null || off == mute);
        return new(true, off ? "Muted." : mute == false && level == null ? $"Sound is on, at {now} percent." : $"Volume {now} percent.", ok, new { now, off });
    }
}

public static class Arrange
{
    public static Task<bool> Maximize(nint h, CancellationToken c = default) =>
        Task.FromResult(PlatformInfo.IsX11 && PlatformInfo.Run("wmctrl", ["-ir", $"0x{h:x}", "-b", "add,maximized_vert,maximized_horz"]).Code == 0);
    public static Task<bool> Half(nint h, bool left, CancellationToken c = default) => Task.FromResult(false);
    public static Task<bool> Desktop(bool show) =>
        Task.FromResult(PlatformInfo.IsX11 && PlatformInfo.Run("wmctrl", ["-k", show ? "on" : "off"]).Code == 0);
}

/// <summary>Global key grabs use GNOME custom keybindings by default, with an automatic X11 passive-grab fallback if GNOME media-keys is inactive.</summary>
public sealed class Hotkeys : IDisposable
{
    Process? _proc;
    readonly CancellationTokenSource _cts = new();
    public bool Ready { get; private set; }
    public bool FallbackActive { get; private set; }

    public static bool GsdMediaKeysRunning() =>
        PlatformInfo.HasTool("pgrep") &&
        (PlatformInfo.Run("pgrep", ["-x", "gsd-media-keys"], 1000).Code == 0 ||
         PlatformInfo.Run("pgrep", ["-x", "gnome-shell"], 1000).Code == 0);

    static string? FindScript(string name)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "scripts", name);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    public Hotkeys(params (uint Vk, Action Do)[] keys)
    {
        if (!PlatformInfo.IsX11) return;
        var force = Environment.GetEnvironmentVariable("ZANGETSU_X11_GRAB") == "1";
        var gsd = GsdMediaKeysRunning();
        if (!force && gsd)
        {
            Ready = true;
            return;
        }
        var script = FindScript("zangetsu-hotkeys.py");
        var py = PlatformInfo.FindTool("python3");
        if (script == null || py == null) return;
        try
        {
            var psi = new ProcessStartInfo(py)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add(script);
            _proc = Process.Start(psi);
            if (_proc == null) return;
            FallbackActive = true;
            var stopAction = keys.Length > 0 ? keys[0].Do : null;
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!_cts.IsCancellationRequested && _proc is { HasExited: false })
                    {
                        var line = await _proc.StandardOutput.ReadLineAsync(_cts.Token);
                        if (line == null) break;
                        if (line.StartsWith("READY", StringComparison.Ordinal)) Ready = true;
                        else if (line.StartsWith("EVENT stop", StringComparison.Ordinal)) stopAction?.Invoke();
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception) { }
            });
            Ready = true;
        }
        catch (Exception) { Ready = false; }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { if (_proc is { HasExited: false }) { _proc.Kill(true); _proc.WaitForExit(300); } } catch (Exception) { }
        try { _proc?.Dispose(); } catch (Exception) { }
        _proc = null;
    }
}

/// <summary>Linux / Zorin OS action execution layer. Uses safe ArgumentList launches and honest Wayland/headless boundaries.</summary>
public sealed class HandsService(IPointer? pointer = null)
{
    readonly IPointer? _pointer = pointer;
    static readonly HashSet<string> Web = ["chrome", "google-chrome", "msedge", "firefox", "brave", "brave-browser", "opera", "vivaldi", "arc", "zen"];
    static readonly HashSet<string> Safe = [.. ".pdf .doc .docx .odt .rtf .txt .md .csv .tsv .xls .xlsx .ods .ppt .pptx .odp .png .jpg .jpeg .gif .webp .bmp .tif .tiff .heic .svg .psd .ai .mp4 .mkv .mov .webm .avi .flv .m4v .mp3 .wav .m4a .flac .ogg .aac .srt .vtt .zip .log .json .prproj .aep .drp .blend .epub".Split(' ')];
    static readonly Dictionary<string, string> Nick = new()
    {
        ["vs code"] = "visual studio code", ["vscode"] = "visual studio code", ["code"] = "visual studio code",
        ["chrome"] = "google chrome", ["obs"] = "obs studio", ["calc"] = "calculator",
        ["explorer"] = "files", ["file explorer"] = "files", ["terminal"] = "terminal",
        ["क्रोम"] = "google chrome", ["फाइलें"] = "files",
    };

    public static bool InputArmed { get; set; }
    public static bool PowerArmed { get; set; }
    static readonly Outcome Unarmed = new(false, "Power control is off in this copy of ZANGETSU.");
    static readonly Outcome NoInput = new(false, "Control of windows is off in this copy of ZANGETSU.");
    static readonly Outcome WaylandMsg = new(false, "GNOME Wayland does not allow direct window control without a portal helper. Run under X11 or bind shortcuts manually.");

    public static bool Browser(nint h) => Web.Contains(Desk.Of(h).App.ToLowerInvariant());
    public static bool Openable(string path) => Directory.Exists(path) || Safe.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static List<(string Name, string Id)> Apps()
    {
        var dirs = new[]
        {
            "/usr/share/applications",
            "/usr/local/share/applications",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/share/applications"),
            "/var/lib/flatpak/exports/share/applications",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/share/flatpak/exports/share/applications"),
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<(string Name, string Id)>();
        foreach (var dir in dirs.Where(Directory.Exists))
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*.desktop"); } catch (Exception) { continue; }
            foreach (var f in files)
            {
                string? name = null; bool noDisplay = false;
                try
                {
                    var inEntry = false;
                    foreach (var raw in File.ReadLines(f))
                    {
                        var l = raw.Trim();
                        if (l.StartsWith('[')) { inEntry = l == "[Desktop Entry]"; continue; }
                        if (!inEntry) continue;
                        if (l.StartsWith("Name=") && name == null) name = l[5..].Trim();
                        if (l.Equals("NoDisplay=true", StringComparison.OrdinalIgnoreCase)) noDisplay = true;
                    }
                }
                catch (Exception) { continue; }
                var id = Path.GetFileNameWithoutExtension(f);
                if (!noDisplay && !string.IsNullOrWhiteSpace(name) && seen.Add(name)) list.Add((name, id));
            }
        }
        return list;
    }

    public Task<Outcome> Open(string app, CancellationToken c = default)
    {
        var q = Match.Norm(app); if (Nick.TryGetValue(q, out var full)) q = full;
        if (Desk.Find(q) is { } up && Match.Score(q, Desk.Name(up)) >= .9)
            return Desk.Focus(up.Handle, c).ContinueWith(t => new Outcome(t.Result, t.Result ? $"{Desk.Name(up)} is in front." : $"{Desk.Name(up)} is already open.", t.Result));
        var hits = Apps().Select(a => (a, s: Match.Score(q, a.Name))).Where(x => x.s >= .74).OrderByDescending(x => x.s).ThenBy(x => x.a.Name.Length).ToList();
        if (hits.Count == 0) return Task.FromResult(new Outcome(false, $"I can't find an app called {app}."));
        var pick = hits[0].a;
        var launcher = PlatformInfo.FindTool("gtk-launch");
        if (launcher == null) return Task.FromResult(new Outcome(false, "gtk-launch is not available on this system."));
        var psi = new ProcessStartInfo(launcher) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
        psi.ArgumentList.Add(pick.Id);
        Process.Start(psi)?.Dispose();
        return Task.FromResult(new Outcome(true, $"Started {pick.Name}.", false, new { pick.Id, session = PlatformInfo.Session }));
    }

    public Task<Outcome> Browse(string url, CancellationToken c = default)
    {
        if (!Uri.TryCreate(url.Contains("://") ? url : "https://" + url, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http"))
            return Task.FromResult(new Outcome(false, "That isn't a web address I can open."));
        var opener = PlatformInfo.FindTool("xdg-open");
        if (opener == null) return Task.FromResult(new Outcome(false, "xdg-open is not available on this system."));
        var psi = new ProcessStartInfo(opener) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
        psi.ArgumentList.Add(u.AbsoluteUri);
        Process.Start(psi)?.Dispose();
        return Task.FromResult(new Outcome(true, $"Asked your browser to open {u.Host}.", false, new { host = u.Host }));
    }

    public Task<Outcome> OpenFile(string path, CancellationToken c = default)
    {
        var name = Path.GetFileName(path.TrimEnd('\\', '/'));
        if (!Directory.Exists(path) && !File.Exists(path)) return Task.FromResult(new Outcome(false, $"{name} isn't there any more."));
        var opener = PlatformInfo.FindTool("xdg-open");
        if (opener == null) return Task.FromResult(new Outcome(false, "xdg-open is not available on this system."));
        var target = Openable(path) ? path : Path.GetDirectoryName(path) ?? path;
        var psi = new ProcessStartInfo(opener) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
        psi.ArgumentList.Add(target);
        Process.Start(psi)?.Dispose();
        return Task.FromResult(Openable(path)
            ? new Outcome(true, $"Asked the system to open {name}.", false, new { path })
            : new Outcome(true, $"{name} could run code, so I'm showing its folder instead.", false, new { folder = target }));
    }

    public static Task<(bool Playing, string Title)?> Playing()
    {
        if (!InputArmed || !PlatformInfo.HasTool("playerctl")) return Task.FromResult<(bool, string)?>(null);
        var (sc, st, _) = PlatformInfo.Run("playerctl", ["status"]);
        if (sc != 0) return Task.FromResult<(bool, string)?>(null);
        var (_, title, _) = PlatformInfo.Run("playerctl", ["metadata", "title"]);
        return Task.FromResult<(bool, string)?>((st.Equals("Playing", StringComparison.OrdinalIgnoreCase), title));
    }

    public static Task<Outcome> Media(bool play, CancellationToken c = default)
    {
        if (!InputArmed) return Task.FromResult(new Outcome(false, "Nothing is playing."));
        if (!PlatformInfo.HasTool("playerctl")) return Task.FromResult(new Outcome(false, "playerctl isn't installed for media control on Linux."));
        var (code, _, err) = PlatformInfo.Run("playerctl", [play ? "play" : "pause"]);
        return Task.FromResult(code == 0 ? new Outcome(true, play ? "Playing." : "Paused.", true) : new Outcome(false, string.IsNullOrWhiteSpace(err) ? "Nothing is playing." : err));
    }

    public static Task<Outcome> Skip(bool next, CancellationToken c = default)
    {
        if (!InputArmed || !PlatformInfo.HasTool("playerctl")) return Task.FromResult(new Outcome(false, "playerctl isn't installed for media control on Linux."));
        var (code, _, err) = PlatformInfo.Run("playerctl", [next ? "next" : "previous"]);
        return Task.FromResult(code == 0 ? new Outcome(true, next ? "Skipped to next." : "Went to previous.", false) : new Outcome(false, err));
    }

    public static Task<Outcome> Seek(double seconds, CancellationToken c = default)
    {
        if (!InputArmed || !PlatformInfo.HasTool("playerctl")) return Task.FromResult(new Outcome(false, "playerctl isn't installed for media control on Linux."));
        var arg = seconds >= 0 ? $"{seconds:0.##}+" : $"{Math.Abs(seconds):0.##}-";
        var (code, _, err) = PlatformInfo.Run("playerctl", ["position", arg]);
        return Task.FromResult(code == 0 ? new Outcome(true, $"{(seconds >= 0 ? "Forward" : "Back")} {Math.Abs(seconds):0} seconds.", false) : new Outcome(false, err));
    }

    public static async Task<string?> Started(string? before, TimeSpan wait, CancellationToken c)
    {
        for (var w = Stopwatch.StartNew(); w.Elapsed < wait;)
        {
            if (await Playing() is { Playing: true, Title: { Length: > 0 } t } && t != before) return t;
            await Task.Delay(250, c);
        }
        return null;
    }

    public static Outcome Lock() => !PowerArmed ? Unarmed : PlatformInfo.Run("loginctl", ["lock-session"]).Code == 0 ? new(true, "Locked.", true) : new(false, "Could not lock session with loginctl.");
    public static Outcome Sleep() { if (!PowerArmed) return Unarmed; _ = Task.Delay(1500).ContinueWith(_ => PlatformInfo.Run("systemctl", ["suspend"])); return new(true, "Going to sleep.", false); }
    public static Outcome Power(string switches, string said)
    {
        if (!PowerArmed) return Unarmed;
        var args = switches.Contains("/r") ? new[] { "reboot" } : switches.Contains("/s") ? new[] { "poweroff" } : new[] { "status" };
        var (code, _, err) = PlatformInfo.Run("systemctl", args);
        return code == 0 ? new(true, said, true) : new(false, "systemctl refused: " + err);
    }

    List<Target> _numbered = [];

    static readonly HashSet<string> ProtectedApps =
    [
        "1password", "bitwarden", "keepass", "keepassxc", "seahorse",
        "gnome-keyring", "gnome-keyring-daemon", "polkit",
        "polkit-gnome-authentication-agent-1", "gcr-prompter",
        "pinentry", "pinentry-gtk-2", "pinentry-gnome3",
        "lastpass", "dashlane", "enpass", "proton-pass"
    ];

    public static Func<bool>? PasswordFieldCheck { get; set; }
    public static HashSet<string> CustomBlockedCombos { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsProtectedWindow(Win32Window? w)
    {
        if (w == null) return false;
        var app = w.App.ToLowerInvariant();
        var title = w.Title.ToLowerInvariant();
        if (ProtectedApps.Any(p => app.Contains(p, StringComparison.Ordinal))) return true;
        if (title.Contains("1password", StringComparison.Ordinal) ||
            title.Contains("bitwarden", StringComparison.Ordinal) ||
            title.Contains("keepass", StringComparison.Ordinal) ||
            title.Contains("unlock keyring", StringComparison.Ordinal) ||
            title.Contains("unlock login keyring", StringComparison.Ordinal))
            return true;
        return false;
    }

    public static string? CheckSafeCombo(string combo)
    {
        var mapped = MapX11Combo(combo);
        if (mapped.Length == 0) return $"Invalid key combination “{combo}”.";
        var tokens = mapped.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.ToLowerInvariant()).ToHashSet();
        if (tokens.Contains("ctrl") && tokens.Contains("alt"))
            return "I don't press ctrl+alt system combinations.";
        if ((tokens.Contains("super_l") || tokens.Contains("super_r")) && tokens.Contains("alt"))
            return "I don't press ZANGETSU's own global hotkeys.";
        if (CustomBlockedCombos.Contains(mapped) || CustomBlockedCombos.Contains(combo.Trim()))
            return "I don't press ZANGETSU's own hotkeys.";
        return null;
    }

    public static string? GuardWindow(nint window = 0)
    {
        if (!InputArmed) return NoInput.Message;
        var front = Desk.Front();
        if (Desk.IsOwn(front) && window == 0)
            return "That's ZANGETSU's own window; only you can press things there.";
        if (IsProtectedWindow(front))
            return $"{Desk.Name(front!)} is a protected password or security window, so I leave it to you.";
        var h = window != 0 ? window : Desk.Working()?.Handle ?? 0;
        if (h != 0)
        {
            var w = Desk.Of(h);
            if (Desk.IsOwn(w)) return "That's ZANGETSU's own window; only you can press things there.";
            if (IsProtectedWindow(w)) return $"{Desk.Name(w)} is a protected password or security window, so I leave it to you.";
        }
        return null;
    }

    public static Action<bool, int, int>? PointerInFlightChanged;
    static int _pointerInFlight;
    public static bool PointerActionInFlight => Volatile.Read(ref _pointerInFlight) > 0;

    static void BeginPointerAction(int targetX, int targetY)
    {
        if (Interlocked.Increment(ref _pointerInFlight) == 1)
            try { PointerInFlightChanged?.Invoke(true, targetX, targetY); } catch (Exception) { }
    }

    static void EndPointerAction()
    {
        if (Interlocked.Decrement(ref _pointerInFlight) <= 0)
        {
            Volatile.Write(ref _pointerInFlight, 0);
            try { PointerInFlightChanged?.Invoke(false, 0, 0); } catch (Exception) { }
        }
    }

    public static Outcome MoveTo(int x, int y)
    {
        if (!InputArmed) return NoInput;
        if (!PlatformInfo.IsX11 || !PlatformInfo.HasTool("xdotool")) return WaylandMsg;
        BeginPointerAction(x, y);
        try
        {
            var r = PlatformInfo.Run("xdotool", ["mousemove", "--sync", x.ToString(), y.ToString()]);
            return r.Code == 0 ? new(true, $"Moved pointer to ({x}, {y}).", true) : new(false, r.Err);
        }
        finally { EndPointerAction(); }
    }

    public static Outcome ClickAt(int x, int y, int button = 1, nint window = 0, int repeat = 1)
    {
        if (GuardWindow(window) is { } blocked) return new(false, blocked);
        if (Desk.IsPointInOwnWindow(x, y)) return new(false, "That point is inside ZANGETSU's own window; only you can press things there.");
        if (!PlatformInfo.IsX11 || !PlatformInfo.HasTool("xdotool")) return WaylandMsg;
        BeginPointerAction(x, y);
        try
        {
            var args = repeat > 1
                ? new[] { "mousemove", "--sync", x.ToString(), y.ToString(), "click", "--repeat", Math.Clamp(repeat, 1, 3).ToString(), "--delay", "60", button.ToString() }
                : new[] { "mousemove", "--sync", x.ToString(), y.ToString(), "click", button.ToString() };
            var r = PlatformInfo.Run("xdotool", args);
            return r.Code == 0 ? new(true, $"Clicked at ({x}, {y}).", true) : new(false, r.Err);
        }
        finally { EndPointerAction(); }
    }

    public async Task<(Target? Best, List<Target> Others)> Find(string label, nint window = 0, bool fields = false, bool ocr = true, CancellationToken c = default)
    {
        if (!PlatformInfo.IsX11) return (null, []);
        var appName = window != 0 ? Desk.Of(window).App : "";
        var a11y = await LinuxVision.A11yTreeAsync(appName, 140, c);
        if (a11y.Count > 0)
        {
            var targets = a11y
                .Where(e => !e.IsPassword && (!fields || e.Kind is "text" or "entry" or "combo_box"))
                .Select(e => new Target(e.Name, e.Kind, e.X, e.Y, e.W, e.H, 1.0, "atspi") { Window = window })
                .ToList();
            var (best, others) = Choose(label, targets, .62);
            if (best != null || others.Count > 1) return (best, others);
        }
        if (!ocr) return (null, []);
        var words = await Ocr.Read(window);
        if (words.Count == 0) return (null, []);
        var ocrTargets = Ocr.ToTargets(words, window);
        return Choose(label, ocrTargets);
    }

    public static List<string> Labels(nint h, int limit = 80) => [];

    public async Task<Outcome> Press(string label, nint window = 0, CancellationToken c = default)
    {
        if (GuardWindow(window) is { } blocked) return new(false, blocked);
        if (!PlatformInfo.IsX11 || !PlatformInfo.HasTool("xdotool")) return WaylandMsg;
        var (best, others) = await Find(label, window, false, true, c);
        if (best != null) return await Press(best, c);
        return others.Count > 1
            ? new(false, $"Several matches fit “{label}”: " + string.Join(" | ", others.Take(4).Select(o => o.Name)))
            : new(false, $"Could not locate “{label}” on screen via AT-SPI or OCR. Call screen_look to click using [y, x] coordinates.");
    }

    public async Task<Outcome> Press(Target t, CancellationToken c = default)
    {
        if (GuardWindow(t.Window) is { } blocked) return new(false, blocked);
        if (!PlatformInfo.IsX11 || !PlatformInfo.HasTool("xdotool")) return WaylandMsg;
        if (t.Window != 0 && Desk.Front()?.Handle != t.Window)
            await Desk.FocusWithTimeout(t.Window, 2000, c);
        var ms = _pointer?.Move(t.Cx, t.Cy) ?? 0;
        _pointer?.Mark("ring", t, t.Name);
        if (ms > 0) try { await Task.Delay(Math.Min(ms, 450), c); } catch (OperationCanceledException) { _pointer?.Clear(); throw; }
        _pointer?.Press();
        var res = ClickAt(t.Cx, t.Cy, 1, t.Window);
        _ = Task.Delay(650).ContinueWith(_ => _pointer?.Clear());
        return res.Ok ? new(true, $"Clicked “{t.Name}”.", true, new { t.Cx, t.Cy }) : res;
    }

    public async Task<Outcome> Show(string label, string? caption = null, string kind = "ring", nint window = 0, CancellationToken c = default)
    {
        if (!PlatformInfo.IsX11) { _pointer?.Clear(); return new(false, $"Target highlighting requires X11 (current session: {PlatformInfo.Session})."); }
        var (best, _) = await Find(label, window, false, true, c);
        if (best == null) { _pointer?.Clear(); return new(false, $"Could not locate “{label}” on screen."); }
        _pointer?.Move(best.Cx, best.Cy);
        _pointer?.Mark(kind, best, caption ?? best.Name);
        return new(true, $"Highlighted “{best.Name}”.", true, new { best.Cx, best.Cy });
    }

    public static string MapX11Combo(string combo)
    {
        if (string.IsNullOrWhiteSpace(combo)) return "";
        var parts = combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return "";
        var mapped = new List<string>(parts.Length);
        foreach (var raw in parts)
        {
            var k = raw.ToLowerInvariant();
            var tok = k switch
            {
                "ctrl" or "control" => "ctrl",
                "alt" => "alt",
                "shift" => "shift",
                "win" or "meta" or "super" or "super_l" => "Super_L",
                "super_r" => "Super_R",
                "enter" or "return" => "Return",
                "esc" or "escape" => "Escape",
                "tab" => "Tab",
                "left" => "Left",
                "right" => "Right",
                "up" => "Up",
                "down" => "Down",
                "backspace" => "BackSpace",
                "delete" or "del" => "Delete",
                "pageup" or "page_up" or "pgup" => "Page_Up",
                "pagedown" or "page_down" or "pgdn" => "Page_Down",
                "home" => "Home",
                "end" => "End",
                "space" or "spacebar" => "space",
                "plus" => "plus",
                "minus" => "minus",
                "f1" or "f2" or "f3" or "f4" or "f5" or "f6" or "f7" or "f8" or "f9" or "f10" or "f11" or "f12" => "F" + k[1..],
                _ when raw.Length == 1 && char.IsLetterOrDigit(raw[0]) => k,
                _ => raw,
            };
            mapped.Add(tok);
        }
        return string.Join('+', mapped);
    }

    public async Task<Outcome> Type(string text, string? field = null, nint window = 0, CancellationToken c = default)
    {
        if (GuardWindow(window) is { } blocked) return new(false, blocked);
        if (PasswordFieldCheck?.Invoke() == true) return new(false, "That looks like a password field. Please type it yourself.");
        if (!PlatformInfo.IsX11 || !PlatformInfo.HasTool("xdotool")) return WaylandMsg;
        var target = window != 0 ? window : Desk.Working()?.Handle ?? 0;
        if (target != 0)
        {
            if (!await Desk.FocusWithTimeout(target, 2500, c)) return new(false, "Could not focus the target window before typing.");
        }
        if (PasswordFieldCheck?.Invoke() == true) return new(false, "That's a password field. Please type it yourself.");
        var r = PlatformInfo.Run("xdotool", ["type", "--clearmodifiers", "--delay", "12", "--", text], Math.Max(4000, text.Length * 25));
        return r.Code == 0 && !HasXdotoolKeyError(r.Err) ? new(true, "Typed.", true) : new(false, r.Err.Length > 0 ? r.Err : "Typing failed.");
    }

    static bool HasXdotoolKeyError(string err) =>
        !string.IsNullOrWhiteSpace(err) &&
        (err.Contains("No such key name", StringComparison.OrdinalIgnoreCase) ||
         err.Contains("Unknown", StringComparison.OrdinalIgnoreCase));

    public async Task<Outcome> Keys(string combo, nint window = 0, CancellationToken c = default)
    {
        if (GuardWindow(window) is { } blocked) return new(false, blocked);
        if (CheckSafeCombo(combo) is { } unsafeMsg) return new(false, unsafeMsg);
        if (!PlatformInfo.IsX11 || !PlatformInfo.HasTool("xdotool")) return WaylandMsg;
        var mapped = MapX11Combo(combo);
        var target = window != 0 ? window : Desk.Working()?.Handle ?? 0;
        if (target != 0)
        {
            if (!await Desk.FocusWithTimeout(target, 2500, c)) return new(false, "Could not focus the target window before pressing keys.");
        }
        var r = PlatformInfo.Run("xdotool", ["key", "--clearmodifiers", "--delay", "25", mapped]);
        if (r.Code != 0 || HasXdotoolKeyError(r.Err))
            return new(false, r.Err.Length > 0 ? r.Err : $"Failed to send key “{mapped}”.");
        return new(true, $"Sent {mapped}.", true, new { combo, mapped });
    }

    public async Task<Sight> Look(nint h, CancellationToken c = default, bool show = false, bool raise = false)
    {
        var sw = Stopwatch.StartNew();
        var title = Desk.Of(h).Title;
        var words = PlatformInfo.IsX11 ? await Ocr.Read(h) : [];
        var things = Ocr.ToTargets(words, h).Where(t => t.Kind == "text").Take(60).ToList();
        _numbered = things;
        return new Sight(h, title, things, DateTime.UtcNow, sw.ElapsedMilliseconds) { Texts = things, All = things };
    }

    public static async Task<List<T>?> Within<T>(Func<List<T>> ask, int ms, CancellationToken c) { try { return await Task.Run(ask, c).WaitAsync(TimeSpan.FromMilliseconds(ms), c); } catch (TimeoutException) { return null; } }
    public Target? Numbered(int n) => n >= 1 && n <= _numbered.Count ? _numbered[n - 1] : null;
    public async Task<List<string>> Text(nint h) => (await Ocr.Read(h)).GroupBy(w => w.Line).Select(g => string.Join(' ', g.OrderBy(w => w.X).Select(w => w.Text))).ToList();

    /// <summary>Finds what the owner described. Two equally good answers come back as a question, never as a guess.</summary>
    public static (Target? Best, List<Target> Others) Choose(string said, IEnumerable<Target> things, double least = .68)
    {
        var l = things.Select(t => t with { Score = Math.Max(Match.Score(said, t.Name), Onscreen.Fits(said, t.Name)) }).Where(t => t.Score >= least).OrderByDescending(t => t.Score).ThenBy(t => t.Y).ToList();
        if (l.Count == 0) return (null, []);
        if (l.Any(t => !t.Frame)) l.RemoveAll(t => t.Frame);
        if (l.Any(t => t.Kind is not ("row" or "text") && l[0].Score - t.Score < .03)) l.RemoveAll(t => t.Kind is "row" or "text");
        var ties = l.Where(t => l[0].Score - t.Score < .03).ToList();
        return ties.Count > 1 ? (null, ties) : (l[0], [.. l.Skip(1).Take(4)]);
    }

    public async Task<(Target? Best, List<Target> Others, int Screens)> Hunt(string said, nint h, int screens, CancellationToken c = default)
    {
        if (!PlatformInfo.IsX11) return (null, [], 0);
        for (var i = 0; i < Math.Max(1, Math.Min(screens, 5)); i++)
        {
            var (best, others) = await Find(said, h, false, true, c);
            if (best != null || others.Count > 1) return (best, others, i + 1);
            if (!InputArmed) break;
            await Scroll(true, 0.75, h, c);
            await Task.Delay(260, c);
        }
        return (null, [], Math.Max(1, Math.Min(screens, 5)));
    }

    public Task<Outcome> Scroll(bool down, double pages, nint window, CancellationToken c = default)
    {
        if (GuardWindow(window) is { } blocked) return Task.FromResult(new Outcome(false, blocked));
        if (!PlatformInfo.IsX11 || !PlatformInfo.HasTool("xdotool")) return Task.FromResult(WaylandMsg);
        var btn = down ? "5" : "4";
        var count = Math.Max(1, (int)Math.Round(pages * 4));
        _pointer?.Scroll(0, 0, down);
        var r = PlatformInfo.Run("xdotool", ["click", "--repeat", count.ToString(), btn]);
        return Task.FromResult(r.Code == 0 ? new Outcome(true, down ? "Scrolled down." : "Scrolled up.", false) : new Outcome(false, r.Err));
    }

    public Task<Outcome> ScrollEnd(bool down, nint window, CancellationToken c = default) => Keys(down ? "End" : "Home", window, c);
    public Task<Outcome> PressBest(string words, nint window, CancellationToken c) => Press(words, window, c);
}

/// <summary>Runs XInput2 physical kill-switch monitor (scripts/zangetsu-killswitch.py) only while BANKAI is active.</summary>
public sealed class KillSwitchMonitor(Action<string> onKill) : IDisposable
{
    Process? _proc;
    readonly Lock _gate = new();
    bool _disposed;

    static string? ScriptPath()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "scripts", "zangetsu-killswitch.py");
            if (File.Exists(p)) return p;
        }
        var cwd = Path.Combine(Environment.CurrentDirectory, "scripts", "zangetsu-killswitch.py");
        return File.Exists(cwd) ? cwd : null;
    }

    public void Arm()
    {
        if (!PlatformInfo.IsX11) return;
        lock (_gate)
        {
            if (_disposed || _proc is { HasExited: false }) return;
            var script = ScriptPath();
            var py = PlatformInfo.FindTool("python3");
            if (script == null || py == null) return;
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
                psi.Environment["ZANGETSU_KILLSWITCH_MANAGED"] = "1";
                psi.ArgumentList.Add(script);
                _proc = Process.Start(psi);
                if (_proc == null) return;
                var p = _proc;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        while (!p.HasExited)
                        {
                            var line = await p.StandardOutput.ReadLineAsync();
                            if (line == null) break;
                            if (line.StartsWith("KILL ", StringComparison.Ordinal))
                                onKill(line[5..].Trim());
                        }
                    }
                    catch (Exception) { }
                });
            }
            catch (Exception) { }
        }
    }

    public void SetPointerInFlight(bool active, int targetX, int targetY)
    {
        lock (_gate)
        {
            if (_proc is not { HasExited: false } p) return;
            try
            {
                p.StandardInput.WriteLine(active ? $"ARM_POINTER {targetX} {targetY}" : "DISARM_POINTER");
                p.StandardInput.Flush();
            }
            catch (Exception) { }
        }
    }

    public void Disarm()
    {
        lock (_gate)
        {
            try { if (_proc is { HasExited: false }) { _proc.Kill(true); _proc.WaitForExit(300); } } catch (Exception) { }
            try { _proc?.Dispose(); } catch (Exception) { }
            _proc = null;
        }
    }

    public void Dispose()
    {
        lock (_gate) { _disposed = true; }
        Disarm();
    }
}
