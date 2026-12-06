// ─────────────────────────────────────────────────────────────────────────────
// MOD: "Google Calendar" card on Settings → Widgets & tools. Paste the calendar's
// secret iCal link to show Google (and phone) events on the island. Read-only.
// Hooked from SettingsWindow.ContentSettings().
// ─────────────────────────────────────────────────────────────────────────────
using System;
using System.Windows;
using System.Windows.Controls;

namespace NabyScape;

public sealed partial class SettingsWindow
{
    private void GoogleCalendarSettings()
    {
        var intro = UI.Caption("Show events from Google Calendar, including ones you add on your phone, on the island's calendar. Read-only: events you add on the island stay on this PC.", 11, UI.Muted);
        var steps = UI.Caption("1. Open Google Calendar settings (button below).\n2. Under Settings for my calendars, choose your calendar, then Integrate calendar.\n3. Copy Secret address in iCal format and paste it here.", 11, UI.Muted);
        steps.Margin = new Thickness(0, 8, 0, 0);
        var open = UI.Button("Open Google Calendar settings", () =>
        {
            try { ShortcutService.Open(new() { Target = "https://calendar.google.com/calendar/r/settings" }); }
            catch (Exception ex) { app.Notify("Could not open the browser", ex.Message); }
        });

        var linkLabel = UI.Caption("Secret address in iCal format", 12); linkLabel.Margin = new Thickness(0, 14, 0, 4);
        var link = new PasswordBox { MaxLength = 2048, Background = System.Windows.Media.Brushes.Transparent, Foreground = System.Windows.Media.Brushes.White, CaretBrush = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Padding = new Thickness(10, 7, 10, 7), FontSize = 12 };
        var linkFrame = new Border { Child = link, Background = UI.Brush("#14161A"), BorderBrush = UI.Brush("#30343B"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 6) };
        UI.Named(link, "Google Calendar secret iCal address");
        var privacy = UI.Caption("Anyone with this link can read your calendar, so it's stored in Windows Credential Manager, not in a settings file.", 10, UI.Muted);

        var status = UI.Caption("", 11, UI.Muted); status.Margin = new Thickness(0, 10, 0, 0);
        Button? connect = null, sync = null, disconnect = null;
        void Refresh()
        {
            bool connected = ModGoogleCalendar.Connected, busy = ModGoogleCalendar.Syncing;
            status.Text = ModGoogleCalendar.StatusText;
            if (connect != null) { connect.Content = connected ? "Replace link" : "Connect"; connect.IsEnabled = !busy; }
            if (sync != null) { sync.Visibility = connected ? Visibility.Visible : Visibility.Collapsed; sync.IsEnabled = !busy; }
            if (disconnect != null) disconnect.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
            linkLabel.Text = connected ? "Replace with a new secret address" : "Secret address in iCal format";
        }
        async void Connect()
        {
            if (link.Password.Trim().Length == 0) { status.Text = "Paste the secret address first."; return; }
            status.Text = "Connecting…";
            var problem = await ModGoogleCalendar.ConnectAsync(link.Password);
            if (problem == null) link.Clear();
            Refresh();
            if (problem != null) status.Text = problem;
        }
        connect = UI.Button("Connect", Connect, true);
        sync = UI.Button("Sync now", async () => { await ModGoogleCalendar.SyncAsync(); Refresh(); });
        disconnect = UI.Button("Disconnect", () => { ModGoogleCalendar.Disconnect(); Refresh(); });
        foreach (var button in new[] { connect, sync, disconnect }) button.Margin = new Thickness(0, 0, 8, 0);
        var buttons = UI.Row(connect, sync, disconnect); buttons.Margin = new Thickness(0, 10, 0, 0);
        link.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { Connect(); e.Handled = true; } };

        void Changed() => Dispatcher.BeginInvoke(new Action(Refresh));
        ModGoogleCalendar.Changed += Changed;
        Closed += (_, _) => ModGoogleCalendar.Changed -= Changed;
        Refresh();

        page.Children.Add(Section("Google Calendar", intro, steps, open, linkLabel, linkFrame, privacy, buttons, status));
    }
}
