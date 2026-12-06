// ─────────────────────────────────────────────────────────────────────────────
// MOD: the calendar column on "Calendar & tasks" condenses as the splitter is
// dragged left, losing functions and changing structure at each step:
//   full    ≥245px  upstream calendar (toolbar, week strip, agenda); "Today" hides <285
//   compact ≥165px  short month header + add, mini week strip, slim agenda rows
//   day     <165px  weekday, big date, month, next few events; below ~105px the
//                   weekday and month switch to short forms so it can shrink further
// Stages crossfade; a little hysteresis stops flicker on a boundary.
// ─────────────────────────────────────────────────────────────────────────────
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace NabyScape;

public sealed partial class OverlayWindow
{
    private static readonly double[] CalendarStageWidths = { 245, 165 };
    private const string CalendarAccent = "#99A6C3"; // NabyScape's calendar rail blue-grey

    private static int ModStageFor(double[] widths, double width)
    {
        int stage = 0;
        while (stage < widths.Length && width < widths[stage]) stage++;
        return stage;
    }

    private FrameworkElement CondensingCalendar(StackPanel full) =>
        ModStages(new FrameworkElement[] { full, CompactCalendar(), DayCalendar() }, CalendarStageWidths);

    // Hosts one view per width band (widest first) and crossfades between them as the
    // host is resized. widths[i] is the minimum width for views[i].
    internal Grid ModStages(FrameworkElement[] views, double[] widths)
    {
        var host = new Grid { ClipToBounds = false };
        foreach (var view in views) { view.Visibility = Visibility.Collapsed; if (view.VerticalAlignment == VerticalAlignment.Stretch && view.Tag as string != "stretch") view.VerticalAlignment = VerticalAlignment.Top; host.Children.Add(view); }
        int stage = -1;

        void Show(int next, bool animate)
        {
            if (next == stage) return;
            var old = stage >= 0 ? views[stage] : null;
            stage = next;
            var view = views[next];
            view.Visibility = Visibility.Visible; view.IsHitTestVisible = true;
            ModQueuePanelResize();
            if (!animate || old == null)
            {
                foreach (var other in views) if (other != view) other.Visibility = Visibility.Collapsed;
                view.Opacity = 1; return;
            }
            // Outgoing view fades quickly and stops taking clicks; incoming one rises in.
            old.IsHitTestVisible = false;
            Motion.Fade(old, 0, 110, 0, () => { if (views[stage] != old) { old.Visibility = Visibility.Collapsed; ModQueuePanelResize(); } old.Opacity = 1; old.IsHitTestVisible = true; });
            Motion.Enter(view, next > Array.IndexOf(views, old) ? 6 : -6, 40);
        }

        host.SizeChanged += (_, e) =>
        {
            double width = e.NewSize.Width;
            if (width <= 0) return;
            int wide = ModStageFor(widths, width + 6), narrow = ModStageFor(widths, width - 6);
            if (stage < 0) Show(ModStageFor(widths, width), false);
            else if (stage < wide || stage > narrow) Show(ModStageFor(widths, width), true);
        };
        return host;
    }

    // Stage views start collapsed (their width is unknown until layout), so the island
    // measures the page too short. Re-fit the panel once a stage has been chosen.
    private bool modResizeQueued;
    private void ModQueuePanelResize()
    {
        if (modResizeQueued) return;
        modResizeQueued = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            modResizeQueued = false;
            if (expanded && Settings.ToolNames.ContainsKey(activePage)) ResizeToolPanel();
        }));
    }

    private Button CalendarAddButton(double size)
    {
        var add = UI.Button("Add local event", () => { calendarEditing = true; RefreshTools(); });
        ModIconButton(add, "plus", "Add event");
        add.Width = add.MinHeight = add.Height = size; add.Margin = new Thickness(0);
        return add;
    }

    private void SelectCalendarDay(DateTime day)
    {
        calendarDay = day; calendarMonth = new(day.Year, day.Month, 1); RefreshTools();
    }

    // ── compact ────────────────────────────────────────────────────────────────
    private FrameworkElement CompactCalendar()
    {
        var view = new StackPanel();

        var header = new DockPanel { LastChildFill = true, MinHeight = 30, Margin = new Thickness(0, 0, 0, 6) };
        var add = CalendarAddButton(28); add.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(add, Dock.Right); header.Children.Add(add);
        bool monthOpen = calendarMonthExpanded;
        var shown = monthOpen ? calendarMonth : calendarDay;
        if (monthOpen)
        {
            var next = ModMonthArrow(true); next.Margin = new Thickness(0, 0, 4, 0);
            DockPanel.SetDock(next, Dock.Right); header.Children.Add(next);
            var previous = ModMonthArrow(false);
            DockPanel.SetDock(previous, Dock.Right); header.Children.Add(previous);
        }
        var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var month = UI.Heading(shown.ToString("MMM"), 17);
        var year = UI.Text(" " + shown.ToString("yyyy"), 11, UI.Muted);
        title.Inlines.Add(new System.Windows.Documents.Run(month.Text) { FontSize = 17, Foreground = month.Foreground });
        title.Inlines.Add(new System.Windows.Documents.Run(year.Text) { FontSize = 11, Foreground = UI.Muted });
        // Click the month to open (or close) the month grid.
        var toggle = UI.Button(monthOpen ? "Show week" : "Show month", () =>
        {
            calendarMonthExpanded = !calendarMonthExpanded;
            if (calendarMonthExpanded) calendarMonth = new(calendarDay.Year, calendarDay.Month, 1);
            RefreshTools();
        });
        toggle.Content = title; toggle.Background = Brushes.Transparent; toggle.BorderThickness = new Thickness(0); toggle.Padding = new Thickness(2, 0, 2, 0); toggle.Margin = new Thickness(-2, 0, 0, 0);
        toggle.MinHeight = 28; toggle.HorizontalAlignment = HorizontalAlignment.Left; toggle.HorizontalContentAlignment = HorizontalAlignment.Left; toggle.ToolTip = monthOpen ? "Back to week" : "Month view";
        header.Children.Add(toggle);
        view.Children.Add(header);

        var week = new UniformGrid { Columns = 7, Margin = new Thickness(0, 2, 0, 10), Visibility = monthOpen ? Visibility.Collapsed : Visibility.Visible };
        UI.Named(week, "Calendar week");
        foreach (var day in MinimalWidgets.Week(calendarDay))
        {
            var cell = new StackPanel();
            var letter = UI.Text(day.ToString("ddd")[..1], 9, UI.Muted); letter.HorizontalAlignment = HorizontalAlignment.Center; cell.Children.Add(letter);
            var number = UI.Text(day.Day.ToString(), 12); number.HorizontalAlignment = HorizontalAlignment.Center; number.VerticalAlignment = VerticalAlignment.Center;
            cell.Children.Add(new Border { Child = number, Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 4, 0, 3), Background = day == calendarDay ? UI.Brush("#343745") : Brushes.Transparent });
            cell.Children.Add(ModDayMarks(day));
            var button = UI.Button(day.ToString("dddd, MMMM d, yyyy"), () => SelectCalendarDay(day));
            button.Content = cell; button.Background = Brushes.Transparent; button.BorderThickness = new Thickness(0); button.Padding = new Thickness(0); button.Margin = new Thickness(0); button.MinHeight = 0; button.ToolTip = day.ToString("D");
            week.Children.Add(button);
        }
        view.Children.Add(week);
        if (monthOpen) view.Children.Add(ModMiniMonth());
        view.Children.Add(ModQuickAddBox());

        var events = DayEvents(calendarDay).ToArray();
        var due = ModDueOn(calendarDay).ToArray();
        if (events.Length == 0) { var none = UI.Text("No events", 11, UI.Muted); none.Margin = new Thickness(0, 0, 0, due.Length > 0 ? 8 : 0); view.Children.Add(none); }
        foreach (var item in events)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
            var rail = new Border { Width = 2, CornerRadius = new CornerRadius(1), Background = UI.Brush(ModEventColor(item)), Margin = new Thickness(0, 2, 8, 2) };
            DockPanel.SetDock(rail, Dock.Left); row.Children.Add(rail);
            var labels = new StackPanel();
            var name = UI.Text(item.Title, 11); ModFadeOverflow(name); labels.Children.Add(name);
            var time = UI.Text("", 9.5, UI.Muted); time.Margin = new Thickness(0, 2, 0, 0); ModFadeOverflow(time); labels.Children.Add(time);
            var entry = item; ModLiveText(time, () => ModJoin(ModEventTimes(entry), ModCountdown(entry)));
            string place = ModCalendarExtras.LocationOf(item);
            if (place.Length > 0) { var line = ModLocationLine(place, 9.5); line.Margin = new Thickness(0, 2, 0, 0); labels.Children.Add(line); }
            row.Children.Add(labels); row.ToolTip = item.Title;
            view.Children.Add(row);
        }
        foreach (var task in due) view.Children.Add(ModDueRow(task, 11));
        return view;
    }

    // ── day ────────────────────────────────────────────────────────────────────
    private FrameworkElement DayCalendar()
    {
        var view = new StackPanel();
        var header = new DockPanel { LastChildFill = true, MinHeight = 30 };
        var add = CalendarAddButton(26); add.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(add, Dock.Right); header.Children.Add(add);
        var weekday = UI.Text(calendarDay.ToString("dddd").ToUpperInvariant(), 10, UI.Brush(CalendarAccent));
        weekday.FontWeight = FontWeights.SemiBold; weekday.VerticalAlignment = VerticalAlignment.Center; weekday.TextTrimming = TextTrimming.CharacterEllipsis;
        header.Children.Add(weekday);
        view.Children.Add(header);

        var number = UI.Text(calendarDay.Day.ToString(), 40); number.FontWeight = FontWeights.Light; number.Margin = new Thickness(-1, -4, 0, -2);
        view.Children.Add(number);
        var month = UI.Text(calendarDay.ToString("MMMM yyyy"), 11, UI.Muted); month.TextTrimming = TextTrimming.CharacterEllipsis;
        view.Children.Add(month);
        if (calendarDay != DateTime.Today)
        {
            var today = UI.Button("Today", () => SelectCalendarDay(DateTime.Today));
            today.FontSize = 10; today.MinHeight = 24; today.Padding = new Thickness(8, 2, 8, 2); today.Margin = new Thickness(0, 6, 0, 0); today.HorizontalAlignment = HorizontalAlignment.Left; today.Background = Brushes.Transparent;
            view.Children.Add(today);
        }
        view.Children.Add(ModDivider(12, 10));

        var events = DayEvents(calendarDay).ToArray();
        if (events.Length == 0) view.Children.Add(UI.Text("No events", 11, UI.Muted));
        foreach (var item in events.Take(3))
        {
            var time = UI.Text("", 9.5, UI.Brush(ModEventColor(item))); var entry = item;
            ModLiveText(time, () => ModJoin(ModEventStart(entry), ModCountdown(entry))); ModFadeOverflow(time);
            var name = UI.Text(item.Title, 11); name.TextTrimming = TextTrimming.CharacterEllipsis; name.TextWrapping = TextWrapping.NoWrap; name.Margin = new Thickness(0, 1, 0, 8); name.ToolTip = item.Title;
            view.Children.Add(time); view.Children.Add(name);
        }
        if (events.Length > 3) view.Children.Add(UI.Text($"+{events.Length - 3} more", 10, UI.Muted));
        // Narrowest widths: short weekday and month so nothing is cut off.
        view.SizeChanged += (_, e) =>
        {
            bool tight = e.NewSize.Width < 105;
            weekday.Text = (tight ? calendarDay.ToString("ddd") : calendarDay.ToString("dddd")).ToUpperInvariant();
            month.Text = tight ? calendarDay.ToString("MMM yyyy") : calendarDay.ToString("MMMM yyyy");
        };
        return view;
    }
}
