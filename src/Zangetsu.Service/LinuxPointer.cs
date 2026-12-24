#if !WINDOWS
using System.Diagnostics;
using System.Text.Json;
using Zangetsu.Core;
using Zangetsu.Hands;

namespace Zangetsu.Service;

/// <summary>
/// Manages the optional Linux X11 click-through AI cursor overlay (scripts/zangetsu-pointer.py).
/// Communicates solely over stdin JSON lines — zero network ports, zero Wayland bypass.
/// </summary>
public sealed class LinuxPointerOverlay : IDisposable
{
    Process? _proc;
    StreamWriter? _stdin;
    readonly Lock _gate = new();
    bool _disposed;
    bool _bankai;

    public static string? ScriptPath()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "scripts", "zangetsu-pointer.py");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    public static bool HasGtk()
    {
        if (!PlatformInfo.HasTool("python3")) return false;
        var (code, _, _) = PlatformInfo.Run("python3", ["-c", "import gi; gi.require_version('Gtk','3.0'); import cairo"], 3000);
        return code == 0;
    }

    public static object Info()
    {
        var hasScript = ScriptPath() != null;
        var hasXdo = PlatformInfo.HasTool("xdotool");
        var hasGtk = PlatformInfo.IsX11 && HasGtk();
        var ready = PlatformInfo.IsX11 && hasScript && hasGtk;
        var note = ready
            ? "X11 AI cursor overlay ready (click-through GTK3/Cairo)."
            : !PlatformInfo.IsX11
                ? $"Session is '{PlatformInfo.Session}'. Global AI cursor requires 'Zorin Desktop on Xorg' at login."
                : !hasScript
                    ? "scripts/zangetsu-pointer.py was not found."
                    : "Install python3-gi gir1.2-gtk-3.0 python3-cairo for the visible AI cursor.";
        return new { ready, hasXdotool = hasXdo, hasGtk, hasScript, note };
    }

    public void Send(string eventName, object? payload)
    {
        if (_disposed || !PlatformInfo.IsX11) return;
        object? cmd = eventName switch
        {
            "pointer.move" => Extract(payload, el => new { op = "move", x = el.Num("x") ?? 0, y = el.Num("y") ?? 0, ms = el.Num("ms") ?? 280 }),
            "pointer.press" => new { op = "press" },
            "pointer.scroll" => Extract(payload, el => new { op = "scroll", x = el.Num("x") ?? 0, y = el.Num("y") ?? 0, down = el.Bool("down") != false }),
            "pointer.mark" => Extract(payload, el => new { op = "mark", kind = el.Str("kind") ?? "ring", x = el.Num("x") ?? 0, y = el.Num("y") ?? 0, w = el.Num("w") ?? 40, h = el.Num("h") ?? 24, label = el.Str("label") ?? "" }),
            "pointer.clear" => Extract(payload, el => new { op = "clear", now = el.Bool("now") == true }),
            "pointer.mode" => Extract(payload, el => { _bankai = el.Bool("bankai") == true; return new { op = "mode", bankai = _bankai }; }),
            _ => null,
        };
        if (cmd == null) return;
        lock (_gate)
        {
            if (_disposed) return;
            if (!EnsureRunning()) return;
            try
            {
                _stdin!.WriteLine(Json.Write(cmd));
                _stdin.Flush();
            }
            catch (Exception)
            {
                StopLocked();
            }
        }
    }

    static object? Extract(object? payload, Func<JsonElement, object> map)
    {
        if (payload == null) return map(Json.Element(new { }));
        return map(Json.Element(payload));
    }

    bool EnsureRunning()
    {
        if (_proc is { HasExited: false } && _stdin != null) return true;
        var script = ScriptPath();
        var py = PlatformInfo.FindTool("python3");
        if (script == null || py == null) return false;
        try
        {
            var psi = new ProcessStartInfo(py)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add(script);
            var p = Process.Start(psi);
            if (p == null) return false;
            Desk.Own.Add((uint)p.Id);
            _proc = p;
            _stdin = p.StandardInput;
            _stdin.WriteLine(Json.Write(new { op = "mode", bankai = _bankai }));
            _stdin.Flush();
            return true;
        }
        catch (Exception) { StopLocked(); return false; }
    }

    void StopLocked()
    {
        try { _stdin?.WriteLine("{\"op\":\"quit\"}"); _stdin?.Flush(); } catch (Exception) { }
        try { _stdin?.Dispose(); } catch (Exception) { }
        try { if (_proc is { HasExited: false }) { _proc.Kill(true); _proc.WaitForExit(500); } } catch (Exception) { }
        try { _proc?.Dispose(); } catch (Exception) { }
        _stdin = null;
        _proc = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            StopLocked();
        }
    }
}
#endif
