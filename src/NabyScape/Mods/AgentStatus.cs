// ─────────────────────────────────────────────────────────────────────────────
// MOD: Capy agent status on the closed island. Each Capy agent keeps its own
// %LOCALAPPDATA%\NabyScape\agent-status\<thread>.json fresh ({"thread":"NABY-3",
// "objective":"Testing phone reconnect","updated":"<ISO time>"}). The idle island
// shows a pulsing dot and the newest live status, e.g. "NABY-3 · Testing phone
// reconnect", where the date normally sits, widening a little to fit; " +N" means
// N more agents are live, and hovering lists them all.
// Priority: anything live (music title, waveform, lyrics, timers, voice, notices,
// volume/brightness feedback) keeps the pill exactly as before; the status only
// fills the otherwise empty idle pill and comes back once it is idle again.
// Files older than 15 minutes, missing or unreadable leave the pill untouched.
// Toggle: Settings → Layout → Closed island → "Show Capy agent status"
// (stored in mod-agent-status.txt). Hooks are one-liners marked "MOD:" in
// OverlayWindow.cs, IdleDock.cs, ClosedLyrics.cs, SettingsCustomization.cs,
// SettingsSearch.cs and SelfTests.cs.
// ─────────────────────────────────────────────────────────────────────────────
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    private static readonly string AppFolder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NabyScape");
    internal static readonly string StatusFolder = System.IO.Path.Combine(AppFolder, "agent-status");
    private static readonly string OptionsPath = System.IO.Path.Combine(AppFolder, "mod-agent-status.txt");
    private static FileSystemWatcher? watcher;
    private static DispatcherTimer? poll, settle;
    private static readonly Dictionary<string, ModAgentStatusEntry> entries = new(StringComparer.OrdinalIgnoreCase);
    private static bool? enabled;
    private static string shownKey = "";
    private static int retries;

    public static event Action? Changed;

    internal static bool Enabled
    {
        get => enabled ??= ReadEnabled();
        set { enabled = value; try { Directory.CreateDirectory(AppFolder); File.WriteAllText(OptionsPath, "show=" + (value ? "1" : "0")); } catch { } Reload(); }
    }
    private static bool ReadEnabled()
    {
        try { return !File.Exists(OptionsPath) || File.ReadAllText(OptionsPath).Trim() != "show=0"; } catch { return true; }
    }

    // Live statuses to show right now, newest first (empty when off, none or all stale).
    internal static IReadOnlyList<ModAgentStatusEntry> Live => Enabled ? Pick(entries.Values, DateTimeOffset.UtcNow) : Array.Empty<ModAgentStatusEntry>();

    internal static IReadOnlyList<ModAgentStatusEntry> Pick(IEnumerable<ModAgentStatusEntry> all, DateTimeOffset now) =>
        all.Where(e => Fresh(e, now)).OrderByDescending(e => e.Updated).ThenBy(e => e.Thread, StringComparer.OrdinalIgnoreCase).ToList();

    internal static bool Fresh(ModAgentStatusEntry e, DateTimeOffset now) => e.Updated <= now + TimeSpan.FromMinutes(5) && now - e.Updated < MaxAge;

    // Tolerant parser: null for anything that is not a usable status (partial write, missing objective or time).
    // A missing "thread" falls back to the file name.
    internal static ModAgentStatusEntry? Parse(string? json, string fallbackThread = "")
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json.TrimStart('\uFEFF'));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            string Field(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? OneLine(v.GetString()) : "";
            string objective = Field("objective"), thread = Field("thread");
            if (thread.Length == 0) thread = OneLine(fallbackThread);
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
            Directory.CreateDirectory(StatusFolder);
            var w = new FileSystemWatcher(StatusFolder, "*.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime };
            void Poke() => dispatcher.BeginInvoke(() => { retries = 0; settle?.Stop(); settle?.Start(); });
            w.Changed += (_, _) => Poke(); w.Created += (_, _) => Poke(); w.Deleted += (_, _) => Poke(); w.Renamed += (_, _) => Poke();
            w.Error += (_, _) => dispatcher.BeginInvoke(() => { watcher?.Dispose(); watcher = null; });
            w.EnableRaisingEvents = true;
            watcher = w;
        }
        catch { watcher = null; }
    }
    // Bounded so a file that stays broken is not re-read forever; the next change or poll tries again.
    private static void Retry() { if (retries++ < 10) settle?.Start(); }
    private static void Reload()
    {
        string[] files;
        try { files = Directory.Exists(StatusFolder) ? Directory.GetFiles(StatusFolder, "*.json") : Array.Empty<string>(); }
        catch { files = entries.Keys.ToArray(); Retry(); }
        foreach (var gone in entries.Keys.Except(files, StringComparer.OrdinalIgnoreCase).ToList()) entries.Remove(gone);
        foreach (var file in files)
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                var parsed = Parse(reader.ReadToEnd(), System.IO.Path.GetFileNameWithoutExtension(file));
                if (parsed != null) entries[file] = parsed; // an empty or half-written file keeps its last good status
                else Retry();                               // and is read again shortly
            }
            catch (FileNotFoundException) { entries.Remove(file); }
            catch (DirectoryNotFoundException) { entries.Remove(file); }
            catch (IOException) { Retry(); }                  // locked mid-write
            catch (UnauthorizedAccessException) { entries.Remove(file); }
        }
        string key = string.Join("\n", Live.Select(e => e.Thread + "|" + e.Objective + "|" + e.Updated.ToUnixTimeSeconds() / 60));
        if (key == shownKey) return;
        shownKey = key;
        Changed?.Invoke();
    }
}

public sealed partial class OverlayWindow
{
    private readonly Ellipse modAgentDot = new() { Width = 6, Height = 6, Fill = UI.Brush("#34C759"), VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 7, 0) };
    private readonly TextBlock modAgentThread = new() { FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = UI.Muted, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap };
    private readonly TextBlock modAgentMore = new() { FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = UI.Muted, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap, Margin = new(5, 0, 0, 0) };
    private readonly TextBlock modAgentObjective = new() { FontSize = 11, FontWeight = FontWeights.Medium, Foreground = UI.Brush("#F2F3F5"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly DockPanel modAgentStatus = new() { LastChildFill = true, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, ClipToBounds = true, Visibility = Visibility.Collapsed, Background = Brushes.Transparent };
    private bool modAgentPulsing;
    private const double ModAgentTextMax = 300, ModAgentDotRoom = 13;

    private bool ModAgentStatusShown => !app.IsolatedDiagnostics && ModAgentStatus.Live.Count > 0 && IdleContent && !TuckRequested && !dockEditing;

    private void ModAddAgentStatus(Grid header)
    {
        if (app.IsolatedDiagnostics) return;
        DockPanel.SetDock(modAgentDot, Dock.Left); DockPanel.SetDock(modAgentThread, Dock.Left); DockPanel.SetDock(modAgentMore, Dock.Right);
        modAgentStatus.Children.Add(modAgentDot); modAgentStatus.Children.Add(modAgentThread); modAgentStatus.Children.Add(modAgentMore); modAgentStatus.Children.Add(modAgentObjective);
        ToolTipService.SetInitialShowDelay(modAgentStatus, 150);
        Grid.SetColumnSpan(modAgentStatus, header.ColumnDefinitions.Count); header.Children.Add(modAgentStatus);
        void Changed() { if (!userHidden) RefreshIdleDock(); }
        ModAgentStatus.Changed += Changed;
        Closed += (_, _) => ModAgentStatus.Changed -= Changed;
        ModAgentStatus.Start(Dispatcher);
    }

    private static string ModAgentLine(ModAgentStatusEntry e) => e.Thread.Length > 0 ? e.Thread + " · " + e.Objective : e.Objective;
    private static string ModAgentMore(int live) => live > 1 ? "+" + (live - 1) : "";

    // Closed width while the status shows: room for the line between the clock and the character.
    private double ModAgentStatusWidth(double baseline)
    {
        if (!ModAgentStatusShown) return baseline;
        var live = ModAgentStatus.Live;
        string line = ModAgentLine(live[0]) + (live.Count > 1 ? "  " + ModAgentMore(live.Count) : "");
        var formatted = new FormattedText(line, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection, new Typeface(FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), modAgentObjective.FontSize, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        double text = Math.Min(ModAgentTextMax, Math.Ceiling(formatted.WidthIncludingTrailingWhitespace)) + ModAgentDotRoom;
        double clock = compactClock.Visibility == Visibility.Visible ? Math.Max(compactClock.ActualWidth, compactClock.DesiredSize.Width) : 0;
        double header = ClosedClockLayout.Slot(app.Settings.ClosedClockPosition, true) == ClosedClockSlot.Center ? 2 * (text + 12) + clock : text + 2 * Math.Max(60, clock + 10);
        double needed = header + compact.Padding.Left + compact.Padding.Right + (surface.Notch ? 32 : 12) + 4;
        return Math.Max(baseline, Math.Min(Math.Max(baseline, expandedWidth), Math.Ceiling(needed)));
    }

    // Runs from RefreshIdleDock: the status takes the date's place on the idle island.
    private void ModRefreshAgentStatus(double headerWidth)
    {
        if (app.IsolatedDiagnostics) return;
        var live = ModAgentStatus.Live;
        bool show = idleClosed && live.Count > 0 && !expanded;
        if (show)
        {
            var room = ClosedClockLayout.Date(clockSlot ?? ClosedClockSlot.Leading, headerWidth, compactClock.Visibility == Visibility.Visible ? compactClock.ActualWidth : 0);
            show = room.MaxWidth >= 60;
            modAgentStatus.MaxWidth = room.MaxWidth; modAgentStatus.HorizontalAlignment = room.Leading ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        }
        if (show)
        {
            var e = live[0];
            modAgentThread.Text = e.Thread.Length > 0 ? e.Thread + " · " : "";
            modAgentThread.Visibility = e.Thread.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            modAgentObjective.Text = e.Objective;
            modAgentMore.Text = ModAgentMore(live.Count);
            modAgentMore.Visibility = live.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            var now = DateTimeOffset.UtcNow;
            string Ago(ModAgentStatusEntry s) { int minutes = (int)Math.Max(0, (now - s.Updated).TotalMinutes); return minutes < 1 ? "just now" : minutes + " min ago"; }
            modAgentStatus.ToolTip = (live.Count > 1 ? live.Count + " Capy agents working\n" : "Capy agent\n") + string.Join("\n", live.Select(s => ModAgentLine(s) + "  (" + Ago(s) + ")"));
            UI.Named(modAgentStatus, "Capy agent status: " + string.Join("; ", live.Select(ModAgentLine)));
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
        var hint = UI.Caption("While Capy agents are working on this PC, the idle island shows the newest one's current objective (+N when more are working; hover to see all). Music, lyrics, timers and notices take priority.", 11, UI.Muted);
        hint.Margin = new(0, -2, 0, 10); target.Children.Add(hint);
    }
}

// Parser and freshness rules, run by --self-test.
internal static class ModAgentStatusTests
{
    internal static void Run(Action<string, Action> test)
    {
        static void Assert(bool pass, string reason) { if (!pass) throw new Exception(reason); }
        test("Capy agent status files parse tolerantly, expire after 15 minutes and newest wins", () =>
        {
            var now = DateTimeOffset.Parse("2026-12-07T18:00:00Z");
            var ok = ModAgentStatus.Parse("\uFEFF{\"thread\":\"NABY-3\",\"objective\":\" Testing\\n phone   reconnect \",\"updated\":\"2026-12-07T17:55:00Z\"}");
            Assert(ok is { Thread: "NABY-3", Objective: "Testing phone reconnect" }, "BOM and whitespace are cleaned to one line");
            Assert(ModAgentStatus.Fresh(ok!, now) && !ModAgentStatus.Fresh(ok!, now.AddMinutes(11)), "Fresh for 15 minutes");
            Assert(!ModAgentStatus.Fresh(ok!, now.AddHours(-1)), "Far-future times are ignored");
            Assert(ModAgentStatus.Parse("{\"objective\":\"Reading\",\"updated\":\"2026-12-07T17:55:00+03:00\"}", "NABY-7") is { Thread: "NABY-7" }, "Thread falls back to the file name");
            foreach (var bad in new[] { "", "   ", "{\"thread\":\"NABY-3\",\"objec", "[]", "{\"thread\":\"NABY-3\",\"updated\":\"2026-12-07T17:55:00Z\"}", "{\"objective\":\"x\"}", "{\"objective\":\"x\",\"updated\":\"soon\"}", "{\"objective\":5,\"updated\":\"2026-12-07T17:55:00Z\"}" })
                Assert(ModAgentStatus.Parse(bad) == null, "Rejects " + bad);
            var older = new ModAgentStatusEntry("NABY-2", "Older", now.AddMinutes(-9));
            var stale = new ModAgentStatusEntry("NABY-1", "Stale", now.AddMinutes(-20));
            var newest = new ModAgentStatusEntry("NABY-4", "Newest", now.AddMinutes(-1));
            var live = ModAgentStatus.Pick(new[] { older, stale, newest }, now);
            Assert(live.Count == 2 && live[0] == newest && live[1] == older, "Newest live status first, stale ones dropped");
            Assert(ModAgentStatus.Pick(new[] { stale }, now).Count == 0, "All stale shows nothing");
        });
    }
}
