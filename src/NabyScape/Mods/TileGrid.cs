// ─────────────────────────────────────────────────────────────────────────────
// MOD: "Tiles" page — a compact, customizable bento grid (inspired by fenn.click).
// Lives in its own file so official updates almost never touch it. The upstream
// hooks are tiny one-liners in UI/Island/CompactOverlay.cs marked "MOD:".
//
//  • Square cells, 4 columns. Tiles can be 1×1, 2×1, 1×2, 2×2 (or 4×1 for media).
//  • "Customize" → move tiles (◀ ▶), cycle their size, hide them, add hidden ones.
//  • Layout is saved to %LOCALAPPDATA%\NabyScape\mod-tiles.txt (one "id,w,h" per line).
// ─────────────────────────────────────────────────────────────────────────────
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using IOPath = System.IO.Path;
using ShapePath = System.Windows.Shapes.Path;

namespace NabyScape;

public sealed partial class OverlayWindow
{
    private sealed class TileSlot { public string Id = ""; public int W = 1; public int H = 1; }
    private sealed record TileKind(string Id, string Name, (int W, int H)[] Sizes);

    private const int TileColumns = 4;
    private static readonly TileKind[] TileCatalog =
    {
        new("media", "Media", new[] { (2, 2), (2, 1), (4, 1) }),
        new("timer", "Timer", new[] { (2, 2), (1, 1), (2, 1) }),
        new("notes", "Notes", new[] { (2, 1), (2, 2), (1, 1) }),
        new("todo", "To-do", new[] { (2, 1), (1, 1), (2, 2) }),
        new("system", "System", new[] { (1, 1), (2, 1) }),
        new("date", "Date", new[] { (1, 1), (2, 1) }),
        new("awake", "Keep awake", new[] { (2, 1), (1, 1) }),
        new("shelf", "File shelf", new[] { (1, 1), (2, 1) }),
        new("capture", "Screenshot", new[] { (1, 1), (2, 1) }),
        new("draw", "Draw", new[] { (1, 1), (2, 1) }),
        new("clips", "Clipboard", new[] { (2, 1), (1, 1) }),
        new("clock", "Clock", new[] { (1, 1), (2, 1) }),
    };
    private static readonly string[] TileDefaults = { "media,2,2", "timer,1,1", "todo,1,1", "system,1,1", "date,1,1", "notes,2,1", "awake,1,1", "draw,1,1" };
    private const double TileAspect = .8; // row height / column width: a bit shorter than square keeps the page compact

    private List<TileSlot>? tileLayout;
    private bool tileEditing;
    private Grid? tileGrid;
    private StackPanel? tileFooter;
    private readonly List<Action> tileUpdaters = new();
    private DispatcherTimer? tileClock;
    private int tileTimerMinutes = 25;
    private (double cpu, double used, double total) tileUsage;
    private int tileTicks;

    private string TileFile => IOPath.Combine(app.Store.DirectoryPath, "mod-tiles.txt");
    private static Brush TileInk => UI.Brush(ThemeInk.IsLight ? "#1D1F24" : "#F2F3F5");
    // NabyScape's own palette: white instrument on a #343840 track (ProgressRing), warm
    // #DCC7AE for focus, #99A6C3 blue-grey for secondary marks (calendar rails/dots).
    private static Brush TileTrack => UI.Brush(ThemeInk.IsLight ? "#D5D8DE" : "#343840");
    private static Brush TileAccent => UI.Brush(ThemeInk.IsLight ? "#1D1D1F" : "#FFFFFF");
    private static readonly Brush TileWarm = UI.Brush("#DCC7AE");
    private static readonly Brush TileSecondary = UI.Brush("#99A6C3");
    private static readonly FontFamily TileGlyphs = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    // ── persistence ────────────────────────────────────────────────────────────
    private static List<TileSlot> ParseTiles(IEnumerable<string> lines)
    {
        var list = new List<TileSlot>();
        foreach (var line in lines)
        {
            var parts = line.Split(',');
            if (parts.Length != 3 || !int.TryParse(parts[1], out int w) || !int.TryParse(parts[2], out int h)) continue;
            var kind = TileCatalog.FirstOrDefault(k => k.Id == parts[0].Trim());
            if (kind == null || list.Any(s => s.Id == kind.Id)) continue;
            if (!kind.Sizes.Contains((w, h))) (w, h) = kind.Sizes[0];
            list.Add(new TileSlot { Id = kind.Id, W = w, H = h });
        }
        return list;
    }
    private List<TileSlot> LoadTiles()
    {
        try { if (File.Exists(TileFile)) return ParseTiles(File.ReadAllLines(TileFile)); }
        catch (Exception ex) { app.Store.Log(ex); }
        return ParseTiles(TileDefaults);
    }
    private void SaveTiles()
    {
        try { File.WriteAllLines(TileFile, (tileLayout ?? new()).Select(s => $"{s.Id},{s.W},{s.H}")); }
        catch (Exception ex) { app.Store.Log(ex); }
    }

    // ── page ───────────────────────────────────────────────────────────────────
    // Mirrors the page loop in BuildCompactBody: lazy page + one navigation dot.
    private void AddTileGridPage(Panel tabRow)
    {
        const string page = "grid";
        FrameworkElement view;
        if (page == activePage) view = BuildTileGrid(); else { view = new Border(); pendingCompactPages.Add(page); }
        view.Visibility = Visibility.Collapsed; compactPages[page] = view; compactPageHost.Children.Add(view);
        var tab = UI.Button(PageName(page), () => SelectPage(page)); tab.Padding = new Thickness(8, 6, 8, 6); tab.FontSize = 10.5; tab.MinHeight = 30; tab.Margin = new Thickness(0, 0, 4, 0); tab.Tag = new CornerRadius(15);
        StyleCategory(tab, page); compactTabs[page] = tab; tabRow.Children.Add(tab);
    }

    private FrameworkElement BuildTileGrid()
    {
        tileLayout ??= LoadTiles();
        tileEditing = false;
        var page = new StackPanel();
        tileGrid = new Grid { Margin = new Thickness(-4, 0, -4, 0) };
        for (int i = 0; i < TileColumns; i++) tileGrid.ColumnDefinitions.Add(new ColumnDefinition());
        tileGrid.SizeChanged += (_, e) => { if (e.WidthChanged) SizeTileRows(); };
        tileFooter = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        page.Children.Add(tileGrid);
        page.Children.Add(tileFooter);

        tileClock?.Stop();
        var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        tileClock = clock;
        clock.Tick += (_, _) => UpdateTiles();
        page.IsVisibleChanged += (_, _) => { if (page.IsVisible) { UpdateTiles(); clock.Start(); } else clock.Stop(); };
        page.Unloaded += (_, _) => clock.Stop();

        RenderTiles();
        return page;
    }

    private double TileCell => Math.Max(60, ((tileGrid?.ActualWidth > 0 ? tileGrid.ActualWidth : bodyWidth + 8)) / TileColumns);
    private void SizeTileRows()
    {
        if (tileGrid == null) return;
        foreach (var row in tileGrid.RowDefinitions) row.Height = new GridLength(TileCell * TileAspect);
    }

    private void UpdateTiles()
    {
        if (++tileTicks % 2 == 1) tileUsage = Native.SystemUsage(); // app.Usage only refreshes while the official system view is open
        foreach (var update in tileUpdaters.ToArray())
        {
            try { update(); } catch (Exception ex) { app.Store.Log(ex); }
        }
    }

    private void RenderTiles()
    {
        if (tileGrid == null || tileFooter == null || tileLayout == null) return;
        tileGrid.Children.Clear(); tileGrid.RowDefinitions.Clear(); tileUpdaters.Clear();
        var taken = new List<bool[]>();
        bool Free(int r, int c, int w, int h)
        {
            for (int y = r; y < r + h; y++) for (int x = c; x < c + w; x++) if (y < taken.Count && taken[y][x]) return false;
            return true;
        }
        foreach (var slot in tileLayout)
        {
            int w = Math.Min(slot.W, TileColumns), h = slot.H, row = 0, col = 0;
            for (bool placed = false; !placed; row++)
                for (col = 0; col <= TileColumns - w; col++)
                    if (Free(row, col, w, h)) { placed = true; break; }
            row--;
            while (taken.Count < row + h) taken.Add(new bool[TileColumns]);
            for (int y = row; y < row + h; y++) for (int x = col; x < col + w; x++) taken[y][x] = true;
            var tile = BuildTile(slot);
            Grid.SetRow(tile, row); Grid.SetColumn(tile, col); Grid.SetColumnSpan(tile, w); Grid.SetRowSpan(tile, h);
            tileGrid.Children.Add(tile);
        }
        for (int i = 0; i < taken.Count; i++) tileGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TileCell * TileAspect) });
        BuildTileFooter();
        UpdateTiles();
    }

    private void TilesChanged()
    {
        SaveTiles(); RenderTiles();
        if (activePage == "grid") ResizeToolPanel();
    }

    private void BuildTileFooter()
    {
        if (tileFooter == null || tileLayout == null) return;
        tileFooter.Children.Clear();
        tileFooter.Margin = new Thickness(0, 6, 0, tileEditing ? 18 : 0);
        if (!tileEditing)
        {
            var customize = TileTextButton("", "Customize", () => { tileEditing = true; TilesChanged(); });
            customize.HorizontalAlignment = HorizontalAlignment.Right;
            tileFooter.Children.Add(customize);
            return;
        }
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, 8) };
        var reset = TileTextButton("", "Reset", () => { tileLayout = ParseTiles(TileDefaults); TilesChanged(); });
        reset.Margin = new Thickness(0, 0, 6, 0);
        var done = UI.Button("Done", () => { tileEditing = false; TilesChanged(); }, true);
        done.Padding = new Thickness(14, 5, 14, 5); done.Tag = new CornerRadius(14);
        actions.Children.Add(reset); actions.Children.Add(done);
        tileFooter.Children.Add(actions);
        var hidden = TileCatalog.Where(k => tileLayout.All(s => s.Id != k.Id)).ToList();
        if (hidden.Count > 0)
        {
            tileFooter.Children.Add(UI.Text("Add tiles", 11, UI.Muted));
            var wrap = new WrapPanel { Margin = new Thickness(0, 6, 0, 6) };
            foreach (var kind in hidden)
            {
                var add = TileTextButton("", kind.Name, () => { tileLayout.Add(new TileSlot { Id = kind.Id, W = kind.Sizes[0].W, H = kind.Sizes[0].H }); TilesChanged(); });
                add.Margin = new Thickness(0, 0, 6, 6);
                wrap.Children.Add(add);
            }
            tileFooter.Children.Add(wrap);
        }
    }

    // ── tile frame + edit controls ─────────────────────────────────────────────
    private FrameworkElement BuildTile(TileSlot slot)
    {
        var kind = TileCatalog.First(k => k.Id == slot.Id);
        var (content, click) = TileContent(slot.Id, slot.W, slot.H);
        var frame = new Border { CornerRadius = new CornerRadius(14), Margin = new Thickness(4), Padding = new Thickness(10), BorderThickness = new Thickness(1), Child = content };
        frame.SetResourceReference(Border.BackgroundProperty, "ControlFill"); frame.SetResourceReference(Border.BorderBrushProperty, "ControlBorder");
        frame.ToolTip = Localization.Text(kind.Name);
        if (click != null && !tileEditing)
        {
            frame.Cursor = Cursors.Hand;
            frame.MouseLeftButtonUp += (_, e) => { if (!e.Handled) { e.Handled = true; click(); } };
        }
        if (!tileEditing) return frame;

        content.Visibility = Visibility.Hidden;
        var host = new Grid();
        host.Children.Add(frame);
        var label = UI.Text(kind.Name, 11, TileInk);
        label.FontWeight = FontWeights.SemiBold; label.HorizontalAlignment = HorizontalAlignment.Center; label.VerticalAlignment = VerticalAlignment.Center; label.Margin = new Thickness(0, 0, 0, 22);
        host.Children.Add(label);
        int index = tileLayout!.IndexOf(slot);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 10) };
        if (index > 0) bar.Children.Add(TileChip("", "Move earlier", () => { tileLayout.RemoveAt(index); tileLayout.Insert(index - 1, slot); TilesChanged(); }));
        if (kind.Sizes.Length > 1) bar.Children.Add(TileChip("", "Change size", () =>
        {
            int at = Array.IndexOf(kind.Sizes, (slot.W, slot.H));
            (slot.W, slot.H) = kind.Sizes[(at + 1) % kind.Sizes.Length]; TilesChanged();
        }));
        bar.Children.Add(TileChip("", "Hide tile", () => { tileLayout.Remove(slot); TilesChanged(); }));
        if (index < tileLayout.Count - 1) bar.Children.Add(TileChip("", "Move later", () => { tileLayout.RemoveAt(index); tileLayout.Insert(index + 1, slot); TilesChanged(); }));
        host.Children.Add(bar);
        return host;
    }

    private (FrameworkElement Content, Action? Click) TileContent(string id, int w, int h)
    {
        bool wide = w >= 2, tall = h >= 2;
        switch (id)
        {
            case "media": return (MediaTile(wide, tall, w), null);
            case "timer": return TimerTile(tall);
            case "notes":
            {
                var panel = new StackPanel();
                panel.Children.Add(TileHeader("", "Notes"));
                var note = UI.Text("", 12, TileInk); note.TextTrimming = TextTrimming.CharacterEllipsis; note.Margin = new Thickness(0, 6, 0, 0);
                panel.Children.Add(note);
                tileUpdaters.Add(() => { var text = (app.Productivity?.Note ?? "").Trim(); note.Text = text.Length == 0 ? "Empty — click to write" : text.Length > 300 ? text[..300] : text; note.Foreground = text.Length == 0 ? UI.Muted : TileInk; });
                return (panel, () => OpenTileTool("notes"));
            }
            case "todo":
            {
                var (ring, setRing, center) = TileRing(TileAccent);
                var title = UI.Text("To-do", 13, TileInk); title.FontWeight = FontWeights.SemiBold;
                var sub = UI.Text("", 11, UI.Muted);
                tileUpdaters.Add(() =>
                {
                    var tasks = app.Productivity?.Tasks ?? new List<TaskItem>();
                    int left = tasks.Count(t => !t.Done);
                    setRing(tasks.Count == 0 ? 0 : (double)(tasks.Count - left) / tasks.Count);
                    center.Text = left.ToString();
                    sub.Text = tasks.Count == 0 ? "No tasks" : left == 0 ? "All done" : $"{left} left";
                });
                return (RingWithText(ring, wide, title, sub), () => OpenTileTool("tasks"));
            }
            case "system":
            {
                // One instrument: outer arc = CPU, inner arc = RAM.
                var host = new Grid { Width = 100, Height = 100 };
                var setCpu = TileArc(host, 0, TileAccent, 6);
                var setRam = TileArc(host, 11, TileSecondary, 6);
                var cpuText = UI.Text("", 19, TileInk); cpuText.FontWeight = FontWeights.SemiBold; cpuText.HorizontalAlignment = HorizontalAlignment.Center;
                var ramText = UI.Text("", 10, TileSecondary); ramText.HorizontalAlignment = HorizontalAlignment.Center;
                var center = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; center.Children.Add(cpuText); center.Children.Add(ramText);
                host.Children.Add(center);
                FrameworkElement view = Fit(host);
                TextBlock? cpuLine = null, ramLine = null;
                if (wide)
                {
                    center.Visibility = Visibility.Collapsed;
                    var box = Fit(host); box.Width = box.Height = 58; box.Margin = new Thickness(0, 0, 12, 0);
                    cpuLine = UI.Text("", 12, TileInk); cpuLine.FontWeight = FontWeights.SemiBold;
                    ramLine = UI.Text("", 11, TileSecondary);
                    var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; lines.Children.Add(cpuLine); lines.Children.Add(ramLine);
                    var row = new DockPanel { VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(box, Dock.Left); row.Children.Add(box); row.Children.Add(lines);
                    view = row;
                }
                tileUpdaters.Add(() =>
                {
                    double ram = tileUsage.total > 0 ? tileUsage.used / tileUsage.total : 0;
                    setCpu(tileUsage.cpu / 100); setRam(ram);
                    cpuText.Text = $"{tileUsage.cpu:0}%"; ramText.Text = $"RAM {100 * ram:0}%";
                    if (cpuLine != null && ramLine != null) { cpuLine.Text = $"CPU  {tileUsage.cpu:0}%"; ramLine.Text = $"RAM  {tileUsage.used:0.0} / {tileUsage.total:0.0} GB"; }
                });
                return (view, null);
            }
            case "date":
            {
                var day = UI.Text("", 11, UI.Muted); day.FontWeight = FontWeights.SemiBold; day.HorizontalAlignment = HorizontalAlignment.Center;
                var number = UI.Text("", 30, TileInk); number.FontWeight = FontWeights.SemiBold; number.HorizontalAlignment = HorizontalAlignment.Center;
                var month = UI.Text("", 11, UI.Muted); month.HorizontalAlignment = HorizontalAlignment.Center; month.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
                var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; stack.Children.Add(day); stack.Children.Add(number); stack.Children.Add(month);
                var en = new System.Globalization.CultureInfo("en-US");
                tileUpdaters.Add(() => { var now = DateTime.Now; day.Text = now.ToString("ddd", en).ToUpperInvariant(); number.Text = now.Day.ToString(); month.Text = now.ToString("MMMM yyyy", en); });
                return (Fit(stack), () => OpenTileTool("calendar"));
            }
            case "awake":
            {
                var (view, glyph, sub) = IconTile("", "Keep awake", wide);
                tileUpdaters.Add(() =>
                {
                    var a = app.Awake; bool on = a?.Active == true;
                    sub.Text = !on ? "Off" : a!.Until is DateTimeOffset until ? "Until " + until.ToLocalTime().ToString("HH:mm") : "Always";
                    glyph.Foreground = on ? TileWarm : TileInk;
                });
                return (view, () =>
                {
                    if (app.Awake == null) return;
                    if (app.Awake.Active) app.Awake.Stop(); else app.Awake.Start(null, false, DateTimeOffset.Now);
                    UpdateTiles();
                });
            }
            case "shelf":
            {
                var (view, _, sub) = IconTile("", "Shelf", wide);
                tileUpdaters.Add(() => { int n = app.Productivity?.Shelf.Count ?? 0; sub.Text = n == 0 ? "Empty" : n == 1 ? "1 file" : $"{n} files"; });
                return (view, () => OpenTileTool("files"));
            }
            case "clips":
            {
                var (view, _, sub) = IconTile("", "Clipboard", wide);
                tileUpdaters.Add(() => { var c = app.Productivity?.Clips.FirstOrDefault(); sub.Text = c == null ? "Nothing yet" : c.Label; });
                return (view, () => OpenTileTool("clips"));
            }
            case "capture":
            {
                var (view, _, _) = IconTile("", "Screenshot", wide, "Snip");
                return (view, () =>
                {
                    Collapse();
                    try { Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true }); }
                    catch (Exception ex) { app.Store.Log(ex); }
                });
            }
            case "draw":
            {
                var (view, _, _) = IconTile("", "Draw", wide, "Ctrl+Alt+D");
                return (view, () => { Collapse(); ScreenDraw.Toggle(); });
            }
            default: // clock
            {
                var time = UI.Text("", 26, TileInk); time.FontWeight = FontWeights.SemiBold; time.HorizontalAlignment = HorizontalAlignment.Center;
                var sub = UI.Text("", 10, UI.Muted); sub.HorizontalAlignment = HorizontalAlignment.Center;
                var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; stack.Children.Add(time); stack.Children.Add(sub);
                tileUpdaters.Add(() => { var now = DateTime.Now; time.Text = now.ToString("HH:mm"); sub.Text = now.ToString("ss") + "s"; });
                return (Fit(stack), null);
            }
        }
    }

    private void OpenTileTool(string tool)
    {
        if (ToolOn(tool)) ShowTools(tool);
        else app.Notify("Turn it on first", $"Enable \"{Settings.ToolNames.GetValueOrDefault(tool, tool)}\" in NabyScape Settings to open it from this tile.");
    }

    // ── media tile ─────────────────────────────────────────────────────────────
    private FrameworkElement MediaTile(bool wide, bool tall, int w)
    {
        double artSize = tall ? 64 : 44;
        var art = new Image { Stretch = Stretch.UniformToFill };
        var artBox = new Border { Width = artSize, Height = artSize, Background = TileTrack, Child = art, Clip = new RectangleGeometry(new Rect(0, 0, artSize, artSize), 10, 10), Margin = new Thickness(0, 0, 10, 0) };
        var title = UI.Text("", tall ? 14 : 12, TileInk); title.FontWeight = FontWeights.SemiBold; title.TextWrapping = TextWrapping.NoWrap; title.TextTrimming = TextTrimming.CharacterEllipsis;
        var artist = UI.Text("", 11, UI.Muted); artist.TextWrapping = TextWrapping.NoWrap; artist.TextTrimming = TextTrimming.CharacterEllipsis;
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; info.Children.Add(title); info.Children.Add(artist);
        var top = new DockPanel(); DockPanel.SetDock(artBox, Dock.Left); top.Children.Add(artBox); top.Children.Add(info);

        double small = tall ? 30 : 26, big = tall ? 36 : 30;
        var previous = Icons.Button("previous", "Previous track", () => _ = app.Media.Command("previous"), false, small);
        var play = Icons.Button("play", "Play or pause", () => _ = app.Media.Command("toggle"), true, big);
        var next = Icons.Button("next", "Next track", () => _ = app.Media.Command("next"), false, small);
        previous.Background = next.Background = Brushes.Transparent; play.Margin = new Thickness(6, 0, 6, 0);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        buttons.Children.Add(previous); buttons.Children.Add(play); buttons.Children.Add(next);

        var fill = new Border { Background = TileInk, CornerRadius = new CornerRadius(2), RenderTransform = new ScaleTransform(0, 1) };
        var track = new Grid { Height = 4, Margin = new Thickness(0, 10, 0, 8), Background = TileTrack }; track.Children.Add(fill);
        track.Clip = null;
        var times = new DockPanel();
        var elapsedText = UI.Text("", 10, UI.Muted); var durationText = UI.Text("", 10, UI.Muted);
        DockPanel.SetDock(durationText, Dock.Right); times.Children.Add(durationText); times.Children.Add(elapsedText);

        FrameworkElement view;
        if (tall)
        {
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(top); stack.Children.Add(track); stack.Children.Add(times); stack.Children.Add(buttons);
            buttons.Margin = new Thickness(0, 4, 0, 0);
            view = stack;
        }
        else
        {
            var grid = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(buttons, Dock.Right); buttons.Margin = new Thickness(6, 0, 0, 0);
            if (w < 4) { info.Children.Add(buttons); buttons.HorizontalAlignment = HorizontalAlignment.Left; buttons.Margin = new Thickness(-4, 2, 0, 0); artist.Visibility = Visibility.Collapsed; }
            else grid.Children.Add(buttons);
            grid.Children.Add(top);
            view = grid;
        }
        bool? lastPlaying = null;
        tileUpdaters.Add(() =>
        {
            var m = app.Media;
            art.Source = m.Available ? m.Artwork : null;
            title.Text = m.Available ? m.Title : "Nothing playing";
            artist.Text = m.Available ? m.Artist : "";
            play.IsEnabled = m.CanToggle;
            if (lastPlaying != m.Playing) { lastPlaying = m.Playing; play.Content = Icons.Create(m.Playing ? "pause" : "play", 16, Brushes.Black); }
            var (at, length) = m.Available ? m.Timeline() : (0d, 0d);
            ((ScaleTransform)fill.RenderTransform).ScaleX = length > 0 ? Math.Clamp(at / length, 0, 1) : 0;
            string fmt = length >= 3600 ? @"h\:mm\:ss" : @"m\:ss";
            elapsedText.Text = length > 0 ? TimeSpan.FromSeconds(Math.Max(0, at)).ToString(fmt) : "";
            durationText.Text = length > 0 ? TimeSpan.FromSeconds(length).ToString(fmt) : "";
        });
        return view;
    }

    // ── timer tile ─────────────────────────────────────────────────────────────
    private (FrameworkElement, Action?) TimerTile(bool tall)
    {
        var (ring, setRing, center) = TileRing(TileAccent, 20);
        var label = UI.Text("", 10, UI.Muted); label.HorizontalAlignment = HorizontalAlignment.Center;
        var stack = new Grid();
        stack.RowDefinitions.Add(new RowDefinition()); stack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        stack.Children.Add(Fit(ring));
        Countdown timer = app.Session.Timer;
        void Toggle()
        {
            var now = DateTimeOffset.Now;
            if (timer.Running) timer.Pause(now);
            else if (timer.RemainingSeconds > 0) timer.Resume(now);
            else timer.Start(tileTimerMinutes * 60, now);
            app.SaveSession(); UpdateTiles();
        }
        void Adjust(int minutes)
        {
            var now = DateTimeOffset.Now;
            bool active = timer.Running || timer.RemainingSeconds > 0;
            if (!active) { tileTimerMinutes = Math.Clamp(tileTimerMinutes + minutes, 1, 180); UpdateTiles(); return; }
            bool running = timer.Running; if (running) timer.Pause(now);
            timer.RemainingSeconds = Math.Max(1, timer.RemainingSeconds + minutes * 60);
            timer.DurationSeconds = Math.Max(timer.RemainingSeconds, timer.DurationSeconds + minutes * 60);
            if (running) timer.Resume(now);
            app.SaveSession(); UpdateTiles();
        }
        Button? play = null;
        if (tall)
        {
            var minus = TileChip("", "5 minutes less", () => Adjust(-5), 30);
            play = Icons.Button("play", "Start or pause the timer", Toggle, true, 34);
            var plus = TileChip("", "5 minutes more", () => Adjust(5), 30);
            play.Margin = new Thickness(8, 0, 8, 0);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
            row.Children.Add(minus); row.Children.Add(play); row.Children.Add(plus);
            Grid.SetRow(row, 1); stack.Children.Add(row);
        }
        bool? lastRunning = null;
        tileUpdaters.Add(() =>
        {
            var now = DateTimeOffset.Now;
            bool active = timer.Running || timer.RemainingSeconds > 0;
            center.Text = active ? timer.Display(now) : Countdown.FormatSeconds(tileTimerMinutes * 60);
            setRing(active ? 1 - timer.Progress(now) : 1);
            if (play != null && lastRunning != timer.Running) { lastRunning = timer.Running; play.Content = Icons.Create(timer.Running ? "pause" : "play", 16, Brushes.Black); }
        });
        // Right-click resets a running or paused timer.
        stack.MouseRightButtonUp += (_, e) => { timer.Reset(); app.SaveSession(); UpdateTiles(); e.Handled = true; };
        stack.Background = Brushes.Transparent;
        stack.ToolTip = Localization.Text("Timer · click the ring to start/pause · right-click to reset");
        return (stack, tall ? null : Toggle);
    }

    // ── small building blocks ──────────────────────────────────────────────────
    private static Viewbox Fit(UIElement child) => new() { Child = child, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both };

    private static (Grid Ring, Action<double> Set, TextBlock Center) TileRing(Brush color, double fontSize = 22)
    {
        var host = new Grid { Width = 100, Height = 100 };
        var set = TileArc(host, 0, color, 6);
        var center = UI.Text("", fontSize, TileInk); center.FontWeight = FontWeights.SemiBold; center.HorizontalAlignment = HorizontalAlignment.Center;
        host.Children.Add(center);
        return (host, set, center);
    }

    // Adds a track + progress arc to a 100×100 grid, inset from the edge; returns the setter.
    private static Action<double> TileArc(Grid host, double inset, Brush color, double thick)
    {
        const double size = 100;
        host.Children.Add(new Ellipse { Stroke = TileTrack, StrokeThickness = thick, Margin = new Thickness(inset + thick / 2) });
        var arc = new ShapePath { Stroke = color, StrokeThickness = thick, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        host.Children.Add(arc);
        return value =>
        {
            value = Math.Clamp(value, 0, .9999);
            if (value < .002) { arc.Data = null; return; }
            double r = size / 2 - inset - thick / 2, c = size / 2, angle = value * 2 * Math.PI;
            var figure = new PathFigure { StartPoint = new Point(c, c - r) };
            figure.Segments.Add(new ArcSegment(new Point(c + r * Math.Sin(angle), c - r * Math.Cos(angle)), new Size(r, r), 0, value > .5, SweepDirection.Clockwise, true));
            arc.Data = new PathGeometry(new[] { figure });
        };
    }

    private static FrameworkElement RingWithText(Grid ring, bool wide, TextBlock title, TextBlock sub)
    {
        if (!wide) return Fit(ring);
        var row = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        var box = Fit(ring); box.Width = box.Height = 56; box.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(box, Dock.Left); row.Children.Add(box);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; text.Children.Add(title); text.Children.Add(sub);
        row.Children.Add(text);
        return row;
    }

    private static StackPanel TileHeader(string glyph, string text)
    {
        var icon = new TextBlock { Text = glyph, FontFamily = TileGlyphs, FontSize = 13, Foreground = UI.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        var label = UI.Text(text, 12, TileInk); label.FontWeight = FontWeights.SemiBold;
        var row = new StackPanel { Orientation = Orientation.Horizontal }; row.Children.Add(icon); row.Children.Add(label);
        return row;
    }

    private static (FrameworkElement View, TextBlock Glyph, TextBlock Sub) IconTile(string glyph, string name, bool wide, string sub = "")
    {
        var icon = new TextBlock { Text = glyph, FontFamily = TileGlyphs, FontSize = 22, Foreground = TileInk, HorizontalAlignment = wide ? HorizontalAlignment.Left : HorizontalAlignment.Center };
        var label = UI.Text(name, 12, TileInk); label.FontWeight = FontWeights.SemiBold; label.TextWrapping = TextWrapping.NoWrap; label.TextTrimming = TextTrimming.CharacterEllipsis;
        var detail = UI.Text(sub, 10, UI.Muted); detail.TextWrapping = TextWrapping.NoWrap; detail.TextTrimming = TextTrimming.CharacterEllipsis;
        if (wide)
        {
            var row = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            icon.Margin = new Thickness(2, 0, 12, 0); icon.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(icon, Dock.Left); row.Children.Add(icon);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; text.Children.Add(label); text.Children.Add(detail);
            row.Children.Add(text);
            return (row, icon, detail);
        }
        label.HorizontalAlignment = detail.HorizontalAlignment = HorizontalAlignment.Center; label.FontSize = 11;
        icon.Margin = new Thickness(0, 0, 0, 6);
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(icon); stack.Children.Add(label); stack.Children.Add(detail);
        return (stack, icon, detail);
    }

    private static Button TileChip(string glyph, string tip, Action action, double size = 24)
    {
        var button = UI.CaptionButton(tip, action);
        button.Content = new TextBlock { Text = glyph, FontFamily = TileGlyphs, FontSize = size * .45, Foreground = TileInk, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        button.Width = button.Height = button.MinHeight = size; button.MinWidth = size; button.Padding = new Thickness(0);
        button.Tag = new CornerRadius(size / 2); button.Margin = new Thickness(2, 0, 2, 0); button.ToolTip = Localization.Text(tip);
        return button;
    }

    private static Button TileTextButton(string glyph, string text, Action action)
    {
        var button = UI.CaptionButton(text, action);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = glyph, FontFamily = TileGlyphs, FontSize = 11, Foreground = TileInk, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        row.Children.Add(UI.Text(Localization.Text(text), 11, TileInk));
        button.Content = row; button.Padding = new Thickness(10, 5, 10, 5); button.Tag = new CornerRadius(13); button.MinHeight = 26;
        return button;
    }
}
