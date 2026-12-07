// ─────────────────────────────────────────────────────────────────────────────
// MOD: hover previews (the panels that show while the pointer rests on the
// closed notch) for the modded pages. They summarise what is already there and
// keep only the one or two things people do most; everything else opens the page.
//   • Time ("focus"): clock, plus Focus / Timer / Stopwatch with play-pause.
//     Timer, Stopwatch and Clock previews fold into it, like the Time page.
//   • Calendar & tasks ("calendar"): next events (Google colours, countdown,
//     place) and open tasks with a checkbox and due day. Tasks fold into it.
//   • Notes & files ("notes"): the note's first lines (read-only) and the newest
//     staged files (click to open, drag out). Files fold into it.
//   • Phone ("phone"): connection status and "Show my phone".
// Two sizes like the upstream previews: a one-line glance on the first hover
// stage, the fuller card once the preview grows. Text never wraps (fade-out).
// Hooks: PeekCarousel.cs (deck ids, names, dots, view builder, refresh, open).
// ─────────────────────────────────────────────────────────────────────────────
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace NabyScape;

public sealed partial class OverlayWindow
{
    private sealed class ModPeekCard
    {
        public readonly Grid Host = new();
        public readonly Grid Compact = new() { VerticalAlignment = VerticalAlignment.Center };
        public readonly Grid Detail = new();
        public string Key = "";
        public Action? Live;
        public ModPeekCard() { Host.Children.Add(Compact); Host.Children.Add(Detail); }
    }
    private readonly Dictionary<string, ModPeekCard> modPeeks = new();

    // ── deck: fold previews the way the pages are folded ───────────────────────
    private static string[] ModHoverDeck(string[] ids)
    {
        var deck = new List<string>();
        foreach (var id in ids)
        {
            string mapped = id switch
            {
                "timer" or "stopwatch" or "clock" => "focus",
                "tasks" when AgendaMerged => "calendar",
                "files" when NotesShelfMerged => "notes",
                _ => id
            };
            if (!deck.Contains(mapped)) deck.Add(mapped);
        }
        deck.Add("phone");
        return deck.ToArray();
    }

    // Short names: the preview footer has room for one word.
    private static string? ModPeekName(string id) => id switch
    {
        "focus" => "Time",
        "calendar" => "Calendar",
        "notes" => "Notes",
        "phone" => "Phone",
        _ => null
    };

    private static bool ModOwnsPeek(string id) => id is "focus" or "calendar" or "notes" or "phone";

    private void ModAddPeekDots(Panel dots)
    {
        const string id = "phone";
        var dot = PlainPeekButton("Show " + PeekName(id) + " preview", () => SelectPeek(id));
        dot.Width = 14; dot.Height = 22;
        dot.Content = new Border { Width = 4, Height = 4, CornerRadius = new CornerRadius(2), Background = Brushes.White, Opacity = .3 };
        peekDots[id] = dot; dots.Children.Add(dot);
    }

    private FrameworkElement? ModBuildPeek(string id)
    {
        if (!ModOwnsPeek(id)) return null;
        var card = new ModPeekCard();
        modPeeks[id] = card;
        return new Border { Child = card.Host, Background = Brushes.Transparent };
    }

    // Phone has no widget of its own, so it opens through the Phone tab.
    private bool ModOpenPeek(string id)
    {
        if (id != "phone") return false;
        LeaveAssistantPanel();
        Reveal(true);
        if (app.Settings.CompactLayout) SelectPage("phone", false);
        ModPhoneShowSoon();
        return true;
    }

    private void ModPhoneShowSoon()
    {
        modPhoneWanted = true;
        if (ModPhone.Running) return;
        var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        wait.Tick += (_, _) =>
        {
            wait.Stop();
            if (ModPhone.Running || !expanded || activePage != "phone") return;
            if (ModPhoneBounds() is Rect r) ModPhone.Start(r);
        };
        wait.Start();
    }

    // Called after upstream refreshes the deck and whenever the preview changes size.
    private void ModUpdatePeek()
    {
        if (!peekInitialized) return;
        foreach (var card in modPeeks.Values)
        {
            card.Compact.Visibility = peekDetailed ? Visibility.Collapsed : Visibility.Visible;
            card.Detail.Visibility = peekDetailed ? Visibility.Visible : Visibility.Collapsed;
        }
        if (peekId == "phone")
            foreach (FrameworkElement child in peekFooter.Children) if (child.Tag as string == "detach") child.Visibility = Visibility.Collapsed;
        if (!modPeeks.TryGetValue(peekId, out var shown)) return;
        string key = peekId switch
        {
            "focus" => "time",
            "calendar" => ModAgendaKey(),
            "notes" => ModNotesKey(),
            "phone" => ModPhoneKey(),
            _ => ""
        };
        if (key != shown.Key)
        {
            shown.Key = key; shown.Live = null;
            shown.Compact.Children.Clear(); shown.Compact.ColumnDefinitions.Clear(); shown.Compact.RowDefinitions.Clear();
            shown.Detail.Children.Clear(); shown.Detail.ColumnDefinitions.Clear(); shown.Detail.RowDefinitions.Clear();
            switch (peekId)
            {
                case "focus": ModBuildTimePeek(shown); break;
                case "calendar": ModBuildAgendaPeek(shown); break;
                case "notes": ModBuildNotesPeek(shown); break;
                case "phone": ModBuildPhonePeek(shown); break;
            }
        }
        shown.Live?.Invoke();
    }

    // ── shared bits ────────────────────────────────────────────────────────────
    private static TextBlock ModLine(string text, double size, Brush? brush = null)
    {
        var line = UI.Text(text, size, brush);
        line.TextWrapping = TextWrapping.NoWrap; line.VerticalAlignment = VerticalAlignment.Center;
        ModFadeOverflow(line);
        return line;
    }

    private static TextBlock ModTabular(string text, double size, Brush? brush = null)
    {
        var t = UI.Text(text, size, brush);
        System.Windows.Documents.Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
        t.VerticalAlignment = VerticalAlignment.Center;
        return t;
    }

    private static void ModColumns(Grid grid, params GridLength[] widths)
    {
        foreach (var w in widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
    }

    private static UIElement ModAt(UIElement element, int column, int row = 0)
    {
        Grid.SetColumn(element, column); Grid.SetRow(element, row);
        return element;
    }

    private static readonly GridLength Star = new(1, GridUnitType.Star), Auto = GridLength.Auto;

    // ── Time ───────────────────────────────────────────────────────────────────
    private string ModClockText(DateTime now) => now.ToString(app.Settings.Clock24Hour ? "HH:mm" : "h:mm");

    private (string name, string value, bool running, bool active, double progress) ModClockState(string id, DateTimeOffset now)
    {
        if (id == "stopwatch")
        {
            var w = app.Session.Stopwatch;
            return ("Stopwatch", w.Display, w.Running, w.Running || w.Elapsed > 0, -1);
        }
        var c = PeekClock(id);
        double remaining = c.Remaining(now);
        string name = id == "focus" ? (c.Phase == "break" ? "Break" : "Focus") : "Timer";
        string value = remaining > 0 ? c.Display(now) : Countdown.FormatSeconds((id == "timer" ? 5 : app.Settings.FocusMinutes) * 60);
        return (name, value, c.Running, remaining > 0, remaining > 0 ? c.Progress(now) : 0);
    }

    private void ModToggleClock(string id)
    {
        if (id == "stopwatch") { app.Session.Stopwatch.Toggle(); app.SaveSession(); }
        else TogglePeekClock(id);
        ModUpdatePeek();
    }

    private void ModBuildTimePeek(ModPeekCard card)
    {
        string[] clocks = { "focus", "timer", "stopwatch" };

        // glance: big clock, then whatever is running
        ModColumns(card.Compact, Star, Auto);
        var glanceClock = ModTabular("", 28); glanceClock.FontWeight = FontWeights.Medium;
        card.Compact.Children.Add(glanceClock);
        var glanceName = UI.Text("", 11, UI.Muted); glanceName.VerticalAlignment = VerticalAlignment.Center; glanceName.Margin = new Thickness(0, 0, 8, 0);
        var glanceValue = ModTabular("", 17);
        string glanceId = "focus";
        var glanceToggle = PeekIcon("play", "Start or pause from preview", () => ModToggleClock(glanceId));
        var glance = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        glance.Children.Add(glanceName); glance.Children.Add(glanceValue); glance.Children.Add(glanceToggle);
        glanceToggle.Margin = new Thickness(6, 0, 0, 0);
        card.Compact.Children.Add(ModAt(glance, 1));

        // full: date + clock on the left, the three clocks on the right
        ModColumns(card.Detail, new GridLength(.42, GridUnitType.Star), new GridLength(18), new GridLength(.58, GridUnitType.Star));
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var date = ModLine("", 11, UI.Muted);
        var clock = ModTabular("", 38); clock.FontWeight = FontWeights.Medium; clock.Margin = new Thickness(0, 2, 0, 0);
        left.Children.Add(date); left.Children.Add(clock);
        card.Detail.Children.Add(left);
        var rows = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var parts = new List<(string id, TextBlock name, TextBlock value, Button toggle, Border bar, Border fill)>();
        foreach (var id in clocks)
        {
            var row = new Grid { Height = 32 };
            ModColumns(row, new GridLength(30), Star, Auto);
            string clockId = id;
            var toggle = PeekIcon("play", "Start or pause " + id + " from preview", () => ModToggleClock(clockId));
            row.Children.Add(toggle);
            var name = ModLine("", 12);
            row.Children.Add(ModAt(name, 1));
            var value = ModTabular("", 14);
            row.Children.Add(ModAt(value, 2));
            var bar = new Border { Height = 2, CornerRadius = new CornerRadius(1), Background = TileTrack, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 2) };
            var fill = new Border { Height = 2, CornerRadius = new CornerRadius(1), Background = UI.Brush("#DCDAD5"), HorizontalAlignment = HorizontalAlignment.Left };
            bar.Child = fill;
            Grid.SetColumn(bar, 1); Grid.SetColumnSpan(bar, 2); row.Children.Add(bar);
            rows.Children.Add(row);
            parts.Add((id, name, value, toggle, bar, fill));
        }
        card.Detail.Children.Add(ModAt(rows, 2));

        card.Live = () =>
        {
            var now = DateTimeOffset.UtcNow; var local = DateTime.Now;
            glanceClock.Text = clock.Text = ModClockText(local);
            date.Text = local.ToString("dddd · MMM d");
            // glance shows the running clock, else a paused one, else the focus default
            var states = clocks.Select(id => (id, s: ModClockState(id, now))).ToList();
            var pick = states.FirstOrDefault(p => p.s.running);
            if (pick.id == null) pick = states.FirstOrDefault(p => p.s.active);
            bool any = pick.id != null;
            if (!any) pick = states[0];
            glanceId = pick.id!;
            glanceName.Text = any ? pick.s.name + (pick.s.running ? "" : " · paused") : "Focus";
            glanceValue.Text = pick.s.value;
            glanceValue.Foreground = any ? Brushes.White : UI.Muted;
            Motion.Icon(glanceToggle, pick.s.running ? "pause" : "play", 14);
            foreach (var p in parts)
            {
                var s = ModClockState(p.id, now);
                p.name.Text = s.name + (s.active && !s.running ? " · paused" : "");
                p.value.Text = s.value;
                p.value.Foreground = s.active ? Brushes.White : UI.Muted;
                Motion.Icon(p.toggle, s.running ? "pause" : "play", 14);
                p.bar.Visibility = s.progress >= 0 && s.active ? Visibility.Visible : Visibility.Hidden;
                p.fill.Width = Math.Max(0, p.bar.ActualWidth * Math.Max(0, s.progress));
            }
        };
    }

    // ── Calendar & tasks ───────────────────────────────────────────────────────
    private List<CalendarEvent> ModUpcoming(int count)
    {
        var now = DateTimeOffset.Now;
        var seen = new HashSet<string>();
        var list = new List<CalendarEvent>();
        for (int d = 0; d < 14 && list.Count < count; d++)
        {
            foreach (var e in DayEvents(DateTime.Today.AddDays(d)))
            {
                if (e.End <= now || !seen.Add(e.Id + e.Start.Ticks)) continue;
                // all-day events only count on their own day
                if (ModIsAllDay(e) && e.Start.LocalDateTime.Date < DateTime.Today.AddDays(d)) continue;
                list.Add(e);
                if (list.Count >= count) break;
            }
        }
        return list;
    }

    private List<TaskItem> ModOpenTasks() =>
        app.Productivity.Tasks.Where(t => !t.Done)
            .OrderBy(t => ModDetailOf(t.Id)?.DueDate ?? DateTime.MaxValue)
            .ToList();

    private string ModAgendaKey()
    {
        var events = ModUpcoming(3);
        string tasks = AgendaMerged ? string.Join("|", app.Productivity.Tasks.Select(t => t.Id + t.Text + t.Done + ModDetailOf(t.Id)?.Due)) : "";
        return string.Join("|", events.Select(e => e.Id + e.Start.Ticks + e.Title + ModCalendarExtras.LocationOf(e))) + "#" + tasks + "#" + DateTime.Today.Ticks;
    }

    private static string ModWhen(CalendarEvent e)
    {
        var day = e.Start.LocalDateTime.Date;
        string time = ModIsAllDay(e) ? "All day" : e.Start.ToLocalTime().ToString("HH:mm");
        if (day <= DateTime.Today) return time;
        string dayText = day == DateTime.Today.AddDays(1) ? "Tmrw" : day.ToString("ddd");
        return ModIsAllDay(e) ? dayText : dayText + " " + time;
    }

    private static string ModDueText(DateTime due)
    {
        var today = DateTime.Today;
        return due < today ? "Overdue" : due == today ? "Today" : due == today.AddDays(1) ? "Tomorrow" : due < today.AddDays(7) ? due.ToString("ddd") : due.ToString("MMM d");
    }

    private void ModBuildAgendaPeek(ModPeekCard card)
    {
        var events = ModUpcoming(3);
        var open = AgendaMerged ? ModOpenTasks() : new List<TaskItem>();
        var next = events.FirstOrDefault();

        // glance: the next event, and how many tasks are open
        ModColumns(card.Compact, new GridLength(3), new GridLength(12), Star, Auto);
        var rail = new Border { Width = 3, Height = 38, CornerRadius = new CornerRadius(1.5), Background = UI.Brush(next != null ? ModEventColor(next) : CalendarAccent), VerticalAlignment = VerticalAlignment.Center };
        card.Compact.Children.Add(rail);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(ModLine(next?.Title ?? "Nothing coming up", 15));
        var sub = ModLine("", 11, UI.Muted); text.Children.Add(sub);
        card.Compact.Children.Add(ModAt(text, 2));
        if (AgendaMerged && open.Count > 0)
        {
            var count = UI.Text(open.Count == 1 ? "1 task" : open.Count + " tasks", 11, UI.Muted);
            count.VerticalAlignment = VerticalAlignment.Center; count.Margin = new Thickness(12, 0, 0, 0);
            card.Compact.Children.Add(ModAt(count, 3));
        }

        // full: up next on the left, open tasks on the right
        bool tasks = AgendaMerged;
        ModColumns(card.Detail, new GridLength(tasks ? .56 : 1, GridUnitType.Star), new GridLength(tasks ? 18 : 0), new GridLength(tasks ? .44 : 0, GridUnitType.Star));
        var left = new StackPanel();
        left.Children.Add(ModLine("Up next · " + DateTime.Now.ToString("ddd, MMM d"), 11, UI.Muted));
        var countdowns = new List<(TextBlock label, CalendarEvent item)>();
        if (events.Count == 0)
        {
            var none = ModLine("Nothing in the next two weeks", 12, UI.Muted); none.Margin = new Thickness(0, 8, 0, 0);
            left.Children.Add(none);
        }
        foreach (var e in events)
        {
            var row = new Grid { Height = 24, Margin = new Thickness(0, e == next ? 5 : 0, 0, 0) };
            ModColumns(row, new GridLength(10), new GridLength(64), Star, Auto);
            row.Children.Add(new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = UI.Brush(ModEventColor(e)), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(ModAt(ModLine(ModWhen(e), 11, UI.Muted), 1));
            row.Children.Add(ModAt(ModLine(e.Title, 12.5), 2));
            var soon = UI.Text("", 10, UI.Muted); soon.VerticalAlignment = VerticalAlignment.Center; soon.Margin = new Thickness(8, 0, 0, 0);
            row.Children.Add(ModAt(soon, 3));
            countdowns.Add((soon, e));
            left.Children.Add(row);
            string place = ModCalendarExtras.LocationOf(e).Trim();
            if (e == next && place.Length > 0)
            {
                var line = ModLocationLine(place, 10); line.Margin = new Thickness(74, -3, 0, 2);
                left.Children.Add(line);
            }
        }
        card.Detail.Children.Add(left);

        if (tasks)
        {
            var right = new StackPanel();
            right.Children.Add(ModLine(open.Count == 0 ? "Tasks · all done" : $"Tasks · {open.Count} open", 11, UI.Muted));
            var p = app.Productivity;
            foreach (var task in open.Take(3))
            {
                var row = new Grid { Height = 26, Margin = new Thickness(0, right.Children.Count == 1 ? 5 : 0, 0, 0) };
                ModColumns(row, Star, Auto);
                var label = ModLine(task.Text, 12.5);
                var item = task;
                var toggle = new CheckBox { Content = label, IsChecked = false, Style = (Style)FindResource("TaskToggle"), Height = 26, Margin = new Thickness(0), VerticalContentAlignment = VerticalAlignment.Center };
                UI.Named(toggle, "Complete " + task.Text + " from preview");
                toggle.Click += (_, _) => { item.Done = toggle.IsChecked == true; label.TextDecorations = item.Done ? TextDecorations.Strikethrough : null; p.Save(); };
                row.Children.Add(toggle);
                if (ModDetailOf(task.Id)?.DueDate is DateTime due)
                {
                    string dueText = ModDueText(due);
                    var badge = UI.Text(dueText, 10, dueText == "Overdue" ? UI.Brush("#E58A8A") : dueText == "Today" ? Brushes.White : UI.Muted);
                    badge.VerticalAlignment = VerticalAlignment.Center; badge.Margin = new Thickness(8, 0, 0, 0);
                    row.Children.Add(ModAt(badge, 1));
                }
                right.Children.Add(row);
            }
            if (open.Count > 3) right.Children.Add(ModLine($"+{open.Count - 3} more", 10.5, UI.Muted));
            if (open.Count == 0) { var done = ModLine("Nothing left to do", 12, UI.Muted); done.Margin = new Thickness(0, 8, 0, 0); right.Children.Add(done); }
            card.Detail.Children.Add(ModAt(right, 2));
        }

        card.Live = () =>
        {
            if (next != null)
            {
                string soon = ModCountdown(next);
                string place = ModCalendarExtras.LocationOf(next).Trim();
                sub.Text = string.Join(" · ", new[] { ModWhen(next), soon, place }.Where(s => s.Length > 0));
            }
            else sub.Text = DateTime.Now.ToString("dddd, MMM d");
            foreach (var (label, item) in countdowns) label.Text = ModCountdown(item);
        };
    }

    // ── Notes & files ──────────────────────────────────────────────────────────
    private string[] ModNoteLines() =>
        (app.Productivity.Note ?? "").Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();

    private string ModNotesKey() =>
        string.Join("\n", ModNoteLines().Take(4)) + "#" + (NotesShelfMerged ? string.Join("|", app.Productivity.Shelf.Select(f => f.Path)) : "");

    private void ModBuildNotesPeek(ModPeekCard card)
    {
        var lines = ModNoteLines();
        var files = NotesShelfMerged ? app.Productivity.Shelf.Where(f => f.Exists).Reverse().ToList() : new List<ShelfItem>();

        // glance: first line of the note, and how many files are staged
        ModColumns(card.Compact, Star, Auto);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(ModLine("Note", 10.5, UI.Muted));
        text.Children.Add(ModLine(lines.FirstOrDefault() ?? "Empty · click to write", 15, lines.Length > 0 ? Brushes.White : UI.Muted));
        card.Compact.Children.Add(text);
        if (files.Count > 0)
        {
            var count = UI.Text(files.Count == 1 ? "1 file" : files.Count + " files", 11, UI.Muted);
            count.VerticalAlignment = VerticalAlignment.Center; count.Margin = new Thickness(12, 0, 0, 0);
            card.Compact.Children.Add(ModAt(count, 1));
        }

        // full: the note's first lines, the newest files beside them
        bool shelf = NotesShelfMerged;
        ModColumns(card.Detail, new GridLength(shelf ? .56 : 1, GridUnitType.Star), new GridLength(shelf ? 18 : 0), new GridLength(shelf ? .44 : 0, GridUnitType.Star));
        var left = new StackPanel();
        left.Children.Add(ModLine("Note", 11, UI.Muted));
        if (lines.Length == 0) { var empty = ModLine("Empty · click to write", 12.5, UI.Muted); empty.Margin = new Thickness(0, 8, 0, 0); left.Children.Add(empty); }
        for (int i = 0; i < Math.Min(4, lines.Length); i++)
        {
            var line = ModLine(lines[i], i == 0 ? 14 : 12.5, i == 0 ? Brushes.White : UI.Brush("#C9CBD1"));
            line.Margin = new Thickness(0, i == 0 ? 6 : 3, 0, 0);
            left.Children.Add(line);
        }
        if (lines.Length > 4) left.Children.Add(ModLine($"+{lines.Length - 4} more lines", 10.5, UI.Muted));
        card.Detail.Children.Add(left);

        if (shelf)
        {
            var right = new StackPanel();
            right.Children.Add(ModLine(files.Count == 0 ? "Files" : $"Files · {files.Count}", 11, UI.Muted));
            if (files.Count == 0) { var none = ModLine("Drop files onto the notch", 12, UI.Muted); none.Margin = new Thickness(0, 8, 0, 0); right.Children.Add(none); }
            foreach (var file in files.Take(3)) right.Children.Add(ModShelfRow(file, right.Children.Count == 1));
            if (files.Count > 3) right.Children.Add(ModLine($"+{files.Count - 3} more", 10.5, UI.Muted));
            card.Detail.Children.Add(ModAt(right, 2));
        }
    }

    // A staged file: click to open, drag out to drop it somewhere.
    private Button ModShelfRow(ShelfItem file, bool first)
    {
        string path = file.Path;
        var button = PlainPeekButton("Open or drag " + file.Name, () =>
        {
            try { ShortcutService.Open(new() { Target = path }); }
            catch (Exception ex) { app.Notify("Could not open file", ex.Message); }
        });
        var row = new DockPanel { LastChildFill = true };
        var art = new Image { Width = 18, Height = 18, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 8, 0) };
        _ = LoadShelfThumbnail(path, art);
        row.Children.Add(art);
        row.Children.Add(ModLine(file.Name, 12.5));
        button.Content = row; button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Padding = new Thickness(2, 0, 2, 0); button.Height = 26; button.Margin = new Thickness(-2, first ? 4 : 0, 0, 0);
        button.ToolTip = file.Name + " · click to open, drag to move it out";
        Point start = default;
        button.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(button);
        button.PreviewMouseMove += (_, e) =>
        {
            var delta = e.GetPosition(button) - start;
            if (e.LeftButton == MouseButtonState.Pressed && (System.IO.File.Exists(path) || System.IO.Directory.Exists(path))
                && (Math.Abs(delta.X) > SystemParameters.MinimumHorizontalDragDistance || Math.Abs(delta.Y) > SystemParameters.MinimumVerticalDragDistance))
                DragDrop.DoDragDrop(button, new DataObject(DataFormats.FileDrop, new[] { path }), DragDropEffects.Copy | DragDropEffects.Link);
        };
        return button;
    }

    // ── Phone ──────────────────────────────────────────────────────────────────
    private static string ModPhoneKey() =>
        $"{ModPhone.Running}|{ModPhone.Finding}|{ModPhone.Reconnecting}|{ModPhone.Shown}|{ModPhone.Device}|{ModPhone.WiFi}|{ModPhone.Mac}|{ModPhone.Problem}";

    private static FrameworkElement ModPhoneGlyph(double height)
    {
        var body = new Border { Width = height * .56, Height = height, CornerRadius = new CornerRadius(height * .14), BorderBrush = UI.Brush("#C9CBD1"), BorderThickness = new Thickness(1.4), VerticalAlignment = VerticalAlignment.Center };
        body.Child = new Border { Width = height * .18, Height = 1.6, CornerRadius = new CornerRadius(1), Background = UI.Brush("#C9CBD1"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, height * .08) };
        return body;
    }

    private void ModBuildPhonePeek(ModPeekCard card)
    {
        bool running = ModPhone.Running;
        string status = ModPhone.Reconnecting && !running ? "Reconnecting…"
            : ModPhone.Finding ? "Looking for your phone…"
            : running ? (ModPhone.Device.Length > 0 ? "Connected · " + ModPhone.Device : "Connecting…")
            : ModPhone.Problem.Length > 0 ? ModPhone.Problem
            : "Not connected";
        string link = ModPhone.WiFi ? (ModPhone.Mac.Length > 0 ? "Wi-Fi · linked by MAC" : "Wi-Fi") : "USB";

        Button Show(string label)
        {
            var b = PlainPeekButton(running ? "Show phone from preview" : "Show my phone from preview", () => ModOpenPeek("phone"));
            b.Content = label; b.FontSize = 12; b.Padding = new Thickness(10, 3, 10, 3);
            return b;
        }

        // glance
        ModColumns(card.Compact, new GridLength(30), Star, Auto);
        card.Compact.Children.Add(ModPhoneGlyph(26));
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(ModLine("Phone", 15));
        text.Children.Add(ModLine(status, 11, UI.Muted));
        card.Compact.Children.Add(ModAt(text, 1));
        card.Compact.Children.Add(ModAt(Show(running ? "Show" : "Connect"), 2));

        // full
        ModColumns(card.Detail, new GridLength(46), Star);
        var glyph = ModPhoneGlyph(44); glyph.VerticalAlignment = VerticalAlignment.Top; glyph.HorizontalAlignment = HorizontalAlignment.Left; glyph.Margin = new Thickness(2, 6, 0, 0);
        card.Detail.Children.Add(glyph);
        var info = new StackPanel();
        info.Children.Add(ModLine("Phone", 11, UI.Muted));
        info.Children.Add(ModLine(running && ModPhone.Device.Length > 0 ? ModPhone.Device : status, 16));
        var sub = ModLine(running ? link + (ModPhone.Shown ? " · on screen" : "") : link + " · opens under the notch", 11, UI.Muted);
        sub.Margin = new Thickness(0, 2, 0, 10);
        info.Children.Add(sub);
        var show = Show(running ? "Show phone" : "Show my phone"); show.HorizontalAlignment = HorizontalAlignment.Left;
        info.Children.Add(show);
        card.Detail.Children.Add(ModAt(info, 1));
    }
}
