// ─────────────────────────────────────────────────────────────────────────────
// MOD: merged island pages.
//   • "Time" (page id "focus"): clock + stopwatch header, then Timer / Focus.
//     Clock and Stopwatch no longer get pages of their own.
//   • "Calendar & tasks" (page id "calendar"): calendar week + agenda, then tasks,
//     when both tools are on. With only one of them on, it behaves as before.
//   • "Notes & files" (page id "notes"): quick note, then a compact file shelf,
//     when both tools are on.
// Upstream hooks are one-liners marked "MOD:" in CompactOverlay.cs,
// UtilityOverlay.cs and SystemMonitorOverlay.cs.
// ─────────────────────────────────────────────────────────────────────────────
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace NabyScape;

public sealed partial class OverlayWindow
{
    private static Settings? ModSettings => (Application.Current as App)?.Settings;
    private static bool AgendaMerged => ModSettings is Settings s && s.ToolEnabled("calendar") && s.ToolEnabled("tasks");
    private static bool NotesShelfMerged => ModSettings is Settings s && s.ToolEnabled("notes") && s.ToolEnabled("files");

    // Tool widgets normally get a page each; Tasks joins Calendar when both are on.
    private static string ModToolPage(string widget) => widget == "tasks" && AgendaMerged ? "calendar" : widget == "files" && NotesShelfMerged ? "notes" : widget;
    private static string? ModPageName(string page) => page switch
    {
        "focus" => "Time",
        "calendar" when AgendaMerged => "Calendar & tasks",
        "notes" when NotesShelfMerged => "Notes & files",
        _ => null
    };

    private static Border ModDivider(double top = 12, double bottom = 12)
    {
        var line = new Border { Height = 1, Margin = new Thickness(0, top, 0, bottom), Opacity = .8 };
        line.SetResourceReference(Border.BackgroundProperty, "SeparatorFill");
        return line;
    }

    // ── Time page ──────────────────────────────────────────────────────────────
    private FrameworkElement BuildTimePage()
    {
        var page = new StackPanel();

        // Header: clock + date on the left, compact stopwatch on the right.
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (clock.Parent is Panel oldClock) oldClock.Children.Remove(clock);
        if (date.Parent is Panel oldDate) oldDate.Children.Remove(date);
        clock.FontSize = 26; clock.FontWeight = FontWeights.Medium; clock.Margin = new Thickness(0); clock.TextWrapping = TextWrapping.NoWrap;
        Typography.SetNumeralAlignment(clock, FontNumeralAlignment.Tabular);
        date.Margin = new Thickness(0, 2, 0, 0);
        var now = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        now.Children.Add(clock); now.Children.Add(date);
        header.Children.Add(now);
        if (WidgetOn("stopwatch"))
        {
            var watch = BuildCompactStopwatch();
            Grid.SetColumn(watch, 1);
            header.Children.Add(watch);
        }
        page.Children.Add(header);

        // Timer and Focus, side by side (stacked on narrow panels), tightened to fit.
        var countdowns = PanelWidgets.Where(w => w.Id is "timer" or "focus").ToList();
        if (countdowns.Count == 0) return page;
        page.Children.Add(ModDivider(14, 12));
        var row = new Grid();
        foreach (var widget in countdowns)
        {
            var view = new CountdownView(app, widget.Id == "focus");
            TightenCountdown(view);
            row.Children.Add(new Border { Child = view });
        }
        void Arrange()
        {
            bool stacked = bodyWidth < 310; int index = 0;
            row.RowDefinitions.Clear(); row.ColumnDefinitions.Clear();
            foreach (Border module in row.Children)
            {
                if (stacked) row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); else row.ColumnDefinitions.Add(new ColumnDefinition());
                Grid.SetRow(module, stacked ? index : 0); Grid.SetColumn(module, stacked ? 0 : index);
                module.Margin = stacked ? new Thickness(0, index == 0 ? 0 : 14, 0, 0) : new Thickness(index == 0 ? 0 : 10, 0, index == 0 ? 10 : 0, 0);
                index++;
            }
        }
        Arrange();
        bodyReflow.Add(Arrange);
        page.Children.Add(row);
        return page;
    }

    // CountdownView is sized for a page of its own; trim its vertical rhythm so the
    // clock header and both countdowns fit in one panel without scrolling.
    private static void TightenCountdown(CountdownView view)
    {
        var parts = view.Children.OfType<FrameworkElement>().ToList();
        if (parts.Count < 5) return;
        parts[0].Margin = new Thickness(0, 0, 0, 4);                         // title + status
        parts[1].Margin = new Thickness(0, 0, 0, 8);                         // ring
        foreach (var ring in parts[1] is Panel instrument ? instrument.Children.OfType<ProgressRing>() : Enumerable.Empty<ProgressRing>())
        { ring.MinHeight = 0; ring.Height = 96; }
        parts[2].Margin = new Thickness(0, 0, 0, 10);                        // start / reset
        parts[4].MinHeight = 0; parts[4].Margin = new Thickness(0, 4, 0, 0); // hint
    }

    private FrameworkElement BuildCompactStopwatch()
    {
        var watch = app.Session.Stopwatch;
        var box = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        var label = UI.Caption("Stopwatch", 10, UI.Muted); label.HorizontalAlignment = HorizontalAlignment.Right; label.Margin = new Thickness(0, 0, 0, 3);
        box.Children.Add(label);
        var digits = UI.Text("00:00", 18); digits.FontWeight = FontWeights.Medium; digits.TextWrapping = TextWrapping.NoWrap; digits.VerticalAlignment = VerticalAlignment.Center;
        Typography.SetNumeralAlignment(digits, FontNumeralAlignment.Tabular);
        var toggle = Icons.Button("play", "Start, pause or resume stopwatch", () => { watch.Toggle(); app.SaveSession(); }, false, 30);
        var reset = Icons.Button("reset", "Reset stopwatch", () => { watch.Reset(); app.SaveSession(); }, false, 30);
        reset.Background = Brushes.Transparent; reset.Content = Icons.Create("reset", 14, UI.Muted);
        toggle.Margin = new Thickness(10, 0, 2, 0);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        row.Children.Add(digits); row.Children.Add(toggle); row.Children.Add(reset);
        box.Children.Add(row);
        bool? shownRunning = null;
        void Refresh()
        {
            digits.Text = watch.Display;
            if (shownRunning != watch.Running) { shownRunning = watch.Running; toggle.Content = Icons.Create(watch.Running ? "pause" : "play", 14, Brushes.White); }
            reset.IsEnabled = watch.Running || watch.Elapsed > 0;
        }
        box.IsVisibleChanged += (_, _) => { app.Updated -= Refresh; if (box.IsVisible) { app.Updated += Refresh; Refresh(); } };
        Refresh();
        return box;
    }

    // ── Notes & files ──────────────────────────────────────────────────────────
    private void AppendNotesShelf()
    {
        if (toolsMode != "notes" || !NotesShelfMerged || !ToolOn("files")) return;
        // Tighten the note: same heading size as the other merged pages, shorter editor.
        foreach (var text in toolsContent.Children.OfType<TextBlock>().Where(UI.IsHeading)) { text.FontSize = 17; text.Margin = new Thickness(0, 0, 0, 8); }
        if (mainNoteEditor != null) mainNoteEditor.Height = 84;
        foreach (var write in toolsContent.Children.OfType<StackPanel>())
            foreach (var meta in write.Children.OfType<TextBlock>()) meta.Visibility = Visibility.Collapsed; // "Saved on this device"
        toolsContent.Children.Add(ModDivider(14, 12));
        int first = toolsContent.Children.Count;
        BuildFileShelf();
        var added = toolsContent.Children.Cast<UIElement>().Skip(first).ToList();
        foreach (var header in added.OfType<FrameworkElement>().Take(1))
            foreach (var text in FindChildren<TextBlock>(header).Where(UI.IsHeading)) text.FontSize = 17;
        foreach (var viewport in added.OfType<ScrollViewer>())
        {
            viewport.MaxHeight = Math.Clamp((app.Settings.PanelMaxHeight - 290) / app.Settings.PanelScale, 96, 220);
            viewport.Margin = new Thickness(0, 8, 0, 0);
            if (viewport.Content is TileFlow gallery)
            {
                gallery.MinimumTileWidth = 92; gallery.Gap = 10;
                foreach (var tile in gallery.Children.OfType<Border>())
                    if (tile.Child is StackPanel content && content.Children.Count > 0 && content.Children[0] is Border frame && frame.Child is Grid preview)
                    {
                        preview.Height = 70; frame.Margin = new Thickness(0, 0, 0, 6);
                        foreach (var image in preview.Children.OfType<Image>()) image.Height = 70;
                    }
                foreach (var empty in gallery.Children.OfType<StackPanel>()) empty.Margin = new Thickness(0, 6, 0, 6); // empty state
            }
        }
        foreach (var footer in added.OfType<DockPanel>()) footer.Margin = new Thickness(0, 8, 0, 0);
    }

    private static System.Collections.Generic.IEnumerable<T> FindChildren<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T match) yield return match;
            foreach (var deeper in FindChildren<T>(child)) yield return deeper;
        }
    }

    // ── Calendar & tasks ───────────────────────────────────────────────────────
    private void AppendAgendaTasks()
    {
        if (calendarEditing || !AgendaMerged || !ToolOn("tasks")) return;
        toolsContent.Children.Add(ModDivider(16, 16));
        int first = toolsContent.Children.Count;
        BuildVisualTasks();
        // Match the calendar's heading size and keep the list short enough to share the panel.
        if (first < toolsContent.Children.Count && toolsContent.Children[first] is DockPanel heading)
        {
            heading.Margin = new Thickness(0, 0, 0, 6);
            foreach (var text in heading.Children.OfType<TextBlock>().Where(UI.IsHeading)) text.FontSize = 17;
        }
        var added = toolsContent.Children.Cast<UIElement>().Skip(first).ToList();
        foreach (var list in added.OfType<ScrollViewer>()) list.MaxHeight = Math.Clamp((app.Settings.PanelMaxHeight - 300) / app.Settings.PanelScale, 92, 220);
        foreach (var composer in added.OfType<Border>()) composer.Margin = new Thickness(0, 8, 0, 0);
    }
}
