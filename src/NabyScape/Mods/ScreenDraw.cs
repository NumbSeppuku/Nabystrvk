// ─────────────────────────────────────────────────────────────────────────────
// MOD: Screen drawing ("scribble") overlay.
// Lives in its own folder so official updates almost never touch it. The only
// upstream edits are two one-line hooks (tray menu + dock button) marked "MOD:".
//
//  Ctrl+Alt+D  open drawing  → press again to switch to "view" (clicks pass through,
//              drawing stays visible) → press again to keep drawing.
//  Esc         close and clear.
//  Keys while drawing: P pen · H highlighter · L line · A arrow · R rectangle
//  O ellipse · E eraser · 1-6 colors · [ ] size · Ctrl+Z / Ctrl+Y undo/redo
//  Delete clear · B board (off/dark/light) · G grid
// ─────────────────────────────────────────────────────────────────────────────
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Forms = System.Windows.Forms;

namespace NabyScape;

internal sealed class ScreenDraw : Window
{
    // ── public entry points ────────────────────────────────────────────────
    private static ScreenDraw? current;
    private static HwndSource? hotkeyWindow;

    /// <summary>Open drawing, or flip between drawing and click-through view.</summary>
    internal static void Toggle()
    {
        if (current == null) { current = new ScreenDraw(); current.Show(); return; }
        current.SetViewMode(!current.viewMode);
    }

    /// <summary>Registers the global Ctrl+Alt+D shortcut. Safe to call once at startup.</summary>
    internal static void InitializeHotkey()
    {
        if (hotkeyWindow != null) return;
        try
        {
            var p = new HwndSourceParameters("NabyScapeDrawHotkey") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = new IntPtr(-3) };
            hotkeyWindow = new HwndSource(p);
            hotkeyWindow.AddHook((IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg == 0x0312 && w.ToInt32() == HotkeyId) { Toggle(); handled = true; }
                return IntPtr.Zero;
            });
            RegisterHotKey(hotkeyWindow.Handle, HotkeyId, 0x0001 | 0x0002 | 0x4000, (uint)'D'); // Alt+Ctrl, no repeat
        }
        catch { /* drawing still works from the dock button and tray menu */ }
    }

    /// <summary>A small pen button for the island's navigation row.</summary>
    internal static Button DockButton(double size = 28)
    {
        var icon = Glyph(PenIcon, Brushes.White, 16);
        var button = new Button
        {
            Content = icon, Width = size, Height = size, MinHeight = size, Padding = new(0),
            Background = Brushes.Transparent, BorderThickness = new(0), Cursor = Cursors.Hand,
            ToolTip = "Draw on screen (Ctrl+Alt+D)", Focusable = false,
            Template = RoundTemplate(),
        };
        System.Windows.Automation.AutomationProperties.SetName(button, "Draw on screen");
        button.Click += (_, _) => Toggle();
        return button;
    }

    // ── state ──────────────────────────────────────────────────────────────
    private enum Tool { Pen, Highlighter, Line, Arrow, Rect, Ellipse, Eraser }
    private const int HotkeyId = 0x4D44;
    private static readonly string[] Palette = { "#FF4D4D", "#FFD43B", "#40C057", "#4DABF7", "#FFFFFF", "#111111" };
    private static readonly double[] Sizes = { 2, 4, 8, 14 };

    private readonly Grid root = new();
    private readonly Border board = new();
    private readonly InkCanvas ink = new();
    private readonly Border toolbar = new();
    private readonly TranslateTransform toolbarMove = new();
    private readonly Dictionary<Tool, Border> toolButtons = new();
    private readonly List<Border> colorButtons = new();
    private readonly List<Border> sizeButtons = new();
    private readonly Stack<(StrokeCollection added, StrokeCollection removed)> undo = new(), redo = new();
    private Tool tool = Tool.Pen;
    private int colorIndex, sizeIndex = 1, boardMode;
    private bool gridOn, viewMode, applyingHistory;
    private Stroke? shape;
    private Point shapeStart;
    private Point? dragStart;

    private ScreenDraw()
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; ResizeMode = ResizeMode.NoResize;
        Topmost = true; ShowInTaskbar = false; Background = Brushes.Transparent; Title = "NabyScape drawing";
        WindowStartupLocation = WindowStartupLocation.Manual; Left = 0; Top = 0; Width = 200; Height = 200;

        // Alpha 1 keeps the whole surface clickable on a layered window while staying invisible.
        board.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        ink.Background = Brushes.Transparent;
        ink.UseCustomCursor = false;
        ink.Strokes.StrokesChanged += StrokesChanged;
        ink.PreviewMouseLeftButtonDown += ShapeDown;
        ink.PreviewMouseMove += ShapeMove;
        ink.PreviewMouseLeftButtonUp += ShapeUp;
        root.Children.Add(board);
        root.Children.Add(ink);
        BuildToolbar();
        root.Children.Add(toolbar);
        Content = root;

        SourceInitialized += (_, _) => FitToMonitor();
        DpiChanged += (_, _) => FitToMonitor();
        Loaded += (_, _) => { Activate(); Keyboard.Focus(this); };
        PreviewKeyDown += OnKey;
        Closed += (_, _) => { if (ReferenceEquals(current, this)) current = null; };
        ApplyTool();
    }

    // ── window placement & click-through ──────────────────────────────────
    private void FitToMonitor()
    {
        var bounds = Forms.Screen.FromPoint(Forms.Cursor.Position).Bounds;
        var hwnd = new WindowInteropHelper(this).Handle;
        SetWindowPos(hwnd, new IntPtr(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0040);
    }

    private void SetViewMode(bool view)
    {
        viewMode = view;
        var hwnd = new WindowInteropHelper(this).Handle;
        int style = GetWindowLong(hwnd, -20);
        style = view ? style | 0x20 | 0x80000 : style & ~0x20; // WS_EX_TRANSPARENT (+ keep WS_EX_LAYERED)
        SetWindowLong(hwnd, -20, style);
        toolbar.Visibility = view ? Visibility.Collapsed : Visibility.Visible;
        board.Background = view ? Brushes.Transparent : BoardBrush();
        if (!view) { Activate(); Keyboard.Focus(this); }
    }

    // ── toolbar ────────────────────────────────────────────────────────────
    private void BuildToolbar()
    {
        toolbar.Background = new SolidColorBrush(Color.FromArgb(240, 0x1E, 0x1F, 0x24));
        toolbar.BorderBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x3C, 0x44));
        toolbar.BorderThickness = new(1); toolbar.CornerRadius = new(14); toolbar.Padding = new(6);
        toolbar.HorizontalAlignment = HorizontalAlignment.Center; toolbar.VerticalAlignment = VerticalAlignment.Top;
        toolbar.Margin = new(0, 18, 0, 0); toolbar.RenderTransform = toolbarMove;
        toolbar.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Opacity = .45 };

        var row = new StackPanel { Orientation = Orientation.Horizontal };

        // grip: drag the toolbar out of the way
        var grip = Glyph("M9,6 h.01 M15,6 h.01 M9,12 h.01 M15,12 h.01 M9,18 h.01 M15,18 h.01", Muted, 16, 2.6);
        var gripHost = new Border { Child = grip, Width = 22, Height = 34, Background = Brushes.Transparent, Cursor = Cursors.SizeAll, ToolTip = "Drag to move" };
        gripHost.MouseLeftButtonDown += (_, e) => { dragStart = e.GetPosition(this); gripHost.CaptureMouse(); };
        gripHost.MouseMove += (_, e) =>
        {
            if (dragStart is not Point s || !gripHost.IsMouseCaptured) return;
            var p = e.GetPosition(this); toolbarMove.X += p.X - s.X; toolbarMove.Y += p.Y - s.Y; dragStart = p;
        };
        gripHost.MouseLeftButtonUp += (_, _) => { dragStart = null; gripHost.ReleaseMouseCapture(); };
        row.Children.Add(gripHost);

        AddTool(row, Tool.Pen, PenIcon, "Pen (P)");
        AddTool(row, Tool.Highlighter, "M15,4 L20,9 11,18 6,13 Z M6,13 L4,19 9,20 11,18 M3,22 H13", "Highlighter (H)");
        AddTool(row, Tool.Line, "M5,19 L19,5", "Line (L) · hold Shift to snap");
        AddTool(row, Tool.Arrow, "M5,19 L19,5 M11,5 H19 V13", "Arrow (A) · hold Shift to snap");
        AddTool(row, Tool.Rect, "M4,6 H20 V18 H4 Z", "Rectangle (R) · Shift for square");
        AddTool(row, Tool.Ellipse, "M12,5 A8,7 0 1 1 11.99,5 Z", "Ellipse (O) · Shift for circle");
        AddTool(row, Tool.Eraser, "M8,20 L3,15 13,5 20,12 12,20 Z M8,10 L15,17 M12,20 H21", "Eraser (E)");
        row.Children.Add(Divider());

        for (int i = 0; i < Palette.Length; i++)
        {
            int index = i;
            var dot = new Ellipse { Width = 16, Height = 16, Fill = Hex(Palette[i]), Stroke = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), StrokeThickness = 1 };
            var b = Chip(dot, $"Color {i + 1}", () => { colorIndex = index; if (tool is Tool.Eraser) tool = Tool.Pen; ApplyTool(); });
            colorButtons.Add(b); row.Children.Add(b);
        }
        row.Children.Add(Divider());

        for (int i = 0; i < Sizes.Length; i++)
        {
            int index = i; double d = 4 + i * 3;
            var dot = new Ellipse { Width = d, Height = d, Fill = Brushes.White };
            var b = Chip(dot, $"Size {i + 1}  ( [ and ] )", () => { sizeIndex = index; ApplyTool(); });
            sizeButtons.Add(b); row.Children.Add(b);
        }
        row.Children.Add(Divider());

        row.Children.Add(Chip(Glyph("M9,6 L4,11 9,16 M4,11 H14 Q20,11 20,16.5 Q20,21 14,21 H10", Brushes.White, 16), "Undo (Ctrl+Z)", Undo));
        row.Children.Add(Chip(Glyph("M15,6 L20,11 15,16 M20,11 H10 Q4,11 4,16.5 Q4,21 10,21 H14", Brushes.White, 16), "Redo (Ctrl+Y)", Redo));
        row.Children.Add(Chip(Glyph("M4,7 H20 M9,7 V4 H15 V7 M6,7 L7,21 H17 L18,7 M10,11 V17 M14,11 V17", Brushes.White, 16), "Clear all (Delete)", ClearAll));
        row.Children.Add(Divider());
        row.Children.Add(Chip(Glyph("M3,4 H21 V16 H3 Z M8,21 L12,16 16,21", Brushes.White, 16), "Board: off / dark / light (B)", CycleBoard));
        row.Children.Add(Chip(Glyph("M4,4 H20 V20 H4 Z M4,9.3 H20 M4,14.6 H20 M9.3,4 V20 M14.6,4 V20", Brushes.White, 16), "Grid (G)", ToggleGrid));
        row.Children.Add(Chip(Glyph("M6,3 L6,19 10,15 13,21 15,20 12,14 18,14 Z", Brushes.White, 16), "Click through — keep drawing visible (Ctrl+Alt+D)", () => SetViewMode(true)));
        row.Children.Add(Chip(Glyph("M6,6 L18,18 M18,6 L6,18", Brushes.White, 16), "Close (Esc)", Close));

        toolbar.Child = row;
    }

    private void AddTool(Panel row, Tool t, string icon, string tip)
    {
        var b = Chip(Glyph(icon, Brushes.White, 17), tip, () => { tool = t; ApplyTool(); });
        toolButtons[t] = b; row.Children.Add(b);
    }

    private static Border Chip(UIElement content, string tip, Action click)
    {
        var b = new Border { Child = content, Width = 34, Height = 34, CornerRadius = new(9), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = tip, Margin = new(1, 0, 1, 0) };
        if (content is FrameworkElement fe) { fe.HorizontalAlignment = HorizontalAlignment.Center; fe.VerticalAlignment = VerticalAlignment.Center; }
        b.MouseEnter += (_, _) => { if (b.Tag is not true) b.Background = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)); };
        b.MouseLeave += (_, _) => { if (b.Tag is not true) b.Background = Brushes.Transparent; };
        b.MouseLeftButtonUp += (_, e) => { click(); e.Handled = true; };
        return b;
    }

    private static UIElement Divider() => new Border { Width = 1, Height = 22, Margin = new(5, 0, 5, 0), Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x3C, 0x44)), VerticalAlignment = VerticalAlignment.Center };

    private static void Select(Border b, bool on) { b.Tag = on; b.Background = on ? new SolidColorBrush(Color.FromArgb(60, 0xC6, 0xF1, 0x35)) : Brushes.Transparent; }

    // ── tools ──────────────────────────────────────────────────────────────
    private Color CurrentColor => ((SolidColorBrush)Hex(Palette[colorIndex])).Color;

    private DrawingAttributes Attributes(bool shapeStroke = false)
    {
        double size = Sizes[sizeIndex];
        var a = new DrawingAttributes { Color = CurrentColor, Width = size, Height = size, FitToCurve = !shapeStroke, IgnorePressure = shapeStroke, StylusTip = StylusTip.Ellipse };
        if (tool == Tool.Highlighter) { a.IsHighlighter = true; a.StylusTip = StylusTip.Rectangle; a.Width = size * 1.6 + 4; a.Height = size * 3 + 10; }
        return a;
    }

    private void ApplyTool()
    {
        foreach (var (t, b) in toolButtons) Select(b, t == tool);
        for (int i = 0; i < colorButtons.Count; i++) Select(colorButtons[i], i == colorIndex && tool != Tool.Eraser);
        for (int i = 0; i < sizeButtons.Count; i++) Select(sizeButtons[i], i == sizeIndex);
        ink.DefaultDrawingAttributes = Attributes();
        double eraser = 10 + Sizes[sizeIndex] * 3;
        ink.EraserShape = new EllipseStylusShape(eraser, eraser);
        ink.EditingMode = tool switch
        {
            Tool.Pen or Tool.Highlighter => InkCanvasEditingMode.Ink,
            Tool.Eraser => InkCanvasEditingMode.EraseByPoint,
            _ => InkCanvasEditingMode.None,
        };
        ink.Cursor = tool is Tool.Line or Tool.Arrow or Tool.Rect or Tool.Ellipse ? Cursors.Cross : null;
    }

    // ── shapes (stored as normal ink strokes so undo and the eraser just work) ──
    private bool ShapeTool => tool is Tool.Line or Tool.Arrow or Tool.Rect or Tool.Ellipse;

    private void ShapeDown(object sender, MouseButtonEventArgs e)
    {
        if (!ShapeTool) return;
        shapeStart = e.GetPosition(ink);
        shape = new Stroke(Points(shapeStart, shapeStart), Attributes(true));
        ink.Strokes.Add(shape);
        ink.CaptureMouse(); e.Handled = true;
    }

    private void ShapeMove(object sender, MouseEventArgs e)
    {
        if (shape == null) return;
        shape.StylusPoints = Points(shapeStart, e.GetPosition(ink));
    }

    private void ShapeUp(object sender, MouseButtonEventArgs e)
    {
        if (shape == null) return;
        shape.StylusPoints = Points(shapeStart, e.GetPosition(ink));
        shape = null; ink.ReleaseMouseCapture(); e.Handled = true;
    }

    private StylusPointCollection Points(Point a, Point b)
    {
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var pts = new List<Point>();
        switch (tool)
        {
            case Tool.Line:
            case Tool.Arrow:
                if (shift) b = Snap(a, b);
                pts.Add(a); pts.Add(b);
                if (tool == Tool.Arrow && (b - a).Length > 4)
                {
                    var dir = b - a; dir.Normalize();
                    double head = 10 + Sizes[sizeIndex] * 2;
                    var left = Rotate(dir, 150) * head; var right = Rotate(dir, -150) * head;
                    pts.Add(b + left); pts.Add(b); pts.Add(b + right);
                }
                break;
            case Tool.Rect:
                if (shift) b = Square(a, b);
                pts.AddRange(new[] { a, new Point(b.X, a.Y), b, new Point(a.X, b.Y), a });
                break;
            case Tool.Ellipse:
                if (shift) b = Square(a, b);
                var c = new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2); double rx = Math.Abs(b.X - a.X) / 2, ry = Math.Abs(b.Y - a.Y) / 2;
                for (int i = 0; i <= 72; i++) { double t = i * Math.PI * 2 / 72; pts.Add(new Point(c.X + rx * Math.Cos(t), c.Y + ry * Math.Sin(t))); }
                break;
        }
        return new StylusPointCollection(pts);
    }

    private static Point Snap(Point a, Point b)
    {
        var d = b - a; double angle = Math.Round(Math.Atan2(d.Y, d.X) / (Math.PI / 4)) * (Math.PI / 4);
        return new Point(a.X + d.Length * Math.Cos(angle), a.Y + d.Length * Math.Sin(angle));
    }

    private static Point Square(Point a, Point b)
    {
        double s = Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
        return new Point(a.X + Math.Sign(b.X - a.X) * s, a.Y + Math.Sign(b.Y - a.Y) * s);
    }

    private static Vector Rotate(Vector v, double degrees)
    {
        double r = degrees * Math.PI / 180; return new Vector(v.X * Math.Cos(r) - v.Y * Math.Sin(r), v.X * Math.Sin(r) + v.Y * Math.Cos(r));
    }

    // ── undo / redo / clear ────────────────────────────────────────────────
    private void StrokesChanged(object? sender, StrokeCollectionChangedEventArgs e)
    {
        if (applyingHistory) return;
        undo.Push((new StrokeCollection(e.Added), new StrokeCollection(e.Removed)));
        redo.Clear();
    }

    private void Undo()
    {
        if (undo.Count == 0) return;
        var step = undo.Pop(); Apply(step.removed, step.added); redo.Push(step);
    }

    private void Redo()
    {
        if (redo.Count == 0) return;
        var step = redo.Pop(); Apply(step.added, step.removed); undo.Push(step);
    }

    private void Apply(StrokeCollection add, StrokeCollection remove)
    {
        applyingHistory = true;
        try
        {
            foreach (var s in remove) if (ink.Strokes.Contains(s)) ink.Strokes.Remove(s);
            foreach (var s in add) if (!ink.Strokes.Contains(s)) ink.Strokes.Add(s);
        }
        finally { applyingHistory = false; }
    }

    private void ClearAll()
    {
        if (ink.Strokes.Count == 0) return;
        ink.Strokes.Clear(); // recorded as one undoable step
    }

    // ── board & grid ───────────────────────────────────────────────────────
    private void CycleBoard() { boardMode = (boardMode + 1) % 3; board.Background = BoardBrush(); }
    private void ToggleGrid() { gridOn = !gridOn; board.Background = BoardBrush(); }

    private Brush BoardBrush()
    {
        Color fill = boardMode switch { 1 => Color.FromRgb(0x1C, 0x1D, 0x22), 2 => Colors.White, _ => Color.FromArgb(1, 0, 0, 0) };
        if (!gridOn) return new SolidColorBrush(fill);
        Color line = boardMode == 2 ? Color.FromArgb(55, 0, 0, 0) : Color.FromArgb(55, 255, 255, 255);
        const double cell = 40;
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(new SolidColorBrush(fill), null, new RectangleGeometry(new Rect(0, 0, cell, cell))));
        var pen = new Pen(new SolidColorBrush(line), 1);
        group.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(0, 0), new Point(cell, 0))));
        group.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(0, 0), new Point(0, cell))));
        return new DrawingBrush(group) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, cell, cell), ViewportUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, cell, cell), ViewboxUnits = BrushMappingMode.Absolute };
    }

    // ── keyboard ───────────────────────────────────────────────────────────
    private void OnKey(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Z when ctrl: Undo(); break;
            case Key.Y when ctrl: Redo(); break;
            case Key.Delete: ClearAll(); break;
            case Key.P: tool = Tool.Pen; ApplyTool(); break;
            case Key.H: tool = Tool.Highlighter; ApplyTool(); break;
            case Key.L: tool = Tool.Line; ApplyTool(); break;
            case Key.A: tool = Tool.Arrow; ApplyTool(); break;
            case Key.R: tool = Tool.Rect; ApplyTool(); break;
            case Key.O: tool = Tool.Ellipse; ApplyTool(); break;
            case Key.E: tool = Tool.Eraser; ApplyTool(); break;
            case Key.B: CycleBoard(); break;
            case Key.G: ToggleGrid(); break;
            case Key.OemOpenBrackets: sizeIndex = Math.Max(0, sizeIndex - 1); ApplyTool(); break;
            case Key.OemCloseBrackets: sizeIndex = Math.Min(Sizes.Length - 1, sizeIndex + 1); ApplyTool(); break;
            case >= Key.D1 and <= Key.D6 when !ctrl:
                colorIndex = e.Key - Key.D1; if (tool == Tool.Eraser) tool = Tool.Pen; ApplyTool(); break;
            default: return;
        }
        e.Handled = true;
    }

    // ── small helpers ──────────────────────────────────────────────────────
    private const string PenIcon = "M4,20 L5,15 16,4 20,8 9,19 Z M14,6 L18,10";
    private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x9A, 0x9C, 0xA5));
    private static Brush Hex(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

    private static FrameworkElement Glyph(string data, Brush color, double size, double thickness = 1.7)
    {
        var path = new Path
        {
            Data = Geometry.Parse(data), Stroke = color, StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        };
        var canvas = new Canvas { Width = 24, Height = 24 }; canvas.Children.Add(path);
        return new Viewbox { Width = size, Height = size, Child = canvas, IsHitTestVisible = false };
    }

    private static ControlTemplate RoundTemplate()
    {
        var t = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border)) { Name = "Bg" };
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(14));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        t.VisualTree = border;
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)), "Bg"));
        t.Triggers.Add(hover);
        return t;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
