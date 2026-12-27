#if !WINDOWS
using Zangetsu.Hands;

namespace Zangetsu.Tests;

public sealed class LinuxDesktopTests
{
    [Fact]
    public void Tesseract_tsv_is_parsed_into_offset_words_and_grouped_lines()
    {
        const string tsv = """
            level	page_num	block_num	par_num	line_num	word_num	left	top	width	height	conf	text
            4	1	1	1	1	0	10	20	200	30	-1	
            5	1	1	1	1	1	10	20	60	24	95.2	Sign
            5	1	1	1	1	2	78	20	35	24	92.0	In
            5	1	1	1	1	3	120	20	40	24	12.0	junk
            5	1	1	1	2	1	10	70	90	26	88.5	Settings
            """;

        var words = Ocr.ParseTsv(tsv, offsetX: 100, offsetY: 50);
        Assert.Equal(3, words.Count);
        Assert.Equal("Sign", words[0].Text);
        Assert.Equal(110, words[0].X);
        Assert.Equal(70, words[0].Y);

        var targets = Ocr.ToTargets(words, (nint)42);
        var line = Assert.Single(targets, t => t.Name == "Sign In");
        Assert.Equal(110, line.X);
        Assert.Equal(70, line.Y);
        Assert.Equal(103, line.W);
        Assert.Contains(targets, t => t.Name == "Settings" && t.Kind == "text");
    }

    [Fact]
    public async Task Disarmed_hands_refuse_pointer_and_click_actions()
    {
        var prev = HandsService.InputArmed;
        HandsService.InputArmed = false;
        try
        {
            var hands = new HandsService();
            var m = HandsService.MoveTo(100, 100);
            var c = HandsService.ClickAt(100, 100);
            var p = await hands.Press("Save");
            Assert.False(m.Ok);
            Assert.False(c.Ok);
            Assert.False(p.Ok);
        }
        finally
        {
            HandsService.InputArmed = prev;
        }
    }

    [Fact]
    public void Own_window_detection_excludes_zangetsu_windows_and_remembers_last_external()
    {
        Desk.Own.Add(99991);
        try
        {
            Assert.True(Desk.IsOwn(new((nint)101, "Some Title", "python3", null, 99991, false)));
            Assert.True(Desk.IsOwn(new((nint)102, "Anything", "Zangetsu", null, 12345, false)));
            Assert.True(Desk.IsOwn(new((nint)103, "ZANGETSU", "python3.12", null, 12346, false)));
            Assert.True(Desk.IsOwn(new((nint)104, "ZANGETSU AI Cursor", "python3", null, 12347, false)));

            var chrome = new Win32Window((nint)201, "YouTube - Google Chrome", "google-chrome", "/usr/bin/google-chrome", 55555, false);
            Assert.False(Desk.IsOwn(chrome));
            Desk.RememberFocus(chrome);
            Assert.Equal((nint)201, Desk.LastExternalHandle);

            var ownWin = new Win32Window((nint)202, "ZANGETSU", "Zangetsu", "/usr/bin/python3", 99991, false);
            Desk.RememberFocus(ownWin);
            Assert.Equal((nint)201, Desk.LastExternalHandle);
        }
        finally
        {
            Desk.Own.Remove(99991);
        }
    }

    [Theory]
    [InlineData("enter", "Return")]
    [InlineData("return", "Return")]
    [InlineData("esc", "Escape")]
    [InlineData("escape", "Escape")]
    [InlineData("tab", "Tab")]
    [InlineData("left", "Left")]
    [InlineData("right", "Right")]
    [InlineData("up", "Up")]
    [InlineData("down", "Down")]
    [InlineData("f5", "F5")]
    [InlineData("f11", "F11")]
    [InlineData("backspace", "BackSpace")]
    [InlineData("delete", "Delete")]
    [InlineData("pageup", "Page_Up")]
    [InlineData("pagedown", "Page_Down")]
    [InlineData("win", "Super_L")]
    [InlineData("meta", "Super_L")]
    [InlineData("ctrl+enter", "ctrl+Return")]
    [InlineData("alt+left", "alt+Left")]
    [InlineData("ctrl+shift+tab", "ctrl+shift+Tab")]
    public void Linux_keysym_mapping_normalizes_xdotool_key_names(string input, string expected)
    {
        Assert.Equal(expected, HandsService.MapX11Combo(input));
    }

    [Fact]
    public async Task Linux_safety_blocks_password_managers_password_fields_ctrl_alt_and_zangetsu_hotkeys()
    {
        Assert.True(HandsService.IsProtectedWindow(new((nint)301, "Vault - Bitwarden", "bitwarden", null, 1111, false)));
        Assert.True(HandsService.IsProtectedWindow(new((nint)302, "Unlock Login Keyring", "gcr-prompter", null, 1112, false)));
        Assert.True(HandsService.IsProtectedWindow(new((nint)303, "Passwords - KeePassXC", "keepassxc", null, 1113, false)));
        Assert.False(HandsService.IsProtectedWindow(new((nint)304, "README.md - Code", "code", null, 1114, false)));

        Assert.NotNull(HandsService.CheckSafeCombo("ctrl+alt+End"));
        Assert.NotNull(HandsService.CheckSafeCombo("ctrl+alt+t"));
        Assert.NotNull(HandsService.CheckSafeCombo("win+alt+c"));
        Assert.NotNull(HandsService.CheckSafeCombo("super+alt+o"));
        Assert.Null(HandsService.CheckSafeCombo("ctrl+l"));
        Assert.Null(HandsService.CheckSafeCombo("f5"));

        var prevArm = HandsService.InputArmed;
        var prevPw = HandsService.PasswordFieldCheck;
        HandsService.InputArmed = true;
        HandsService.PasswordFieldCheck = () => true;
        try
        {
            var hands = new HandsService();
            var typed = await hands.Type("secret123");
            Assert.False(typed.Ok);
            Assert.Contains("password field", typed.Message, StringComparison.OrdinalIgnoreCase);

            var badKey = await hands.Keys("ctrl+alt+End");
            Assert.False(badKey.Ok);
            Assert.Contains("ctrl+alt", badKey.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            HandsService.InputArmed = prevArm;
            HandsService.PasswordFieldCheck = prevPw;
        }
    }

    [Fact]
    public void Vision_coordinates_scale_from_normalized_0_1000_with_window_offset()
    {
        var box = new Zangetsu.Core.Mind.VisionCoords.CaptureBox(OffsetX: 100, OffsetY: 50, CaptureW: 1920, CaptureH: 1080, ImageW: 1280, ImageH: 720);
        var (cx, cy) = Zangetsu.Core.Mind.VisionCoords.ToPixels(yNorm: 500, xNorm: 500, box);
        Assert.Equal(1060, cx);
        Assert.Equal(590, cy);

        var (lx, ly) = Zangetsu.Core.Mind.VisionCoords.ToPixels(yNorm: 0, xNorm: 0, box);
        Assert.Equal(100, lx);
        Assert.Equal(50, ly);

        var (rx, ry) = Zangetsu.Core.Mind.VisionCoords.ToPixels(yNorm: 1000, xNorm: 1000, box);
        Assert.Equal(2020, rx);
        Assert.Equal(1130, ry);
    }

    [Fact]
    public void Sword_3d_uses_lazy_loader_existing_glb_shader_and_retreat_halts_raf()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? htmlPath = null;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Zangetsu.Cli", "ui", "index.html");
            if (File.Exists(candidate)) { htmlPath = candidate; break; }
            dir = dir.Parent;
        }
        Assert.NotNull(htmlPath);
        var html = File.ReadAllText(htmlPath!);

        // Must NOT eagerly import Three.js or GLTFLoader via <script type="module">.
        Assert.DoesNotContain("<script type=\"module\">", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("import * as THREE from \"/vendor/three.module.js\"", html, StringComparison.Ordinal);

        // Must default to 3D GLB (falling back cleanly to static PNG/SVG) while preserving optional Static mode.
        Assert.Contains("settings[\"sword.mode\"] || \"3d\"", html, StringComparison.Ordinal);
        Assert.Contains("window.ensureZangetsu3D = function", html, StringComparison.Ordinal);
        Assert.Contains("if (mode !== \"3d\")", html, StringComparison.Ordinal);
        Assert.Contains("import(\"/vendor/three.module.js\")", html, StringComparison.Ordinal);
        Assert.Contains("import(\"/vendor/GLTFLoader.js\")", html, StringComparison.Ordinal);

        // Retreat Sword replaces Compact and halts rAF immediately; zero duplicate cloth/chain meshes.
        Assert.DoesNotContain("id=\"btn-compact\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"btn-retreat\"", html, StringComparison.Ordinal);
        Assert.Contains("applySwordRetreated", html, StringComparison.Ordinal);
        Assert.Contains("duplicateMeshesAdded: 0", html, StringComparison.Ordinal);
        Assert.Contains("onBeforeCompile", html, StringComparison.Ordinal);
        Assert.Contains("smoothstep(0.765, 0.96, zN)", html, StringComparison.Ordinal);
        Assert.Contains("smoothstep(0.84, 0.96, zN)", html, StringComparison.Ordinal);
        Assert.Contains("window.addEventListener(\"blur\", stop3D)", html, StringComparison.Ordinal);
        Assert.Contains("bakeSwordSnapshot", html, StringComparison.Ordinal);

        // Part 5: Material-3 side-by-side layout, slide-over Tools drawer, no redundant banners or orange audio hint.
        Assert.DoesNotContain("id=\"shikai-banner\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"audio-hint\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"tools-drawer\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"btn-tools\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"btn-audio-mode\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"voice-state-pill\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"action-chip-bar\"", html, StringComparison.Ordinal);
        Assert.Contains("addEventListener(\"tool.step\"", html, StringComparison.Ordinal);
        Assert.Contains("addEventListener(\"voice.state\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Mode_transition_logging_records_caller_and_reason()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"zangetsu-mode-test-{Guid.NewGuid():N}.log");
        var prev = Zangetsu.Core.Guardian.GuardianService.ModeLogPath;
        Zangetsu.Core.Guardian.GuardianService.ModeLogPath = tmp;
        try
        {
            Zangetsu.Core.Guardian.GuardianService.LogModeTransition("BANKAI", "SHIKAI", "KillSwitch", "double_esc");
            Zangetsu.Core.Guardian.GuardianService.LogModeTransition("SHIKAI", "BANKAI", "shortcut/ui", "toggle_to_bankai");
            var text = File.ReadAllText(tmp);
            Assert.Contains("BANKAI -> SHIKAI caller=KillSwitch reason=double_esc", text, StringComparison.Ordinal);
            Assert.Contains("SHIKAI -> BANKAI caller=shortcut/ui reason=toggle_to_bankai", text, StringComparison.Ordinal);
        }
        finally
        {
            Zangetsu.Core.Guardian.GuardianService.ModeLogPath = prev;
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void Closing_window_shuts_down_core_and_bridge_cleanly()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? root = null;
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "scripts", "zangetsu-app.py"))) { root = dir.FullName; break; }
            dir = dir.Parent;
        }
        Assert.NotNull(root);
        var appPy = File.ReadAllText(Path.Combine(root!, "scripts", "zangetsu-app.py"));
        var uiCs = File.ReadAllText(Path.Combine(root!, "src", "Zangetsu.Cli", "Ui.cs"));
        var html = File.ReadAllText(Path.Combine(root!, "src", "Zangetsu.Cli", "ui", "index.html"));

        Assert.Contains("def shutdown_all(", appPy, StringComparison.Ordinal);
        Assert.Contains("def _pkill_leftovers(", appPy, StringComparison.Ordinal);
        Assert.Contains("view.terminate_web_process()", appPy, StringComparison.Ordinal);
        Assert.Contains("win.connect(\"delete-event\", close_app)", appPy, StringComparison.Ordinal);
        Assert.Contains("win.connect(\"destroy\", close_app)", appPy, StringComparison.Ordinal);
        Assert.Contains("keep_background_enabled()", appPy, StringComparison.Ordinal);
        Assert.Contains("if (name == \"quit\")", uiCs, StringComparison.Ordinal);
        Assert.Contains("HadSseClient", uiCs, StringComparison.Ordinal);
        Assert.Contains("stop.Cancel()", uiCs, StringComparison.Ordinal);
        Assert.Contains("id=\"btn-quit-app\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"chk-keep-bg\"", html, StringComparison.Ordinal);
    }
}
#endif
