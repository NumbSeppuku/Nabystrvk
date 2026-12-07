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
    // Width/height of the phone's screen, learned from the mirror's first frame (Galaxy A34 until then).
    public static double Ratio { get; private set; } = double.TryParse(Get("ratio"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var r) && r > 0.2 && r <= 1 ? r : 1080.0 / 2340.0;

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
    private static string? exe;
    public static string? Exe
    {
        get
        {
            if (exe != null && File.Exists(exe) && (Get("path").Length == 0 || exe == Get("path"))) return exe;
            return exe = FindExe();
        }
    }

    private static string? FindExe()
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

    private static string AdbOf(string scrcpy) { var adb = Path.Combine(Path.GetDirectoryName(scrcpy)!, "adb.exe"); return File.Exists(adb) ? adb : ""; }

    private static string RunAdb(string adb, string arguments, int timeoutMs)
    {
        if (adb.Length == 0) return "";
        try
        {
            var info = new ProcessStartInfo(adb, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(info)!;
            var output = p.StandardOutput.ReadToEndAsync(); var error = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } return ""; }
            return (output.Wait(500) ? output.Result : "") + (error.Wait(500) ? error.Result : "");
        }
        catch { return ""; }
    }

    // Starts adb's background server ahead of time (it outlives NabyScape and is shared with scrcpy),
    // so connecting doesn't pay for it.
    public static void Warm() { if (Exe is string scrcpy) Task.Run(() => RunAdb(AdbOf(scrcpy), "start-server", 8000)); }

    // ── start / stop ──
    public static bool Finding { get; private set; }
    // Away from home: the phone's Tailscale address (100.x.y.z or its device name), used when
    // the phone can't be found on this network.
    public static string Remote => Get("remote");
    public static bool Away { get; private set; }
    // A phone on the USB cable wins over Wi-Fi: it works on any network (e.g. one that blocks Tailscale).
    public static bool Cable { get; private set; }
    // The mirror dropped (cable pulled, Wi-Fi lost…) and is coming back on its own.
    public static bool Reconnecting { get; private set; }

    private sealed record Route(string Kind, string Address);   // usb (serial) · wifi (IP) · away (Tailscale host)

    private static readonly Stopwatch clock = new();
    private static Rect startBounds;
    private static bool framed, everFramed;   // this attempt / since Start()
    private static int failures;      // drops/failed attempts since the last frame
    private static int generation;    // bumped by Start/Stop so a pending reconnect knows it's stale
    private static bool exitHooked;
    private static readonly int[] Backoff = { 500, 1000, 2000, 3000, 5000, 5000 };

    public static async void Start(Rect bounds)
    {
        if (Running || Finding) return;
        failures = 0; everFramed = false; generation++;
        await StartAsync(bounds, generation);
    }

    private static async Task StartAsync(Rect bounds, int gen)
    {
        if (Running || Finding || gen != generation) return;
        clock.Restart(); startBounds = bounds; framed = false;
        Problem = ""; Device = ""; Window = IntPtr.Zero; Shown = false;
        lock (logLock) log.Clear();
        if (Exe is not string scrcpy) { Problem = "scrcpy isn't installed."; Reconnecting = false; Changed?.Invoke(); return; }
        Finding = true; Changed?.Invoke();
        Route? route;
        try { route = await Task.Run(() => FindRoute(scrcpy)); }
        finally { Finding = false; }
        if (gen != generation || Running) { Changed?.Invoke(); return; }
        if (route == null) { Failed(gen, Problem.Length > 0 ? Problem : WiFi ? "Couldn't reach your phone by cable, Wi-Fi or Tailscale. Is it on and online?" : "No phone found. Plug it in by USB and make sure USB debugging is on.", !everFramed); return; }
        Cable = WiFi && route.Kind == "usb"; Away = route.Kind == "away";
        Note($"route {route.Kind} {route.Address} found after {clock.ElapsedMilliseconds} ms");
        if (!exitHooked && Application.Current != null) { exitHooked = true; Application.Current.Exit += (_, _) => Stop(); }
        try { Launch(scrcpy, route, bounds); }
        catch (Exception ex) { Problem = "Couldn't start scrcpy: " + ex.Message; Reconnecting = false; }
        Changed?.Invoke();
    }

    // Probes every way to the phone at once and takes the best that answers: cable, then
    // this Wi-Fi, then Tailscale. Only when all of those fail does it search the network.
    private static async Task<Route?> FindRoute(string scrcpy)
    {
        string adb = AdbOf(scrcpy);
        var usb = Task.Run(() => { RunAdb(adb, "start-server", 8000); return UsbSerial(adb); });
        if (!WiFi) return await usb is string only ? new Route("usb", only) : Problem.Length > 0 ? null : new Route("usb", "");
        string known = Get("ip"), mac = Mac;
        var nearby = new List<string>();
        if (known.Length > 0) nearby.Add(known);
        if (mac.Length > 0 && Lookup(mac) is string cached && !nearby.Contains(cached)) nearby.Add(cached);
        // An answer on port 5555 isn't proof it's this phone: DHCP may have given its old IP to another
        // device. If the MAC differs, accept it only when adb confirms the phone's serial number (the phone
        // itself with a new Wi-Fi MAC, which then gets re-learned). With no serial to compare, don't guess.
        bool unsure = false;
        var lan = Task.Run(async () =>
        {
            if (await FirstOpen(nearby, 1200) is not string ip) return null;
            if (mac.Length == 0 || MacOf(ip) is not string seen || seen == mac) return ip;
            if (Serial.Length > 0 && IsThisPhone(adb, ip)) return ip;
            unsure = true; return null;
        });
        var away = Remote.Length > 0 ? FirstOpen(new[] { Remote }, 3000) : Task.FromResult<string?>(null);
        var cable = await usb;
        if (Problem.Length > 0) return null;
        if (cable is string serial)
        {
            KeepWifiReady(adb, serial);
            return new Route("usb", serial);
        }
        // This Wi-Fi beats Tailscale, but once Tailscale has answered, only wait a moment longer for it.
        if (await Task.WhenAny(lan, away) == away && away.Result != null) await Task.WhenAny(lan, Task.Delay(300));
        if (lan.IsCompleted && lan.Result is string ip) { if (ip != known) Remember("ip", ip); return new Route("wifi", ip); }
        if (await away is string host) return new Route("away", host);
        if (await lan is string late) { if (late != known) Remember("ip", late); return new Route("wifi", late); }
        if (mac.Length > 0 && FindByMac(mac) is string found)
        {
            if (await FirstOpen(new[] { found }, 1500) is string ok) { Remember("ip", ok); return new Route("wifi", ok); }
            Problem = "Your phone is on this Wi-Fi, but wireless debugging is off (it resets when the phone restarts). Plug it in by USB once.";
        }
        if (unsure && Problem.Length == 0) Problem = "Couldn't confirm it's your phone at its usual Wi-Fi address (its network ID changed). Plug it in by USB once so NabyScape can recognise it again.";
        return null;
    }

    public static string Serial => Get("serial");
    private static bool IsThisPhone(string adb, string ip)
    {
        RunAdb(adb, $"connect {ip}:5555", 4000);
        return RunAdb(adb, $"-s {ip}:5555 shell getprop ro.serialno", 3000).Trim() == Serial;
    }

    // On the cable in Wi-Fi mode: make sure the phone also listens on Wi-Fi (port 5555) and
    // remember its Wi-Fi address, so pulling the cable hands over to Wi-Fi instead of failing.
    private static void KeepWifiReady(string adb, string serial)
    {
        if (Serial != serial) Remember("serial", serial);
        if (!RunAdb(adb, $"-s {serial} shell getprop service.adb.tcp.port", 3000).Trim().StartsWith("5555"))
        {
            RunAdb(adb, $"-s {serial} tcpip 5555", 5000);
            RunAdb(adb, $"-s {serial} wait-for-usb-device", 8000);
        }
        string wlan = RunAdb(adb, $"-s {serial} shell ip addr show wlan0", 3000);
        var inet = Regex.Match(wlan, @"inet (\d{1,3}(?:\.\d{1,3}){3})/");
        if (inet.Success && inet.Groups[1].Value != Get("ip")) Remember("ip", inet.Groups[1].Value);
        var ether = Regex.Match(wlan, @"link/ether ([0-9a-f]{2}(?::[0-9a-f]{2}){5})", RegexOptions.IgnoreCase);
        if (inet.Success && ether.Success && ether.Groups[1].Value.ToLowerInvariant() != Mac) Remember("mac", ether.Groups[1].Value.ToLowerInvariant());   // only while on Wi-Fi: that's the MAC the network sees
    }

    private static async Task<string?> FirstOpen(IEnumerable<string> hosts, int timeoutMs)
    {
        var tries = hosts.Select(async host => await Open(host, timeoutMs) ? host : null).ToList();
        while (tries.Count > 0)
        {
            var done = await Task.WhenAny(tries); tries.Remove(done);
            if (done.Result is string host) return host;
        }
        return null;
    }

    private static async Task<bool> Open(string host, int timeoutMs)
    {
        try
        {
            using var cancel = new System.Threading.CancellationTokenSource(timeoutMs);
            using var client = new System.Net.Sockets.TcpClient();
            await client.ConnectAsync(host, 5555, cancel.Token);
            return true;
        }
        catch { return false; }
    }

    private static void Launch(string scrcpy, Route route, Rect bounds)
    {
        // Encode at the size the mirror is shown (long side, 16-px aligned): far less for the phone
        // to encode and the PC to decode than the full 2340-px screen, so less lag at the same sharpness.
        int size = Math.Max(720, (int)Math.Ceiling(Math.Max(bounds.Width, bounds.Height) / 16) * 16);
        var args = new List<string>
        {
            "--window-borderless", "--always-on-top", $"--window-title=\"{WindowTitle}\"", "--stay-awake",
            $"--window-x={(int)bounds.X}", $"--window-y={(int)bounds.Y}", $"--window-width={(int)bounds.Width}", $"--window-height={(int)bounds.Height}"
        };
        if (ScreenOff) args.Add("--turn-screen-off");
        if (!Audio) args.Add("--no-audio");
        switch (route.Kind)
        {
            case "usb":    // plenty of bandwidth: full frame rate, generous bitrate
                args.Add(route.Address.Length > 0 ? "--serial=" + route.Address : "--select-usb");
                args.AddRange(new[] { "--video-bit-rate=16M", "--max-size=" + size });
                break;
            case "wifi":
                args.AddRange(new[] { "--tcpip=" + route.Address, "--video-bit-rate=8M", "--max-size=" + size, "--max-fps=60" });
                break;
            default:       // over the internet: lighter stream
                args.AddRange(new[] { "--tcpip=" + route.Address, "--video-bit-rate=4M", "--max-size=" + Math.Min(size, 1280), "--max-fps=45" });
                break;
        }
        var info = new ProcessStartInfo(scrcpy, string.Join(" ", args))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(scrcpy)!
        };
        adbPath = AdbOf(scrcpy); serial = route.Kind == "usb" ? route.Address : route.Address + ":5555";
        var started = Process.Start(info)!;
        KillWithUs(started);
        started.EnableRaisingEvents = true;
        started.OutputDataReceived += (_, e) => Read(e.Data);
        started.ErrorDataReceived += (_, e) => Read(e.Data);
        started.Exited += (_, _) => OnUi(() => Exited(started, info.Arguments));
        started.BeginOutputReadLine(); started.BeginErrorReadLine();
        process = started;
    }

    // Android 16 only sends video once something on screen changes, so a still screen could leave
    // the mirror empty for up to a minute. Blinking the status-bar clock is a change it can send.
    private static string adbPath = "", serial = "";
    private static void Nudge()
    {
        int gen = generation; string adb = adbPath, device = serial;
        if (adb.Length == 0 || device.Length == 0) return;
        Task.Run(async () =>
        {
            for (int i = 0; i < 2; i++)
            {
                await Task.Delay(i == 0 ? 250 : 1500);
                if (framed || gen != generation) return;
                RunAdb(adb, $"-s {device} shell \"cmd statusbar send-disable-flag clock; cmd statusbar send-disable-flag none\"", 3000);
                Note("nudged the phone for its first frame");
            }
        });
    }

    private static void Exited(Process started, string arguments)
    {
        if (!ReferenceEquals(process, started)) { started.Dispose(); return; }
        int code = started.ExitCode;
        process = null; Window = IntPtr.Zero; Shown = false; started.Dispose();
        if (code != 0)   // keep scrcpy's own output for troubleshooting
            try { lock (logLock) File.WriteAllLines(Path.Combine(Path.GetDirectoryName(OptionsPath)!, "mod-phone-last.log"), log.Prepend(arguments).Append("exit " + code)); } catch { }
        if (code == 0) { Reconnecting = false; Changed?.Invoke(); return; }   // closed on purpose
        string all; lock (logLock) all = string.Join("\n", log);
        // Things another try won't fix: the phone wants a tap, or scrcpy rejected its options.
        bool hopeless = Regex.IsMatch(all, @"unauthorized|Multiple .*devices|At most one|Unrecognized option|unknown option", RegexOptions.IgnoreCase)
            || (!everFramed && Regex.IsMatch(all, @"Could not find any ADB device|device not found", RegexOptions.IgnoreCase));
        Failed(generation, Explain() ?? "scrcpy stopped (code " + code + ").", hopeless);
    }

    // Comes back by itself (re-checking cable, Wi-Fi and Tailscale) after a drop, a handful of times
    // with growing pauses, unless Stop() was pressed in between. A first connect that never showed
    // the phone only gets two quick retries (scrcpy sometimes crashes just as the video starts).
    private static void Failed(int gen, string problem, bool hopeless)
    {
        failures++;
        if (hopeless || failures > (everFramed ? Backoff.Length : 2) || gen != generation)
        {
            Reconnecting = false; Problem = problem; Changed?.Invoke();
            return;
        }
        Reconnecting = true; Problem = ""; Changed?.Invoke();
        int delay = framed && failures == 1 ? 300 : Backoff[failures - 1];
        Task.Delay(delay).ContinueWith(_ => OnUi(() => { if (gen == generation) _ = StartAsync(startBounds, gen); }));
    }

    public static void Stop()
    {
        generation++; Reconnecting = false;
        var running = process; process = null; Window = IntPtr.Zero; Shown = false;
        try { if (running is { HasExited: false }) running.Kill(true); } catch { }
        Changed?.Invoke();
    }

    private static void OnUi(Action action) { if (Application.Current?.Dispatcher is Dispatcher d) d.BeginInvoke(action); else action(); }
    private static void Remember(string key, string value) => OnUi(() => { if (Get(key) != value) Set(key, value); });
    private static void Note(string line) { lock (logLock) log.Add("NabyScape: " + line); }

    // scrcpy belongs to NabyScape: if the island quits or crashes, Windows closes the mirror too.
    // (adb's shared server may break away and keep running, so the next connect is quick.)
    private static IntPtr job;
    private static void KillWithUs(Process child)
    {
        try
        {
            if (job == IntPtr.Zero)
            {
                var limits = new JobLimits { LimitFlags = 0x2000 | 0x1000 };   // KILL_ON_JOB_CLOSE | SILENT_BREAKAWAY_OK
                var created = CreateJobObject(IntPtr.Zero, null);
                if (created == IntPtr.Zero || !SetInformationJobObject(created, 9, ref limits, Marshal.SizeOf<JobLimits>())) { Note("no job object: error " + Marshal.GetLastWin32Error()); return; }
                job = created;
            }
            if (!AssignProcessToJobObject(job, child.Handle)) Note("scrcpy not tied to NabyScape: error " + Marshal.GetLastWin32Error());
        }
        catch { }
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JobLimits info, int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits   // JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit; public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize; public uint ActiveProcessLimit;
        public UIntPtr Affinity; public uint PriorityClass, SchedulingClass;
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    private static void Read(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (logLock) { log.Add(line); if (log.Count > 80) log.RemoveAt(0); }
        if (line.Contains("Renderer:", StringComparison.OrdinalIgnoreCase) && !framed) Nudge();
        var device = Regex.Match(line, @"Device: \[[^\]]*\]\s*(.+?)\s*(?:\(Android|$)");
        if (device.Success) { Device = device.Groups[1].Value.Trim(); Notify(); }
        // The first decoded frame: the mirror is live. Its shape also gives the phone's screen ratio.
        var texture = Regex.Match(line, @"Texture[^:]*:\s*(\d+)x(\d+)");
        if (texture.Success)
        {
            if (!framed) { framed = everFramed = true; Note($"first frame after {clock.ElapsedMilliseconds} ms"); }
            OnUi(() => { failures = 0; Reconnecting = false; });
            double w = double.Parse(texture.Groups[1].Value), h = double.Parse(texture.Groups[2].Value), ratio = Math.Min(w, h) / Math.Max(w, h);
            if (w > 0 && h > 0 && Math.Abs(ratio - Ratio) > 0.01) { Ratio = ratio; Remember("ratio", ratio.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture)); }
            Notify();
        }
        var ip = Regex.Match(line, @"(\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3}):5555");
        if (ip.Success && WiFi && !Away && !Cable) Remember("ip", ip.Groups[1].Value);
        // Once connected over Wi-Fi, remember the phone's MAC so a new IP can be found later, and its
        // serial number (Wi-Fi or Tailscale) so a changed MAC can be told apart from another device.
        if (line.Contains("Connected to", StringComparison.OrdinalIgnoreCase) && ip.Success)
        {
            string address = ip.Groups[1].Value, adb = adbPath; bool away = Away;
            Task.Run(() =>
            {
                if (!away && MacOf(address) is string mac && Mac != mac) Remember("mac", mac);
                if (Serial.Length == 0 && RunAdb(adb, $"-s {address}:5555 shell getprop ro.serialno", 3000).Trim() is { Length: > 0 } id && !id.Contains(' ')) Remember("serial", id);
            });
        }
        if (line.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase) && Explain() is string why) { Problem = why; Notify(); }
    }

    private static void Notify() => Application.Current?.Dispatcher.BeginInvoke(new Action(() => Changed?.Invoke()));

    private static string? Explain()
    {
        string all; lock (logLock) all = string.Join("\n", log);
        if (all.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)) return "Tap \"Allow\" on the USB debugging pop-up on your phone, then try again.";
        if (Regex.IsMatch(all, @"Could not find any ADB device|No device|device not found|Could not connect", RegexOptions.IgnoreCase))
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

    // Last resort when the phone answers nowhere: pings every address on this PC's local /24
    // networks (which makes Windows learn their MACs) and looks for the phone's MAC.
    public static string? FindByMac(string mac)
    {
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
            try { Task.WaitAll(pings, 3000); } catch { }
            if (Lookup(mac) is string found) return found;
        }
        return null;
    }

    // Serial of a phone on the USB cable. adb on Windows doesn't print "usb:" in its listing, so tell
    // cables apart by name: network devices are host:port or mDNS names, emulators are emulator-N.
    // More than one phone on cables: don't guess which one to show.
    private static string? UsbSerial(string adb)
    {
        var phones = RunAdb(adb, "devices", 4000).Split('\n').Select(l => Regex.Match(l, @"^(\S+)\s+device\b")).Where(m => m.Success).Select(m => m.Groups[1].Value)
            .Where(s => !s.Contains(':') && !s.Contains("._adb") && !s.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
        if (phones.Count > 1) Problem = "More than one phone is plugged in. Unplug the others.";
        return phones.Count == 1 ? phones[0] : null;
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
        // Reconnecting/finding count as connected here, so a drop doesn't restart the hidden countdown.
        if (!ModPhone.Running && !ModPhone.Reconnecting && !ModPhone.Finding) { modPhoneHiddenSince = null; ModPhoneFrameTick(false); return; }
        if (ModPhone.Running) ModPhone.Place(bounds);
        ModPhoneFrameTick(bounds != null && ModPhone.Running && ModPhone.Shown);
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
        ModPhone.Warm();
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
            state.Text = ModPhone.Reconnecting && !running ? "Reconnecting…" : ModPhone.Finding ? "Looking for your phone…" : running ? (ModPhone.Device.Length > 0 ? ModPhone.Device + (ModPhone.Away ? " · away" : ModPhone.Cable ? " · cable" : "") : ModPhone.Away ? "Connecting through Tailscale…" : "Connecting…") : "Not connected";
            state.Foreground = running && ModPhone.Device.Length > 0 ? UI.Brush(CalendarAccent) : UI.Muted;

            // Main action
            var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            if (!installed)
            {
                var copy = UI.Button("Copy install command", () => { try { Clipboard.SetText("winget install Genymobile.scrcpy"); } catch { } }, true);
                copy.Background = Brushes.White; copy.Content = new TextBlock { Text = "Copy install command", Foreground = Brushes.Black, FontWeight = FontWeights.SemiBold };
                copy.Margin = new Thickness(0, 0, 8, 6); actions.Children.Add(copy);
            }
            else if (!running && !ModPhone.Reconnecting)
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
