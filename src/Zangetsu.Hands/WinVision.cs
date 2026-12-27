#if WINDOWS
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Interop.UIAutomationClient;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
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
/// Fast Windows JPEG screen capture (BitBlt + WinRT BitmapEncoder) with optional UI Automation controls
/// carrying normalized [y, x] coordinates (0-1000) and non-password input value previews.
/// </summary>
public static class WinVision
{
    static readonly Regex ProtectedRe = new(
        @"(1password|bitwarden|keepass|keepassxc|credentialuibroker|consent|logonui|windowssecurity|sechealthui|lockapp|lastpass|dashlane|enpass|proton-pass)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly int[] InteractiveTypes =
    [
        UIA_ControlTypeIds.UIA_ButtonControlTypeId,
        UIA_ControlTypeIds.UIA_HyperlinkControlTypeId,
        UIA_ControlTypeIds.UIA_MenuItemControlTypeId,
        UIA_ControlTypeIds.UIA_TabItemControlTypeId,
        UIA_ControlTypeIds.UIA_CheckBoxControlTypeId,
        UIA_ControlTypeIds.UIA_RadioButtonControlTypeId,
        UIA_ControlTypeIds.UIA_ListItemControlTypeId,
        UIA_ControlTypeIds.UIA_ComboBoxControlTypeId,
        UIA_ControlTypeIds.UIA_SplitButtonControlTypeId,
        UIA_ControlTypeIds.UIA_TreeItemControlTypeId,
        UIA_ControlTypeIds.UIA_EditControlTypeId,
        UIA_ControlTypeIds.UIA_DataItemControlTypeId,
    ];

    [DllImport("user32.dll")] static extern nint GetDC(nint h);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint h, nint dc);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleBitmap(nint dc, int w, int h);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint o);
    [DllImport("gdi32.dll")] static extern bool BitBlt(nint d, int x, int y, int w, int h, nint s, int sx, int sy, uint op);
    [DllImport("gdi32.dll")] static extern int GetDIBits(nint dc, nint b, uint start, uint n, byte[] bits, ref BITMAPINFOHEADER i, uint use);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint o);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint o);
    [StructLayout(LayoutKind.Sequential)] struct BITMAPINFOHEADER { public uint Size; public int W, H; public ushort Planes, Bits; public uint Comp, Image; public int Xp, Yp; public uint Used, Important; }

    public static VisionCapture? LastCapture { get; private set; }
    public static double LastCaptureMs { get; private set; }

    static byte[] GrabScreen(int x, int y, int w, int h)
    {
        var sc = GetDC(0);
        var dc = CreateCompatibleDC(sc);
        var bmp = CreateCompatibleBitmap(sc, w, h);
        var old = SelectObject(dc, bmp);
        try
        {
            BitBlt(dc, 0, 0, w, h, sc, x, y, 0x00CC0020);
            var info = new BITMAPINFOHEADER { Size = 40, W = w, H = -h, Planes = 1, Bits = 32 };
            var px = new byte[w * h * 4];
            SelectObject(dc, old);
            GetDIBits(sc, bmp, 0, (uint)h, px, ref info, 0);
            for (int k = 3; k < px.Length; k += 4) px[k] = 255;
            return px;
        }
        finally
        {
            DeleteObject(bmp);
            DeleteDC(dc);
            _ = ReleaseDC(0, sc);
        }
    }

    static string KindOf(int t) => t switch
    {
        var x when x == UIA_ControlTypeIds.UIA_ButtonControlTypeId => "push_button",
        var x when x == UIA_ControlTypeIds.UIA_HyperlinkControlTypeId => "link",
        var x when x == UIA_ControlTypeIds.UIA_EditControlTypeId => "entry",
        var x when x == UIA_ControlTypeIds.UIA_MenuItemControlTypeId => "menu_item",
        var x when x == UIA_ControlTypeIds.UIA_TabItemControlTypeId => "tab",
        var x when x == UIA_ControlTypeIds.UIA_CheckBoxControlTypeId => "check_box",
        var x when x == UIA_ControlTypeIds.UIA_RadioButtonControlTypeId => "radio_button",
        var x when x == UIA_ControlTypeIds.UIA_ComboBoxControlTypeId => "combo_box",
        var x when x == UIA_ControlTypeIds.UIA_ListItemControlTypeId => "list_item",
        var x when x == UIA_ControlTypeIds.UIA_TreeItemControlTypeId => "tree_item",
        var x when x == UIA_ControlTypeIds.UIA_DataItemControlTypeId => "row",
        _ => "control",
    };

    public static List<A11yElement> UiaElements(nint window, int capX, int capY, int capW, int capH, int limit = 40)
    {
        var list = new List<A11yElement>();
        if (window == 0) return list;
        try
        {
            var app = Desk.Of(window).App;
            var req = Uia.Auto.CreateCacheRequest();
            req.AddProperty(UIA_PropertyIds.UIA_NamePropertyId);
            req.AddProperty(UIA_PropertyIds.UIA_ControlTypePropertyId);
            req.AddProperty(UIA_PropertyIds.UIA_BoundingRectanglePropertyId);
            req.AddProperty(UIA_PropertyIds.UIA_IsOffscreenPropertyId);
            req.AddProperty(UIA_PropertyIds.UIA_IsPasswordPropertyId);
            req.AddProperty(UIA_PropertyIds.UIA_HasKeyboardFocusPropertyId);
            req.AddProperty(UIA_PropertyIds.UIA_ValueValuePropertyId);

            var cond = Uia.Auto.CreateOrConditionFromArray([.. InteractiveTypes.Select(id => Uia.Auto.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, id))]);
            var root = Uia.Auto.ElementFromHandle(window);
            var all = root?.FindAllBuildCache(TreeScope.TreeScope_Descendants, cond, req);
            if (all == null) return list;
            double sw = Math.Max(1, capW);
            double sh = Math.Max(1, capH);
            for (int i = 0; i < Math.Min(all.Length, 2500) && list.Count < limit; i++)
            {
                var e = all.GetElement(i);
                try
                {
                    if (e.CachedIsOffscreen != 0) continue;
                    var isPw = e.CachedIsPassword != 0;
                    var r = e.CachedBoundingRectangle;
                    var w = r.right - r.left;
                    var h = r.bottom - r.top;
                    if (w < 4 || h < 4) continue;
                    var name = (e.CachedName ?? "").Trim();
                    var kind = KindOf(e.CachedControlType);
                    if (name.Length == 0 && kind is "entry") name = "entry";
                    if (name.Length == 0) continue;
                    var val = "";
                    if (!isPw && kind is "entry" or "combo_box")
                    {
                        try
                        {
                            var rawVal = e.GetCachedPropertyValue(UIA_PropertyIds.UIA_ValueValuePropertyId) as string;
                            if (!string.IsNullOrWhiteSpace(rawVal))
                                val = rawVal.Trim().Length > 60 ? rawVal.Trim()[..60] : rawVal.Trim();
                        }
                        catch (COMException) { }
                    }
                    var cxNorm = Math.Clamp((int)Math.Round(((r.left + w / 2.0) - capX) * 1000.0 / sw), 0, 1000);
                    var cyNorm = Math.Clamp((int)Math.Round(((r.top + h / 2.0) - capY) * 1000.0 / sh), 0, 1000);
                    list.Add(new(app, kind, name.Length > 140 ? name[..140] : name, r.left, r.top, w, h, isPw, e.CachedHasKeyboardFocus != 0, cyNorm, cxNorm, val));
                }
                catch (COMException) { }
            }
        }
        catch (COMException) { }
        return list;
    }

    public static async Task<VisionCapture> CaptureAsync(int maxWidth = 1280, int quality = 70, CancellationToken c = default, bool includeA11y = false, int a11yLimit = 40)
    {
        var sw = Stopwatch.StartNew();
        var front = Desk.Working();
        var activeApp = front?.App ?? "";
        var activeTitle = front?.Title ?? "";
        var wins = Desk.All().Where(w => !Desk.IsOwn(w)).Select(w => new VisionWindowInfo(w.Handle, w.App, w.Title)).ToList();

        int wx = 0, wy = 0, ww = 0, wh = 0;
        if (front != null && Win.GetWindowRect(front.Handle, out var wr)) { wx = wr.Left; wy = wr.Top; ww = wr.W; wh = wr.H; }

        if (ProtectedRe.IsMatch($"{activeApp} {activeTitle}"))
        {
            return new(false, true, $"Password manager or security prompt ({(activeTitle.Length > 0 ? activeTitle : activeApp)}) is active; screen capture skipped.", sw.Elapsed.TotalMilliseconds, "win32-gdi", 0, 0, 0, 0, 0, 0, 0, 0, wx, wy, ww, wh, activeApp, activeTitle, "", 0, "", wins);
        }

        try
        {
            int capX = GetSystemMetrics(76); // SM_XVIRTUALSCREEN
            int capY = GetSystemMetrics(77); // SM_YVIRTUALSCREEN
            int capW = GetSystemMetrics(78); // SM_CXVIRTUALSCREEN
            int capH = GetSystemMetrics(79); // SM_CYVIRTUALSCREEN
            if (capW <= 0 || capH <= 0) { capX = 0; capY = 0; capW = GetSystemMetrics(0); capH = GetSystemMetrics(1); }
            if (capW <= 0 || capH <= 0)
                return new(false, false, "Could not read Windows display metrics.", sw.Elapsed.TotalMilliseconds, "win32-gdi", 0, 0, 0, 0, 0, 0, 0, 0, wx, wy, ww, wh, activeApp, activeTitle, "", 0, "", wins);

            // Run GDI capture and UI Automation element walk in parallel.
            var grabTask = Task.Run(() => GrabScreen(capX, capY, capW, capH), c);
            var a11yTask = includeA11y && front != null
                ? Task.Run(() => UiaElements(front.Handle, capX, capY, capW, capH, a11yLimit), c)
                : Task.FromResult<List<A11yElement>>([]);

            var pixels = await grabTask;
            var imgW = capW;
            var imgH = capH;
            if (maxWidth > 0 && capW > maxWidth)
            {
                imgW = maxWidth;
                imgH = Math.Max(1, (int)Math.Round(capH * (maxWidth / (double)capW)));
            }

            using var bmp = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, capW, capH, BitmapAlphaMode.Ignore);
            using var stream = new InMemoryRandomAccessStream();
            var props = new BitmapPropertySet
            {
                ["ImageQuality"] = new BitmapTypedValue(Math.Clamp(quality, 30, 95) / 100.0f, PropertyType.Single),
            };
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream, props).AsTask(c);
            encoder.SetSoftwareBitmap(bmp);
            if (imgW != capW || imgH != capH)
            {
                encoder.BitmapTransform.ScaledWidth = (uint)imgW;
                encoder.BitmapTransform.ScaledHeight = (uint)imgH;
                encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Linear;
            }
            await encoder.FlushAsync().AsTask(c);

            var len = (int)stream.Size;
            var jpeg = new byte[len];
            stream.Seek(0);
            using (var netStream = stream.AsStreamForRead())
            {
                int read = 0;
                while (read < len)
                {
                    var n = await netStream.ReadAsync(jpeg.AsMemory(read, len - read), c);
                    if (n <= 0) break;
                    read += n;
                }
            }

            var a11y = await a11yTask;
            var sha1 = Convert.ToHexStringLower(SHA1.HashData(jpeg));
            var b64 = Convert.ToBase64String(jpeg);
            var cap = new VisionCapture(true, false, null, sw.Elapsed.TotalMilliseconds, "win32-gdi", capW, capH, capW, capH, imgW, imgH, capX, capY, wx, wy, ww, wh, activeApp, activeTitle, b64, jpeg.Length, sha1, wins, a11y);
            LastCaptureMs = cap.Ms;
            LastCapture = cap;
            return cap;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e)
        {
            return new(false, false, e.Message, sw.Elapsed.TotalMilliseconds, "win32-gdi", 0, 0, 0, 0, 0, 0, 0, 0, wx, wy, ww, wh, activeApp, activeTitle, "", 0, "", wins);
        }
    }
}
#endif
