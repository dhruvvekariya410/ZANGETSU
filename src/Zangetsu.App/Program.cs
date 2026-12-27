#if WINDOWS
using System.Diagnostics;
using System.Drawing;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Zangetsu.App;

static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindowW(string? cls, string title);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint h, int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint h);

    [STAThread]
    static int Main(string[] args)
    {
        var port = 3737;
        foreach (var a in args)
        {
            if (a.StartsWith("port=", StringComparison.OrdinalIgnoreCase) && int.TryParse(a[5..], out var p) && p is >= 1024 and <= 65535)
                port = p;
        }

        using var mutex = new Mutex(true, @"Local\ZangetsuApp", out var isOwner);
        if (!isOwner)
        {
            FocusExisting();
            return 0;
        }

        ApplicationConfiguration.Initialize();

        var bridge = EnsureBridge(port);
        RegisterOwnPid(port);

        // If WebView2 Runtime isn't installed, fall back seamlessly to Edge/Chrome --app mode.
        if (!HasWebView2Runtime())
        {
            TryOpenBrowserApp(port);
            return 0;
        }

        Application.Run(new CockpitForm(port, bridge));
        return 0;
    }

    static void FocusExisting()
    {
        var h = FindWindowW(null, "ZANGETSU");
        if (h == 0) return;
        ShowWindow(h, 9); // SW_RESTORE
        SetForegroundWindow(h);
    }

    static bool HasWebView2Runtime()
    {
        try
        {
            var v = CoreWebView2Environment.GetAvailableBrowserVersionString();
            return !string.IsNullOrEmpty(v);
        }
        catch (Exception)
        {
            return false;
        }
    }

    static bool IsListening(int port)
    {
        try
        {
            using var client = new TcpClient();
            var task = client.ConnectAsync("127.0.0.1", port);
            return task.Wait(250) && client.Connected;
        }
        catch (Exception)
        {
            return false;
        }
    }

    static string CliPath() => Path.Combine(AppContext.BaseDirectory, "zangetsu-cli.exe");

    static Process? EnsureBridge(int port)
    {
        if (IsListening(port)) return null;
        var cli = CliPath();
        if (!File.Exists(cli)) return null;
        try
        {
            var psi = new ProcessStartInfo(cli)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = AppContext.BaseDirectory,
            };
            psi.ArgumentList.Add("ui");
            psi.ArgumentList.Add($"port={port}");
            var proc = Process.Start(psi);
            for (var i = 0; i < 50; i++)
            {
                if (IsListening(port)) return proc;
                if (proc is { HasExited: true }) break;
                Thread.Sleep(200);
            }
            return proc;
        }
        catch (Exception)
        {
            return null;
        }
    }

    static void RegisterOwnPid(int port)
    {
        _ = port;
        var cli = CliPath();
        if (!File.Exists(cli)) return;
        try
        {
            var psi = new ProcessStartInfo(cli)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = AppContext.BaseDirectory,
            };
            psi.ArgumentList.Add("own.register");
            psi.ArgumentList.Add($"pid={Environment.ProcessId}");
            Process.Start(psi)?.Dispose();
        }
        catch (Exception) { }
    }

    internal static bool KeepBackgroundEnabled()
    {
        if (Environment.GetEnvironmentVariable("ZANGETSU_KEEP_BACKGROUND") == "1") return true;
        var cli = CliPath();
        if (!File.Exists(cli)) return false;
        try
        {
            var psi = new ProcessStartInfo(cli)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = AppContext.BaseDirectory,
            };
            psi.ArgumentList.Add("settings");
            using var p = Process.Start(psi);
            if (p == null) return false;
            var json = p.StandardOutput.ReadToEnd();
            p.WaitForExit(2000);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("ui.keepBackground", out var v))
                return string.Equals(v.ToString(), "true", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { }
        return false;
    }

    internal static void ShutdownAll(Process? bridge)
    {
        var cli = CliPath();
        if (File.Exists(cli))
        {
            try
            {
                var psi = new ProcessStartInfo(cli)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = AppContext.BaseDirectory,
                };
                psi.ArgumentList.Add("quit");
                using var q = Process.Start(psi);
                q?.WaitForExit(2500);
            }
            catch (Exception) { }
        }
        if (bridge != null)
        {
            try
            {
                if (!bridge.HasExited && !bridge.WaitForExit(1200))
                    bridge.Kill(entireProcessTree: true);
            }
            catch (Exception) { }
            finally { bridge.Dispose(); }
        }
    }

    internal static void TryOpenBrowserApp(int port)
    {
        var url = $"http://127.0.0.1:{port}/";
        string[] candidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"BraveSoftware\Brave-Browser\Application\brave.exe"),
        ];
        foreach (var bin in candidates)
        {
            if (!File.Exists(bin)) continue;
            try
            {
                var psi = new ProcessStartInfo(bin) { UseShellExecute = false };
                psi.ArgumentList.Add($"--app={url}");
                psi.ArgumentList.Add("--window-size=1280,820");
                Process.Start(psi)?.Dispose();
                return;
            }
            catch (Exception) { }
        }
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception) { }
    }
}

sealed class CockpitForm : Form
{
    readonly int _port;
    readonly string _url;
    readonly Process? _bridge;
    readonly WebView2 _webView;
    bool _shuttingDown;

    public CockpitForm(int port, Process? bridge)
    {
        _port = port;
        _url = $"http://127.0.0.1:{port}/";
        _bridge = bridge;

        Text = "ZANGETSU";
        Size = new Size(1280, 820);
        MinimumSize = new Size(760, 560);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(0x0A, 0x0D, 0x13);

        var iconPath = FindIcon();
        if (iconPath != null)
        {
            try { Icon = new Icon(iconPath); }
            catch (Exception) { }
        }

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.FromArgb(0x0A, 0x0D, 0x13),
        };
        Controls.Add(_webView);

        Load += async (_, _) => await InitWebViewAsync();
        FormClosing += OnClosing;
    }

    static string? FindIcon()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "assets", "zangetsu.ico");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    async Task InitWebViewAsync()
    {
        try
        {
            var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zangetsu", "webview2");
            Directory.CreateDirectory(dataDir);
            var env = await CoreWebView2Environment.CreateAsync(null, dataDir);
            await _webView.EnsureCoreWebView2Async(env);

            var core = _webView.CoreWebView2;
            core.PermissionRequested += (_, e) =>
            {
                if (e.PermissionKind == CoreWebView2PermissionKind.Microphone &&
                    e.Uri.StartsWith(_url, StringComparison.OrdinalIgnoreCase))
                {
                    e.State = CoreWebView2PermissionState.Allow;
                    e.Handled = true;
                }
                else
                {
                    e.State = CoreWebView2PermissionState.Deny;
                    e.Handled = true;
                }
            };
            core.NewWindowRequested += (_, e) =>
            {
                if (e.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    e.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    if (!e.Uri.StartsWith(_url, StringComparison.OrdinalIgnoreCase))
                    {
                        e.Handled = true;
                        try { Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true })?.Dispose(); }
                        catch (Exception) { }
                    }
                }
            };
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsSwipeNavigationEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = true;

            _webView.Source = new Uri(_url);
        }
        catch (Exception)
        {
            Program.TryOpenBrowserApp(_port);
            _shuttingDown = true;
            Close();
        }
    }

    void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        // Minimizing never triggers FormClosing, so background voice stays active while minimized.
        // Closing the window cleanly stops WebView2 audio, ZangetsuCore, and bridge unless ui.keepBackground is true.
        var keepBg = Program.KeepBackgroundEnabled();
        Hide();
        try { _webView.Dispose(); }
        catch (Exception) { }
        if (!keepBg) Program.ShutdownAll(_bridge);
    }
}
#endif
