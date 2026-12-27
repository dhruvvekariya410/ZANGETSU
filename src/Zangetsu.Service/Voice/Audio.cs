using System.Runtime.InteropServices;
using Zangetsu.Service;

namespace Zangetsu.Voice;

#if WINDOWS
/// <summary>Just enough of the Windows audio interfaces to capture and play without another dependency.</summary>
static class Wasapi
{
    [StructLayout(LayoutKind.Sequential, Pack = 2)] public struct Format { public ushort Tag, Channels; public uint Rate, Bytes; public ushort Align, Bits, Extra; }
    public static Format Pcm16(int rate) => new() { Tag = 1, Channels = 1, Rate = (uint)rate, Bytes = (uint)rate * 2, Align = 2, Bits = 16 };
    [StructLayout(LayoutKind.Sequential)] public struct Props { public uint Size; public int Offload, Category; public int Options; }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class Enumerator;
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IEnumerator { void EnumEndpoints(); [PreserveSig] int GetDefault(int flow, int role, out IDevice d); [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice d); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] public interface IDevice { [PreserveSig] int Activate(ref Guid iid, int ctx, nint p, [MarshalAs(UnmanagedType.IUnknown)] out object o); [PreserveSig] int OpenStore(int mode, out IStore s); [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id); [PreserveSig] int GetState(out int state); }
    [StructLayout(LayoutKind.Sequential)] public struct Key { public Guid Fmt; public int Pid; }
    [StructLayout(LayoutKind.Sequential)] public struct Variant { public ushort Vt, R1, R2, R3; public nint P, Q; }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] public interface IStore { void Count(); void At(); [PreserveSig] int Get(ref Key k, out Variant v); }
    [ComImport, Guid("726778CD-F60A-4EDA-82DE-E47610CD78AA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IClient
    {
        [PreserveSig] int Initialize(int share, uint flags, long buffer, long period, ref Format f, nint session); [PreserveSig] int GetBufferSize(out uint n); [PreserveSig] int GetLatency(out long l); [PreserveSig] int GetPadding(out uint n); [PreserveSig] int IsSupported(int share, ref Format f, out nint closest); [PreserveSig] int GetMix(out nint f); [PreserveSig] int GetPeriod(out long d, out long m);
        [PreserveSig] int Start(); [PreserveSig] int Stop(); [PreserveSig] int Reset(); [PreserveSig] int SetEvent(nint h); [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        [PreserveSig] int IsOffload(int cat, out int b); [PreserveSig] int SetProps(ref Props p); [PreserveSig] int GetSizeLimits(ref Format f, int e, out long a, out long b);
    }
    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] public interface ICapture { [PreserveSig] int Get(out nint data, out uint frames, out uint flags, out ulong pos, out ulong qpc); [PreserveSig] int Release(uint n); [PreserveSig] int Next(out uint n); }
    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] public interface IRender { [PreserveSig] int Get(uint n, out nint data); [PreserveSig] int Release(uint n, uint flags); }
    [StructLayout(LayoutKind.Sequential)] struct Effect { public Guid Id; public int CanSet, State; }
    [ComImport, Guid("4460B3AE-4B44-4527-8676-7548A8ACD260"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IEffects { void Reg(); void Unreg(); [PreserveSig] int Get(out nint e, out uint n); }

    public const uint Event = 0x40000, Convert = 0x80000000 | 0x08000000, Loopback = 0x20000;
    static IDevice Device(int flow, string? id) { var e = (IEnumerator)new Enumerator(); IDevice d; var r = id is { Length: > 0 } ? e.GetDevice(id, out d) : e.GetDefault(flow, 2, out d); if (id is { Length: > 0 } && (r != 0 || d.GetState(out var st) != 0 || st != 1)) r = e.GetDefault(flow, 2, out d); /* the chosen one is unplugged */ if (r != 0) throw new InvalidOperationException(flow == 1 ? "No microphone is available." : "No speakers are available."); return d; }

    public static (IClient Client, string Name) Open(int flow, int rate, int ms, string? id = null, uint extra = 0)
    {
        var d = Device(flow, id); var iid = typeof(IClient).GUID; Marshal.ThrowExceptionForHR(d.Activate(ref iid, 23, 0, out var o)); var c = (IClient)o;
        // The communications category is what makes Windows run echo cancellation and noise removal on this stream.
        if (extra == 0) { var p = new Props { Size = (uint)Marshal.SizeOf<Props>(), Category = 3 }; c.SetProps(ref p); }
        var f = Pcm16(rate); var h = c.Initialize(0, Event * (extra == 0 ? 1u : 0u) | Convert | extra, ms * 10_000L, 0, ref f, 0); if (h == unchecked((int)0x80070005)) throw new UnauthorizedAccessException("Windows is blocking the microphone. Allow desktop apps in Settings, Privacy, Microphone."); Marshal.ThrowExceptionForHR(h); return (c, Name(d));
    }
    static string Name(IDevice d) { if (d.OpenStore(0, out var s) != 0) return "unknown"; var k = new Key { Fmt = new("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 14 }; return s.Get(ref k, out var v) == 0 && v.Vt == 31 ? Marshal.PtrToStringUni(v.P) ?? "unknown" : "unknown"; }
    public static T Service<T>(IClient c) { var iid = typeof(T).GUID; Marshal.ThrowExceptionForHR(c.GetService(ref iid, out var o)); return (T)o; }

    /// <summary>Asks Windows which effects are really running on a capture stream, instead of assuming.</summary>
    public static (bool Echo, bool Noise) Effects(IClient c)
    {
        try
        {
            var m = Service<IEffects>(c); if (m.Get(out var p, out var n) != 0) return (false, false); bool echo = false, noise = false;
            for (int i = 0; i < n; i++) { var e = Marshal.PtrToStructure<Effect>(p + i * Marshal.SizeOf<Effect>()); if (e.State == 1 && e.Id == new Guid("6f64adbe-8211-11e2-8c70-2c27d7f001fa")) echo = true; if (e.State == 1 && (e.Id == new Guid("6f64adbf-8211-11e2-8c70-2c27d7f001fa") || e.Id == new Guid("6f64adcf-8211-11e2-8c70-2c27d7f001fa"))) noise = true; }
            Marshal.FreeCoTaskMem(p); return (echo, noise);
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { return (false, false); }
    }
}

/// <summary>The microphones and speakers Windows knows, for the settings window.</summary>
public static class Devices
{
    public static async Task<object> List()
    {
        async Task<object[]> Of(Windows.Devices.Enumeration.DeviceClass k) => [.. (await Windows.Devices.Enumeration.DeviceInformation.FindAllAsync(k)).Where(d => d.IsEnabled).Select(d => (Id: System.Text.RegularExpressions.Regex.Match(d.Id, @"\{0\.0\.[01]\.\d+\}\.\{[0-9a-fA-F\-]+\}").Value, d.Name)).Where(d => d.Id.Length > 0).Select(d => new { id = d.Id, name = d.Name })];
        return new { microphones = await Of(Windows.Devices.Enumeration.DeviceClass.AudioCapture), speakers = await Of(Windows.Devices.Enumeration.DeviceClass.AudioRender) };
    }
}

public interface IMic : IDisposable { event Action<float[]>? Heard; void Start(); void Stop(); bool Running { get; } bool Echo { get; } string Name { get; } }

/// <summary>The microphone at 16 kHz in 32 ms frames. Open only while listening is on, so Windows' own indicator tells the truth.</summary>
public sealed class Mic(Func<string?> device) : IMic
{
    public const int Rate = 16000, Frame = 512; Thread? _t; volatile bool _run; public event Action<float[]>? Heard; public bool Running => _run; public bool Echo { get; private set; } public bool Noise { get; private set; } public string Name { get; private set; } = "";
    public void Start()
    {
        if (_run) return; var ready = new TaskCompletionSource(); _run = true;
        _t = new Thread(() =>
        {
            try
            {
                var (c, name) = Wasapi.Open(1, Rate, 100, device()); Name = name; using var ev = new AutoResetEvent(false); c.SetEvent(ev.SafeWaitHandle.DangerousGetHandle()); var cap = Wasapi.Service<Wasapi.ICapture>(c); Marshal.ThrowExceptionForHR(c.Start()); (Echo, Noise) = Wasapi.Effects(c); ready.TrySetResult();
                var f = new float[Frame]; int n = 0; var raw = new short[8192];
                while (_run)
                {
                    ev.WaitOne(200);
                    while (_run && cap.Next(out var left) == 0 && left > 0)
                    {
                        if (cap.Get(out var p, out var k, out var flags, out _, out _) != 0) break; if (raw.Length < k) raw = new short[k]; if ((flags & 2) != 0) Array.Clear(raw, 0, (int)k); else Marshal.Copy(p, raw, 0, (int)k); cap.Release(k);
                        for (int i = 0; i < k; i++) { f[n++] = raw[i] / 32768f; if (n == Frame) { n = 0; Heard?.Invoke((float[])f.Clone()); } }
                    }
                    if (cap.Next(out _) is var h && h < 0) throw new COMException("The microphone went away.", h);
                }
                c.Stop();
            }
            catch (Exception e) { _run = false; if (!ready.TrySetException(e)) Log.Error("microphone", e); }
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "microphone" }; _t.SetApartmentState(ApartmentState.MTA); _t.Start(); ready.Task.GetAwaiter().GetResult();
    }
    public void Stop() { _run = false; _t?.Join(600); }
    public void Dispose() => Stop();
}

public interface ISpeaker : IDisposable { void Play(float[] samples); void Cut(); Task Drained(); bool Playing { get; } float Level { get; }
    /// <summary>Seconds of speech still waiting to be heard.</summary>
    double Queued => 0; }

/// <summary>Speech output at 24 kHz with 60 ms of buffering, so an interruption is silent almost at once.</summary>
public sealed class Speaker(Func<string?> device, Func<double> volume) : ISpeaker
{
    public const int Rate = 24000; readonly Queue<float> _q = new(); readonly object _gate = new(); Thread? _t; volatile bool _run, _disposed; TaskCompletionSource _drained = Done();
    static TaskCompletionSource Done() { var t = new TaskCompletionSource(); t.SetResult(); return t; }
    public bool Playing { get { lock (_gate) return _q.Count > 0 || !_drained.Task.IsCompleted; } } public float Level { get; private set; } public event Action<float>? Levelled; public bool Duck { get; set; }
    public Task Drained() { lock (_gate) return _drained.Task; }
    public double Queued { get { lock (_gate) return _q.Count / (double)Rate; } }
    public void Play(float[] s)
    {
        if (_disposed) return;
        lock (_gate) { if (_drained.Task.IsCompleted) _drained = new(TaskCreationOptions.RunContinuationsAsynchronously); foreach (var x in s) _q.Enqueue(x); if (_run) return; _run = true; }
        _t = new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "speaker" }; _t.SetApartmentState(ApartmentState.MTA); _t.Start();
    }
    /// <summary>Drops everything queued, with a very short fade so it doesn't click.</summary>
    public void Cut() { lock (_gate) { if (_q.Count > 240) { var head = _q.Take(240).ToArray(); _q.Clear(); for (int i = 0; i < 240; i++) _q.Enqueue(head[i] * (1 - i / 240f)); } } }

    void Loop()
    {
        try
        {
            var (c, _) = Wasapi.Open(0, Rate, 60, device()); using var ev = new AutoResetEvent(false); c.SetEvent(ev.SafeWaitHandle.DangerousGetHandle()); c.GetBufferSize(out var size); var r = Wasapi.Service<Wasapi.IRender>(c); Marshal.ThrowExceptionForHR(c.Start()); var quiet = 0; var buf = new short[size]; float duck = 1;
            while (!_disposed)
            {
                ev.WaitOne(100); if (_disposed) break; c.GetPadding(out var used); var n = (int)(size - used); if (n <= 0) continue; double e = 0; int got = 0; var v = (float)Math.Clamp(volume(), 0, 1);
                lock (_gate) { for (; got < n && _q.Count > 0; got++) { duck += ((Duck ? .25f : 1) - duck) * .002f; var x = _q.Dequeue() * v * duck; e += x * x; buf[got] = (short)(Math.Clamp(x, -1, 1) * 32767); } if (got == 0 && quiet >= size && !_drained.Task.IsCompleted) _drained.TrySetResult(); }
                Array.Clear(buf, got, n - got); if (r.Get((uint)n, out var p) != 0) throw new COMException("The speakers went away."); Marshal.Copy(buf, 0, p, n); r.Release((uint)n, 0);
                Level = got > 0 ? (float)Math.Sqrt(e / got) : 0; Levelled?.Invoke(Level); quiet = got > 0 ? 0 : quiet + n;
                if (quiet > Rate * 4) { lock (_gate) if (_q.Count == 0) { _run = false; break; } } // no silent stream is left open
            }
            c.Stop();
        }
        catch (Exception e) { Log.Error("speaker", e); }
        finally { lock (_gate) { _run = false; _q.Clear(); _drained.TrySetResult(); } Level = 0; }
    }
    public void Dispose() { _disposed = true; lock (_gate) { _q.Clear(); _drained.TrySetResult(); } _t?.Join(400); }
}
#else
/// <summary>Linux / Zorin OS audio device discovery via PipeWire/PulseAudio (pactl).</summary>
public static class Devices
{
    static object[] Parse(string kind)
    {
        if (!Zangetsu.Hands.PlatformInfo.HasTool("pactl")) return [];
        var (code, text, _) = Zangetsu.Hands.PlatformInfo.Run("pactl", ["list", kind, "short"], 3000);
        if (code != 0 || text.Length == 0) return [];
        return [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split('\t'))
            .Where(p => p.Length >= 2 && !LinuxAec.IsZangetsuAecName(p[1].Trim()))
            .Select(p => (object)new { id = p[1].Trim(), name = p[1].Trim() })];
    }
    public static Task<object> List() => Task.FromResult<object>(new { microphones = Parse("sources"), speakers = Parse("sinks") });
}

public interface IMic : IDisposable { event Action<float[]>? Heard; void Start(); void Stop(); bool Running { get; } bool Echo { get; } string Name { get; } }

/// <summary>Detects, cleans up, and optionally loads PulseAudio/PipeWire module-echo-cancel on Linux (opt-in only).</summary>
public static class LinuxAec
{
    public static string? Source { get; private set; }
    public static string? Sink { get; private set; }
    public static string Status { get; private set; } = "disabled (strict speaker gate active)";
    static bool _attempted;

    public static bool IsZangetsuAecName(string? name) =>
        !string.IsNullOrEmpty(name) &&
        (name.Contains("zangetsu_aec", StringComparison.OrdinalIgnoreCase) ||
         name.Contains("echo-cancel", StringComparison.OrdinalIgnoreCase) ||
         name.Contains("echo_cancel", StringComparison.OrdinalIgnoreCase));

    /// <summary>Unloads any stale/duplicate zangetsu_aec module-echo-cancel instances left behind by earlier runs.</summary>
    public static int CleanupStale()
    {
        if (!Zangetsu.Hands.PlatformInfo.HasTool("pactl")) return 0;
        var (code, mods, _) = Zangetsu.Hands.PlatformInfo.Run("pactl", ["list", "modules", "short"], 2000);
        if (code != 0 || string.IsNullOrWhiteSpace(mods)) return 0;
        var removed = 0;
        foreach (var line in mods.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var cols = line.Split('\t');
            if (cols.Length < 2) continue;
            var modId = cols[0].Trim();
            var modName = cols[1].Trim();
            var args = cols.Length >= 3 ? cols[2] : "";
            if (modName.Equals("module-echo-cancel", StringComparison.OrdinalIgnoreCase)
                && (args.Contains("zangetsu_aec", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(args)))
            {
                if (Zangetsu.Hands.PlatformInfo.Run("pactl", ["unload-module", modId], 1500).Code == 0)
                    removed++;
            }
        }
        Source = null;
        Sink = null;
        _attempted = false;
        if (removed > 0) Log.Info($"unloaded {removed} stale module-echo-cancel instance(s)");
        return removed;
    }

    public static bool EnsureLoaded(bool allowLoad = false)
    {
        if (!allowLoad)
        {
            Status = "disabled (using real mic + strict speaker gate)";
            return false;
        }
        if (Source != null && Sink != null) return true;
        if (_attempted) return HasVerifiedPair;
        _attempted = true;
        if (!Zangetsu.Hands.PlatformInfo.HasTool("pactl"))
        {
            Status = "unavailable (pactl not installed)";
            return false;
        }
        var (sc, sources, _) = Zangetsu.Hands.PlatformInfo.Run("pactl", ["list", "sources", "short"], 2000);
        var (kc, sinks, _) = Zangetsu.Hands.PlatformInfo.Run("pactl", ["list", "sinks", "short"], 2000);
        Source = FindAecName(sc == 0 ? sources : "");
        Sink = FindAecName(kc == 0 ? sinks : "");
        if (Source != null && Sink != null)
        {
            Status = $"active ({Source})";
            return true;
        }
        // Only load ONE instance when explicitly opted in via voice.linuxAec=true.
        var r = Zangetsu.Hands.PlatformInfo.Run("pactl", ["load-module", "module-echo-cancel", "aec_method=webrtc", "source_name=zangetsu_aec_src", "sink_name=zangetsu_aec_sink"], 3000);
        if (r.Code != 0)
            r = Zangetsu.Hands.PlatformInfo.Run("pactl", ["load-module", "module-echo-cancel", "source_name=zangetsu_aec_src", "sink_name=zangetsu_aec_sink"], 3000);
        if (r.Code == 0)
        {
            var (sc2, s2, _) = Zangetsu.Hands.PlatformInfo.Run("pactl", ["list", "sources", "short"], 2000);
            var (kc2, k2, _) = Zangetsu.Hands.PlatformInfo.Run("pactl", ["list", "sinks", "short"], 2000);
            Source = FindAecName(sc2 == 0 ? s2 : "");
            Sink = FindAecName(kc2 == 0 ? k2 : "");
            if (Source != null && Sink != null)
            {
                Status = $"loaded ({Source} / {Sink})";
                return true;
            }
            if (Source != null && Sink == null)
            {
                Status = "partial (AEC source without sink — strict speaker gate active)";
                return false;
            }
        }
        Status = $"unavailable ({(r.Err.Length > 0 ? r.Err : "module-echo-cancel failed to load")})";
        return false;
    }

    public static bool HasVerifiedPair => Source != null && Sink != null;

    static string? FindAecName(string shortList)
    {
        foreach (var line in shortList.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var cols = line.Split('\t');
            if (cols.Length < 2) continue;
            var name = cols[1].Trim();
            if (name.Contains("echo-cancel", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("echo_cancel", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("zangetsu_aec", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("webrtc", StringComparison.OrdinalIgnoreCase))
                return name;
        }
        return null;
    }
}

/// <summary>Auto-detects wired/BT earphones vs laptop speakers via PulseAudio/PipeWire Active Port.</summary>
public static class LinuxAudioMode
{
    static DateTime _checkedAt;
    static string _detected = "speaker";
    static readonly Lock Gate = new();

    public static string ParseActivePort(string pactlSinksOutput)
    {
        if (string.IsNullOrWhiteSpace(pactlSinksOutput)) return "speaker";
        var inRunning = false;
        string? runningPort = null;
        string? firstPort = null;
        foreach (var raw in pactlSinksOutput.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("Sink #", StringComparison.Ordinal)) { inRunning = false; continue; }
            if (line.StartsWith("State:", StringComparison.Ordinal)) inRunning = line.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
            if (line.StartsWith("Active Port:", StringComparison.Ordinal))
            {
                var port = line["Active Port:".Length..].Trim();
                firstPort ??= port;
                if (inRunning) runningPort = port;
            }
        }
        var active = runningPort ?? firstPort ?? "";
        return active.Contains("headphone", StringComparison.OrdinalIgnoreCase)
            || active.Contains("headset", StringComparison.OrdinalIgnoreCase)
            || active.Contains("earbud", StringComparison.OrdinalIgnoreCase)
            || active.Contains("handsfree", StringComparison.OrdinalIgnoreCase)
            || active.Contains("a2dp", StringComparison.OrdinalIgnoreCase)
            ? "earphones"
            : "speaker";
    }

    public static string Detect(bool force = false)
    {
        lock (Gate)
        {
            if (!force && (DateTime.UtcNow - _checkedAt).TotalSeconds < 4) return _detected;
            _checkedAt = DateTime.UtcNow;
            if (!Zangetsu.Hands.PlatformInfo.HasTool("pactl")) return _detected = "speaker";
            var (code, text, _) = Zangetsu.Hands.PlatformInfo.Run("pactl", ["list", "sinks"], 1500);
            _detected = code == 0 ? ParseActivePort(text) : "speaker";
            return _detected;
        }
    }

    public static string Effective(Zangetsu.Core.Store.Settings settings)
    {
        var pref = (settings.Get("voice.audioMode", "auto") ?? "auto").Trim().ToLowerInvariant();
        if (pref is "earphones" or "headphones") return "earphones";
        if (pref == "speaker") return "speaker";
        return settings.Flag("voice.headphones") ? "earphones" : Detect();
    }
}

/// <summary>Linux microphone capture at 16 kHz mono s16le using pw-cat (PipeWire) or parec (PulseAudio).</summary>
public sealed class Mic(Func<string?> device) : IMic
{
    public const int Rate = 16000, Frame = 512;
    Thread? _t; System.Diagnostics.Process? _p; volatile bool _run;
    public event Action<float[]>? Heard; public bool Running => _run; public bool Echo { get; private set; } public string Name { get; private set; } = "";

    static bool IsEchoCancelledSource(string? sourceName)
    {
        var name = sourceName;
        if (string.IsNullOrEmpty(name) && Zangetsu.Hands.PlatformInfo.HasTool("pactl"))
        {
            var (code, text, _) = Zangetsu.Hands.PlatformInfo.Run("pactl", ["get-default-source"], 1500);
            if (code == 0 && text.Length > 0) name = text.Trim();
        }
        return !string.IsNullOrEmpty(name) &&
            (name.Contains("echo-cancel", StringComparison.OrdinalIgnoreCase)
             || name.Contains("echo_cancel", StringComparison.OrdinalIgnoreCase)
             || name.Contains("zangetsu_aec", StringComparison.OrdinalIgnoreCase)
             || name.Contains("webrtc", StringComparison.OrdinalIgnoreCase)
             || name.Contains("aec", StringComparison.OrdinalIgnoreCase));
    }

    public void Start()
    {
        if (_run) return;
        var pw = Zangetsu.Hands.PlatformInfo.FindTool("pw-cat");
        var pa = Zangetsu.Hands.PlatformInfo.FindTool("parec");
        if (pw == null && pa == null) throw new InvalidOperationException("No PipeWire (pw-cat) or PulseAudio (parec) recorder is installed.");
        var psi = pw != null ? new System.Diagnostics.ProcessStartInfo(pw) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true } : new System.Diagnostics.ProcessStartInfo(pa!) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
        var target = device();
        if (string.IsNullOrEmpty(target) && LinuxAec.EnsureLoaded() && LinuxAec.Source != null)
            target = LinuxAec.Source;
        Echo = IsEchoCancelledSource(target) && LinuxAec.HasVerifiedPair;
        if (pw != null)
        {
            foreach (var a in new[] { "--record", "--rate", Rate.ToString(), "--channels", "1", "--format", "s16", "-" }) psi.ArgumentList.Add(a);
            if (!string.IsNullOrEmpty(target)) { psi.ArgumentList.Add("--target"); psi.ArgumentList.Add(target); }
            Name = target ?? "PipeWire default";
        }
        else
        {
            foreach (var a in new[] { "--raw", $"--rate={Rate}", "--channels=1", "--format=s16le", "--latency-msec=100" }) psi.ArgumentList.Add(a);
            if (!string.IsNullOrEmpty(target)) psi.ArgumentList.Add($"--device={target}");
            Name = target ?? "PulseAudio default";
        }
        _p = System.Diagnostics.Process.Start(psi) ?? throw new InvalidOperationException("Could not open the microphone stream.");
        _run = true;
        _t = new Thread(() =>
        {
            try
            {
                var s = _p.StandardOutput.BaseStream; var bytes = new byte[Frame * 2]; var f = new float[Frame];
                while (_run)
                {
                    int got = 0; while (got < bytes.Length && _run) { var n = s.Read(bytes, got, bytes.Length - got); if (n <= 0) return; got += n; }
                    if (!_run) return;
                    for (int i = 0; i < Frame; i++) f[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
                    Heard?.Invoke((float[])f.Clone());
                }
            }
            catch (Exception e) { if (_run) Log.Error("microphone", e); }
            finally { _run = false; }
        }) { IsBackground = true, Name = "microphone" };
        _t.Start();
    }

    public void Stop() { _run = false; try { if (_p is { HasExited: false }) _p.Kill(true); } catch (Exception) { } _p?.Dispose(); _p = null; _t?.Join(500); }
    public void Dispose() => Stop();
}

public interface ISpeaker : IDisposable { void Play(float[] samples); void Cut(); Task Drained(); bool Playing { get; } float Level { get; } double Queued => 0; }

/// <summary>Linux speaker output at 24 kHz mono s16le using pw-cat (PipeWire) or paplay (PulseAudio).</summary>
public sealed class Speaker(Func<string?> device, Func<double> volume) : ISpeaker
{
    public const int Rate = 24000;
    readonly Queue<float> _q = new(); readonly object _gate = new(); Thread? _t; System.Diagnostics.Process? _p; volatile bool _run, _disposed; TaskCompletionSource _drained = Done();
    static TaskCompletionSource Done() { var t = new TaskCompletionSource(); t.SetResult(); return t; }
    public bool Playing { get { lock (_gate) return _q.Count > 0 || !_drained.Task.IsCompleted; } }
    public float Level { get; private set; } public event Action<float>? Levelled; public bool Duck { get; set; }
    public Task Drained() { lock (_gate) return _drained.Task; }
    public double Queued { get { lock (_gate) return _q.Count / (double)Rate; } }

    public void Play(float[] s)
    {
        if (_disposed) return;
        lock (_gate) { if (_drained.Task.IsCompleted) _drained = new(TaskCreationOptions.RunContinuationsAsynchronously); foreach (var x in s) _q.Enqueue(x); if (_run) return; _run = true; }
        _t = new Thread(Loop) { IsBackground = true, Name = "speaker" }; _t.Start();
    }

    public void Cut()
    {
        lock (_gate) _q.Clear();
    }

    void Loop()
    {
        System.Diagnostics.Process? p = null;
        try
        {
            var pw = Zangetsu.Hands.PlatformInfo.FindTool("pw-cat");
            var pa = Zangetsu.Hands.PlatformInfo.FindTool("paplay");
            if (pw == null && pa == null) throw new InvalidOperationException("No PipeWire (pw-cat) or PulseAudio (paplay) player is installed.");
            var psi = new System.Diagnostics.ProcessStartInfo(pw ?? pa!) { UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true };
            var target = device();
            if (string.IsNullOrEmpty(target) && LinuxAec.HasVerifiedPair && LinuxAec.Sink != null) target = LinuxAec.Sink;
            if (pw != null) { foreach (var a in new[] { "--playback", "--rate", Rate.ToString(), "--channels", "1", "--format", "s16", "-" }) psi.ArgumentList.Add(a); if (!string.IsNullOrEmpty(target)) { psi.ArgumentList.Add("--target"); psi.ArgumentList.Add(target); } }
            else { foreach (var a in new[] { "--raw", $"--rate={Rate}", "--channels=1", "--format=s16le", "--latency-msec=100" }) psi.ArgumentList.Add(a); if (!string.IsNullOrEmpty(target)) psi.ArgumentList.Add($"--device={target}"); }
            p = System.Diagnostics.Process.Start(psi); if (p == null) return;
            lock (_gate) _p = p;
            var buf = new byte[1200]; var quiet = 0;
            while (!_disposed)
            {
                int n = 0; double e = 0; var v = (float)Math.Clamp(volume(), 0, 1);
                lock (_gate) { for (; n < buf.Length / 2 && _q.Count > 0; n++) { var x = _q.Dequeue() * v * (Duck ? .25f : 1f); e += x * x; BitConverter.TryWriteBytes(buf.AsSpan(n * 2), (short)(Math.Clamp(x, -1, 1) * 32767)); } if (n == 0 && quiet > 8 && !_drained.Task.IsCompleted) _drained.TrySetResult(); }
                if (n > 0) { p.StandardInput.BaseStream.Write(buf, 0, n * 2); p.StandardInput.BaseStream.Flush(); Level = (float)Math.Sqrt(e / n); Levelled?.Invoke(Level); quiet = 0; }
                else { quiet++; Level = 0; Thread.Sleep(20); if (quiet > 200) { lock (_gate) if (_q.Count == 0) { _run = false; break; } } }
            }
        }
        catch (Exception e) { if (!_disposed) Log.Error("speaker", e); }
        finally
        {
            lock (_gate) { _run = false; _q.Clear(); _drained.TrySetResult(); if (_p == p) _p = null; }
            Level = 0;
            try { if (p is { HasExited: false }) p.Kill(true); } catch (Exception) { }
            try { p?.StandardInput.Close(); p?.Dispose(); } catch (Exception) { }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        System.Diagnostics.Process? p;
        lock (_gate) { _q.Clear(); _drained.TrySetResult(); p = _p; _p = null; }
        try { if (p is { HasExited: false }) p.Kill(true); } catch (Exception) { }
        try { p?.Dispose(); } catch (Exception) { }
        _t?.Join(400);
    }
}
#endif
