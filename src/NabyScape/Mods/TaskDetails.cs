// ─────────────────────────────────────────────────────────────────────────────
// MOD: per-task details (notes, a link, a picture) in a pop-up card. Opened from
// the hover-only details button on a task row, by right-clicking a row, or by
// clicking a task's arc on the ring. Nothing is added to the normal layout; a
// tiny dot on the row's right edge marks tasks that have details.
// Stored outside NabyScape's own data so updates never touch it:
//   %LOCALAPPDATA%\NabyScape\mod-task-details.json
//   %LOCALAPPDATA%\NabyScape\mod-task-images\<task id>.<ext>
// ─────────────────────────────────────────────────────────────────────────────
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NabyScape;

public sealed class ModTaskDetail
{
    public string Notes { get; set; } = "";
    public string Link { get; set; } = "";
    public string Image { get; set; } = "";
    public string Location { get; set; } = "";
    public string Due { get; set; } = "";          // yyyy-MM-dd
    internal bool IsEmpty => Notes.Trim().Length == 0 && Link.Trim().Length == 0 && Image.Length == 0 && Location.Trim().Length == 0 && Due.Length == 0;
    internal DateTime? DueDate => DateTime.TryParseExact(Due, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;
}

public sealed partial class OverlayWindow
{
    private static readonly string ModDataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NabyScape");
    private static string ModDetailsFile => Path.Combine(ModDataDirectory, "mod-task-details.json");
    private static string ModImagesDirectory => Path.Combine(ModDataDirectory, "mod-task-images");
    private static readonly string[] ModImageExtensions = { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff" };
    private static Dictionary<string, ModTaskDetail>? modTaskDetails;

    private static Dictionary<string, ModTaskDetail> ModTaskDetails
    {
        get
        {
            if (modTaskDetails != null) return modTaskDetails;
            try { modTaskDetails = File.Exists(ModDetailsFile) ? JsonSerializer.Deserialize<Dictionary<string, ModTaskDetail>>(File.ReadAllText(ModDetailsFile)) : null; } catch { }
            return modTaskDetails ??= new();
        }
    }

    private static bool ModHasTaskDetails(string id) => ModTaskDetails.TryGetValue(id, out var detail) && (detail.Notes.Trim().Length > 0 || detail.Link.Trim().Length > 0 || detail.Image.Length > 0);
    internal static ModTaskDetail? ModDetailOf(string id) => ModTaskDetails.TryGetValue(id, out var detail) ? detail : null;
    internal static ModTaskDetail ModDetailFor(string id) => ModTaskDetails.TryGetValue(id, out var detail) ? detail : ModTaskDetails[id] = new ModTaskDetail();

    private void ModSaveTaskDetails()
    {
        try
        {
            // Drop empty entries and entries for tasks that no longer exist.
            var live = app.Productivity?.Tasks.Select(t => t.Id).ToHashSet() ?? new HashSet<string>();
            foreach (var key in ModTaskDetails.Keys.ToList())
                if (ModTaskDetails[key].IsEmpty || live.Count > 0 && !live.Contains(key))
                {
                    ModDeleteImage(ModTaskDetails[key].Image);
                    ModTaskDetails.Remove(key);
                }
            Directory.CreateDirectory(ModDataDirectory);
            File.WriteAllText(ModDetailsFile, JsonSerializer.Serialize(ModTaskDetails, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { app.Store.Log(ex); }
    }

    private static void ModDeleteImage(string path)
    {
        try { if (path.Length > 0 && path.StartsWith(ModImagesDirectory, StringComparison.OrdinalIgnoreCase) && File.Exists(path)) File.Delete(path); } catch { }
    }

    private Popup? modDetailsPopup;
    internal bool ModDetailsOpen => modDetailsPopup?.IsOpen == true;

    private static TextBox ModField(string name, string text, double height = 0)
    {
        var box = UI.Input(name, text);
        box.FontSize = 11; box.Padding = new Thickness(8, 5, 8, 5); box.Margin = new Thickness(0, 4, 0, 10);
        if (height > 0)
        {
            box.AcceptsReturn = true; box.TextWrapping = TextWrapping.Wrap; box.Height = height;
            box.VerticalContentAlignment = VerticalAlignment.Top; box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
        return box;
    }

    private static Button ModSmallButton(string text, Action action)
    {
        var button = UI.Button(text, action);
        button.FontSize = 10.5; button.MinHeight = 26; button.Padding = new Thickness(10, 3, 10, 3); button.Margin = new Thickness(0, 0, 6, 0);
        return button;
    }

    private void OpenTaskDetails(TaskItem task, FrameworkElement anchor)
    {
        if (modDetailsPopup != null) modDetailsPopup.IsOpen = false;
        var detail = ModTaskDetails.TryGetValue(task.Id, out var existing) ? existing : new ModTaskDetail();
        void Changed() => ModTaskDetails[task.Id] = detail;

        var card = new Border
        {
            Width = 280, Padding = new Thickness(14, 12, 14, 12), CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(.7),
            Background = UI.Brush("#111216"), BorderBrush = UI.Brush("#3A3D44"), Margin = new Thickness(0, 6, 0, 0)
        };
        var content = new StackPanel();
        card.Child = content;

        // Header: title (one line, fades), close.
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 2) };
        Popup? popup = null;
        var close = Icons.Button("x", "Close details", () => { if (popup != null) popup.IsOpen = false; }, false, 24);
        close.Background = Brushes.Transparent; DockPanel.SetDock(close, Dock.Right); header.Children.Add(close);
        var title = UI.Text(task.Text, 13, task.Done ? UI.Muted : Brushes.White); title.FontWeight = FontWeights.Medium; title.VerticalAlignment = VerticalAlignment.Center;
        ModFadeOverflow(title);
        header.Children.Add(title);
        content.Children.Add(header);
        var state = UI.Text(task.Done ? "Done" : "Open", 10, UI.Muted); state.Margin = new Thickness(0, 0, 0, 10);
        content.Children.Add(state);

        // Notes
        content.Children.Add(UI.Text("Notes", 10, UI.Muted));
        var notes = ModField("Task notes", detail.Notes, 72);
        notes.MaxLength = 4000;
        notes.TextChanged += (_, _) => { detail.Notes = notes.Text; Changed(); };
        content.Children.Add(notes);

        // Link
        content.Children.Add(UI.Text("Link", 10, UI.Muted));
        var linkRow = new DockPanel { LastChildFill = true };
        var link = ModField("Task link", detail.Link); link.MaxLength = 2048; link.Margin = new Thickness(0, 4, 0, 10);
        var open = Icons.Button("link", "Open link", () =>
        {
            var url = link.Text.Trim();
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            { try { ShortcutService.Open(new() { Target = uri.AbsoluteUri }); } catch (Exception ex) { app.Notify("Could not open link", ex.Message); } }
            else app.Notify("Not a web link", "Use a full http:// or https:// address.");
        }, false, 28);
        open.Margin = new Thickness(6, 4, 0, 10); open.VerticalAlignment = VerticalAlignment.Top;
        void LinkState() => open.IsEnabled = link.Text.Trim().Length > 0;
        LinkState();
        link.TextChanged += (_, _) => { detail.Link = link.Text; Changed(); LinkState(); };
        DockPanel.SetDock(open, Dock.Right); linkRow.Children.Add(open); linkRow.Children.Add(link);
        content.Children.Add(linkRow);

        // Location (opens in Google Maps) and due day, side by side.
        var placeColumn = new StackPanel(); var dueColumn = new StackPanel();
        placeColumn.Children.Add(UI.Text("Location", 10, UI.Muted));
        var placeRow = new DockPanel { LastChildFill = true };
        var place = ModField("Task location", detail.Location); place.MaxLength = 200;
        var map = Icons.Button("arrow", "Open in Google Maps", () => ModOpenMaps(place.Text), false, 28);
        map.Margin = new Thickness(6, 4, 0, 10); map.VerticalAlignment = VerticalAlignment.Top; map.ToolTip = "Open in Google Maps";
        void PlaceState() => map.IsEnabled = place.Text.Trim().Length > 0;
        PlaceState();
        place.TextChanged += (_, _) => { detail.Location = place.Text.Trim(); Changed(); PlaceState(); };
        DockPanel.SetDock(map, Dock.Right); placeRow.Children.Add(map); placeRow.Children.Add(place);
        placeColumn.Children.Add(placeRow);
        var dueLabel = UI.Text("Due", 10, UI.Muted); dueColumn.Children.Add(dueLabel);
        var due = ModField("Task due day", detail.DueDate is DateTime d0 ? d0.ToString(d0.Year == DateTime.Today.Year ? "MMM d" : "MMM d yyyy", System.Globalization.CultureInfo.InvariantCulture).ToLowerInvariant() : "");
        due.MaxLength = 40; due.ToolTip = "fri, tomorrow, dec 25, 12/25…";
        due.TextChanged += (_, _) =>
        {
            string typed = due.Text.Trim();
            var parsed = typed.Length == 0 ? null : ModQuick.ReadDate(typed, DateTime.Today);
            if (typed.Length == 0) { detail.Due = ""; dueLabel.Text = "Due"; }
            else if (parsed is DateTime when) { detail.Due = when.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture); dueLabel.Text = "Due · " + when.ToString("ddd MMM d"); }
            else dueLabel.Text = "Due · ?";
            Changed();
        };
        if (detail.DueDate is DateTime d1) dueLabel.Text = "Due · " + d1.ToString("ddd MMM d");
        dueColumn.Children.Add(due);
        var placeDue = new Grid();
        placeDue.ColumnDefinitions.Add(new ColumnDefinition()); placeDue.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) }); placeDue.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
        Grid.SetColumn(dueColumn, 2); placeDue.Children.Add(placeColumn); placeDue.Children.Add(dueColumn);
        content.Children.Add(placeDue);

        // Picture
        content.Children.Add(UI.Text("Picture", 10, UI.Muted));
        var picture = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        content.Children.Add(picture);
        var status = UI.Text("", 10, UI.Muted); status.Margin = new Thickness(0, 6, 0, 0); status.Visibility = Visibility.Collapsed;
        content.Children.Add(status);
        void Status(string text) { status.Text = text; status.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; }

        void SetImage(Func<string, string> write)
        {
            try
            {
                Directory.CreateDirectory(ModImagesDirectory);
                string previous = detail.Image;
                string target = write(Path.Combine(ModImagesDirectory, task.Id + "-" + DateTime.Now.Ticks));
                detail.Image = target; Changed();
                if (!string.Equals(previous, target, StringComparison.OrdinalIgnoreCase)) ModDeleteImage(previous);
                Status(""); RenderPicture();
            }
            catch (Exception ex) { app.Store.Log(ex); Status("Couldn't add that picture."); }
        }
        void AddFromFile(string path)
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (!ModImageExtensions.Contains(extension)) { Status("That file isn't a picture."); return; }
            if (new FileInfo(path).Length > 20 * 1024 * 1024) { Status("Pictures must be under 20 MB."); return; }
            SetImage(stem => { var target = stem + extension; File.Copy(path, target, true); return target; });
        }
        void AddFromClipboard()
        {
            if (Clipboard.ContainsImage() && Clipboard.GetImage() is BitmapSource bitmap)
                SetImage(stem => { var target = stem + ".png"; using var stream = File.Create(target); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); encoder.Save(stream); return target; });
            else if (Clipboard.ContainsFileDropList() && Clipboard.GetFileDropList().Cast<string>().FirstOrDefault() is string file) AddFromFile(file);
            else Status("There's no picture on the clipboard.");
        }
        void Browse()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Add a picture", Filter = "Pictures|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp;*.tif;*.tiff" };
            if (popup != null) popup.StaysOpen = true;
            bool chosen = dialog.ShowDialog(this) == true;
            if (popup != null) { popup.StaysOpen = false; if (!popup.IsOpen) popup.IsOpen = true; }
            if (chosen) AddFromFile(dialog.FileName);
        }
        void RenderPicture()
        {
            picture.Children.Clear();
            if (detail.Image.Length > 0 && File.Exists(detail.Image))
            {
                try
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.DecodePixelWidth = 520; bitmap.UriSource = new Uri(detail.Image); bitmap.EndInit(); bitmap.Freeze();
                    var image = new Image { Source = bitmap, Stretch = Stretch.UniformToFill, MaxHeight = 150, Cursor = Cursors.Hand, ToolTip = "Open picture" };
                    var frame = new Border { Child = image, CornerRadius = new CornerRadius(10), ClipToBounds = true, MaxHeight = 150, Background = TileTrack };
                    image.SizeChanged += (_, _) => frame.Clip = new RectangleGeometry(new Rect(0, 0, image.ActualWidth, image.ActualHeight), 10, 10);
                    image.MouseLeftButtonUp += (_, _) => { try { ShortcutService.Open(new() { Target = detail.Image }); } catch (Exception ex) { app.Notify("Could not open picture", ex.Message); } };
                    picture.Children.Add(frame);
                }
                catch { Status("Couldn't load the picture."); }
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
                actions.Children.Add(ModSmallButton("Replace…", Browse));
                actions.Children.Add(ModSmallButton("Remove", () => { ModDeleteImage(detail.Image); detail.Image = ""; Changed(); RenderPicture(); }));
                picture.Children.Add(actions);
            }
            else
            {
                if (detail.Image.Length > 0) { detail.Image = ""; Changed(); }
                var drop = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), BorderBrush = UI.Brush("#30343B"), Background = UI.Brush("#14161A"), Padding = new Thickness(10, 10, 10, 10) };
                var inner = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                var icon = Icons.Create("image", 18, UI.Muted); icon.HorizontalAlignment = HorizontalAlignment.Center; inner.Children.Add(icon);
                var hint = UI.Text("Drop, paste (Ctrl+V) or add a picture", 10, UI.Muted); hint.Margin = new Thickness(0, 6, 0, 8); hint.HorizontalAlignment = HorizontalAlignment.Center; inner.Children.Add(hint);
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                buttons.Children.Add(ModSmallButton("Add…", Browse));
                var paste = ModSmallButton("Paste", AddFromClipboard); paste.Margin = new Thickness(0); buttons.Children.Add(paste);
                inner.Children.Add(buttons);
                drop.Child = inner;
                picture.Children.Add(drop);
            }
        }
        RenderPicture();

        // Drop a picture anywhere on the card; Ctrl+V pastes one when not typing.
        card.AllowDrop = true;
        card.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        card.Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0) AddFromFile(files[0]); e.Handled = true; };
        card.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && popup != null) { popup.IsOpen = false; e.Handled = true; }
            else if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && Keyboard.FocusedElement is not TextBox && Clipboard.ContainsImage()) { AddFromClipboard(); e.Handled = true; }
        };

        popup = new Popup
        {
            Child = card, PlacementTarget = anchor, Placement = PlacementMode.Bottom, StaysOpen = false,
            AllowsTransparency = true, PopupAnimation = Motion.Enabled ? PopupAnimation.Fade : PopupAnimation.None
        };
        popup.Closed += (_, _) =>
        {
            ModSaveTaskDetails();
            if (ReferenceEquals(modDetailsPopup, popup)) modDetailsPopup = null;
            // Refresh so the "has details" dot appears or disappears.
            if (toolsMode == "calendar" && !calendarEditing) RefreshTools();   // dot, due badge and location line
        };
        modDetailsPopup = popup;
        popup.IsOpen = true;
        notes.Focus(); notes.CaretIndex = notes.Text.Length;
    }
}
