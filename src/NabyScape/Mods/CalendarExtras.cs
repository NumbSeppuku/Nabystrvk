// ─────────────────────────────────────────────────────────────────────────────
// MOD: calendar extras on "Calendar & tasks".
//   • Quick-add box under the week/month grid (rules in QuickAddParser.cs) with
//     grey ghost text that predicts the next part (Tab or → accepts) and an
//     undo chip for a few seconds after adding.
//   • Locations for events (quick-add, the event editor, Google's LOCATION) shown
//     under the event; click to open Google Maps.
//   • Repeating events ("every mon 4pm") stored as one rule; delete one or all.
//   • Local all-day events; "in 25 min" countdown on today's next event.
//   • Task due days: a ring under the day in the week/month grid and the day's
//     due tasks listed under its events.
// Stored outside NabyScape's own data: %LOCALAPPDATA%\NabyScape\mod-calendar-extras.json
// ─────────────────────────────────────────────────────────────────────────────
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace NabyScape;

public sealed class ModEventExtra
{
    public string Location { get; set; } = "";
    public bool AllDay { get; set; }
}

public sealed class ModSeries
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public string Location { get; set; } = "";
    public string Repeat { get; set; } = "weekly";   // daily, weekly, monthly
    public int Interval { get; set; } = 1;
    public List<DayOfWeek> Days { get; set; } = new();
    public DateTime First { get; set; }
    public DateTime? Until { get; set; }
    public int StartMinutes { get; set; }
    public int Minutes { get; set; } = 60;
    public bool AllDay { get; set; }
    public List<DateTime> Skips { get; set; } = new();
}

public sealed class ModCalendarData
{
    public Dictionary<string, ModEventExtra> Events { get; set; } = new();
    public List<ModSeries> Series { get; set; } = new();
    public List<string> Places { get; set; } = new();
    public List<string> Titles { get; set; } = new();
}

internal static class ModCalendarExtras
{
    private static readonly string FilePath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NabyScape", "mod-calendar-extras.json");
    private static ModCalendarData? data;

    private static ModCalendarData Data
    {
        get
        {
            if (data != null) return data;
            try { data = File.Exists(FilePath) ? JsonSerializer.Deserialize<ModCalendarData>(File.ReadAllText(FilePath)) : null; } catch { }
            data ??= new();
            data.Events ??= new(); data.Series ??= new(); data.Places ??= new(); data.Titles ??= new();
            return data;
        }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Data, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public static IReadOnlyList<string> Places => Data.Places;
    public static IReadOnlyList<string> Titles => Data.Titles;

    internal static DateTimeOffset Local(DateTime time)
    {
        var zone = TimeZoneInfo.Local;
        if (zone.IsInvalidTime(time)) time = time.AddHours(1);
        return new DateTimeOffset(time, zone.GetUtcOffset(time));
    }

    // ── one-off local events ──
    public static void SetExtra(string id, string location, bool allDay, IEnumerable<string> liveIds)
    {
        var live = liveIds.ToHashSet();
        foreach (var key in Data.Events.Keys.Where(k => !live.Contains(k)).ToList()) Data.Events.Remove(key);
        if (location.Trim().Length > 0 || allDay) Data.Events[id] = new ModEventExtra { Location = location.Trim(), AllDay = allDay };
        Save();
    }

    public static void Forget(string id) { if (Data.Events.Remove(id)) Save(); }

    // Drops info for local events deleted elsewhere (e.g. the event's own Delete menu).
    public static void Prune(IEnumerable<string> liveIds)
    {
        var live = liveIds.ToHashSet();
        var gone = Data.Events.Keys.Where(k => !live.Contains(k)).ToList();
        if (gone.Count == 0) return;
        foreach (var key in gone) Data.Events.Remove(key);
        Save();
    }

    // ── repeating events ──
    public static ModSeries AddSeries(ModQuickResult r)
    {
        var series = new ModSeries
        {
            Title = r.Title, Location = r.Location, Repeat = r.Repeat, Interval = Math.Max(1, r.Interval), Days = r.RepeatDays.ToList(),
            First = r.Day.Date, Until = r.Until?.Date, AllDay = r.AllDay,
            StartMinutes = (int)(r.Start ?? TimeSpan.Zero).TotalMinutes,
            Minutes = r.AllDay ? 24 * 60 : Math.Max(1, (int)(r.EndTime - r.StartTime).TotalMinutes)
        };
        Data.Series.Add(series); Save();
        return series;
    }

    public static void RemoveSeries(string id) { if (Data.Series.RemoveAll(s => s.Id == id) > 0) Save(); }

    public static void SkipOccurrence(CalendarEvent item)
    {
        if (SeriesOf(item) is not ModSeries series || OccurrenceDay(item) is not DateTime day) return;
        if (!series.Skips.Contains(day)) series.Skips.Add(day);
        Save();
    }

    public static ModSeries? SeriesOf(CalendarEvent item)
    {
        if (!item.Id.StartsWith("mser:", StringComparison.Ordinal)) return null;
        var parts = item.Id.Split(':');
        return parts.Length == 3 ? Data.Series.FirstOrDefault(s => s.Id == parts[1]) : null;
    }

    private static DateTime? OccurrenceDay(CalendarEvent item) =>
        DateTime.TryParseExact(item.Id.Split(':').Last(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    private static bool Occurs(ModSeries s, DateTime day)
    {
        if (day < s.First.Date || s.Until is DateTime until && day > until.Date || s.Skips.Contains(day)) return false;
        switch (s.Repeat)
        {
            case "daily": return (day - s.First.Date).Days % s.Interval == 0;
            case "monthly":
                int months = (day.Year - s.First.Year) * 12 + day.Month - s.First.Month;
                return day.Day == s.First.Day && months % s.Interval == 0;
            default:
                var days = s.Days.Count > 0 ? s.Days : new List<DayOfWeek> { s.First.DayOfWeek };
                if (!days.Contains(day.DayOfWeek)) return false;
                int weeks = (day.AddDays(-(int)day.DayOfWeek) - s.First.Date.AddDays(-(int)s.First.DayOfWeek)).Days / 7;
                return weeks % s.Interval == 0;
        }
    }

    // Hooked from DayEvents: occurrences of repeating events on one day.
    public static IEnumerable<CalendarEvent> SeriesOn(DateTime day)
    {
        day = day.Date;
        foreach (var s in Data.Series.ToList())
        {
            if (!Occurs(s, day)) continue;
            var start = s.AllDay ? day : day.AddMinutes(s.StartMinutes);
            var end = s.AllDay ? day.AddDays(1) : start.AddMinutes(s.Minutes);
            yield return new CalendarEvent { Id = $"mser:{s.Id}:{day:yyyyMMdd}", Title = s.Title, Start = Local(start), End = Local(end) };
        }
    }

    // ── per-event info for every kind of event ──
    public static string LocationOf(CalendarEvent item)
    {
        if (ModGoogleCalendar.IsGoogle(item)) return ModGoogleCalendar.LocationOf(item) ?? "";
        if (SeriesOf(item) is ModSeries series) return series.Location;
        return Data.Events.TryGetValue(item.Id, out var extra) ? extra.Location : "";
    }

    public static bool IsAllDay(CalendarEvent item) =>
        ModGoogleCalendar.IsAllDay(item) || SeriesOf(item)?.AllDay == true || Data.Events.TryGetValue(item.Id, out var extra) && extra.AllDay;

    // Recent titles and places power the ghost-text prediction.
    public static void Remember(string title, string place)
    {
        static void Push(List<string> list, string value, int cap)
        {
            value = value.Trim();
            if (value.Length == 0) return;
            list.RemoveAll(v => v.Equals(value, StringComparison.OrdinalIgnoreCase));
            list.Insert(0, value);
            if (list.Count > cap) list.RemoveRange(cap, list.Count - cap);
        }
        Push(Data.Titles, title, 40); Push(Data.Places, place, 20);
        Save();
    }
}

public sealed partial class OverlayWindow
{
    private static string modQuickDraft = "";
    private static bool modQuickFocus;
    private static object? modQuickChip;
    private static string modQuickChipText = "";
    private static Action? modQuickUndo;

    // ── small shared pieces ────────────────────────────────────────────────────
    private static bool ModIsAllDay(CalendarEvent item) => ModCalendarExtras.IsAllDay(item);
    private static string ModEventColor(CalendarEvent item) => ModGoogleCalendar.ColorOf(item) ?? CalendarAccent;
    private static string ModEventTimes(CalendarEvent item) =>
        ModIsAllDay(item) ? "All day" : item.Start.ToLocalTime().ToString("HH:mm") + " – " + item.End.ToLocalTime().ToString("HH:mm");
    private static string ModEventStart(CalendarEvent item) =>
        ModIsAllDay(item) ? "All day" : item.Start.ToLocalTime().ToString("HH:mm");

    internal void ModOpenMaps(string place)
    {
        place = place.Trim();
        if (place.Length == 0) return;
        try { ShortcutService.Open(new() { Target = "https://www.google.com/maps/search/?api=1&query=" + Uri.EscapeDataString(place) }); }
        catch (Exception ex) { app.Notify("Could not open Maps", ex.Message); }
    }

    private static FrameworkElement ModPin(Brush brush, double height)
    {
        var pin = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M6,0 C2.7,0 0,2.6 0,5.9 C0,10.3 6,16 6,16 C6,16 12,10.3 12,5.9 C12,2.6 9.3,0 6,0 Z M6,8.3 A2.3,2.3 0 1 1 6,3.7 A2.3,2.3 0 1 1 6,8.3 Z"),
            Fill = brush, Stretch = Stretch.Uniform, Height = height, Width = height * .75, VerticalAlignment = VerticalAlignment.Center
        };
        return pin;
    }

    // "📍 studio" line: one line with fade, click opens Google Maps (and never toggles a task's checkbox).
    private FrameworkElement ModLocationLine(string place, double size)
    {
        var row = new DockPanel { LastChildFill = true, Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = place + " · open in Google Maps" };
        var pin = ModPin(UI.Muted, size); pin.Margin = new Thickness(0, 0, 4, 0);
        DockPanel.SetDock(pin, Dock.Left); row.Children.Add(pin);
        var text = UI.Text(place, size, UI.Muted); text.VerticalAlignment = VerticalAlignment.Center; ModFadeOverflow(text);
        row.Children.Add(text);
        row.MouseEnter += (_, _) => text.Foreground = Brushes.White;
        row.MouseLeave += (_, _) => text.Foreground = UI.Muted;
        row.MouseLeftButtonDown += (_, e) => { ModOpenMaps(place); e.Handled = true; };
        return row;
    }

    // "in 25 min" for today's next event, "now" while one is running.
    private string ModCountdown(CalendarEvent item)
    {
        var now = DateTimeOffset.Now;
        if (ModIsAllDay(item)) return "";
        if (item.Start <= now && item.End > now) return "now";
        if (item.Start <= now || item.Start.LocalDateTime.Date != DateTime.Today) return "";
        var next = DayEvents(DateTime.Today).Where(e => !ModIsAllDay(e) && e.Start > now).OrderBy(e => e.Start).FirstOrDefault();
        if (next?.Id != item.Id) return "";
        var span = item.Start - now;
        if (span.TotalMinutes < 1) return "in <1 min";
        if (span.TotalMinutes < 60) return $"in {(int)Math.Ceiling(span.TotalMinutes)} min";
        int hours = (int)span.TotalHours, minutes = span.Minutes;
        return minutes == 0 ? $"in {hours} h" : $"in {hours} h {minutes} min";
    }

    private static void ModLiveText(TextBlock text, Func<string> compute)
    {
        text.Text = compute();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        timer.Tick += (_, _) => text.Text = compute();
        text.Loaded += (_, _) => { text.Text = compute(); timer.Start(); };
        text.Unloaded += (_, _) => timer.Stop();
    }

    private static string ModJoin(string a, string b) => b.Length == 0 ? a : a + " · " + b;

    // ── agenda rows (hooked from CalendarAgendaEvent) ──────────────────────────
    private void ModDecorateAgendaEvent(CalendarEvent item, TextBlock time, TextBlock range, FrameworkElement actions)
    {
        var row = time.Parent as Grid;
        var labels = range.Parent as StackPanel;
        if (labels?.Children.Count > 0 && labels.Children[0] is TextBlock title) { title.TextWrapping = TextWrapping.NoWrap; ModFadeOverflow(title); title.ToolTip = item.Title; }

        if (ModGoogleCalendar.IsGoogle(item))
        {
            actions.Visibility = Visibility.Collapsed;
            var feed = ModGoogleCalendar.FeedOf(item);
            time.ToolTip = range.ToolTip = "From " + (feed?.DisplayName ?? "Google Calendar");
            if (feed != null && row != null)
                foreach (var rail in row.Children.OfType<Border>().Where(b => Grid.GetColumn(b) == 1)) rail.Background = UI.Brush(feed.Color);
        }
        else if (ModCalendarExtras.SeriesOf(item) is ModSeries series && row != null)
        {
            // The upstream menu deletes from NabyScape's own store; repeats live here instead.
            actions.Visibility = Visibility.Collapsed;
            var more = MinimalWidgets.More("Event actions · " + item.Title,
                ("Delete this one", () => MutateUtility(() => ModCalendarExtras.SkipOccurrence(item))),
                ("Delete whole series", () => MutateUtility(() => ModCalendarExtras.RemoveSeries(series.Id))));
            more.Margin = new Thickness(0); Grid.SetColumn(more, 3); row.Children.Add(more); MinimalWidgets.Reveal(more, row);
            time.ToolTip = range.ToolTip = "Repeats " + ModQuick.RepeatText(series.Repeat, series.Interval, series.Days, series.First);
        }

        string span = range.Text;
        if (ModIsAllDay(item))
        {
            time.Text = "All day";
            var last = item.End.LocalDateTime.AddDays(-1).Date;
            span = last <= item.Start.LocalDateTime.Date ? "All day" : $"{item.Start.LocalDateTime:MMM d} – {last:MMM d}";
        }
        if (ModCalendarExtras.SeriesOf(item) is ModSeries repeat) span = ModJoin(span, ModQuick.RepeatText(repeat.Repeat, repeat.Interval, repeat.Days, repeat.First));
        ModLiveText(range, () => ModJoin(span, ModCountdown(item)));

        string place = ModCalendarExtras.LocationOf(item);
        if (place.Length > 0 && labels != null)
        {
            var line = ModLocationLine(place, 10); line.Margin = new Thickness(0, 4, 0, 0); line.HorizontalAlignment = HorizontalAlignment.Left;
            labels.Children.Insert(labels.Children.IndexOf(range) + 1, line);
        }
    }

    // ── task due days ──────────────────────────────────────────────────────────
    private IEnumerable<TaskItem> ModDueOn(DateTime day) =>
        app.Productivity.Tasks.Where(t => !t.Done && ModDetailOf(t.Id)?.DueDate == day.Date);

    private static FrameworkElement ModTaskRing(double size) =>
        new Ellipse { Width = size, Height = size, Stroke = UI.Brush(CalendarAccent), StrokeThickness = 1, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };

    // Event dot plus (when a task is due) a small ring, centred under a day number.
    private FrameworkElement ModDayMarks(DateTime day)
    {
        var marks = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Height = 4 };
        marks.Children.Add(new Border { Width = 3, Height = 3, CornerRadius = new CornerRadius(2), Background = UI.Brush(CalendarAccent), Opacity = DayEvents(day).Any() ? 1 : 0, VerticalAlignment = VerticalAlignment.Center });
        if (ModDueOn(day).Any()) { var ring = ModTaskRing(4); ring.Margin = new Thickness(2, 0, 0, 0); marks.Children.Add(ring); }
        return marks;
    }

    private FrameworkElement ModDueRow(TaskItem task, double size)
    {
        var row = new DockPanel { LastChildFill = true, Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 0, 8), ToolTip = "Task due · open details" };
        var ring = ModTaskRing(size - 2); ring.Margin = new Thickness(1, 0, 7, 0);
        DockPanel.SetDock(ring, Dock.Left); row.Children.Add(ring);
        var kind = UI.Text("task", size - 1.5, UI.Muted); kind.Margin = new Thickness(6, 0, 0, 0); kind.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(kind, Dock.Right); row.Children.Add(kind);
        var name = UI.Text(task.Text, size); name.VerticalAlignment = VerticalAlignment.Center; ModFadeOverflow(name);
        row.Children.Add(name);
        row.MouseLeftButtonUp += (_, e) => { OpenTaskDetails(task, row); e.Handled = true; };
        return row;
    }

    // Due badge (+ location for full rows) shown under a task's name.
    private FrameworkElement? ModTaskMeta(TaskItem task, bool withPlace)
    {
        var detail = ModDetailOf(task.Id);
        if (detail == null) return null;
        bool hasDue = detail.DueDate is DateTime, hasPlace = withPlace && detail.Location.Trim().Length > 0;
        if (!hasDue && !hasPlace) return null;
        var meta = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 2, 0, 0) };
        if (detail.DueDate is DateTime due)
        {
            var today = DateTime.Today;
            string text = due < today && !task.Done ? "Overdue" : due == today ? "Today" : due == today.AddDays(1) ? "Tomorrow" : due < today.AddDays(7) && due > today ? due.ToString("ddd") : due.ToString("MMM d");
            var color = text == "Overdue" ? UI.Brush("#E58A8A") : text == "Today" ? Brushes.White : UI.Muted;
            var badge = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(5, 0, 5, 1), Background = TileTrack, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Child = UI.Text(text, 9, color), ToolTip = "Due " + due.ToString("D") };
            DockPanel.SetDock(badge, Dock.Left); meta.Children.Add(badge);
        }
        if (hasPlace) meta.Children.Add(ModLocationLine(detail.Location.Trim(), 9.5));
        else meta.Children.Add(new Border());
        return meta;
    }

    // ── quick-add box ──────────────────────────────────────────────────────────
    private FrameworkElement ModQuickAddBox()
    {
        var input = UI.Input("Quick add event", modQuickDraft);
        input.MaxLength = 300; input.BorderThickness = new Thickness(0); input.Background = Brushes.Transparent; input.Margin = new Thickness(0);
        input.Padding = new Thickness(8, 6, 8, 6); input.MinHeight = 30; input.FontSize = 11;

        string dayName = calendarDay == DateTime.Today ? "today" : calendarDay == DateTime.Today.AddDays(1) ? "tomorrow" : calendarDay.ToString("ddd MMM d");
        var placeholder = UI.Text("Add to " + dayName + " · 2pm Band at studio", 11, UI.Muted);
        placeholder.IsHitTestVisible = false; placeholder.Margin = new Thickness(10, 0, 8, 0); placeholder.VerticalAlignment = VerticalAlignment.Center; ModFadeOverflow(placeholder);

        var typed = new Run { Foreground = Brushes.Transparent };
        var rest = new Run();
        var ghost = new TextBlock { FontSize = 11, IsHitTestVisible = false, Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap, Visibility = Visibility.Collapsed };
        ghost.Inlines.Add(typed); ghost.Inlines.Add(rest);

        ModQuick.Ghost? current = null;
        double TextWidth(string value)
        {
            var typeface = new Typeface(input.FontFamily, input.FontStyle, input.FontWeight, input.FontStretch);
            return new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, input.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(input).PixelsPerDip).WidthIncludingTrailingWhitespace;
        }
        void Update()
        {
            placeholder.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            current = input.IsKeyboardFocused && input.CaretIndex == input.Text.Length && input.SelectionLength == 0
                ? ModQuick.Suggest(input.Text, calendarDay, DateTime.Now, ModCalendarExtras.Places, ModCalendarExtras.Titles) : null;
            typed.Text = input.Text;
            rest.Text = current?.Text ?? "";
            rest.FontStyle = current?.Hint == true ? FontStyles.Italic : FontStyles.Normal;
            rest.Foreground = current?.Hint == true ? UI.Brush("#5C6068") : UI.Brush("#8A8F99");
            bool fits = current != null && input.ActualWidth > 0 && TextWidth(input.Text + (current?.Text ?? "")) < input.ActualWidth - 20;
            ghost.Visibility = fits ? Visibility.Visible : Visibility.Collapsed;
        }
        input.Loaded += (_, _) => { ghost.FontFamily = placeholder.FontFamily = input.FontFamily; Update(); };

        // Undo chip covers the box for a few seconds; typing dismisses it.
        Border? chip = null;
        if (modQuickChip != null && modQuickUndo is Action undo)
        {
            var text = UI.Text("✓ " + modQuickChipText, 10.5, UI.Muted); text.VerticalAlignment = VerticalAlignment.Center; ModFadeOverflow(text);
            var undoButton = UI.Button("Undo", () => MutateUtility(() => { undo(); modQuickChip = null; modQuickUndo = null; }));
            undoButton.FontSize = 10.5; undoButton.MinHeight = 22; undoButton.Padding = new Thickness(8, 1, 8, 1); undoButton.Margin = new Thickness(6, 0, 4, 0); undoButton.Background = TileTrack;
            var dock = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(undoButton, Dock.Right); dock.Children.Add(undoButton); dock.Children.Add(text);
            chip = new Border { Child = dock, Background = UI.Brush("#14161A"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 0, 0, 0) };
            chip.MouseLeftButtonDown += (_, _) => { chip.Visibility = Visibility.Collapsed; modQuickChip = null; input.Focus(); };
        }

        input.TextChanged += (_, _) =>
        {
            modQuickDraft = input.Text;
            if (chip != null && input.Text.Length > 0) { chip.Visibility = Visibility.Collapsed; modQuickChip = null; }
            Update();
        };
        input.SelectionChanged += (_, _) => Update();
        input.GotKeyboardFocus += (_, _) => Update();
        input.LostKeyboardFocus += (_, _) => Update();
        input.SizeChanged += (_, _) => Update();
        input.PreviewKeyDown += (_, e) =>
        {
            if ((e.Key == Key.Tab || e.Key == Key.Right && input.CaretIndex == input.Text.Length) && current is ModQuick.Ghost g && !g.Hint && Keyboard.Modifiers == ModifierKeys.None)
            {
                input.Text += g.Text; input.CaretIndex = input.Text.Length; e.Handled = true;
            }
            else if (e.Key == Key.Enter && input.Text.Trim().Length > 0) { ModQuickCommit(input.Text); e.Handled = true; }
            else if (e.Key == Key.Escape) { input.Clear(); Keyboard.ClearFocus(); e.Handled = true; }
        };
        void Refocus() { if (modQuickFocus && input.IsVisible) { modQuickFocus = false; input.Focus(); input.CaretIndex = input.Text.Length; } }
        input.Loaded += (_, _) => Refocus();
        input.IsVisibleChanged += (_, _) => Refocus();

        var grid = new Grid();
        grid.Children.Add(input); grid.Children.Add(placeholder); grid.Children.Add(ghost);
        if (chip != null) grid.Children.Add(chip);
        return new Border { Child = grid, Background = UI.Brush("#14161A"), BorderBrush = UI.Brush("#30343B"), BorderThickness = new Thickness(.7), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 12) };
    }

    private void ModQuickCommit(string text)
    {
        var r = ModQuick.Parse(text, calendarDay, DateTime.Now);
        if (r.Title.Length == 0) { app.Notify("Add a title", "For example: 2:15 to 4pm Band Rehearsal at studio"); return; }
        bool added = false;
        MutateUtility(() =>
        {
            Action undo;
            if (r.IsTask)
            {
                if (!app.Productivity.AddTask(r.Title)) { app.Notify("Task limit reached", "Remove a task before adding another."); return; }
                var task = app.Productivity.Tasks[^1];
                if (r.Location.Length > 0 || r.HasDate)
                {
                    var detail = ModDetailFor(task.Id);
                    detail.Location = r.Location;
                    if (r.HasDate) detail.Due = r.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    ModSaveTaskDetails();
                }
                undo = () => app.Productivity.RemoveTask(task.Id);
            }
            else if (r.Repeat.Length > 0)
            {
                var series = ModCalendarExtras.AddSeries(r);
                undo = () => ModCalendarExtras.RemoveSeries(series.Id);
            }
            else
            {
                var item = app.Calendar.Add(r.Title, ModCalendarExtras.Local(r.StartTime), ModCalendarExtras.Local(r.EndTime), "");
                if (r.Location.Length > 0 || r.AllDay) ModCalendarExtras.SetExtra(item.Id, r.Location, r.AllDay, app.Calendar.Events.Select(e => e.Id));
                undo = () => { app.Calendar.Remove(item.Id); ModCalendarExtras.Forget(item.Id); };
            }
            ModCalendarExtras.Remember(r.IsTask ? "" : r.Title, r.Location);
            if (!r.IsTask) { calendarDay = r.Day; calendarMonth = new(r.Day.Year, r.Day.Month, 1); }
            var token = new object();
            modQuickChip = token; modQuickChipText = ModQuick.Describe(r, DateTime.Today); modQuickUndo = undo;
            ModLater(5000, () => { if (modQuickChip == token) { modQuickChip = null; modQuickUndo = null; if (toolsMode == "calendar" && !calendarEditing) RefreshTools(); } });
            modQuickDraft = ""; added = true;
        });
        if (added) modQuickFocus = true;
    }

    // ── full calendar (upstream view): quick-add, due marks and rows ──────────
    // Called from AppendAgendaTasks right after BuildCalendar filled toolsContent.
    private void ModEnhanceCalendar(int start)
    {
        if (calendarEditing || start + 1 >= toolsContent.Children.Count) return;
        ModCalendarExtras.Prune(app.Calendar.Events.Select(e => e.Id));
        if (app.Productivity.Tasks.Count > 0 && ModTaskDetails.Keys.Any(id => app.Productivity.Tasks.All(t => t.Id != id))) ModSaveTaskDetails();
        int after = start + 1;   // month grid (collapsed unless expanded)
        if (toolsContent.Children[start + 1] is Grid month && month.Visibility == Visibility.Visible) ModMarkMonth(month);
        if (after + 1 < toolsContent.Children.Count && toolsContent.Children[after + 1] is UniformGrid week) { ModMarkWeek(week); after++; }
        toolsContent.Children.Insert(after + 1, ModQuickAddBox());

        var due = ModDueOn(calendarDay).ToList();
        if (due.Count == 0) return;
        foreach (var empty in toolsContent.Children.OfType<TextBlock>().Skip(0).Where(t => t.Text == "No events for this day.")) empty.Margin = new Thickness(0, 0, 0, 10);
        foreach (var task in due) toolsContent.Children.Add(ModDueRow(task, 12));
    }

    private static DateTime? ModDayOf(Button button) =>
        DateTime.TryParseExact(System.Windows.Automation.AutomationProperties.GetName(button), "dddd, MMMM d, yyyy", CultureInfo.CurrentCulture, DateTimeStyles.None, out var day) ? day : null;

    private void ModMarkWeek(UniformGrid week)
    {
        week.Margin = new Thickness(week.Margin.Left, week.Margin.Top, week.Margin.Right, 10);
        foreach (var button in week.Children.OfType<Button>())
            if (ModDayOf(button) is DateTime day && button.Content is StackPanel content && content.Children.Count == 3 && ModDueOn(day).Any())
            {
                content.Children.RemoveAt(2);
                content.Children.Add(ModDayMarks(day));
            }
    }

    private void ModMarkMonth(Grid month)
    {
        foreach (var button in month.Children.OfType<Button>())
            if (ModDayOf(button) is DateTime day && button.Content is string number && ModDueOn(day).Any())
            {
                var cell = new Grid();
                cell.Children.Add(new TextBlock { Text = number, Foreground = button.Foreground, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                var ring = ModTaskRing(4); ring.HorizontalAlignment = HorizontalAlignment.Right; ring.VerticalAlignment = VerticalAlignment.Top; ring.Margin = new Thickness(0, 2, 3, 0);
                cell.Children.Add(ring);
                button.Content = cell; button.HorizontalContentAlignment = HorizontalAlignment.Stretch; button.VerticalContentAlignment = VerticalAlignment.Stretch;
            }
    }

    // ── compact calendar: mini month grid ─────────────────────────────────────
    private FrameworkElement ModMiniMonth()
    {
        var view = new StackPanel { Margin = new Thickness(0, 2, 0, 10) };
        var letters = new UniformGrid { Columns = 7, Margin = new Thickness(0, 0, 0, 2) };
        foreach (var name in new[] { "S", "M", "T", "W", "T", "F", "S" }) { var l = UI.Text(name, 9, UI.Muted); l.HorizontalAlignment = HorizontalAlignment.Center; letters.Children.Add(l); }
        view.Children.Add(letters);
        var grid = new UniformGrid { Columns = 7 };
        UI.Named(grid, "Calendar month");
        var first = calendarMonth;
        int offset = (int)first.DayOfWeek, count = DateTime.DaysInMonth(first.Year, first.Month);
        int cells = (int)Math.Ceiling((offset + count) / 7.0) * 7;
        for (int i = 0; i < cells; i++)
        {
            var day = first.AddDays(i - offset);
            bool inMonth = day.Month == first.Month, selected = day == calendarDay, today = day == DateTime.Today;
            var number = UI.Text(day.Day.ToString(), 10, selected ? Brushes.White : today ? UI.Brush(CalendarAccent) : inMonth ? Brushes.White : UI.Muted);
            if (!inMonth) number.Opacity = .45;
            if (today && !selected) number.FontWeight = FontWeights.SemiBold;
            number.HorizontalAlignment = HorizontalAlignment.Center; number.VerticalAlignment = VerticalAlignment.Center;
            var cell = new StackPanel();
            cell.Children.Add(new Border { Child = number, Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = selected ? UI.Brush("#343745") : Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Center });
            cell.Children.Add(ModDayMarks(day));
            var pick = day;
            var button = UI.Button(day.ToString("dddd, MMMM d, yyyy"), () => { calendarDay = pick; calendarMonth = new(pick.Year, pick.Month, 1); RefreshTools(); });
            button.Content = cell; button.Background = Brushes.Transparent; button.BorderThickness = new Thickness(0); button.Padding = new Thickness(0, 1, 0, 1); button.Margin = new Thickness(0); button.MinHeight = 0; button.ToolTip = day.ToString("D");
            grid.Children.Add(button);
        }
        view.Children.Add(grid);
        return view;
    }

    private Button ModMonthArrow(bool forward)
    {
        var arrow = UI.Button(forward ? "Next calendar month" : "Previous calendar month", () => { calendarMonth = calendarMonth.AddMonths(forward ? 1 : -1); RefreshTools(); });
        var icon = Icons.Create("chevron", 8, UI.Muted); icon.RenderTransformOrigin = new Point(.5, .5); icon.RenderTransform = new RotateTransform(forward ? -90 : 90);
        arrow.Content = icon; arrow.Width = 20; arrow.MinHeight = 24; arrow.Padding = new Thickness(0); arrow.Margin = new Thickness(0); arrow.Background = Brushes.Transparent; arrow.VerticalAlignment = VerticalAlignment.Center;
        return arrow;
    }
}
