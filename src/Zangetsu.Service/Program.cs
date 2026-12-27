using System.Text.Json;
using Zangetsu.Core;
using Zangetsu.Core.Guardian;
using Zangetsu.Core.Mind;
using Zangetsu.Core.Planning;
using Zangetsu.Core.Store;
using Zangetsu.Core.Wire;
using Zangetsu.Hands;

namespace Zangetsu.Service;

public static class Program
{
    public static async Task<int> Main()
    {
        using var one = new Mutex(true, OperatingSystem.IsWindows() ? @"Local\ZangetsuCore-" + Peer.Name : "ZangetsuCore-" + Peer.Name, out var mine); if (!mine) return 0;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Info("FATAL " + e.ExceptionObject); TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("background", e.Exception); e.SetObserved(); };
        // Only the owner's own ZANGETSU may touch the PC's power. A trial copy runs on borrowed data or another pipe.
        Zangetsu.Hands.HandsService.InputArmed = true; Zangetsu.Hands.HandsService.PowerArmed = Environment.GetEnvironmentVariable("ZANGETSU_DATA") == null && Environment.GetEnvironmentVariable("ZANGETSU_PIPE") == null;
        try { var k = new Kernel(Paths.Data); if (Environment.GetEnvironmentVariable("ZANGETSU_NO_VOICE") == null) { var v = new Voice.Conversation(k); k.Voice = v; v.Arm(); } using var host = new Host(k); await host.Run(); return 0; } catch (Exception e) { Log.Error("start", e); return 1; }
    }
}

/// <summary>Answers the overlay and the tools, and runs the quiet background loops.</summary>
public sealed class Host : IDisposable
{
    readonly Kernel k; readonly TaskCompletionSource _quit = new(); readonly CancellationTokenSource _stop = new(); Hotkeys? _keys; bool _hidden, _greeted; DateTimeOffset _left;
    public Kernel Kernel => k;

    public Host(Kernel kernel)
    {
        k = kernel; k.Local.Suspend(null);
        k.On("hello", Hello); k.On("awake", _ => { Greet(); return Done; });
        k.On("own.register", a => { if (a.Num("pid") is > 0 and var pid) Desk.Own.Add((uint)pid); return Done; });
        k.On("ask", async a => await k.Assistant.Ask(a.Str("text") ?? throw new ArgumentException("Say what you need."), a.Str("via") ?? "typed", a.Bool("speak") != false));
        k.On("listen", async _ => { if (k.Voice == null) { k.Show(new("notice", [new Notice("Voice isn't running. Type with Ctrl+Alt+Space, or Ctrl+Alt+I if that one is taken.", "quiet")], null, 5)); return null; } await k.Voice.Listen(); return null; });
        k.On("dismissed", _ => { k.Voice?.Hush(); k.Keeper.Dismiss(); return Done; });
        k.On("approve", async a => Shown(await k.Assistant.Decide(a.Str("id")!, true))); k.On("decline", async a => Shown(await k.Assistant.Decide(a.Str("id")!, false)));
        k.On("panels", a => { k.Panels = (int)(a.Num("n") ?? -1); return Done; }); k.On("warm", _ => { k.Local.Warm(); return Done; }); k.On("continue", async _ => await k.Assistant.Ask("continue", "typed"));
        // The owner clicked a tab or a card in the explainer, or closed it.
        k.On("guide", a => { if (a.Bool("closed") == true) { k.Voice?.Pause(); k.Explainer.Closed(); } else if (k.Explainer.Now != null) { var at = ((int)(a.Num("tab") ?? 0), (int)(a.Num("card") ?? 0)); if (k.Voice != null) _ = k.Voice.Tour(at, "en"); else k.Explainer.Point(at.Item1, at.Item2); } return Done; });
        k.On("sharingan", a => { k.Assistant.Eye(a.Bool("on") != false); return Done; });
        k.On("stop", a => { Emergency(a.Str("reason") ?? "rpc_stop", a.Str("caller") ?? "Pipe.stop"); return Done; });
        k.On("resume", a => { ResumeNow(a.Str("reason") ?? "rpc_resume", a.Str("caller") ?? "Pipe.resume"); return Done; });
        k.On("halt.toggle", a => { var c = a.Str("caller") ?? "shortcut/ui"; if (k.Guardian.Halted) ResumeNow("toggle_to_bankai", c); else Emergency("toggle_to_shikai", c); return Task.FromResult<object?>(new { halted = k.Guardian.Halted }); });
        k.On("quit", a =>
        {
            // Stop mic, speaker, Live session, and helper processes immediately — never keep answering during teardown.
            try { k.Voice?.Shutdown(); } catch (Exception) { }
            try { k.Assistant.Interrupt(); } catch (Exception) { }
#if !WINDOWS
            try { _killSwitch?.Disarm(); } catch (Exception) { }
            try { LinuxVision.Shutdown(); } catch (Exception) { }
#endif
            k.Pipe.Broadcast("quit");
            new Thread(() => { Thread.Sleep(2000); Environment.Exit(0); }) { IsBackground = true, Name = "quit-watchdog" }.Start();
            _ = Task.Delay(120).ContinueWith(_ => _quit.TrySetResult());
            return Done;
        });
        k.On("brief", _ => { var p = k.Plan(); var b = k.Briefer.Start(p, k.Issues(p), null, null); k.Show(b.Scene); return Task.FromResult<object?>(b.Spoken); });

        // What the settings window may read and change. Changes are the owner's; models can't reach these.
        k.On("settings", _ => Task.FromResult<object?>(k.Settings.All()));
        k.On("settings.set", a => { var n = a.Str("key")!; k.Settings.Set(n, a.Str("value") ?? "", Origin.Owner); if (n == "eye") k.Pipe.Broadcast("eye", new { kind = a.Str("value") }); if (n.StartsWith("volume") || n == "mute") k.Pipe.Broadcast("volume", Volume()); k.Events.Publish("settings.changed", new { key = n }, Origin.Owner, "settings"); return Done; });
        k.On("status", _ => Task.FromResult<object?>(Status())); k.On("history", a => Task.FromResult<object?>(k.Guardian.History((int)(a.Num("limit") ?? 60)))); k.On("events", a => Task.FromResult<object?>(k.Events.Recent(a.Str("prefix") ?? "", (int)(a.Num("limit") ?? 50))));
        k.On("grants", _ => Task.FromResult<object?>(k.Guardian.Grants())); k.On("grants.set", a => { k.Guardian.SetGrant(a.Str("capability")!, a.Str("scope") ?? "*", a.Str("mode")!, Origin.Owner, a.Num("hours") is { } h ? TimeSpan.FromHours(h) : null); return Done; });
        k.On("capabilities", _ => Task.FromResult<object?>(Capabilities.All.Values)); k.On("usage", _ => Task.FromResult<object?>(k.Usage.Month()));
        k.On("memory", a => { var q = a.Str("query"); var f = string.IsNullOrWhiteSpace(q) ? k.Memory.Entities().SelectMany(e => k.Memory.About(e.Id).Select(x => (Entity: e, Fact: x))).Take(400).ToList() : k.Memory.Search(q, 60); return Task.FromResult<object?>(f.Select(x => new { x.Fact.Id, entity = x.Entity.Name, x.Entity.Kind, x.Fact.Key, x.Fact.Value, x.Fact.Certainty, x.Fact.Source, x.Fact.Updated }).ToList()); });
        k.On("memory.correct", a => { var f = k.Db.Query("SELECT entity,key FROM facts WHERE id=$id", new { id = a.Str("id") }, r => (r.Str("entity"), r.Str("key"))).First(); k.Memory.Correct(f.Item1, f.Item2, a.Str("value")!); return Done; });
        k.On("memory.forget", a => { k.Memory.Forget(a.Str("id")!, Origin.Owner); return Done; });
        k.On("secret.set", a => { var n = a.Str("name")!; if (n is not ("gemini" or "ai.openai" or "ai.anthropic" or "ai.openrouter" or "ai.groq" or "ai.custom" or "google.client" or "google.secret" or "github" or "cloud")) throw new ArgumentException("Unknown credential."); if (string.IsNullOrWhiteSpace(a.Str("value"))) k.Secrets.Remove(n); else k.Secrets.Set(n, a.Str("value")!.Trim()); k.Events.Publish("secret.changed", new { name = n }, Origin.Owner, "settings"); return Done; });
        k.On("secret.import", a => { var varName = a.Str("variable")!; var v = OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable(varName, EnvironmentVariableTarget.User) ?? Environment.GetEnvironmentVariable(varName) : Environment.GetEnvironmentVariable(varName); if (string.IsNullOrWhiteSpace(v)) throw new ArgumentException("That variable isn't set."); k.Secrets.Set(a.Str("name")!, v.Trim()); k.Events.Publish("secret.changed", new { name = a.Str("name") }, Origin.Owner, "settings"); return Done; });
        // Which AI thinks, and the pieces that work without the internet.
        k.On("ai", _ => Task.FromResult<object?>(new { chosen = k.Cloud.Chosen.Id, on = k.Settings.Flag("mind.cloud"), ready = k.Cortex.Available(), local = k.Local.Available, loaded = k.Local.Running, voice = k.Secrets.Has("gemini") ? "gemini" : "local", providers = Provider.All.Select(p => new { p.Id, p.Name, p.KeyPage, p.Cost, key = k.Secrets.Has(p.Secret), model = k.Cloud.Model(p), ready = k.Cloud.Ready(p) }) }));
        k.On("ai.models", async a => await k.Cloud.Models(a.Str("id") ?? "", _stop.Token)); k.On("ai.try", async a => await k.Cloud.Try(a.Str("id") ?? "", _stop.Token));
        k.On("parts", _ => Task.FromResult<object?>(k.Parts.Report())); k.On("parts.get", a => { _ = k.Parts.Get(a.Str("id") ?? ""); return Done; }); k.On("parts.stop", _ => { k.Parts.Stop(); return Done; });
        k.On("parts.remove", async a => { k.Local.Reload(); k.Voice?.Release(); await Task.Run(() => k.Parts.Remove(a.Str("id") ?? "")); return k.Parts.Report(); });
        k.On("parts.folder", a =>
        {
            var f = Path.GetFullPath(a.Str("folder") ?? throw new ArgumentException("Choose a folder.")); if (!Directory.Exists(f)) throw new ArgumentException("That folder doesn't exist."); if (Json.Element(k.Parts.Report()).Bool("busy") == true) throw new InvalidOperationException("Wait for the download to finish first.");
            k.Local.Reload(); k.Voice?.Release(); k.Settings.Set("models.folder", f, Origin.Owner); Paths.Models = f; return Task.FromResult<object?>(k.Parts.Report());
        });
        k.Parts.Finished += id => { if (id.StartsWith("mind.")) { k.Settings.Set("mind.size", id[5..], Origin.Owner); k.Local.Reload(); } k.Show(new("notice", [new Notice(Parts.Standard.First(p => p.Id == id).Name + " is ready.")], null, 8)); };
        k.On("audio", async _ => await Zangetsu.Voice.Devices.List());
        k.Connectors ??= new(k);
        k.On("connectors", _ => Task.FromResult<object?>(k.Connectors.Report())); k.On("connectors.sync", async _ => { await k.Connectors.SyncAll(true, _stop.Token); return k.Connectors.Report(); });
        k.On("google.signin", async _ => await k.Connectors.Google.SignIn(OpenUrl, _stop.Token)); k.On("google.signout", async _ => { await k.Connectors.Google.SignOut(_stop.Token); return new { ok = true }; });
        k.On("chats.import", async a => { var f = a.Str("file")!; var (n, u, s) = await Task.Run(() => k.Chats.Import(f)); return new { added = n, updated = u, skipped = s }; }); k.On("chats", a => Task.FromResult<object?>(a.Str("query") is { Length: > 0 } q ? k.Chats.Search(q, 20).Select(x => new { x.Id, x.Source, x.Title, x.At, x.Piece }) : k.Chats.Counts())); k.On("chats.forget", a => Task.FromResult<object?>(new { ok = k.Chats.Forget(a.Str("id")!) }));
        k.On("agent.tools", _ => Task.FromResult<object?>(Tools.Agents(k).Select(t => new { name = t.Name, description = t.What, inputSchema = t.Parameters })));
        k.On("agent.call", async a => { var t = Tools.Agents(k).FirstOrDefault(x => x.Name == a.Str("name")) ?? throw new KeyNotFoundException("That isn't offered."); k.Events.Publish("agent.call", new { tool = t.Name }, Origin.Model, "mcp"); try { return new { text = await t.Run(a.GetProperty("args"), k.Guardian.Stop), failed = false }; } catch (Exception e) when (e is ArgumentException or KeyNotFoundException or InvalidOperationException) { return new { text = e.Message, failed = true }; } });
        k.On("workflows", _ => Task.FromResult<object?>(k.Workflows.All())); k.On("workflows.forget", a => Task.FromResult<object?>(new { ok = k.Workflows.Forget(a.Str("name")!) }));
        k.On("phone.pair", a => Task.FromResult<object?>(k.Connectors.Get<Phone>().Pair(a.Str("url") ?? ""))); k.On("phone.unpair", async _ => { await k.Connectors.Get<Phone>().Unpair(_stop.Token); return new { ok = true }; });
        k.On("cut.silence", async a => { var f = a.Str("file")!; return await k.Guardian.Run(new("media.process", new { file = f }, Origin.Owner, "command", "Remove silence"), $"Remove silence from a copy of {Path.GetFileName(f)}", c => Media.CutSilence(f, pause: a.Num("pause") ?? .7, c: c)); });
        k.On("screen.info", _ =>
        {
#if WINDOWS
            return Task.FromResult<object?>(new { session = "win32", canTrackWindows = true, canCaptureBackground = true, screenshotTool = "dxgi/gdi", hasTesseract = false, note = "Windows desktop awareness is active.", watching = k.Settings.Flag("screen.watch", true), last = _lastScreen, pointer = new { ready = true, hasXdotool = true, hasGtk = true, note = "Windows DirectComposition AI cursor ready." } });
#else
            var el = Json.Element(Ocr.ScreenInfo());
            var ptr = LinuxPointerOverlay.Info();
            return Task.FromResult<object?>(new
            {
                session = el.Str("session"),
                canTrackWindows = el.Bool("canTrackWindows") == true,
                canCaptureBackground = el.Bool("canCaptureBackground") == true,
                screenshotTool = el.Str("screenshotTool"),
                hasTesseract = el.Bool("hasTesseract") == true,
                note = el.Str("note"),
                watching = k.Settings.Flag("screen.watch", true),
                last = _lastScreen,
                pointer = ptr,
            });
#endif
        });
        k.On("screen.ocr", async _ => await CaptureScreenText(_stop.Token));
        k.On("pointer.test", async _ => await TestPointer(_stop.Token));
        k.On("shortcuts.info", _ => Task.FromResult<object?>(ShortcutsInfo()));
        k.On("shortcuts.apply", a => Task.FromResult<object?>(ShortcutsApply(a)));
        k.On("shortcuts.test", _ => Task.FromResult<object?>(ShortcutsTest()));
#if !WINDOWS
        HandsService.PasswordFieldCheck ??= LinuxVision.IsFocusedPasswordSync;
        _pointer = new LinuxPointerOverlay();
        _killSwitch = new KillSwitchMonitor(reason => Emergency(reason, "KillSwitch"));
        HandsService.PointerInFlightChanged = (active, tx, ty) => _killSwitch?.SetPointerInFlight(active, tx, ty);
        k.PointerTap = (name, payload) => _pointer?.Send(name, payload);
#endif
        k.UnleashBankai = (how, caller) => ResumeNow(how, caller);
        // Start in SHIKAI standby (halted mode) so nothing acts until the owner unleashes BANKAI.
        if (Environment.GetEnvironmentVariable("ZANGETSU_START_ACTIVE") != "1")
            k.Guardian.EmergencyStop("startup", "Host.ctor");
#if !WINDOWS
        _pointer?.Send("pointer.mode", new { bankai = !k.Guardian.Halted });
        if (!k.Guardian.Halted && Environment.GetEnvironmentVariable("ZANGETSU_NO_KEYS") == null) _killSwitch?.Arm();
#endif
    }

#if !WINDOWS
    readonly LinuxPointerOverlay? _pointer;
    readonly KillSwitchMonitor? _killSwitch;
#endif

    static void OpenUrl(string url)
    {
        if (OperatingSystem.IsLinux())
        {
            var psi = new System.Diagnostics.ProcessStartInfo("xdg-open") { UseShellExecute = false, RedirectStandardError = true };
            psi.ArgumentList.Add(url);
            System.Diagnostics.Process.Start(psi)?.Dispose();
        }
        else
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
    }

    static Task<object?> Done => Task.FromResult<object?>(new { ok = true });
    Reply Shown(Reply r) { if (r.Scene != null) k.Show(r.Scene); else if (r.Text.Length > 0) k.Show(new("notice", [new Notice(r.Text)], null, 5)); return r; }
    object Volume() => new { @interface = k.Settings.Number("volume.interface", .7), startup = k.Settings.Number("volume.startup", .8), mute = k.Settings.Flag("mute") };

    public object Status() => new
    {
        started = k.Started, memoryMb = Environment.WorkingSet / 1048576, autonomy = k.Guardian.Mode, halted = k.Guardian.Halted, quiet = k.Attention.Mode(k.Presence).Mode, presence = k.Presence, localModel = new { k.Local.Available, k.Local.Running, k.Local.Suspended, loadMs = k.Local.LoadMs }, voice = k.Voice?.Status(),
#if WINDOWS
        platform = new { os = "windows", session = "win32", secretsBackend = k.Secrets.Backend },
#else
        platform = new { os = OperatingSystem.IsLinux() ? "linux" : "other", session = PlatformInfo.Session, secretsBackend = k.Secrets.Backend },
#endif
        connectors = k.Db.Query<object>("SELECT * FROM connectors ORDER BY id", null, r => new { id = r.Str("id"), state = r.Str("state"), detail = r.StrN("detail"), synced = r.TimeN("synced") }), historyIntact = k.Guardian.VerifyLedger() == null, pending = k.Guardian.Pending(), keys = _keys?.Ready,
    };

    Task<object?> Hello(JsonElement a)
    {
        if (a.Str("role") is "shell" or "app" && a.Num("pid") is > 0 and var pid) { Desk.Own.Add((uint)pid); _hidden = false; }
        if (a.Str("role") == "shell") Setup(); var animate = k.Settings.Get("startup.sequence", "full"); var quiet = k.Attention.Mode(k.Presence).Mode is not (Quiet.None or Quiet.Break);
        var wake = a.Bool("first") == true && animate != "off" && !quiet && !_greeted; if (a.Bool("first") == true && !wake && a.Str("role") == "shell") _ = Task.Delay(900).ContinueWith(_ => Greet());
        return Task.FromResult<object?>(new { still = k.Settings.Flag("motion.reduced"), eye = k.Settings.Get("eye", "sharingan"), volume = new { @interface = k.Settings.Number("volume.interface", .7), startup = k.Settings.Number("volume.startup", .8) }, mute = k.Settings.Flag("mute"), wake, sharingan = k.Assistant.Mangekyo });
    }

    /// <summary>The first time, when nothing can think or speak yet, the settings window opens on its first page. Never again once it was shown.</summary>
    void Setup()
    {
        if (k.Settings.Flag("setup.shown") || k.Cortex.Available() || k.Secrets.Has("gemini") || Environment.GetEnvironmentVariable("ZANGETSU_NO_SETUP") != null) return; var exe = Path.Combine(AppContext.BaseDirectory, "ZangetsuSettings.exe"); if (!File.Exists(exe)) return;
        k.Settings.Set("setup.shown", "true", Origin.Owner); _ = Task.Delay(4500).ContinueWith(_ => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "Start") { UseShellExecute = false })?.Dispose(); } catch (Exception e) { Log.Error("setup", e); } });
    }

    /// <summary>The first thing shown after starting: only runs automatically if the owner enables brief.auto.</summary>
    void Greet()
    {
        if (_greeted) return; _greeted = true;
        if (!k.Settings.Flag("brief.auto", false)) return;
        if (k.Attention.Mode(k.Presence).Mode is not (Quiet.None or Quiet.Break)) return;
        // One briefing a day. A restart is not a new morning; the plan is one question away if it is wanted again.
        var today = "brief." + k.Clock.Now.LocalDateTime.ToString("yyyyMMdd"); if (Convert.ToInt32(k.Db.Scalar("SELECT COUNT(*) FROM spoken WHERE key=$today", new { today })) > 0) return;
        var p = k.Plan(); var b = k.Briefer.Start(p, k.Issues(p), null, null); k.Show(b.Scene); k.Attention.Said(today); if (k.Voice != null) _ = k.Voice.Say(b.Spoken, "en");
    }

    object? _lastScreen;
    public void Emergency(string how, string caller = "Host.Emergency")
    {
        k.Guardian.EmergencyStop(how, caller); k.Assistant.Interrupt(); _lastScreen = null;
#if !WINDOWS
        _killSwitch?.Disarm();
        _pointer?.Send("pointer.mode", new { bankai = false });
        _pointer?.Send("pointer.clear", new { now = true });
#endif
        k.Voice?.ModeChanged(false);
        k.Pipe.Broadcast("halted", new { halted = true, mode = "shikai", caller, reason = how }); k.Pipe.Broadcast("clear"); k.Pipe.Broadcast("pointer.clear", new { now = true }); k.Pipe.Broadcast("sound", new { name = "dismiss" });
        k.Show(new("notice", [new Notice("SHIKAI standby active (halted mode). Actions are paused. Press Super+Alt+C or click the mode switch to unleash BANKAI.", "normal")], null, 12));
    }

    public void ResumeNow(string how, string caller = "Host.ResumeNow")
    {
        k.Guardian.Resume(Origin.Owner, caller, how);
#if !WINDOWS
        _pointer?.Send("pointer.mode", new { bankai = true });
        if (Environment.GetEnvironmentVariable("ZANGETSU_NO_KEYS") == null) _killSwitch?.Arm();
#endif
        k.Voice?.ModeChanged(true);
        k.Pipe.Broadcast("halted", new { halted = false, mode = "bankai", caller, reason = how }); k.Pipe.Broadcast("sound", new { name = "done" });
        k.Show(new("notice", [new Notice("BANKAI — Tensa Zangetsu unleashed! Full active mode is ON.", "good")], null, 6));
    }

    object ShortcutsInfo()
    {
        var open = k.Settings.Get("shortcut.open", "<Super><Alt>o");
        var listen = k.Settings.Get("shortcut.listen", "<Super><Alt>z");
        var mode = k.Settings.Get("shortcut.mode", "<Super><Alt>c");
        var look = k.Settings.Get("shortcut.look", "<Super><Alt>x");
#if WINDOWS
        return new { open, listen, mode, look, fallbackActive = false, ok = true, note = "Windows global hotkeys active." };
#else
        var script = FindRepoScript("zangetsu-shortcuts.py");
        JsonElement check = default;
        if (script != null && PlatformInfo.FindTool("python3") is { } py)
        {
            var r = PlatformInfo.Run(py, [script, "--check"], 4000);
            if (r.Code == 0 && r.Out.StartsWith('{')) check = Json.Element(r.Out);
        }
        return new
        {
            open,
            listen,
            mode,
            look,
            fallbackActive = _keys?.FallbackActive == true,
            keysReady = _keys?.Ready == true,
            check = check.ValueKind == JsonValueKind.Object ? (object)check : null,
        };
#endif
    }

    object ShortcutsApply(JsonElement a)
    {
        var open = (a.Str("open") ?? k.Settings.Get("shortcut.open", "<Super><Alt>o")).Trim();
        var listen = (a.Str("listen") ?? k.Settings.Get("shortcut.listen", "<Super><Alt>z")).Trim();
        var mode = (a.Str("mode") ?? k.Settings.Get("shortcut.mode", "<Super><Alt>c")).Trim();
        var look = (a.Str("look") ?? k.Settings.Get("shortcut.look", "<Super><Alt>x")).Trim();
        k.Settings.Set("shortcut.open", open, Origin.Owner);
        k.Settings.Set("shortcut.listen", listen, Origin.Owner);
        k.Settings.Set("shortcut.mode", mode, Origin.Owner);
        k.Settings.Set("shortcut.look", look, Origin.Owner);
#if WINDOWS
        return new { ok = true, note = "Saved shortcut preferences." };
#else
        var script = FindRepoScript("zangetsu-shortcuts.py");
        var py = PlatformInfo.FindTool("python3");
        if (script == null || py == null) return new { ok = false, note = "zangetsu-shortcuts.py or python3 unavailable." };
        var r = PlatformInfo.Run(py, [script, "--apply", "--open-bind", open, "--listen-bind", listen, "--mode-bind", mode, "--look-bind", look], 5000);
        return r.Code == 0 && r.Out.StartsWith('{')
            ? Json.Element(r.Out)
            : new { ok = false, note = r.Err.Length > 0 ? r.Err : r.Out };
#endif
    }

    object ShortcutsTest()
    {
#if WINDOWS
        return new { ok = true, note = "Windows shortcuts active." };
#else
        var keySh = FindRepoScript("zangetsu-key.sh");
        if (keySh == null) return new { ok = false, note = "scripts/zangetsu-key.sh was not found." };
        var testRun = PlatformInfo.Run("bash", [keySh, "test"], 4000);
        var script = FindRepoScript("zangetsu-shortcuts.py");
        JsonElement check = default;
        if (script != null && PlatformInfo.FindTool("python3") is { } py)
        {
            var r = PlatformInfo.Run(py, [script, "--check"], 4000);
            if (r.Code == 0 && r.Out.StartsWith('{')) check = Json.Element(r.Out);
        }
        return new
        {
            ok = testRun.Code == 0,
            wrapperExit = testRun.Code,
            wrapperErr = testRun.Err,
            fallbackActive = _keys?.FallbackActive == true,
            check = check.ValueKind == JsonValueKind.Object ? (object)check : null,
        };
#endif
    }

    static string? FindRepoScript(string name)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "scripts", name);
            if (File.Exists(p)) return p;
        }
        var cwd = Path.Combine(Environment.CurrentDirectory, "scripts", name);
        return File.Exists(cwd) ? cwd : null;
    }

    async Task<object> TestPointer(CancellationToken c)
    {
#if WINDOWS
        var t = new Target("ZANGETSU AI Cursor", "button", 420, 260, 180, 44, 1, "test");
        k.Pipe.Broadcast("pointer.move", new { x = 510, y = 282, ms = 360 });
        await Task.Delay(380, c);
        k.Pipe.Broadcast("pointer.mark", new { kind = "ring", x = t.X, y = t.Y, w = t.W, h = t.H, label = t.Name });
        k.Pipe.Broadcast("pointer.press");
        await Task.Delay(900, c);
        k.Pipe.Broadcast("pointer.clear", new { now = false });
        return new { ok = true, note = "Cursor demo sent to Windows overlay." };
#else
        var info = Json.Element(LinuxPointerOverlay.Info());
        if (info.Bool("ready") != true)
            return new { ok = false, note = info.Str("note") ?? "Linux AI cursor overlay is not ready." };
        _pointer!.Send("pointer.mode", new { bankai = !k.Guardian.Halted });
        _pointer.Send("pointer.move", new { x = 280, y = 220, ms = 340 });
        await Task.Delay(380, c);
        _pointer.Send("pointer.move", new { x = 620, y = 340, ms = 420 });
        await Task.Delay(440, c);
        _pointer.Send("pointer.mark", new { kind = "ring", x = 530, y = 316, w = 180, h = 48, label = k.Guardian.Halted ? "SHIKAI Cursor" : "BANKAI Cursor" });
        _pointer.Send("pointer.press", null);
        await Task.Delay(1100, c);
        _pointer.Send("pointer.clear", new { now = false });
        return new { ok = true, note = "AI cursor demo completed on your X11 desktop." };
#endif
    }

    async Task<object> CaptureScreenText(CancellationToken c)
    {
        if (k.Attention.Mode(k.Presence).Mode is Quiet.Privacy) return new { ok = false, note = "Privacy mode is active." };
#if !WINDOWS
        var cap = await LinuxVision.CaptureAsync(1280, 70, true, c, includeA11y: true, a11yLimit: 24);
        if (cap.Protected)
            return new { ok = false, app = cap.ActiveApp, title = cap.ActiveTitle, text = "", note = cap.Error ?? "Password manager is active." };
        if (cap.Ok)
        {
            var a11y = cap.A11y ?? await LinuxVision.A11yTreeAsync(cap.ActiveApp, 24, c);
            var controls = a11y.Where(x => !x.IsPassword).Take(14).Select(x => $"{x.Kind}: {x.Name}{(x.CxNorm > 0 || x.CyNorm > 0 ? $" @ [{x.CyNorm},{x.CxNorm}]" : "")}").ToList();
            var controlsLine = controls.Count > 0 ? $"\nControls: {string.Join(" | ", controls)}" : "\nControls: (none exposed via AT-SPI; vision JPEG ready)";
            var winList = cap.Windows.Count > 0 ? $"\nWindows: {string.Join(", ", cap.Windows.Take(8).Select(w => w.App))}" : "";
            _lastScreen = new { app = cap.ActiveApp, title = cap.ActiveTitle, at = k.Clock.Now, snippet = $"{cap.ImageW}x{cap.ImageH} JPEG ({cap.JpegBytes / 1024} KB, {cap.Ms:0} ms via {cap.Method}){controlsLine}" };
            k.Events.Publish("screen.read", new { app = cap.ActiveApp, title = cap.ActiveTitle, ms = cap.Ms, bytes = cap.JpegBytes, method = cap.Method, controls = controls.Count }, Origin.Owner, "screen");
            return new
            {
                ok = true,
                app = cap.ActiveApp,
                title = cap.ActiveTitle,
                ms = cap.Ms,
                bytes = cap.JpegBytes,
                width = cap.ImageW,
                height = cap.ImageH,
                method = cap.Method,
                controls = controls.Count,
                text = $"{cap.ActiveApp} — {cap.ActiveTitle} ({cap.ImageW}x{cap.ImageH} JPEG, {cap.JpegBytes / 1024} KB in {cap.Ms:0} ms via {cap.Method}){winList}{controlsLine}",
                note = "Fast JPEG captured locally + AT-SPI controls inspected (never stored to disk permanently).",
            };
        }
#else
        var wcap = await WinVision.CaptureAsync(1280, 70, c, includeA11y: true, a11yLimit: 24);
        if (wcap.Protected)
            return new { ok = false, app = wcap.ActiveApp, title = wcap.ActiveTitle, text = "", note = wcap.Error ?? "Password manager is active." };
        if (wcap.Ok)
        {
            var controls = (wcap.A11y ?? []).Where(x => !x.IsPassword).Take(14).Select(x => $"{x.Kind}: {x.Name}{(x.CxNorm > 0 || x.CyNorm > 0 ? $" @ [{x.CyNorm},{x.CxNorm}]" : "")}").ToList();
            var controlsLine = controls.Count > 0 ? $"\nControls: {string.Join(" | ", controls)}" : "\nControls: (none exposed via UIA; vision JPEG ready)";
            var winList = wcap.Windows.Count > 0 ? $"\nWindows: {string.Join(", ", wcap.Windows.Take(8).Select(w => w.App))}" : "";
            _lastScreen = new { app = wcap.ActiveApp, title = wcap.ActiveTitle, at = k.Clock.Now, snippet = $"{wcap.ImageW}x{wcap.ImageH} JPEG ({wcap.JpegBytes / 1024} KB, {wcap.Ms:0} ms via {wcap.Method}){controlsLine}" };
            k.Events.Publish("screen.read", new { app = wcap.ActiveApp, title = wcap.ActiveTitle, ms = wcap.Ms, bytes = wcap.JpegBytes, method = wcap.Method, controls = controls.Count }, Origin.Owner, "screen");
            return new
            {
                ok = true,
                app = wcap.ActiveApp,
                title = wcap.ActiveTitle,
                ms = wcap.Ms,
                bytes = wcap.JpegBytes,
                width = wcap.ImageW,
                height = wcap.ImageH,
                method = wcap.Method,
                controls = controls.Count,
                text = $"{wcap.ActiveApp} — {wcap.ActiveTitle} ({wcap.ImageW}x{wcap.ImageH} JPEG, {wcap.JpegBytes / 1024} KB in {wcap.Ms:0} ms via {wcap.Method}){winList}{controlsLine}",
                note = "Fast JPEG captured locally + UI Automation controls inspected (never stored to disk permanently).",
            };
        }
#endif
        var front = Desk.Front();
        var tmp = Path.Combine(Path.GetTempPath(), $"zangetsu-snap-{Guid.NewGuid():n}.png");
        try
        {
            await Ocr.Save(tmp);
            var text = "";
#if !WINDOWS
            text = await Ocr.ReadFile(tmp, c);
#else
            var words = await Ocr.Read(front?.Handle ?? 0);
            text = string.Join(' ', words.Select(w => w.Text));
#endif
            var snippet = text.Length > 1200 ? text[..1200] + "…" : text;
            _lastScreen = new { app = front?.App ?? "", title = front?.Title ?? "", at = k.Clock.Now, snippet };
            k.Events.Publish("screen.read", new { app = front?.App ?? "", title = front?.Title ?? "", chars = text.Length }, Origin.Owner, "screen");
            return new
            {
                ok = true,
                app = front?.App ?? "",
                title = front?.Title ?? "",
                text = snippet,
                note = snippet.Length > 0 ? "Captured locally and deleted immediately." : "Snapshot succeeded, but no readable text found (install tesseract-ocr for offline OCR).",
            };
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new { ok = false, app = front?.App ?? "", title = front?.Title ?? "", text = "", note = e.Message };
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } }
    }

    public async Task Run(CancellationToken outside = default)
    {
        using var all = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, outside); k.Pipe.Start(); if (Environment.GetEnvironmentVariable("ZANGETSU_NO_KEYS") == null) _keys = new Hotkeys((0x23, () => Emergency("Ctrl+Alt+End"))); Log.Info($"core ready, pid {Environment.ProcessId}, keys {_keys?.Ready}");
        _ = Every(TimeSpan.FromSeconds(4), Watch, all.Token); _ = Every(TimeSpan.FromSeconds(45), Think, all.Token); _ = Every(TimeSpan.FromHours(6), Care, all.Token); _ = Every(TimeSpan.FromSeconds(1), k.Reminders.Due, all.Token);
        _ = Every(TimeSpan.FromSeconds(60), () => k.Guardian.Halted || k.Attention.Mode(k.Presence).Mode is Quiet.Gaming or Quiet.Recording ? Task.CompletedTask : k.Connectors!.SyncAll(false, all.Token), all.Token);
        using var r = outside.Register(() => _quit.TrySetResult()); await _quit.Task; _stop.Cancel(); Log.Info("core stopped");
    }

    static async Task Every(TimeSpan t, Func<Task> f, CancellationToken c) { try { while (!c.IsCancellationRequested) { try { await f(); } catch (Exception e) when (e is not OperationCanceledException) { Log.Error("loop", e); } await Task.Delay(t, c); } } catch (OperationCanceledException) { } }

    string[] _words = []; DateTimeOffset _wordsAt;
    /// <summary>Notices the situation. Titles stay in memory and are not stored.</summary>
    Task Watch()
    {
        var now = k.Clock.Now; if (now - _wordsAt > TimeSpan.FromMinutes(5)) { _words = k.ProjectWords(); _wordsAt = now; }
        var p = k.Presence = k.Eyes.Look(_words, now); var mode = k.Attention.Mode(p).Mode; if (p.IdleSeconds > 600) _left = now;
        if (k.Settings.Flag("screen.watch", true) && !k.Guardian.Halted && mode is not (Quiet.Recording or Quiet.Privacy) && p.Activity.Window is { } win && (win.App.Length > 0 || win.Title.Length > 0))
            _lastScreen = new { app = win.App, title = win.Title, at = now, kind = p.Activity.Kind.ToString().ToLowerInvariant() };
        var heavy = mode is Quiet.Gaming or Quiet.Recording ? k.Attention.Mode(p).Why ?? "you asked for quiet" : p.RenderingNow && k.Settings.Flag("yield.render") ? "a render is running" : null;
        if (heavy != k.Local.Suspended) { k.Local.Suspend(heavy); k.Events.Publish("model.yielded", new { on = heavy != null, why = heavy }); }
        var hide = mode is Quiet.Recording or Quiet.Privacy; if (hide != _hidden) { _hidden = hide; k.Pipe.Broadcast("hide", new { on = hide }); }
        k.Local.Trim(TimeSpan.FromMinutes(Profile.Release(k.Settings))); return Task.CompletedTask;
    }

    /// <summary>Once in a while: is anything going wrong, is it time for something, is the owner drifting?</summary>
    async Task Think()
    {
        var p = k.Presence; if (p == null || k.Guardian.Halted) return; var now = k.Clock.Now; var r = Routine.From(k.Settings); var t = TimeOnly.FromDateTime(now.LocalDateTime); var day = now.LocalDateTime.ToString("yyyyMMdd"); var here = p.IdleSeconds < 90 && p.Now.AddSeconds(-p.IdleSeconds) > k.ActedAt.AddSeconds(1.5);
        var plan = k.Plan(); var issues = k.Issues(plan);
        var autoBrief = k.Settings.Flag("brief.auto", false);
        if (here && t >= r.Start.AddMinutes(-12) && t < r.Start.AddMinutes(5)) k.Local.Warm(); // ready by the time work starts
        if (autoBrief && here && t >= r.Start.AddMinutes(-10) && t < r.Start) { var first = plan.On(now.LocalDateTime.Date).FirstOrDefault(); if (first != null) await k.Offer("prepare." + day, Severity.Attention, $"Work starts in {Phrase.Length((r.Start - t).TotalMinutes)}. First up: {first.Title}.", null, routine: true); }
        if (autoBrief && here && t >= r.Start && t < r.End) { var b = k.Briefer.Start(plan, issues, null, null); await k.Offer("brief." + day, Severity.Attention, b.Spoken, b.Scene, routine: true); }
        if (autoBrief && here && t >= r.End && t < r.End.AddHours(2)) { var done = k.Work.All(false).Where(x => x.Status == Core.Planning.Status.Done && x.Done?.LocalDateTime.Date == now.LocalDateTime.Date).ToList(); if (done.Count > 0 || plan.Outlooks.Count > 0) { var e = k.Briefer.Evening(plan, done); await k.Offer("evening." + day, Severity.Attention, e.Spoken, e.Scene, routine: true); } }
        if (!here) return;
        foreach (var i in issues.Where(i => i.Severity != Severity.Info).Take(2)) await k.Offer("issue." + i.Key, i.Severity, $"{i.What} {i.Why} {i.Recommend}", new("notice", [new Agenda([new(i.What, i.Critical is { } c && c > now ? "by " + Phrase.Day(c, now) : null, i.Recommend, i.Severity == Severity.Urgent ? "warn" : "normal")])], null, 14));
        if (k.Workflows.Habit() is { } habit) await k.Offer("habit." + string.Join("|", habit), Severity.Info, $"You often {Phrase.List(habit)} together. Say “when I say”, a phrase, and those steps, and I'll do them in one go.", null, again: TimeSpan.FromDays(30));
        if (now > k.TalkingUntil && k.Keeper.Consider(p, plan) is { } v) await Discipline(v);
    }

    async Task Discipline(Intervention v)
    {
        var text = k.Briefer.Nudge(v); k.Events.Publish("discipline." + v.Push.ToString().ToLowerInvariant(), new { task = v.Task.Task.Title, v.Why }); k.Attention.Said(v.Key); k.Sound("reveal");
        k.Show(new("notice", [new Notice(text), new Notice("Ctrl+Alt+X dismisses this for half an hour.", "quiet")], null, 16)); if (k.Voice != null) await k.Voice.Say(text, "en");
        if (v.Push != Push.Enforce) return;
        // Enforcement only does what the owner authorised in advance, never closes anything, and can be undone.
        await Task.Delay(8000); if (k.Keeper.Consider(k.Presence!, k.Plan()) == null && k.Presence!.Activity.Kind != Doing.Entertainment) return;
        var w = Desk.Front(); await k.Assistant.Act("media.pause", new { app = w == null ? "" : Desk.Name(w) }, "Pause playback", "discipline protocol", c => HandsService.Media(false, c), "en", Origin.System, undo: () => HandsService.Media(true));
        if (w != null) await k.Assistant.Act("window.manage", new { app = Desk.Name(w) }, "Minimise " + Desk.Name(w), "discipline protocol", _ => { Desk.Minimize(w.Handle); return Task.FromResult(new Outcome(true, "Minimised.", true)); }, "en", Origin.System, undo: () => { Desk.Restore(w.Handle); return Task.FromResult(new Outcome(true, "")); });
    }

    /// <summary>Housekeeping: a restorable daily backup and a bounded log.</summary>
    Task Care()
    {
        var dir = Paths.In("backups"); Directory.CreateDirectory(dir); var f = Path.Combine(dir, $"zangetsu-{k.Clock.Now.LocalDateTime:yyyy-MM-dd}.db"); if (!File.Exists(f)) k.Db.BackupTo(f);
        foreach (var old in new DirectoryInfo(dir).GetFiles("zangetsu-*.db").OrderByDescending(x => x.Name).Skip(7)) old.Delete(); k.Events.Prune(TimeSpan.FromDays(14), TimeSpan.FromDays(90)); return Task.CompletedTask;
    }

    public void Dispose() { _stop.Cancel(); _keys?.Dispose();
#if !WINDOWS
        _killSwitch?.Dispose();
        _pointer?.Dispose();
        LinuxVision.Shutdown();
#endif
        (k.Voice as IDisposable)?.Dispose(); k.Dispose(); }
}
