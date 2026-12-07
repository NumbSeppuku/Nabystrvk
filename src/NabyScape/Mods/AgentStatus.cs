// ─────────────────────────────────────────────────────────────────────────────
// MOD: Capy agent status on the closed island. While a Capy agent keeps
// %LOCALAPPDATA%\NabyScape\agent-status.json fresh ({"thread":"NABY-3",
// "objective":"Testing phone reconnect","updated":"<ISO time>"}), the idle island
// shows a pulsing dot and "NABY-3 · Testing phone reconnect" where the date
// normally sits, and widens a little to fit. Hover it for the full text.
// Priority: anything live (music title, waveform, lyrics, timers, voice, notices,
// volume/brightness feedback) keeps the pill exactly as before; the status only
// fills the otherwise empty idle pill and comes back once it is idle again.
// A missing, stale (over 15 minutes) or unreadable file leaves the pill untouched.
// Toggle: Settings → Layout → Closed island → "Show Capy agent status"
// (stored in mod-agent-status.txt). Hooks are one-liners marked "MOD:" in
// OverlayWindow.cs, IdleDock.cs, ClosedLyrics.cs, SettingsCustomization.cs
// and SettingsSearch.cs.
// ─────────────────────────────────────────────────────────────────────────────
using System;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace NabyScape;

internal sealed record ModAgentStatusEntry(string Thread, string Objective, DateTimeOffset Updated);

internal static class ModAgentStatus
{
    internal static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(15);
    private static readonly string Folder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NabyScape");
    internal static readonly string StatusPath = System.IO.Path.Combine(Folder, "agent-status.json");
    private static readonly string OptionsPath = System.IO.Path.Combine(Folder, "mod-agent-status.txt");
    private static FileSystemWatcher? watcher;
    private static DispatcherTimer? poll, settle;
    private static ModAgentStatusEntry? entry;
    private static bool? enabled;
    private static string shownKey = "";

    public static event Action? Changed;

    internal static bool Enabled
    {
        get => enabled ??= ReadEnabled();
        set { enabled = value; try { Directory.CreateDirectory(Folder); File.WriteAllText(OptionsPath, "show=" + (value ? "1" : "0")); } catch { } Reload(); }
    }
    private static bool ReadEnabled()
    {
        try { return !File.Exists(OptionsPath) || File.ReadAllText(OptionsPath).Trim() != "show=0"; } catch { return true; }
    }

    // The status to show right now, or null (off, no file, stale or unreadable).
    internal static ModAgentStatusEntry? Current => Enabled && entry is { } e && Fresh(e, DateTimeOffset.UtcNow) ? e : null;

    internal static bool Fresh(ModAgentStatusEntry e, DateTimeOffset now) => e.Updated <= now + TimeSpan.FromMinutes(5) && now - e.Updated < MaxAge;

    // Tolerant parser: null for anything that is not a usable status (partial write, missing objective or time).
    internal static ModAgentStatusEntry? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json.TrimStart('\uFEFF'));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            string Field(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? OneLine(v.GetString()) : "";
            string objective = Field("objective"), thread = Field("thread");
            if (objective.Length == 0 || !DateTimeOffset.TryParse(Field("updated"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var updated)) return null;
            return new(thread.Length > 24 ? thread[..24] : thread, objective.Length > 200 ? objective[..200] : objective, updated);
        }
        catch (JsonException) { return null; }
    }
    private static string OneLine(string? text) => string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    internal static void Start(Dispatcher dispatcher)
    {
        if (poll != null) return;
        settle = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(200) };
        settle.Tick += (_, _) => { settle.Stop(); Reload(); };
        // Light fallback: catches missed watcher events and lets a status expire on time.
        poll = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(20) };
        poll.Tick += (_, _) => { if (watcher == null) Watch(dispatcher); Reload(); };
        poll.Start();
        Watch(dispatcher);
        Reload();
    }
    private static void Watch(Dispatcher dispatcher)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var w = new FileSystemWatcher(Folder, "agent-status.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime };
            void Poke() => dispatcher.BeginInvoke(() => { settle?.Stop(); settle?.Start(); });
            w.Changed += (_, _) => Poke(); w.Created += (_, _) => Poke(); w.Deleted += (_, _) => Poke(); w.Renamed += (_, _) => Poke();
            w.Error += (_, _) => dispatcher.BeginInvoke(() => { watcher?.Dispose(); watcher = null; });
            w.EnableRaisingEvents = true;
            watcher = w;
        }
        catch { watcher = null; }
    }
    private static void Reload()
    {
        if (!File.Exists(StatusPath)) entry = null;
        else
        {
            try
            {
                using var stream = new FileStream(StatusPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                var parsed = Parse(reader.ReadToEnd());
                if (parsed != null) entry = parsed;          // a half-written file keeps the last good status
                else if (stream.Length > 0) settle?.Start(); // and is read again shortly
                else entry = null;
            }
            catch (FileNotFoundException) { entry = null; }
            catch (IOException) { settle?.Start(); }         // locked mid-write: retry
            catch (UnauthorizedAccessException) { entry = null; }
        }
        var current = Current;
        string key = current == null ? "" : current.Thread + "\n" + current.Objective + "\n" + current.Updated.ToUnixTimeSeconds() / 60;
        if (key == shownKey) return;
        shownKey = key;
        Changed?.Invoke();
    }
}

public sealed partial class OverlayWindow
{
    private readonly Ellipse modAgentDot = new() { Width = 6, Height = 6, Fill = UI.Brush("#34C759"), VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 7, 0) };
    private readonly TextBlock modAgentThread = new() { FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = UI.Muted, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap };
    private readonly TextBlock modAgentObjective = new() { FontSize = 11, FontWeight = FontWeights.Medium, Foreground = UI.Brush("#F2F3F5"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly DockPanel modAgentStatus = new() { LastChildFill = true, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, ClipToBounds = true, Visibility = Visibility.Collapsed, Background = Brushes.Transparent };
    private bool modAgentPulsing;
    private const double ModAgentTextMax = 300, ModAgentDotRoom = 13;

    private bool ModAgentStatusShown => ModAgentStatus.Current != null && IdleContent && !TuckRequested && !dockEditing;

    private void ModAddAgentStatus(Grid header)
    {
        DockPanel.SetDock(modAgentDot, Dock.Left); DockPanel.SetDock(modAgentThread, Dock.Left);
        modAgentStatus.Children.Add(modAgentDot); modAgentStatus.Children.Add(modAgentThread); modAgentStatus.Children.Add(modAgentObjective);
        ToolTipService.SetInitialShowDelay(modAgentStatus, 150);
        Grid.SetColumnSpan(modAgentStatus, header.ColumnDefinitions.Count); header.Children.Add(modAgentStatus);
        void Changed() { if (!userHidden) RefreshIdleDock(); }
        ModAgentStatus.Changed += Changed;
        Closed += (_, _) => ModAgentStatus.Changed -= Changed;
        ModAgentStatus.Start(Dispatcher);
    }

    private string ModAgentLine(ModAgentStatusEntry e) => e.Thread.Length > 0 ? e.Thread + " · " + e.Objective : e.Objective;

    // Closed width while the status shows: room for the line between the clock and the character.
    private double ModAgentStatusWidth(double baseline)
    {
        if (!ModAgentStatusShown || ModAgentStatus.Current is not { } e) return baseline;
        var formatted = new FormattedText(ModAgentLine(e), System.Globalization.CultureInfo.CurrentUICulture, FlowDirection, new Typeface(FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), modAgentObjective.FontSize, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        double text = Math.Min(ModAgentTextMax, Math.Ceiling(formatted.WidthIncludingTrailingWhitespace)) + ModAgentDotRoom;
        double clock = compactClock.Visibility == Visibility.Visible ? Math.Max(compactClock.ActualWidth, compactClock.DesiredSize.Width) : 0;
        double header = ClosedClockLayout.Slot(app.Settings.ClosedClockPosition, true) == ClosedClockSlot.Center ? 2 * (text + 12) + clock : text + 2 * Math.Max(60, clock + 10);
        double needed = header + compact.Padding.Left + compact.Padding.Right + (surface.Notch ? 32 : 12) + 4;
        return Math.Max(baseline, Math.Min(Math.Max(baseline, expandedWidth), Math.Ceiling(needed)));
    }

    // Runs from RefreshIdleDock: the status takes the date's place on the idle island.
    private void ModRefreshAgentStatus(double headerWidth)
    {
        var e = ModAgentStatus.Current;
        bool show = idleClosed && e != null && !expanded;
        if (show)
        {
            var room = ClosedClockLayout.Date(clockSlot ?? ClosedClockSlot.Leading, headerWidth, compactClock.Visibility == Visibility.Visible ? compactClock.ActualWidth : 0);
            show = room.MaxWidth >= 60;
            modAgentStatus.MaxWidth = room.MaxWidth; modAgentStatus.HorizontalAlignment = room.Leading ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        }
        if (show && e != null)
        {
            modAgentThread.Text = e.Thread.Length > 0 ? e.Thread + " · " : "";
            modAgentThread.Visibility = e.Thread.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            modAgentObjective.Text = e.Objective;
            int minutes = (int)Math.Max(0, (DateTimeOffset.UtcNow - e.Updated).TotalMinutes);
            modAgentStatus.ToolTip = ModAgentLine(e) + "\nCapy agent · updated " + (minutes < 1 ? "just now" : minutes + " min ago");
            UI.Named(modAgentStatus, "Capy agent status: " + ModAgentLine(e));
            idleDate.Visibility = Visibility.Collapsed;
        }
        modAgentStatus.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        bool pulse = show && Motion.Enabled && !app.Settings.ReduceMotion;
        if (pulse == modAgentPulsing) return;
        modAgentPulsing = pulse;
        if (pulse)
        {
            var animation = new DoubleAnimation(1, .3, TimeSpan.FromMilliseconds(900)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
            Timeline.SetDesiredFrameRate(animation, 20);
            modAgentDot.BeginAnimation(OpacityProperty, animation);
        }
        else { modAgentDot.BeginAnimation(OpacityProperty, null); modAgentDot.Opacity = 1; }
    }
}

public sealed partial class SettingsWindow
{
    private void AgentStatusSettings(Panel target)
    {
        target.Children.Add(Check("Show Capy agent status", ModAgentStatus.Enabled, v => ModAgentStatus.Enabled = v));
        var hint = UI.Caption("While a Capy agent is working on this PC, the idle island shows its current objective. Music, lyrics, timers and notices take priority.", 11, UI.Muted);
        hint.Margin = new(0, -2, 0, 10); target.Children.Add(hint);
    }
}


// Parser and freshness rules, run by --self-test.
internal static class ModAgentStatusTests
{
    internal static void Run(Action<string, Action> test)
    {
        static void Assert(bool pass, string reason) { if (!pass) throw new Exception(reason); }
        test("Capy agent status file parses tolerantly and expires after 15 minutes", () =>
        {
            var now = DateTimeOffset.Parse("2026-12-07T18:00:00Z");
            var ok = ModAgentStatus.Parse("\uFEFF{\"thread\":\"NABY-3\",\"objective\":\" Testing\\n phone   reconnect \",\"updated\":\"2026-12-07T17:55:00Z\"}");
            Assert(ok is { Thread: "NABY-3", Objective: "Testing phone reconnect" }, "BOM and whitespace are cleaned to one line");
            Assert(ModAgentStatus.Fresh(ok!, now) && !ModAgentStatus.Fresh(ok!, now.AddMinutes(11)), "Fresh for 15 minutes");
            Assert(!ModAgentStatus.Fresh(ok!, now.AddHours(-1)), "Far-future times are ignored");
            Assert(ModAgentStatus.Parse("{\"objective\":\"Reading\",\"updated\":\"2026-12-07T17:55:00+03:00\"}") is { Thread: "" }, "Thread is optional");
            foreach (var bad in new[] { "", "   ", "{\"thread\":\"NABY-3\",\"objec", "[]", "{\"thread\":\"NABY-3\",\"updated\":\"2026-12-07T17:55:00Z\"}", "{\"objective\":\"x\"}", "{\"objective\":\"x\",\"updated\":\"soon\"}", "{\"objective\":5,\"updated\":\"2026-12-07T17:55:00Z\"}" })
                Assert(ModAgentStatus.Parse(bad) == null, "Rejects " + bad);
        });
    }
}
