// ─────────────────────────────────────────────────────────────────────────────
// MOD: "Phone" page — shows the Android phone right under the island.
//   • Uses scrcpy (open source, already installed via winget) over USB or Wi-Fi:
//     a borderless, always-on-top mirror docked under the island while the Phone
//     page is open. Full control: click/type/scroll; right-click = back,
//     middle-click = home. Hidden when the island closes; stopped after 90 s hidden.
//   • Phone Link is offered as a fallback (separate window).
// Hooks: CompactOverlay (tab + page builder), OwnedPopups (keep the island open
// while the pointer is on the phone). Options: %LOCALAPPDATA%\NabyScape\mod-phone.txt
// ─────────────────────────────────────────────────────────────────────────────
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace NabyScape;

internal static class ModPhone
{
    private const string WindowTitle = "NabyScape Phone";
    private static readonly string OptionsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NabyScape", "mod-phone.txt");
    private static Dictionary<string, string>? options;
    private static Process? process;
    private static readonly object logLock = new();
    private static readonly List<string> log = new();

    public static event Action? Changed;
    public static IntPtr Window { get; private set; }
    public static bool Running => process is { HasExited: false };
    public static bool Shown { get; private set; }
    public static string Device { get; private set; } = "";
    public static string Problem { get; private set; } = "";
    public static double Ratio { get; private set; } = 1080.0 / 2340.0;   // Galaxy A34; read from the phone when possible

    // ── options ──
    private static Dictionary<string, string> Options
    {
        get
        {
            if (options != null) return options;
            options = new(StringComparer.OrdinalIgnoreCase);
            try { foreach (var line in File.ReadAllLines(OptionsPath)) { var kv = line.Split('=', 2); if (kv.Length == 2) options[kv[0].Trim()] = kv[1].Trim(); } } catch { }
            return options;
        }
    }
    public static string Get(string key, string fallback = "") => Options.TryGetValue(key, out var v) ? v : fallback;
    public static void Set(string key, string value)
    {
        Options[key] = value;
        try { Directory.CreateDirectory(Path.GetDirectoryName(OptionsPath)!); File.WriteAllLines(OptionsPath, Options.Select(p => p.Key + "=" + p.Value)); } catch { }
        Changed?.Invoke();
    }
    public static bool WiFi => Get("mode") == "wifi";
    public static bool ScreenOff => Get("screenOff", "1") == "1";
    public static bool Audio => Get("audio", "1") == "1";

    // ── finding scrcpy ──
    public static string? Exe
    {
        get
        {
            string configured = Get("path");
            if (configured.Length > 0 && File.Exists(configured)) return configured;
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                try { var candidate = Path.Combine(dir.Trim(), "scrcpy.exe"); if (dir.Trim().Length > 0 && File.Exists(candidate)) return candidate; } catch { }
            var packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages");
            try
            {
                foreach (var package in Directory.GetDirectories(packages, "Genymobile.scrcpy*"))
                    if (Directory.GetFiles(package, "scrcpy.exe", SearchOption.AllDirectories).OrderByDescending(f => f).FirstOrDefault() is string found) return found;
            }
            catch { }
            return null;
        }
    }

    // ── start / stop ──
    public static bool Finding { get; private set; }
    // Away from home: the phone's Tailscale address (100.x.y.z or its device name), used when
    // the phone can't be found on this network.
    public static string Remote => Get("remote");
    public static bool Away { get; private set; }
    private static string target = "";
    // A phone on the USB cable wins over Wi-Fi: it works on any network (e.g. one that blocks Tailscale).
    public static bool Cable { get; private set; }

    private static DateTime startedAt;
    private static Rect startBounds;
    private static int retries;

    public static async void Start(Rect bounds) => await StartAsync(bounds, false);

    private static async Task StartAsync(Rect bounds, bool retry)
    {
        if (Running || Finding) return;
        if (!retry) retries = 0;
        startedAt = DateTime.Now; startBounds = bounds;
        Problem = ""; Device = ""; Window = IntPtr.Zero; Shown = false;
        lock (logLock) log.Clear();
        if (Exe is not string exe) { Problem = "scrcpy isn't installed."; Changed?.Invoke(); return; }
        target = Get("ip"); Away = false;
        Cable = WiFi && await Task.Run(() => UsbAttached(exe));
        // Wi-Fi: the router may have given the phone a new IP, so look it up by MAC first.
        if (Cable) { }
        else if (WiFi && Mac.Length > 0)
        {
            Finding = true; Changed?.Invoke();
            string? found = await Task.Run(() => FindByMac(Mac));
            Finding = false;
            if (found != null) { target = found; if (found != Get("ip")) Set("ip", found); }
            else if (Remote.Length > 0) { target = Remote; Away = true; }   // not on this network: go through Tailscale
            else if (Get("ip").Length == 0) { Problem = "Couldn't find your phone on this network. Is its Wi-Fi on?"; Changed?.Invoke(); return; }
        }
        else if (WiFi && target.Length == 0 && Remote.Length > 0) { target = Remote; Away = true; }
        if (Running) return;
        await Task.Run(() => ReadRatio(exe));
        var args = new List<string>
        {
            "--window-borderless", "--always-on-top", $"--window-title=\"{WindowTitle}\"", "--stay-awake",
            $"--window-x={(int)bounds.X}", $"--window-y={(int)bounds.Y}", $"--window-width={(int)bounds.Width}", $"--window-height={(int)bounds.Height}"
        };
        if (ScreenOff) args.Add("--turn-screen-off");
        if (!Audio) args.Add("--no-audio");
        if (WiFi && !Cable) args.Add(target.Length > 0 ? "--tcpip=" + target : "--tcpip");
        if (Away) args.AddRange(new[] { "--video-bit-rate=4M", "--max-size=1280", "--max-fps=45" });   // lighter stream over the internet
        else args.Add("--select-usb");
        try
        {
            var info = new ProcessStartInfo(exe, string.Join(" ", args))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(exe)!
            };
            var started = Process.Start(info)!;
            started.EnableRaisingEvents = true;
            started.OutputDataReceived += (_, e) => Read(e.Data);
            started.ErrorDataReceived += (_, e) => Read(e.Data);
            started.Exited += (_, _) => Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!ReferenceEquals(process, started)) return;
                Window = IntPtr.Zero; Shown = false;
                if (started.ExitCode != 0)   // keep scrcpy's own output for troubleshooting
                    try { lock (logLock) File.WriteAllLines(Path.Combine(Path.GetDirectoryName(OptionsPath)!, "mod-phone-last.log"), log.Prepend(info.Arguments).Append("exit " + started.ExitCode)); } catch { }
                // scrcpy sometimes crashes (a Windows exception code, not an error exit) just as
                // the video starts; start it again quietly a couple of times before giving up.
                if (started.ExitCode < 0 && retries < 2 && DateTime.Now - startedAt < TimeSpan.FromSeconds(20))
                {
                    retries++; process = null; Changed?.Invoke();
                    _ = StartAsync(startBounds, true);
                    return;
                }
                if (Problem.Length == 0 && started.ExitCode != 0) Problem = Explain() ?? "scrcpy stopped (code " + started.ExitCode + ").";
                Changed?.Invoke();
            }));
            started.BeginOutputReadLine(); started.BeginErrorReadLine();
            process = started;
            if (Application.Current != null) Application.Current.Exit += (_, _) => Stop();
        }
        catch (Exception ex) { Problem = "Couldn't start scrcpy: " + ex.Message; }
        Changed?.Invoke();
    }

    public static void Stop()
    {
        var running = process; process = null; Window = IntPtr.Zero; Shown = false;
        try { if (running is { HasExited: false }) running.Kill(true); } catch { }
        Changed?.Invoke();
    }

    private static void Read(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (logLock) { log.Add(line); if (log.Count > 80) log.RemoveAt(0); }
        var device = Regex.Match(line, @"Device: \[[^\]]*\]\s*(.+?)\s*(?:\(Android|$)");
        if (device.Success) { Device = device.Groups[1].Value.Trim(); Notify(); }
        var ip = Regex.Match(line, @"(\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3}):5555");
        if (ip.Success && WiFi && !Away && !Cable) { string address = ip.Groups[1].Value; Application.Current?.Dispatcher.BeginInvoke(new Action(() => { if (Get("ip") != address) Set("ip", address); })); }
        // Once connected over Wi-Fi, remember the phone's MAC so a new IP can be found later.
        if (line.Contains("Connected to", StringComparison.OrdinalIgnoreCase) && ip.Success && !Away)
        {
            string address = ip.Groups[1].Value;
            Task.Run(() => { if (MacOf(address) is string mac) Application.Current?.Dispatcher.BeginInvoke(new Action(() => { if (Mac != mac) Set("mac", mac); })); });
        }
        if (line.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase) && Explain() is string why) { Problem = why; Notify(); }
    }

    private static void Notify() => Application.Current?.Dispatcher.BeginInvoke(new Action(() => Changed?.Invoke()));

    private static string? Explain()
    {
        string all; lock (logLock) all = string.Join("\n", log);
        if (all.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)) return "Tap \"Allow\" on the USB debugging pop-up on your phone, then try again.";
        if (Regex.IsMatch(all, @"Could not find any ADB device|No device|device not found", RegexOptions.IgnoreCase))
            return WiFi ? "Phone not found on Wi-Fi. Plug it in by USB once and press Show my phone (it switches to Wi-Fi), or check the IP." : "No phone found. Plug it in by USB and make sure USB debugging is on.";
        if (Regex.IsMatch(all, @"Multiple .*devices", RegexOptions.IgnoreCase)) return "More than one phone/emulator is connected. Unplug the others.";
        if (all.Contains("Device disconnected", StringComparison.OrdinalIgnoreCase)) return "Phone disconnected.";
        var error = all.Split('\n').LastOrDefault(l => l.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase));
        return error?.Replace("ERROR:", "").Trim();
    }

    // ── finding the phone by MAC ──
    public static string Mac => Get("mac").ToLowerInvariant().Replace('-', ':');

    private static Dictionary<string, string> ArpTable()
    {
        var table = new Dictionary<string, string>();   // ip → mac (aa:bb:..)
        try
        {
            var info = new ProcessStartInfo("arp", "-a") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using var p = Process.Start(info)!;
            string text = p.StandardOutput.ReadToEnd(); p.WaitForExit(3000);
            foreach (Match m in Regex.Matches(text, @"(\d{1,3}(?:\.\d{1,3}){3})\s+([0-9a-f]{2}(?:-[0-9a-f]{2}){5})", RegexOptions.IgnoreCase))
                table[m.Groups[1].Value] = m.Groups[2].Value.ToLowerInvariant().Replace('-', ':');
        }
        catch { }
        return table;
    }

    private static string? MacOf(string ip) => ArpTable().TryGetValue(ip, out var mac) ? mac : null;

    private static string? Lookup(string mac) => ArpTable().FirstOrDefault(pair => pair.Value == mac).Key;

    // Checks the ARP cache; if the phone isn't there, pings every address on this
    // PC's local /24 networks (which makes Windows learn their MACs) and checks again.
    public static string? FindByMac(string mac)
    {
        string? known = Get("ip");
        if (known.Length > 0 && Lookup(mac) == known && Reachable(known)) return known;
        if (Lookup(mac) is string cached && Reachable(cached)) return cached;
        var prefixes = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && a.PrefixLength >= 16)
            .Select(a => string.Join('.', a.Address.ToString().Split('.').Take(3)))
            .Distinct().Take(3).ToList();
        for (int round = 0; round < 2; round++)
        {
            var pings = prefixes.SelectMany(prefix => Enumerable.Range(1, 254).Select(async i =>
            {
                try { using var ping = new System.Net.NetworkInformation.Ping(); await ping.SendPingAsync($"{prefix}.{i}", 500); } catch { }
            })).ToArray();
            try { Task.WaitAll(pings, 8000); } catch { }
            if (Lookup(mac) is string found) return found;
        }
        return null;
    }

    private static bool Reachable(string ip)
    {
        try { using var ping = new System.Net.NetworkInformation.Ping(); return ping.Send(ip, 700).Status == System.Net.NetworkInformation.IPStatus.Success; }
        catch { return false; }
    }

    // A real phone on USB ("usb:" in adb's long listing; emulators have none).
    private static bool UsbAttached(string exe)
    {
        try
        {
            var adb = Path.Combine(Path.GetDirectoryName(exe)!, "adb.exe");
            if (!File.Exists(adb)) return false;
            var info = new ProcessStartInfo(adb, "devices -l") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(info)!;
            string output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(3000)) { try { p.Kill(); } catch { } return false; }
            return output.Split((char)10).Any(line => Regex.IsMatch(line, @"^\S+\s+device\s.*usb:"));
        }
        catch { return false; }
    }

    // "Physical size: 1080x2340" → width/height ratio for the docked window.
    private static void ReadRatio(string exe)
    {
        try
        {
            var adb = Path.Combine(Path.GetDirectoryName(exe)!, "adb.exe");
            if (!File.Exists(adb)) return;
            string serial = WiFi && !Cable && target.Length > 0 ? "-s " + target + ":5555" : "-d";   // never ask an emulator
            var info = new ProcessStartInfo(adb, serial + " shell wm size") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(info)!;
            if (!p.WaitForExit(1500)) { try { p.Kill(); } catch { } return; }
            var m = Regex.Matches(p.StandardOutput.ReadToEnd(), @"(\d{3,5})x(\d{3,5})").LastOrDefault();
            if (m != null) { double w = double.Parse(m.Groups[1].Value), h = double.Parse(m.Groups[2].Value); if (w > 0 && h > 0) Ratio = Math.Min(w, h) / Math.Max(w, h); }
        }
        catch { }
    }

    // ── window placement ──
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? cls, string title);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLong(IntPtr hwnd, int index, IntPtr value);
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }

    private static Rect placed;

    // Called every tick: show the mirror at bounds (device pixels) or hide it.
    public static void Place(Rect? bounds)
    {
        if (!Running) return;
        if (Window == IntPtr.Zero || !IsWindow(Window))
        {
            Window = FindWindow(null, WindowTitle);
            if (Window == IntPtr.Zero) return;
            // Keep it off the taskbar and Alt+Tab: it belongs to the island.
            const int GWL_EXSTYLE = -20; const long WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000;
            long style = GetWindowLong(Window, GWL_EXSTYLE).ToInt64();
            ShowWindow(Window, 0);
            SetWindowLong(Window, GWL_EXSTYLE, new IntPtr((style | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW));
            Shown = false; placed = Rect.Empty;
            Changed?.Invoke();
        }
        if (bounds is Rect r)
        {
            if (!Shown || placed != r)
            {
                const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
                SetWindowPos(Window, new IntPtr(-1), (int)r.X, (int)r.Y, (int)r.Width, (int)r.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                if (!Shown) ShowWindow(Window, 4);
                placed = r; Shown = true;
            }
        }
        else if (Shown) { ShowWindow(Window, 0); Shown = false; }
    }

    // The whole hanging frame (device pixels) while it is shown.
    public static Rect Frame { get; set; } = Rect.Empty;

    public static bool PointerOnPhone()
    {
        if (!Shown || Window == IntPtr.Zero || !GetCursorPos(out var p)) return false;
        if (!Frame.IsEmpty && Frame.Contains(p.X, p.Y)) return true;
        return GetWindowRect(Window, out var r) && p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;
    }

    // Keeps the frame window directly beneath the mirror in the topmost band.
    public static void PlaceFrame(IntPtr frame, Rect r)
    {
        const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
        SetWindowPos(frame, Window != IntPtr.Zero ? Window : new IntPtr(-1), (int)r.X, (int)r.Y, (int)r.Width, (int)r.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }
    public static void Style(IntPtr hwnd)
    {
        const int GWL_EXSTYLE = -20; const long WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_APPWINDOW = 0x40000;
        long style = GetWindowLong(hwnd, GWL_EXSTYLE).ToInt64();
        SetWindowLong(hwnd, GWL_EXSTYLE, new IntPtr((style | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE) & ~WS_EX_APPWINDOW));
    }
}

// The bezel the phone hangs in: a strap from the island's bottom edge into a
// rounded frame around the mirror, painted in the island's own colour.
internal sealed class ModPhoneFrame : Window
{
    public const double Neck = 16, Bezel = 9, Overlap = 2;   // DIPs
    private readonly System.Windows.Shapes.Path shape = new();

    public ModPhoneFrame()
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false; ShowActivated = false; Topmost = true; Focusable = false; Title = "NabyScape Phone Frame";
        Width = 10; Height = 10; Left = -10000; Top = -10000;
        Content = shape;
        SourceInitialized += (_, _) => ModPhone.Style(new WindowInteropHelper(this).Handle);
        SizeChanged += (_, _) => Redraw();
    }

    public IntPtr Handle => new WindowInteropHelper(this).EnsureHandle();

    public void Paint(Brush fill)
    {
        var color = fill is SolidColorBrush solid ? solid.Color : Colors.Black;
        color.A = 255;   // a see-through bezel would show the overlap with the island
        if (shape.Fill is not SolidColorBrush current || current.Color != color) { var brush = new SolidColorBrush(color); brush.Freeze(); shape.Fill = brush; }
    }

    private void Redraw()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 60) return;
        double frameTop = Overlap + Neck, radius = Bezel + 12;
        var body = new RectangleGeometry(new Rect(0, frameTop, w, h - frameTop), radius, radius);
        double cx = w / 2, hw = Math.Min(w * 0.2, 64), f = 7, b = frameTop + 1;
        var strap = new StreamGeometry();
        using (var c = strap.Open())
        {
            var arc = new Size(f, f);
            c.BeginFigure(new Point(cx - hw - f, 0), true, true);
            c.LineTo(new Point(cx + hw + f, 0), true, false);
            c.ArcTo(new Point(cx + hw, f), arc, 0, false, SweepDirection.Counterclockwise, true, false);
            c.LineTo(new Point(cx + hw, b - f), true, false);
            c.ArcTo(new Point(cx + hw + f, b), arc, 0, false, SweepDirection.Counterclockwise, true, false);
            c.LineTo(new Point(cx - hw - f, b), true, false);
            c.ArcTo(new Point(cx - hw, b - f), arc, 0, false, SweepDirection.Counterclockwise, true, false);
            c.LineTo(new Point(cx - hw, f), true, false);
            c.ArcTo(new Point(cx - hw - f, 0), arc, 0, false, SweepDirection.Counterclockwise, true, false);
        }
        strap.Freeze();
        shape.Data = new CombinedGeometry(GeometryCombineMode.Union, body, strap);
    }
}

public sealed partial class OverlayWindow
{
    private DispatcherTimer? modPhoneTimer;
    private DateTime? modPhoneHiddenSince;
    private static bool modPhoneWanted = true;

    // Hooked into OwnedPopupOpen: clicking the phone mustn't close the island.
    private static bool ModPhoneHolding => ModPhone.PointerOnPhone();

    private void AddPhonePage(Panel tabRow)
    {
        const string page = "phone";
        FrameworkElement view;
        if (page == activePage) view = BuildPhonePage(); else { view = new Border(); pendingCompactPages.Add(page); }
        view.Visibility = Visibility.Collapsed; compactPages[page] = view; compactPageHost.Children.Add(view);
        var tab = UI.Button(PageName(page), () => SelectPage(page)); tab.Padding = new Thickness(8, 6, 8, 6); tab.FontSize = 10.5; tab.MinHeight = 30; tab.Margin = new Thickness(0, 0, 4, 0); tab.Tag = new CornerRadius(15);
        StyleCategory(tab, page); compactTabs[page] = tab; tabRow.Children.Add(tab);
    }

    // Where the phone goes: centred under the island, as tall as the screen allows.
    private Rect? ModPhoneBounds()
    {
        if (!IsLoaded || surface.ActualWidth <= 0) return null;
        var bottom = surface.PointToScreen(new Point(surface.ActualWidth / 2, surface.SurfaceHeight));
        var source = PresentationSource.FromVisual(this);
        double scale = source?.CompositionTarget?.TransformToDevice.M22 ?? 1;
        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)bottom.X, (int)bottom.Y)).WorkingArea;
        double neck = ModPhoneFrame.Neck * scale, bezel = ModPhoneFrame.Bezel * scale, overlap = ModPhoneFrame.Overlap * scale;
        double top = Math.Round(bottom.Y + neck + bezel);
        double height = Math.Min(screen.Bottom - top - bezel - 8 * scale, 900 * scale);
        if (height < 200 * scale) return null;
        double width = Math.Round(height * ModPhone.Ratio);
        var phone = new Rect(Math.Round(bottom.X - width / 2), top, width, Math.Round(height));
        double frameTop = Math.Round(bottom.Y - overlap), b = Math.Round(bezel);
        modPhoneFrameRect = new Rect(phone.X - b, frameTop, phone.Width + 2 * b, phone.Bottom + b - frameTop);
        return phone;
    }

    private void ModPhoneTick()
    {
        bool want = expanded && activePage == "phone" && modPhoneWanted;
        var bounds = want ? ModPhoneBounds() : null;
        if (!ModPhone.Running) { modPhoneHiddenSince = null; ModPhoneFrameTick(false); return; }
        ModPhone.Place(bounds);
        ModPhoneFrameTick(bounds != null && ModPhone.Shown);
        if (bounds != null) modPhoneHiddenSince = null;
        else
        {
            modPhoneHiddenSince ??= DateTime.Now;
            if (DateTime.Now - modPhoneHiddenSince > TimeSpan.FromSeconds(90)) { ModPhone.Stop(); modPhoneHiddenSince = null; }
        }
    }

    private ModPhoneFrame? modPhoneFrame;
    private Rect modPhoneFrameRect, modPhoneFramePlaced = Rect.Empty;

    private void ModPhoneFrameTick(bool show)
    {
        if (!show)
        {
            if (modPhoneFrame?.IsVisible == true) modPhoneFrame.Hide();
            modPhoneFramePlaced = Rect.Empty; ModPhone.Frame = Rect.Empty;
            return;
        }
        modPhoneFrame ??= new ModPhoneFrame();
        modPhoneFrame.Paint(OpenFill);
        if (!modPhoneFrame.IsVisible) { modPhoneFrame.Show(); modPhoneFramePlaced = Rect.Empty; }
        if (modPhoneFramePlaced != modPhoneFrameRect)
        {
            ModPhone.PlaceFrame(modPhoneFrame.Handle, modPhoneFrameRect);
            modPhoneFramePlaced = modPhoneFrameRect;
        }
        ModPhone.Frame = modPhoneFrameRect;
    }

    private void ModPhoneEnsureTimer()
    {
        if (modPhoneTimer != null) return;
        modPhoneTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(120) };
        modPhoneTimer.Tick += (_, _) => ModPhoneTick();
        modPhoneTimer.Start();
    }

    private static Button ModPill(string text, bool on, Action click)
    {
        var pill = UI.Button(text, click);
        pill.FontSize = 10.5; pill.MinHeight = 26; pill.Padding = new Thickness(10, 2, 10, 2); pill.Margin = new Thickness(0, 0, 6, 6); pill.Tag = new CornerRadius(13);
        pill.Background = on ? UI.Brush("#343745") : Brushes.Transparent;
        pill.Foreground = on ? Brushes.White : UI.Muted;
        return pill;
    }

    private FrameworkElement BuildPhonePage()
    {
        ModPhoneEnsureTimer();
        var page = new StackPanel();

        // Header: "Phone" + live status on the right.
        var header = new DockPanel { LastChildFill = true, MinHeight = 30, Margin = new Thickness(0, 0, 0, 8) };
        var state = UI.Text("", 10.5, UI.Muted); state.VerticalAlignment = VerticalAlignment.Center; state.Margin = new Thickness(10, 0, 0, 0);
        DockPanel.SetDock(state, Dock.Right); header.Children.Add(state);
        var heading = UI.Heading("Phone", 17); heading.VerticalAlignment = VerticalAlignment.Center; header.Children.Add(heading);
        page.Children.Add(header);

        var body = new StackPanel();
        page.Children.Add(body);

        void Render()
        {
            body.Children.Clear();
            bool installed = ModPhone.Exe != null, running = ModPhone.Running;
            state.Text = ModPhone.Finding ? "Looking for your phone…" : running ? (ModPhone.Device.Length > 0 ? ModPhone.Device + (ModPhone.Away ? " · away" : ModPhone.Cable ? " · cable" : "") : ModPhone.Away ? "Connecting through Tailscale…" : "Connecting…") : "Not connected";
            state.Foreground = running && ModPhone.Device.Length > 0 ? UI.Brush(CalendarAccent) : UI.Muted;

            // Main action
            var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            if (!installed)
            {
                var copy = UI.Button("Copy install command", () => { try { Clipboard.SetText("winget install Genymobile.scrcpy"); } catch { } }, true);
                copy.Background = Brushes.White; copy.Content = new TextBlock { Text = "Copy install command", Foreground = Brushes.Black, FontWeight = FontWeights.SemiBold };
                copy.Margin = new Thickness(0, 0, 8, 6); actions.Children.Add(copy);
            }
            else if (!running)
            {
                var show = UI.Button("Show my phone", () => { modPhoneWanted = true; if (ModPhoneBounds() is Rect r) ModPhone.Start(r); else ModPhone.Start(new Rect(100, 100, 420, 900)); }, true);
                show.Background = Brushes.White; show.Content = new TextBlock { Text = "Show my phone", Foreground = Brushes.Black, FontWeight = FontWeights.SemiBold };
                show.Margin = new Thickness(0, 0, 8, 6); actions.Children.Add(show);
            }
            else
            {
                var toggle = UI.Button(modPhoneWanted ? "Hide phone" : "Show phone", () => { modPhoneWanted = !modPhoneWanted; Render(); });
                toggle.Margin = new Thickness(0, 0, 8, 6); actions.Children.Add(toggle);
                var stop = UI.Button("Disconnect", ModPhone.Stop);
                stop.Margin = new Thickness(0, 0, 8, 6); actions.Children.Add(stop);
            }
            var link = UI.Button("Open Phone Link", () =>
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\Microsoft.YourPhone_8wekyb3d8bbwe!App") { UseShellExecute = true }); }
                catch (Exception ex) { app.Notify("Could not open Phone Link", ex.Message); }
            });
            link.Background = Brushes.Transparent; link.Margin = new Thickness(0, 0, 0, 6); link.ToolTip = "Microsoft Phone Link: separate window, no setup beyond pairing";
            actions.Children.Add(link);
            body.Children.Add(actions);

            // Message line (one line, fades if long)
            string message = !installed ? "scrcpy isn't installed. Paste the command into PowerShell, then reopen this page."
                : ModPhone.Problem.Length > 0 ? ModPhone.Problem
                : running ? (modPhoneWanted ? "Right-click = back · middle-click = home · type to type." : "Hidden. Still connected for a little while.")
                : ModPhone.WiFi ? "Wi-Fi: same network as this PC. First time, plug in USB once." : "Plug the phone in by USB with USB debugging on.";
            var note = UI.Text(message, 10.5, ModPhone.Problem.Length > 0 ? UI.Brush("#E5A88A") : UI.Muted); note.Margin = new Thickness(0, 0, 0, 12); note.ToolTip = message; ModFadeOverflow(note);
            body.Children.Add(note);

            // Options (apply on next connect)
            body.Children.Add(new TextBlock { Text = running ? "Options · apply next time you connect" : "Options", FontSize = 10, Foreground = UI.Muted, Margin = new Thickness(0, 0, 0, 6) });
            var row = new WrapPanel();
            row.Children.Add(ModPill("USB", !ModPhone.WiFi, () => ModPhone.Set("mode", "usb")));
            row.Children.Add(ModPill("Wi-Fi", ModPhone.WiFi, () => ModPhone.Set("mode", "wifi")));
            row.Children.Add(ModPill(ModPhone.ScreenOff ? "Phone screen off" : "Phone screen on", ModPhone.ScreenOff, () => ModPhone.Set("screenOff", ModPhone.ScreenOff ? "0" : "1")));
            row.Children.Add(ModPill(ModPhone.Audio ? "Sound on PC" : "Sound on phone", ModPhone.Audio, () => ModPhone.Set("audio", ModPhone.Audio ? "0" : "1")));
            body.Children.Add(row);

            if (ModPhone.WiFi)
            {
                var ipRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 4, 0, 0) };
                var label = UI.Text("Phone IP", 10.5, UI.Muted); label.VerticalAlignment = VerticalAlignment.Center; label.Margin = new Thickness(0, 0, 8, 0);
                DockPanel.SetDock(label, Dock.Left); ipRow.Children.Add(label);
                var ip = UI.Input("Phone IP address", ModPhone.Get("ip")); ip.FontSize = 11; ip.Padding = new Thickness(8, 4, 8, 4); ip.MaxLength = 64; ip.ToolTip = "Leave empty to find it automatically over USB the first time";
                ip.LostKeyboardFocus += (_, _) => { if (ip.Text.Trim() != ModPhone.Get("ip")) ModPhone.Set("ip", ip.Text.Trim()); };
                ipRow.Children.Add(ip);
                body.Children.Add(ipRow);
                var awayRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 6, 0, 0) };
                var awayLabel = UI.Text("Away", 10.5, UI.Muted); awayLabel.VerticalAlignment = VerticalAlignment.Center; awayLabel.Margin = new Thickness(0, 0, 8, 0); awayLabel.Width = label.Width = 50;
                DockPanel.SetDock(awayLabel, Dock.Left); awayRow.Children.Add(awayLabel);
                var away = UI.Input("Phone Tailscale address", ModPhone.Remote); away.FontSize = 11; away.Padding = new Thickness(8, 4, 8, 4); away.MaxLength = 128;
                away.ToolTip = "The phone's Tailscale address (100.x.y.z). Used when the phone isn't on the same Wi-Fi.";
                away.LostKeyboardFocus += (_, _) => { if (away.Text.Trim() != ModPhone.Remote) ModPhone.Set("remote", away.Text.Trim()); };
                awayRow.Children.Add(away);
                body.Children.Add(awayRow);
                var linked = UI.Text(ModPhone.Mac.Length > 0 ? "Linked by MAC " + ModPhone.Mac + " · the IP updates itself" : "Connect once over Wi-Fi to link this phone by its MAC.", 10, UI.Muted);
                linked.Margin = new Thickness(0, 6, 0, 0); ModFadeOverflow(linked);
                body.Children.Add(linked);
            }
            ModQueuePanelResize();
        }

        void Changed() => Dispatcher.BeginInvoke(new Action(() => { if (page.IsLoaded) Render(); }));
        ModPhone.Changed += Changed;
        page.Unloaded += (_, _) => ModPhone.Changed -= Changed;
        page.Loaded += (_, _) => { ModPhone.Changed -= Changed; ModPhone.Changed += Changed; Render(); };
        Render();
        return page;
    }
}
