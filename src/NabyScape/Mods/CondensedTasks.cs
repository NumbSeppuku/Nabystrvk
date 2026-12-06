// ─────────────────────────────────────────────────────────────────────────────
// MOD: the tasks column on "Calendar & tasks" condenses as the splitter is
// dragged right (same crossfading stage host as the calendar):
//   full    ≥125px  upstream tasks list (rows polished: one line + fade, hover-only ×)
//   compact ≥92px   "Tasks" + open-count badge, slim rows, finished tasks folded
//                   into "N done", add box kept at the bottom
//   ring    ≥60px   segmented ring (one arc per task, hover an arc for its name,
//                   click it for details); click the centre to complete the next
//                   task
//   bar     <60px   vertical progress bar with count; click to complete next
// Text never wraps: long titles fade out at the right edge instead. Rows show a
// details button (TaskDetails.cs) and × only on hover.
// ─────────────────────────────────────────────────────────────────────────────
using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace NabyScape;

public sealed partial class OverlayWindow
{
    private static readonly double[] TaskStageWidths = { 125, 92, 60 };
    private static bool modTasksShowDone, modFocusComposer;
    private static Brush ModRowCover => UI.Brush(ThemeInk.IsLight ? "#F2F2F3F5" : "#F2141518");

    private FrameworkElement CondensingTasks(StackPanel full)
    {
        var tasks = app.Productivity.Tasks.ToArray();
        foreach (var list in full.Children.OfType<ScrollViewer>().Select(v => v.Content).OfType<StackPanel>()) ModPolishTaskRows(list, tasks);
        var host = ModStages(new[] { full, CompactTasks(), RingTasks(), BarTasks() }, TaskStageWidths);
        host.VerticalAlignment = VerticalAlignment.Stretch; host.Tag = "stretch";
        return host;
    }

    // ── shared polish ──────────────────────────────────────────────────────────
    // One line only; when the text is cut off, its last ~26px fade out.
    internal static void ModFadeOverflow(TextBlock text)
    {
        text.TextWrapping = TextWrapping.NoWrap; text.TextTrimming = TextTrimming.None;
        void Update()
        {
            double width = text.ActualWidth;
            if (width <= 0 || string.IsNullOrEmpty(text.Text)) { text.OpacityMask = null; return; }
            var typeface = new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch);
            double full = new FormattedText(text.Text, CultureInfo.CurrentUICulture, text.FlowDirection, typeface, text.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(text).PixelsPerDip).WidthIncludingTrailingWhitespace;
            if (full <= width + .5) { text.OpacityMask = null; return; }
            var mask = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            mask.GradientStops.Add(new GradientStop(Colors.Black, Math.Max(0, 1 - 26 / width)));
            mask.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
            mask.Freeze(); text.OpacityMask = mask;
        }
        text.SizeChanged += (_, _) => Update();
        text.Loaded += (_, _) => Update();
    }

    // The button takes no space and is invisible until its row is hovered.
    private static void ModHoverOnly(FrameworkElement button, FrameworkElement owner)
    {
        button.Visibility = Visibility.Hidden;
        owner.MouseEnter += (_, _) => { button.Visibility = Visibility.Visible; Motion.Fade(button, 1, 120); };
        owner.MouseLeave += (_, _) => { if (!button.IsKeyboardFocusWithin) button.Visibility = Visibility.Hidden; };
        button.LostKeyboardFocus += (_, _) => { if (!owner.IsMouseOver) button.Visibility = Visibility.Hidden; };
    }

    // Upstream rows dock the × on the right, reserving its width. Overlay it instead.
    private void ModPolishTaskRows(StackPanel list, TaskItem[] tasks)
    {
        int index = 0;
        foreach (var frame in list.Children.OfType<Border>().ToList())
        {
            var task = index < tasks.Length ? tasks[index++] : null;
            if (frame.Child is not DockPanel row) continue;
            var remove = row.Children.OfType<Button>().FirstOrDefault();
            var check = row.Children.OfType<CheckBox>().FirstOrDefault();
            if (remove == null || check == null || check.Content is not TextBlock label) continue;
            row.Children.Remove(remove);
            var overlay = new Grid();
            frame.Child = overlay;
            overlay.Children.Add(row);
            if (task != null) ModRowActions(frame, overlay, remove, task);
            else { remove.HorizontalAlignment = HorizontalAlignment.Right; remove.VerticalAlignment = VerticalAlignment.Center; remove.Background = ModRowCover; overlay.Children.Add(remove); ModHoverOnly(remove, frame); }
            ModFadeOverflow(label);
            var meta = task != null ? ModTaskMeta(task, true) : null;
            if (meta != null) { check.Content = null; var stack = new StackPanel(); stack.Children.Add(label); stack.Children.Add(meta); check.Content = stack; }
            row.SizeChanged += (_, _) => { label.MaxWidth = Math.Max(40, row.ActualWidth - 34); if (meta != null) meta.MaxWidth = label.MaxWidth; }; // runs after upstream's -66
        }
        foreach (var empty in list.Children.OfType<TextBlock>()) ModFadeOverflow(empty);
    }

    // Hover-only [details][×] cluster over the row's right edge; a small dot marks
    // tasks that have details, without taking any layout space.
    private void ModRowActions(FrameworkElement frame, Grid overlay, Button remove, TaskItem task)
    {
        var details = Icons.Button("notes", "Details for " + task.Text, () => OpenTaskDetails(task, frame), false, 24);
        details.Background = Brushes.Transparent; details.Margin = new Thickness(0); details.ToolTip = "Details";
        remove.Background = Brushes.Transparent; remove.Margin = new Thickness(0);
        if (remove.Parent is Panel old) old.Children.Remove(remove);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Background = ModRowCover };
        actions.Children.Add(details); actions.Children.Add(remove);
        var dot = new Border { Width = 4, Height = 4, CornerRadius = new CornerRadius(2), Background = UI.Brush(CalendarAccent), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), IsHitTestVisible = false, Visibility = ModHasTaskDetails(task.Id) ? Visibility.Visible : Visibility.Collapsed, ToolTip = "Has details" };
        overlay.Children.Add(dot);
        overlay.Children.Add(actions);
        ModHoverOnly(actions, frame);
        frame.MouseRightButtonUp += (_, e) => { OpenTaskDetails(task, frame); e.Handled = true; };
    }

    private static void ModLater(double milliseconds, Action action)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); action(); };
        timer.Start();
    }

    private void ModSetTaskDone(ProductivityTaskRef item, bool done)
    {
        item.Set(done);
        utilityMutating = true;
        try { app.Productivity.Save(); } finally { utilityMutating = false; }
        RefreshTools();
    }

    // Small wrapper so the views can flip a task without knowing its concrete type.
    private readonly record struct ProductivityTaskRef(Action<bool> Set);

    // ── compact ────────────────────────────────────────────────────────────────
    private FrameworkElement CompactTasks()
    {
        var p = app.Productivity;
        var tasks = p.Tasks.ToArray();
        int open = tasks.Count(t => !t.Done), done = tasks.Length - open;
        var view = new StackPanel();

        var header = new DockPanel { LastChildFill = true, MinHeight = 30, Margin = new Thickness(0, 0, 0, 4) };
        var title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var heading = UI.Heading("Tasks", 15); heading.VerticalAlignment = VerticalAlignment.Center; title.Children.Add(heading);
        if (open > 0)
            title.Children.Add(new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 0, 6, 1), Margin = new Thickness(6, 1, 0, 0), Background = TileTrack, VerticalAlignment = VerticalAlignment.Center, Child = UI.Text(open.ToString(), 10) });
        header.Children.Add(title);
        view.Children.Add(header);

        var list = new StackPanel();
        var viewport = UI.Scroll(list); viewport.Tag = "panel-content-scroll";
        viewport.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; viewport.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        viewport.MaxHeight = Math.Clamp((app.Settings.PanelMaxHeight - 190) / app.Settings.PanelScale, 92, 320);
        UI.Named(viewport, "Task list");
        foreach (var item in tasks.Where(t => !t.Done)) list.Children.Add(CompactTaskRow(item));
        if (done > 0)
        {
            var toggleRow = new StackPanel { Orientation = Orientation.Horizontal };
            toggleRow.Children.Add(UI.Text($"{done} done", 10, UI.Muted));
            var chevron = Icons.Create("chevron", 7, UI.Muted); chevron.Margin = new Thickness(6, 1, 0, 0); chevron.VerticalAlignment = VerticalAlignment.Center;
            chevron.RenderTransformOrigin = new Point(.5, .5); chevron.RenderTransform = new RotateTransform(modTasksShowDone ? 0 : -90);
            toggleRow.Children.Add(chevron);
            var toggle = UI.Button(modTasksShowDone ? "Hide finished tasks" : "Show finished tasks", () => { modTasksShowDone = !modTasksShowDone; RefreshTools(); });
            toggle.Content = toggleRow; toggle.Background = Brushes.Transparent; toggle.BorderThickness = new Thickness(0); toggle.Padding = new Thickness(4, 2, 4, 2); toggle.MinHeight = 24; toggle.HorizontalAlignment = HorizontalAlignment.Left; toggle.Margin = new Thickness(0, 4, 0, 0);
            list.Children.Add(toggle);
            if (modTasksShowDone)
                foreach (var item in tasks.Where(t => t.Done)) list.Children.Add(CompactTaskRow(item));
        }
        if (tasks.Length == 0) { var empty = UI.Text("No tasks yet", 11, UI.Muted); empty.Margin = new Thickness(2, 6, 0, 0); ModFadeOverflow(empty); list.Children.Add(empty); }
        view.Children.Add(viewport);   // new tasks: "-" in the shared input below the page
        return view;
    }

    private FrameworkElement CompactTaskComposer()
    {
        var p = app.Productivity;
        var input = UI.Input("New task", taskDraft); input.MaxLength = 240; input.BorderThickness = new Thickness(0); input.Background = Brushes.Transparent; input.Margin = new Thickness(0); input.Padding = new Thickness(8, 6, 6, 6); input.MinHeight = 30; input.FontSize = 11;
        var placeholder = UI.Caption("Add a task…", 11, UI.Muted); placeholder.IsHitTestVisible = false; placeholder.Margin = new Thickness(9, 0, 0, 0); placeholder.VerticalAlignment = VerticalAlignment.Center;
        void Hint() => placeholder.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Hint();
        input.TextChanged += (_, _) => { taskDraft = input.Text; Hint(); };
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !string.IsNullOrWhiteSpace(input.Text))
            {
                string text = input.Text; modFocusComposer = true;
                MutateUtility(() => { if (p.AddTask(text)) taskDraft = ""; else app.Notify("Task limit reached", "Remove a task before adding another. Your draft is still here."); });
                e.Handled = true;
            }
            else if (e.Key == Key.Escape) { input.Clear(); Keyboard.ClearFocus(); e.Handled = true; }
        };
        input.Loaded += (_, _) => { if (modFocusComposer) { modFocusComposer = false; input.Focus(); input.CaretIndex = input.Text.Length; } };
        var grid = new Grid(); grid.Children.Add(input); grid.Children.Add(placeholder);
        return new Border { Child = grid, Background = UI.Brush("#14161A"), BorderBrush = UI.Brush("#30343B"), BorderThickness = new Thickness(.7), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 8, 0, 0) };
    }

    private FrameworkElement CompactTaskRow(TaskItem task)
    {
        string text = task.Text; bool done = task.Done;
        var p = app.Productivity;
        ProductivityTaskRef item = new(v => task.Done = v);
        var frame = new Border { CornerRadius = new CornerRadius(7), Background = Brushes.Transparent, Padding = new Thickness(2, 0, 2, 0) };
        var grid = new Grid { MinHeight = 30 };
        frame.Child = grid;
        var label = UI.Text(text, 11, done ? UI.Muted : Brushes.White);
        if (done) label.TextDecorations = TextDecorations.Strikethrough;
        var check = new CheckBox { Style = (Style)FindResource("TaskToggle"), IsChecked = done, Content = label, Margin = new Thickness(0, 4, 0, 4), VerticalAlignment = VerticalAlignment.Center };
        UI.Named(check, text);
        // Let the check animate before the list refolds.
        check.Click += (_, _) => { bool now = check.IsChecked == true; ModLater(240, () => ModSetTaskDone(item, now)); };
        grid.Children.Add(check);
        var x = Icons.Button("x", "Remove task " + text, () => MutateUtility(() => p.RemoveTask(task.Id)), false, 24);
        ModRowActions(frame, grid, x, task);
        ModFadeOverflow(label);
        var meta = ModTaskMeta(task, false);
        if (meta != null) { check.Content = null; var stack = new StackPanel(); stack.Children.Add(label); stack.Children.Add(meta); check.Content = stack; }
        grid.SizeChanged += (_, _) => { label.MaxWidth = Math.Max(24, grid.ActualWidth - 30); if (meta != null) meta.MaxWidth = label.MaxWidth; };
        frame.MouseEnter += (_, _) => frame.Background = UI.Brush("#0BFFFFFF");
        frame.MouseLeave += (_, _) => frame.Background = Brushes.Transparent;
        return frame;
    }

    // ── segmented ring ─────────────────────────────────────────────────────────
    private static Path ModArc(double size, double thickness, double startDegrees, double sweepDegrees, Brush brush)
    {
        double r = (size - thickness) / 2, c = size / 2;
        Point At(double degrees) { double a = (degrees - 90) * Math.PI / 180; return new Point(c + r * Math.Cos(a), c + r * Math.Sin(a)); }
        Geometry geometry;
        if (sweepDegrees >= 359.9) geometry = new EllipseGeometry(new Point(c, c), r, r);
        else
        {
            var figure = new PathFigure { StartPoint = At(startDegrees), IsClosed = false };
            figure.Segments.Add(new ArcSegment(At(startDegrees + sweepDegrees), new Size(r, r), 0, sweepDegrees > 180, SweepDirection.Clockwise, true));
            geometry = new PathGeometry(new[] { figure });
        }
        return new Path { Data = geometry, Stroke = brush, StrokeThickness = thickness, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Width = size, Height = size };
    }

    private FrameworkElement RingTasks()
    {
        var p = app.Productivity;
        var tasks = p.Tasks.ToArray();
        int done = tasks.Count(t => t.Done), open = tasks.Length - done;
        var next = tasks.FirstOrDefault(t => !t.Done);
        const double size = 58, thick = 5;

        var view = new StackPanel();
        var caption = UI.Text("Tasks", 10, UI.Muted); caption.HorizontalAlignment = HorizontalAlignment.Center; caption.Margin = new Thickness(0, 7, 0, 10);
        view.Children.Add(caption);

        var ring = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center };
        Path? nextArc = null;
        if (tasks.Length == 0 || tasks.Length > 12)
        {
            // No tasks, or too many to segment: one continuous track + fill.
            ring.Children.Add(ModArc(size, thick, 0, 360, TileTrack));
            if (tasks.Length > 0 && done > 0) ring.Children.Add(ModArc(size, thick, 0, 360.0 * done / tasks.Length, TileAccent));
            if (tasks.Length > 0) ring.ToolTip = string.Join("\n", tasks.Select(t => (t.Done ? "✓  " : "○  ") + t.Text));
        }
        else
        {
            double slot = 360.0 / tasks.Length;
            double capDegrees = thick / ((size - thick) / 2) * 180 / Math.PI;
            double gap = tasks.Length == 1 ? 0 : Math.Min(16, slot * .3) + capDegrees;
            for (int i = 0; i < tasks.Length; i++)
            {
                var task = tasks[i];
                double sweep = tasks.Length == 1 ? 360 : slot - gap;
                var arc = ModArc(size, thick, i * slot + gap / 2, sweep, task.Done ? TileAccent : TileTrack);
                // Each arc is its own target: hover for the name, click for details.
                arc.ToolTip = (task.Done ? "✓  " : "") + task.Text;
                ToolTipService.SetInitialShowDelay(arc, 150);
                arc.Cursor = Cursors.Hand;
                arc.MouseEnter += (_, _) => { arc.StrokeThickness = thick + 2; if (!task.Done) arc.Stroke = UI.Muted; };
                arc.MouseLeave += (_, _) => { arc.StrokeThickness = thick; arc.Stroke = task.Done ? TileAccent : TileTrack; };
                arc.MouseLeftButtonUp += (_, e) => { OpenTaskDetails(task, ring); e.Handled = true; };
                ring.Children.Add(arc);
                if (ReferenceEquals(task, next)) { nextArc = ModArc(size, thick, i * slot + gap / 2, sweep, TileAccent); nextArc.Opacity = 0; nextArc.IsHitTestVisible = false; ring.Children.Add(nextArc); }
            }
        }

        // Centre: count; clicking it completes the next open task.
        var count = UI.Text(tasks.Length == 0 ? "0" : open == 0 ? "✓" : $"{done}/{tasks.Length}", 12);
        count.HorizontalAlignment = HorizontalAlignment.Center; count.VerticalAlignment = VerticalAlignment.Center;
        Typography.SetNumeralAlignment(count, FontNumeralAlignment.Tabular);
        var centre = UI.Button(next != null ? "Complete next task: " + next.Text : "Tasks", () =>
        {
            if (next == null) return;
            var item = next;
            if (nextArc != null) Motion.Fade(nextArc, 1, 260);
            ModLater(320, () => ModSetTaskDone(new(v => item.Done = v), true));
        });
        double inner = size - thick * 2 - 8;
        centre.Content = count; centre.Width = centre.Height = inner; centre.MinHeight = 0; centre.Padding = new Thickness(0);
        centre.Background = Brushes.Transparent; centre.BorderThickness = new Thickness(0); centre.Tag = new CornerRadius(inner / 2);
        centre.HorizontalAlignment = HorizontalAlignment.Center; centre.VerticalAlignment = VerticalAlignment.Center;
        centre.ToolTip = next != null ? "Click to complete: " + next.Text : tasks.Length == 0 ? "No tasks" : "All done";
        ring.Children.Add(centre);
        view.Children.Add(ring);

        var title = UI.Text(next?.Text ?? (tasks.Length == 0 ? "No tasks" : "All done"), 10, next != null ? Brushes.White : UI.Muted);
        title.HorizontalAlignment = HorizontalAlignment.Center; title.Margin = new Thickness(0, 10, 0, 0);
        ModFadeOverflow(title);
        view.Children.Add(title);
        if (open > 1) { var more = UI.Text($"+{open - 1} more", 9.5, UI.Muted); more.HorizontalAlignment = HorizontalAlignment.Center; more.Margin = new Thickness(0, 3, 0, 0); view.Children.Add(more); }
        view.SizeChanged += (_, _) => title.MaxWidth = Math.Max(20, view.ActualWidth);
        return view;
    }

    // ── vertical bar ───────────────────────────────────────────────────────────
    private FrameworkElement BarTasks()
    {
        var p = app.Productivity;
        var tasks = p.Tasks.ToArray();
        int done = tasks.Count(t => t.Done);
        var next = tasks.FirstOrDefault(t => !t.Done);
        double fraction = tasks.Length == 0 ? 0 : (double)done / tasks.Length;

        var layout = new Grid { MinHeight = 120 };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var count = UI.Text(tasks.Length == 0 ? "0" : $"{done}/{tasks.Length}", 11); count.HorizontalAlignment = HorizontalAlignment.Center; count.Margin = new Thickness(0, 7, 0, 0);
        Typography.SetNumeralAlignment(count, FontNumeralAlignment.Tabular);
        layout.Children.Add(count);

        var fill = new Border { CornerRadius = new CornerRadius(3), Background = TileAccent, VerticalAlignment = VerticalAlignment.Bottom, Height = 0 };
        var track = new Border { Width = 6, CornerRadius = new CornerRadius(3), Background = TileTrack, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 10), Child = fill, ClipToBounds = true };
        track.SizeChanged += (_, _) => { fill.BeginAnimation(HeightProperty, null); fill.Height = track.ActualHeight * fraction; };
        Grid.SetRow(track, 1); layout.Children.Add(track);

        var caption = UI.Text(tasks.Length > 0 && done == tasks.Length ? "all" : "done", 9.5, UI.Muted); caption.HorizontalAlignment = HorizontalAlignment.Center; caption.Margin = new Thickness(0, 0, 0, 4);
        Grid.SetRow(caption, 2); layout.Children.Add(caption);

        var button = UI.Button(next != null ? "Complete next task: " + next.Text : "Tasks", () =>
        {
            if (next == null) return;
            var item = next;
            double target = track.ActualHeight * (done + 1) / tasks.Length;
            if (Motion.Enabled) fill.BeginAnimation(HeightProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            ModLater(320, () => ModSetTaskDone(new(v => item.Done = v), true));
        });
        button.Content = layout; button.Background = Brushes.Transparent; button.BorderThickness = new Thickness(0); button.Padding = new Thickness(0);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch; button.VerticalContentAlignment = VerticalAlignment.Stretch;
        var openTitles = tasks.Where(t => !t.Done).Select(t => "○  " + t.Text).ToArray();
        button.ToolTip = openTitles.Length == 0 ? (tasks.Length == 0 ? "No tasks" : "All done") : "Click to complete the first:\n" + string.Join("\n", openTitles);
        return new Grid { Tag = "stretch", VerticalAlignment = VerticalAlignment.Stretch, Children = { button } };
    }
}
