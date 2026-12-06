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
        "phone" => "Phone",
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

    // ── Split layout helpers ───────────────────────────────────────────────────
    // Wide enough panels show merged pages as two columns with a hairline between.
    private bool ModSplitLayout => bodyWidth >= 360;

    private StackPanel ModTakeChildren(int from)
    {
        var column = new StackPanel();
        foreach (var item in toolsContent.Children.Cast<UIElement>().Skip(from).ToList())
        { toolsContent.Children.Remove(item); column.Children.Add(item); }
        return column;
    }

    // Column ratios the user dragged to, per page, kept in a small file next to NabyScape's data.
    private static readonly string ModLayoutFile = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NabyScape", "mod-layout.txt");
    private static System.Collections.Generic.Dictionary<string, double>? modRatios;
    private static System.Collections.Generic.Dictionary<string, double> ModRatios
    {
        get
        {
            if (modRatios != null) return modRatios;
            modRatios = new();
            try
            {
                if (System.IO.File.Exists(ModLayoutFile))
                    foreach (var line in System.IO.File.ReadAllLines(ModLayoutFile))
                        if (line.Split('=') is [var key, var value] && double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ratio))
                            modRatios[key.Trim()] = Math.Clamp(ratio, .1, .9);
            }
            catch { }
            return modRatios;
        }
    }
    private static void ModSaveRatio(string key, double ratio)
    {
        ModRatios[key] = Math.Clamp(ratio, .1, .9);
        try { System.IO.File.WriteAllLines(ModLayoutFile, ModRatios.Select(pair => pair.Key + "=" + pair.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture))); } catch { }
    }

    // Two columns with a hairline between them. The hairline is a splitter: drag it to
    // change the ratio (remembered per page), double-click it to reset.
    private static Grid ModSplit(string key, FrameworkElement left, FrameworkElement right, double defaultRatio, double leftMin, double rightMin)
    {
        double ratio = ModRatios.TryGetValue(key, out var saved) ? saved : defaultRatio;
        var grid = new Grid();
        var leftColumn = new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star), MinWidth = leftMin };
        var rightColumn = new ColumnDefinition { Width = new GridLength(1 - ratio, GridUnitType.Star), MinWidth = rightMin };
        grid.ColumnDefinitions.Add(leftColumn);
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(23) });
        grid.ColumnDefinitions.Add(rightColumn);
        var line = new Border { Width = 1, Opacity = .8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 4), IsHitTestVisible = false };
        line.SetResourceReference(Border.BackgroundProperty, "SeparatorFill");
        var splitter = new GridSplitter
        {
            Width = 23, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Background = Brushes.Transparent, Focusable = false, ShowsPreview = false,
            Cursor = System.Windows.Input.Cursors.SizeWE, ToolTip = "Drag to resize · double-click to reset"
        };
        void Highlight(bool on) { if (on) { line.Width = 2; line.Opacity = 1; line.Background = UI.Muted; } else { line.Width = 1; line.Opacity = .8; line.SetResourceReference(Border.BackgroundProperty, "SeparatorFill"); } }
        splitter.MouseEnter += (_, _) => Highlight(true);
        splitter.MouseLeave += (_, _) => { if (!splitter.IsDragging) Highlight(false); };
        splitter.DragCompleted += (_, _) =>
        {
            if (!splitter.IsMouseOver) Highlight(false);
            double total = leftColumn.ActualWidth + rightColumn.ActualWidth;
            if (total <= 0) return;
            double next = leftColumn.ActualWidth / total;
            leftColumn.Width = new GridLength(next, GridUnitType.Star); rightColumn.Width = new GridLength(1 - next, GridUnitType.Star);
            ModSaveRatio(key, next);
        };
        splitter.MouseDoubleClick += (_, e) =>
        {
            leftColumn.Width = new GridLength(defaultRatio, GridUnitType.Star); rightColumn.Width = new GridLength(1 - defaultRatio, GridUnitType.Star);
            ModSaveRatio(key, defaultRatio); e.Handled = true;
        };
        Grid.SetColumn(line, 1); Grid.SetColumn(splitter, 1); Grid.SetColumn(right, 2);
        left.VerticalAlignment = VerticalAlignment.Top;
        if (right.Tag as string != "stretch") right.VerticalAlignment = VerticalAlignment.Top;
        grid.Children.Add(left); grid.Children.Add(line); grid.Children.Add(right); grid.Children.Add(splitter);
        return grid;
    }

    // MinimalWidgets.Header wraps its actions under the title below 330px; columns are
    // narrower than that, so rebuild it as a single docked row.
    private static DockPanel ModFlatHeader(Grid header, double bottom)
    {
        var heading = (FrameworkElement)header.Children[0];
        var actions = (FrameworkElement)header.Children[1];
        header.Children.Clear();
        var row = new DockPanel { LastChildFill = true, MinHeight = 30, Margin = new Thickness(0, 0, 0, bottom) };
        actions.HorizontalAlignment = HorizontalAlignment.Right; actions.VerticalAlignment = VerticalAlignment.Center; actions.Margin = new Thickness(0);
        heading.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(actions, Dock.Right);
        row.Children.Add(actions); row.Children.Add(heading);
        return row;
    }

    private static Button ModIconButton(Button button, string icon, string tip)
    {
        button.Content = Icons.Create(icon, 13, UI.Muted);
        button.ToolTip = tip; button.Width = 30; button.MinHeight = 30; button.Padding = new Thickness(0);
        return button;
    }

    private static FrameworkElement ModHeadingRow(TextBlock heading, double bottom)
    {
        heading.FontSize = 17; heading.Margin = new Thickness(0); heading.VerticalAlignment = VerticalAlignment.Center;
        return new Border { MinHeight = 30, Margin = new Thickness(0, 0, 0, bottom), Child = heading };
    }

    // ── Notes & files ──────────────────────────────────────────────────────────
    private void AppendNotesShelf(int start)
    {
        if (toolsMode != "notes" || !NotesShelfMerged || !ToolOn("files")) return;
        bool split = ModSplitLayout;
        double maxHeight = app.Settings.PanelMaxHeight, scale = app.Settings.PanelScale;
        foreach (var write in toolsContent.Children.OfType<StackPanel>())
            foreach (var meta in write.Children.OfType<TextBlock>()) meta.Visibility = Visibility.Collapsed; // "Saved on this device"
        if (mainNoteEditor != null) mainNoteEditor.Height = split ? Math.Clamp((maxHeight - 170) / scale, 120, 300) : 84;

        if (!split)
        {
            foreach (var text in toolsContent.Children.OfType<TextBlock>().Where(UI.IsHeading)) { text.FontSize = 17; text.Margin = new Thickness(0, 0, 0, 8); }
            toolsContent.Children.Add(ModDivider(14, 12));
            int first = toolsContent.Children.Count;
            BuildFileShelf();
            ModCompactShelf(toolsContent.Children.Cast<UIElement>().Skip(first).ToList(), Math.Clamp((maxHeight - 290) / scale, 96, 220), false);
            return;
        }

        // Notes on the left, file shelf on the right, equal halves.
        var notes = ModTakeChildren(start);
        if (notes.Children.Count > 0 && notes.Children[0] is TextBlock heading && UI.IsHeading(heading))
        { notes.Children.RemoveAt(0); notes.Children.Insert(0, ModHeadingRow(heading, 8)); }
        int shelfStart = toolsContent.Children.Count;
        BuildFileShelf();
        var shelf = ModTakeChildren(shelfStart);
        ModCompactShelf(shelf.Children.Cast<UIElement>().ToList(), Math.Clamp((maxHeight - 200) / scale, 96, 300), true);
        toolsContent.Children.Add(ModSplit("notes", notes, shelf, .5, 140, 140));
    }

    private static void ModCompactShelf(System.Collections.Generic.List<UIElement> added, double viewportHeight, bool column)
    {
        if (added.Count > 0 && added[0] is Grid header && header.Children.Count == 2)
        {
            foreach (var text in FindChildren<TextBlock>(header).Where(UI.IsHeading)) text.FontSize = 17;
            if (column)
            {
                if (header.Children[0] is StackPanel title && title.Children.Count > 1 && title.Children[1] is FrameworkElement count) count.Margin = new Thickness(8, 0, 0, 0);
                if (header.Children[1] is StackPanel actions && actions.Children.Count > 0 && actions.Children[0] is Button add)
                { ModIconButton(add, "plus", "Add files…"); add.Margin = new Thickness(0, 0, 2, 0); }
                if (header.Parent is Panel parent)
                {
                    int index = parent.Children.IndexOf(header);
                    parent.Children.RemoveAt(index);
                    parent.Children.Insert(index, ModFlatHeader(header, 8));
                }
            }
        }
        foreach (var viewport in added.OfType<ScrollViewer>())
        {
            viewport.MaxHeight = viewportHeight;
            viewport.Margin = new Thickness(0, column ? 0 : 8, 0, 0);
            if (viewport.Content is TileFlow gallery)
            {
                gallery.MinimumTileWidth = column ? 88 : 92; gallery.Gap = 10;
                foreach (var tile in gallery.Children.OfType<Border>())
                    if (tile.Child is StackPanel content && content.Children.Count > 0 && content.Children[0] is Border frame && frame.Child is Grid preview)
                    {
                        preview.Height = 70; frame.Margin = new Thickness(0, 0, 0, 6);
                        foreach (var image in preview.Children.OfType<Image>()) image.Height = 70;
                    }
                foreach (var empty in gallery.Children.OfType<StackPanel>()) // empty state
                {
                    empty.Margin = new Thickness(0, column ? 28 : 6, 0, 6);
                    foreach (var text in empty.Children.OfType<TextBlock>()) { text.TextWrapping = TextWrapping.Wrap; text.TextAlignment = TextAlignment.Center; }
                }
            }
        }
        foreach (var footer in added.OfType<DockPanel>().Where(d => d.MinHeight < 30)) footer.Margin = new Thickness(0, 8, 0, 0);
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
    private void AppendAgendaTasks(int start)
    {
        if (calendarEditing) { CompactEventEditor(start); return; }
        ModEnhanceCalendar(start);   // quick-add box, due marks/rows (CalendarExtras.cs)
        if (!AgendaMerged || !ToolOn("tasks")) { toolsContent.Children.Add(ModQuickAddBox()); return; }
        double maxHeight = app.Settings.PanelMaxHeight, scale = app.Settings.PanelScale;

        if (!ModSplitLayout)
        {
            toolsContent.Children.Add(ModDivider(16, 16));
            int first = toolsContent.Children.Count;
            BuildVisualTasks();
            if (first < toolsContent.Children.Count && toolsContent.Children[first] is DockPanel heading)
            {
                heading.Margin = new Thickness(0, 0, 0, 6);
                foreach (var text in heading.Children.OfType<TextBlock>().Where(UI.IsHeading)) text.FontSize = 17;
            }
            var added = toolsContent.Children.Cast<UIElement>().Skip(first).ToList();
            foreach (var list in added.OfType<ScrollViewer>()) list.MaxHeight = Math.Clamp((maxHeight - 300) / scale, 92, 220);
            foreach (var composer in added.OfType<Border>().ToList()) toolsContent.Children.Remove(composer);   // one input for both: see ModQuickAddBox
            toolsContent.Children.Add(ModQuickAddBox());
            return;
        }

        // Calendar on the left (wide), tasks as a narrow column on the right.
        var calendar = ModTakeChildren(start);
        Button? todayButton = null;
        if (calendar.Children.Count > 0 && calendar.Children[0] is Grid toolbar && toolbar.Children.Count == 2)
        {
            if (toolbar.Children[1] is StackPanel actions)
                foreach (var button in actions.Children.OfType<Button>())
                {
                    if (button.Content is string label && label == "Today") { button.Padding = new Thickness(6, 4, 6, 4); button.Margin = new Thickness(2, 0, 4, 0); todayButton = button; }
                    else if (button.Content is string add && add == "Add event") ModIconButton(button, "plus", "Add event");
                    else { button.Width = 24; button.Margin = new Thickness(0, 0, 2, 0); }
                }
            var monthTitles = FindChildren<TextBlock>(toolbar.Children[0]).Where(UI.IsHeading).ToList();
            calendar.Children.RemoveAt(0);
            calendar.Children.Insert(0, ModFlatHeader(toolbar, 6));
            // Narrow calendar column (splitter dragged left): drop "Today", then shrink the month title.
            calendar.SizeChanged += (_, e) =>
            {
                double width = e.NewSize.Width;
                if (todayButton != null) todayButton.Visibility = width < 285 ? Visibility.Collapsed : Visibility.Visible;
                foreach (var title in monthTitles) title.FontSize = width < 245 ? 14 : 17;
            };
        }

        int tasksStart = toolsContent.Children.Count;
        BuildVisualTasks();
        var tasks = ModTakeChildren(tasksStart);
        foreach (var heading in tasks.Children.OfType<DockPanel>().Take(1))
        {
            heading.Margin = new Thickness(0, 0, 0, 6); heading.MinHeight = 30;
            foreach (var text in heading.Children.OfType<TextBlock>()) { text.VerticalAlignment = VerticalAlignment.Center; if (UI.IsHeading(text)) text.FontSize = 17; }
        }
        foreach (var list in tasks.Children.OfType<ScrollViewer>())
        {
            list.MaxHeight = Math.Clamp((maxHeight - 190) / scale, 92, 320);
            if (list.Content is StackPanel rows)
                foreach (var empty in rows.Children.OfType<TextBlock>()) empty.Margin = new Thickness(4, 10, 0, 10);
        }
        foreach (var composer in tasks.Children.OfType<Border>().ToList()) tasks.Children.Remove(composer);   // one input for both
        toolsContent.Children.Add(ModSplit("calendar", CondensingCalendar(calendar), CondensingTasks(tasks), 1 - Math.Clamp(bodyWidth * .3, 124, 170) / (bodyWidth - 23), 70, 40)); // see CondensedCalendar.cs / CondensedTasks.cs
        // One input under both columns: events, or tasks starting with "-".
        var quick = ModQuickAddBox(); quick.Margin = new Thickness(0, 10, 0, 0);
        toolsContent.Children.Add(quick);
    }

    // The upstream editor is one long column and its Save / Cancel buttons fall below
    // the panel. Put the buttons on the title row and pack the fields tighter.
    private void CompactEventEditor(int start)
    {
        var parts = toolsContent.Children.Cast<UIElement>().Skip(start).ToList();
        if (parts.Count != 12 || parts[0] is not TextBlock heading || parts[1] is not TextBlock hint || parts[11] is not StackPanel buttons || buttons.Children.Count != 2) return;
        foreach (var part in parts) toolsContent.Children.Remove(part);

        // Title row: heading left, Cancel + Save right.
        var save = (Button)buttons.Children[0]; var cancel = (Button)buttons.Children[1];
        buttons.Children.Clear();
        foreach (var button in new[] { cancel, save }) { button.MinHeight = 30; button.Padding = new Thickness(12, 4, 12, 4); button.FontSize = 11; button.Margin = new Thickness(6, 0, 0, 0); buttons.Children.Add(button); }
        heading.Text = "New event"; heading.FontSize = 17; heading.Margin = new Thickness(0); heading.VerticalAlignment = VerticalAlignment.Center;
        buttons.VerticalAlignment = VerticalAlignment.Center;
        var top = new DockPanel { LastChildFill = true, MinHeight = 30 };
        DockPanel.SetDock(buttons, Dock.Right); top.Children.Add(buttons); top.Children.Add(heading);
        toolsContent.Children.Add(top);

        hint.Text = "Saved on this device · YYYY-MM-DD, 24-hour HH:mm, your Windows time zone";
        hint.FontSize = 10; hint.TextWrapping = TextWrapping.Wrap; hint.Margin = new Thickness(0, 4, 0, 10);
        toolsContent.Children.Add(hint);

        static void Label(UIElement part, string? text = null)
        { if (part is TextBlock label) { if (text != null) label.Text = text; label.Margin = new Thickness(0, 0, 0, 4); } }
        Label(parts[2]);
        if (parts[3] is FrameworkElement title) title.Margin = new Thickness(0, 0, 0, 8);
        toolsContent.Children.Add(parts[2]); toolsContent.Children.Add(parts[3]);

        // Start and End side by side when there is room.
        Label(parts[4], "Start"); Label(parts[6], "End");
        foreach (var row in new[] { parts[5], parts[7] }.OfType<Grid>())
        {
            if (row.ColumnDefinitions.Count == 2) row.ColumnDefinitions[1].Width = new GridLength(66);
            foreach (var box in row.Children.OfType<TextBox>()) box.Margin = new Thickness(0, 0, Grid.GetColumn(box) == 0 ? 8 : 0, 8);
        }
        if (bodyWidth >= 360)
        {
            var times = new Grid();
            times.ColumnDefinitions.Add(new ColumnDefinition()); times.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) }); times.ColumnDefinitions.Add(new ColumnDefinition());
            var startColumn = new StackPanel(); startColumn.Children.Add(parts[4]); startColumn.Children.Add(parts[5]);
            var endColumn = new StackPanel(); endColumn.Children.Add(parts[6]); endColumn.Children.Add(parts[7]);
            Grid.SetColumn(endColumn, 2);
            times.Children.Add(startColumn); times.Children.Add(endColumn);
            toolsContent.Children.Add(times);
        }
        else foreach (var part in parts.Skip(4).Take(4)) toolsContent.Children.Add(part);

        // Location (ours) next to the meeting link.
        Label(parts[8], "Meeting URL · optional");
        var placeLabel = UI.Text("Location · optional", 11, UI.Muted); placeLabel.Margin = new Thickness(0, 0, 0, 4);
        var place = UI.Input("Event location", ""); place.MaxLength = 200; place.Margin = new Thickness(0, 0, 0, 8);
        if (parts[9] is FrameworkElement link) link.Margin = new Thickness(0, 0, 0, 8);
        if (bodyWidth >= 360)
        {
            var extras = new Grid();
            extras.ColumnDefinitions.Add(new ColumnDefinition()); extras.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) }); extras.ColumnDefinitions.Add(new ColumnDefinition());
            var placeColumn = new StackPanel(); placeColumn.Children.Add(placeLabel); placeColumn.Children.Add(place);
            var linkColumn = new StackPanel(); linkColumn.Children.Add(parts[8]); linkColumn.Children.Add(parts[9]);
            Grid.SetColumn(linkColumn, 2);
            extras.Children.Add(placeColumn); extras.Children.Add(linkColumn);
            toolsContent.Children.Add(extras);
        }
        else { toolsContent.Children.Add(placeLabel); toolsContent.Children.Add(place); toolsContent.Children.Add(parts[8]); toolsContent.Children.Add(parts[9]); }
        // Upstream's Save runs first; then attach the location to the event it just added.
        var before = app.Calendar.Events.Select(e => e.Id).ToHashSet();
        save.Click += (_, _) =>
        {
            string where = place.Text.Trim();
            if (where.Length == 0 || app.Calendar.Events.FirstOrDefault(e => !before.Contains(e.Id)) is not CalendarEvent added) return;
            ModCalendarExtras.SetExtra(added.Id, where, false, app.Calendar.Events.Select(e => e.Id));
            ModCalendarExtras.Remember(added.Title, where);
            RefreshTools();
        };
        if (parts[10] is FrameworkElement status) status.Margin = new Thickness(0, 6, 0, 0);
        toolsContent.Children.Add(parts[10]);
    }
}
