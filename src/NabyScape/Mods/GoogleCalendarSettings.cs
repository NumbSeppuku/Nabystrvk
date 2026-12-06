// ─────────────────────────────────────────────────────────────────────────────
// MOD: "Google Calendar" card on Settings → Widgets & tools. Paste each calendar's
// secret iCal link (one per Google account or calendar) to show its events on the
// island. Each calendar gets a name and colour and can be removed on its own.
// Read-only. Hooked from SettingsWindow.ContentSettings().
// ─────────────────────────────────────────────────────────────────────────────
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NabyScape;

public sealed partial class SettingsWindow
{
    private void GoogleCalendarSettings()
    {
        var intro = UI.Caption("Show events from Google Calendar, including ones you add on your phone, on the island's calendar. Add one link per Google account or calendar. Read-only: events you add on the island stay on this PC.", 11, UI.Muted);
        var steps = UI.Caption("1. Open Google Calendar settings (button below), signed in to the account.\n2. Under Settings for my calendars, choose a calendar, then Integrate calendar.\n3. Copy Secret address in iCal format and paste it here. Repeat for each calendar.", 11, UI.Muted);
        steps.Margin = new Thickness(0, 8, 0, 0);
        var open = UI.Button("Open Google Calendar settings", () =>
        {
            try { ShortcutService.Open(new() { Target = "https://calendar.google.com/calendar/r/settings" }); }
            catch (Exception ex) { app.Notify("Could not open the browser", ex.Message); }
        });
        open.Margin = new Thickness(0, 10, 0, 0); open.HorizontalAlignment = HorizontalAlignment.Left;

        // ── connected calendars ──
        var listLabel = UI.Caption("Connected calendars", 12); listLabel.Margin = new Thickness(0, 16, 0, 6);
        var list = new StackPanel();
        var captions = new Dictionary<string, TextBlock>();
        string shape = "";

        FrameworkElement FeedRow(ModCalendarFeed feed)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // A plain Border: shapes inside settings buttons get recoloured by the button template.
            var swatch = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = UI.Brush(feed.Color) };
            var dot = new Border
            {
                Child = swatch, Background = Brushes.Transparent, Padding = new Thickness(6), CornerRadius = new CornerRadius(13),
                Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand,
                ToolTip = "Change colour", Focusable = true
            };
            UI.Named(dot, "Change colour of " + feed.DisplayName);
            dot.MouseEnter += (_, _) => dot.Background = UI.Brush("#22262C");
            dot.MouseLeave += (_, _) => dot.Background = Brushes.Transparent;
            dot.MouseLeftButtonUp += (_, e) => { ModGoogleCalendar.CycleColor(feed); e.Handled = true; };
            dot.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { ModGoogleCalendar.CycleColor(feed); e.Handled = true; } };
            row.Children.Add(dot);

            var name = new TextBox
            {
                Text = feed.Name, MaxLength = 60, Background = Brushes.Transparent, Foreground = Brushes.White, CaretBrush = Brushes.White,
                BorderThickness = new Thickness(0), Padding = new Thickness(8, 5, 8, 1), FontSize = 12, TextWrapping = TextWrapping.NoWrap
            };
            UI.Named(name, "Calendar name");
            var caption = new TextBlock { Text = ModGoogleCalendar.FeedStatus(feed), FontSize = 10, Foreground = UI.Muted, Margin = new Thickness(10, 0, 8, 5), TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
            captions[feed.Id] = caption;
            var stack = new StackPanel(); stack.Children.Add(name); stack.Children.Add(caption);
            var frame = new Border { Child = stack, Background = UI.Brush("#14161A"), BorderBrush = UI.Brush("#30343B"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8) };
            void Commit() { ModGoogleCalendar.Rename(feed, name.Text); if (name.Text.Trim().Length == 0) name.Text = feed.Name; }
            name.LostKeyboardFocus += (_, _) => Commit();
            name.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { Commit(); Keyboard.ClearFocus(); e.Handled = true; }
                else if (e.Key == Key.Escape) { name.Text = feed.Name; Keyboard.ClearFocus(); e.Handled = true; }
            };
            Grid.SetColumn(frame, 1); row.Children.Add(frame);

            var remove = UI.Button("Remove", () =>
            {
                var answer = MessageBox.Show(this, $"Remove \"{feed.DisplayName}\" from NabyScape? Its events disappear from the island. Nothing changes in Google Calendar.", "Remove calendar", MessageBoxButton.OKCancel, MessageBoxImage.None);
                if (answer == MessageBoxResult.OK) ModGoogleCalendar.Remove(feed);
            });
            UI.Named(remove, "Remove " + feed.DisplayName);
            remove.Margin = new Thickness(8, 0, 0, 0); remove.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(remove, 2); row.Children.Add(remove);
            return row;
        }

        // ── add a calendar ──
        var linkLabel = UI.Caption("Add a calendar: secret address in iCal format", 12); linkLabel.Margin = new Thickness(0, 10, 0, 4);
        var link = new PasswordBox { MaxLength = 2048, Background = Brushes.Transparent, Foreground = Brushes.White, CaretBrush = Brushes.White, BorderThickness = new Thickness(0), Padding = new Thickness(10, 7, 10, 7), FontSize = 12 };
        var linkFrame = new Border { Child = link, Background = UI.Brush("#14161A"), BorderBrush = UI.Brush("#30343B"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 6) };
        UI.Named(link, "Google Calendar secret iCal address");
        var privacy = UI.Caption("Anyone with a link like this can read that calendar, so links are stored in Windows Credential Manager, not in a settings file.", 10, UI.Muted);

        var status = UI.Caption("", 11, UI.Muted); status.Margin = new Thickness(0, 10, 0, 0);
        Button? add = null, sync = null;
        string? message = null;
        void Refresh()
        {
            var feeds = ModGoogleCalendar.Feeds;
            string now = string.Join("|", feeds.Select(f => f.Id + f.Color));
            if (now != shape)
            {
                shape = now; list.Children.Clear(); captions.Clear();
                foreach (var feed in feeds) list.Children.Add(FeedRow(feed));
            }
            foreach (var feed in feeds) if (captions.TryGetValue(feed.Id, out var caption)) caption.Text = ModGoogleCalendar.FeedStatus(feed);
            listLabel.Visibility = list.Visibility = feeds.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            bool busy = ModGoogleCalendar.Syncing;
            status.Text = message ?? ModGoogleCalendar.StatusText;
            if (add != null) { add.Content = feeds.Count > 0 ? "Add calendar" : "Connect"; add.IsEnabled = !busy; }
            if (sync != null) { sync.Visibility = feeds.Count > 0 ? Visibility.Visible : Visibility.Collapsed; sync.IsEnabled = !busy; }
            linkLabel.Text = feeds.Count > 0 ? "Add another calendar: secret address in iCal format" : "Secret address in iCal format";
        }
        async void Add()
        {
            if (link.Password.Trim().Length == 0) { message = "Paste a secret address first."; Refresh(); return; }
            message = "Connecting…"; Refresh();
            var problem = await ModGoogleCalendar.AddAsync(link.Password);
            if (problem == null) link.Clear();
            message = problem; Refresh();   // an error stays until the next add or sync
        }
        add = UI.Button("Connect", Add, true);
        sync = UI.Button("Sync now", async () => { message = null; await ModGoogleCalendar.SyncAsync(); Refresh(); });
        foreach (var button in new[] { add, sync }) button.Margin = new Thickness(0, 0, 8, 0);
        var buttons = UI.Row(add, sync); buttons.Margin = new Thickness(0, 10, 0, 0);
        link.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Add(); e.Handled = true; } };

        void Changed() => Dispatcher.BeginInvoke(new Action(() => { if (message != "Connecting…") Refresh(); }));
        ModGoogleCalendar.Changed += Changed;
        Closed += (_, _) => ModGoogleCalendar.Changed -= Changed;
        Refresh();

        page.Children.Add(Section("Google Calendar", intro, steps, open, listLabel, list, linkLabel, linkFrame, privacy, buttons, status));
    }
}
