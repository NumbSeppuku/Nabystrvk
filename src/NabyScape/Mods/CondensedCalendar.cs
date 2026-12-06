// ─────────────────────────────────────────────────────────────────────────────
// MOD: the calendar column on "Calendar & tasks" condenses as the splitter is
// dragged left, losing functions and changing structure at each step:
//   full    ≥245px  upstream calendar (toolbar, week strip, agenda); "Today" hides <285
//   compact ≥165px  short month header + add, mini week strip, slim agenda rows
//   day     ≥112px  weekday, big date, month, next few events
//   icon    <112px  calendar-icon tile: weekday, big date, event dots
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
    private static readonly double[] CalendarStageWidths = { 245, 165, 112 };
    private const string CalendarAccent = "#99A6C3"; // NabyScape's calendar rail blue-grey

    private static int CalendarStageFor(double width)
    {
        int stage = 0;
        while (stage < CalendarStageWidths.Length && width < CalendarStageWidths[stage]) stage++;
        return stage;
    }

    private FrameworkElement CondensingCalendar(StackPanel full)
    {
        var views = new FrameworkElement[] { full, CompactCalendar(), DayCalendar(), IconCalendar() };
        var host = new Grid { ClipToBounds = false };
        foreach (var view in views) { view.Visibility = Visibility.Collapsed; view.VerticalAlignment = VerticalAlignment.Top; host.Children.Add(view); }
        int stage = -1;

        void Show(int next, bool animate)
        {
            if (next == stage) return;
            var old = stage >= 0 ? views[stage] : null;
            stage = next;
            var view = views[next];
            view.Visibility = Visibility.Visible; view.IsHitTestVisible = true;
            if (!animate || old == null)
            {
                foreach (var other in views) if (other != view) other.Visibility = Visibility.Collapsed;
                view.Opacity = 1; return;
            }
            // Outgoing view fades quickly and stops taking clicks; incoming one rises in.
            old.IsHitTestVisible = false;
            Motion.Fade(old, 0, 110, 0, () => { if (views[stage] != old) { old.Visibility = Visibility.Collapsed; } old.Opacity = 1; old.IsHitTestVisible = true; });
            Motion.Enter(view, next > Array.IndexOf(views, old) ? 6 : -6, 40);
        }

        host.SizeChanged += (_, e) =>
        {
            double width = e.NewSize.Width;
            if (width <= 0) return;
            int wide = CalendarStageFor(width + 6), narrow = CalendarStageFor(width - 6);
            if (stage < 0) Show(CalendarStageFor(width), false);
            else if (stage < wide || stage > narrow) Show(CalendarStageFor(width), true);
        };
        return host;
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
        calendarDay = day; calendarMonth = new(day.Year, day.Month, 1); calendarMonthExpanded = false; RefreshTools();
    }

    // ── compact ────────────────────────────────────────────────────────────────
    private FrameworkElement CompactCalendar()
    {
        var view = new StackPanel();

        var header = new DockPanel { LastChildFill = true, MinHeight = 30, Margin = new Thickness(0, 0, 0, 6) };
        var add = CalendarAddButton(28); add.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(add, Dock.Right); header.Children.Add(add);
        var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var month = UI.Heading(calendarDay.ToString("MMM"), 17);
        var year = UI.Text(" " + calendarDay.ToString("yyyy"), 11, UI.Muted);
        title.Inlines.Add(new System.Windows.Documents.Run(month.Text) { FontSize = 17, Foreground = month.Foreground });
        title.Inlines.Add(new System.Windows.Documents.Run(year.Text) { FontSize = 11, Foreground = UI.Muted });
        header.Children.Add(title);
        view.Children.Add(header);

        var week = new UniformGrid { Columns = 7, Margin = new Thickness(0, 2, 0, 12) };
        UI.Named(week, "Calendar week");
        foreach (var day in MinimalWidgets.Week(calendarDay))
        {
            var cell = new StackPanel();
            var letter = UI.Text(day.ToString("ddd")[..1], 9, UI.Muted); letter.HorizontalAlignment = HorizontalAlignment.Center; cell.Children.Add(letter);
            var number = UI.Text(day.Day.ToString(), 12); number.HorizontalAlignment = HorizontalAlignment.Center; number.VerticalAlignment = VerticalAlignment.Center;
            cell.Children.Add(new Border { Child = number, Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 4, 0, 3), Background = day == calendarDay ? UI.Brush("#343745") : Brushes.Transparent });
            cell.Children.Add(new Border { Width = 3, Height = 3, CornerRadius = new CornerRadius(2), Background = UI.Brush(CalendarAccent), Opacity = DayEvents(day).Any() ? 1 : 0, HorizontalAlignment = HorizontalAlignment.Center });
            var button = UI.Button(day.ToString("dddd, MMMM d, yyyy"), () => SelectCalendarDay(day));
            button.Content = cell; button.Background = Brushes.Transparent; button.BorderThickness = new Thickness(0); button.Padding = new Thickness(0); button.Margin = new Thickness(0); button.MinHeight = 0; button.ToolTip = day.ToString("D");
            week.Children.Add(button);
        }
        view.Children.Add(week);

        var events = DayEvents(calendarDay).ToArray();
        if (events.Length == 0) view.Children.Add(UI.Text("No events", 11, UI.Muted));
        foreach (var item in events)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
            var rail = new Border { Width = 2, CornerRadius = new CornerRadius(1), Background = UI.Brush(CalendarAccent), Margin = new Thickness(0, 2, 8, 2) };
            DockPanel.SetDock(rail, Dock.Left); row.Children.Add(rail);
            var labels = new StackPanel();
            var name = UI.Text(item.Title, 11); name.TextTrimming = TextTrimming.CharacterEllipsis; name.TextWrapping = TextWrapping.NoWrap; labels.Children.Add(name);
            var time = UI.Text(item.Start.ToLocalTime().ToString("HH:mm") + " – " + item.End.ToLocalTime().ToString("HH:mm"), 9.5, UI.Muted); time.Margin = new Thickness(0, 2, 0, 0); labels.Children.Add(time);
            row.Children.Add(labels); row.ToolTip = item.Title;
            view.Children.Add(row);
        }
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
            var time = UI.Text(item.Start.ToLocalTime().ToString("HH:mm"), 9.5, UI.Brush(CalendarAccent));
            var name = UI.Text(item.Title, 11); name.TextTrimming = TextTrimming.CharacterEllipsis; name.TextWrapping = TextWrapping.NoWrap; name.Margin = new Thickness(0, 1, 0, 8); name.ToolTip = item.Title;
            view.Children.Add(time); view.Children.Add(name);
        }
        if (events.Length > 3) view.Children.Add(UI.Text($"+{events.Length - 3} more", 10, UI.Muted));
        return view;
    }

    // ── icon ───────────────────────────────────────────────────────────────────
    private FrameworkElement IconCalendar()
    {
        var events = DayEvents(calendarDay).ToArray();
        var tile = new Border
        {
            CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1), Padding = new Thickness(0, 9, 0, 10),
            HorizontalAlignment = HorizontalAlignment.Stretch, MaxWidth = 96, MinWidth = 72, Margin = new Thickness(0, 2, 0, 0),
            ToolTip = calendarDay.ToString("D") + (events.Length == 0 ? " · no events" : $" · {events.Length} event{(events.Length == 1 ? "" : "s")}")
        };
        tile.SetResourceReference(Border.BackgroundProperty, "ControlFill");
        tile.SetResourceReference(Border.BorderBrushProperty, "ControlBorder");
        var content = new StackPanel();
        var weekday = UI.Text(calendarDay.ToString("ddd").ToUpperInvariant(), 10, UI.Brush(CalendarAccent));
        weekday.FontWeight = FontWeights.SemiBold; weekday.HorizontalAlignment = HorizontalAlignment.Center;
        content.Children.Add(weekday);
        var number = UI.Text(calendarDay.Day.ToString(), 38); number.FontWeight = FontWeights.Light; number.HorizontalAlignment = HorizontalAlignment.Center; number.Margin = new Thickness(0, -3, 0, -1);
        content.Children.Add(number);
        var dots = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Height = 5 };
        for (int i = 0; i < Math.Min(3, events.Length); i++)
            dots.Children.Add(new Border { Width = 4, Height = 4, CornerRadius = new CornerRadius(2), Background = UI.Brush(CalendarAccent), Margin = new Thickness(2, 0, 2, 0) });
        content.Children.Add(dots);
        tile.Child = content;
        // Tapping the tile jumps back to today.
        var button = UI.Button("Calendar · " + calendarDay.ToString("D"), () => SelectCalendarDay(DateTime.Today));
        button.Content = tile; button.Background = Brushes.Transparent; button.BorderThickness = new Thickness(0); button.Padding = new Thickness(0); button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        return button;
    }
}
