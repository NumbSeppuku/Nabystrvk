// ─────────────────────────────────────────────────────────────────────────────
// MOD: read-only Google Calendar sync through the calendar's private iCal link
// ("Secret address in iCal format"). Works with any iCal (.ics) link.
//   • Several calendars (one link each), each with a name and colour.
//   • Links are kept in Windows Credential Manager; only names and colours go
//     to %LOCALAPPDATA%\NabyScape\mod-calendars.json.
//   • Every 10 minutes (and on demand) the feed is fetched and expanded into
//     CalendarEvent objects for roughly the past 2 months and the next 6.
//   • Events appear next to local ones through the DayEvents hook; they are
//     never written into NabyScape's own calendar store.
// Supported: time zones (TZID / UTC / floating), all-day and multi-day events,
// RRULE DAILY/WEEKLY/MONTHLY/YEARLY with INTERVAL, COUNT, UNTIL, BYDAY (incl.
// "2TU"/"-1FR"), BYMONTHDAY, EXDATE, edited single occurrences (RECURRENCE-ID)
// and cancelled events.
// ─────────────────────────────────────────────────────────────────────────────
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace NabyScape;

internal sealed class ModCalendarFeed
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Color { get; set; } = "";
    [JsonIgnore] public List<CalendarEvent> Events = new();
    [JsonIgnore] public HashSet<string> AllDay = new();
    [JsonIgnore] public string Error = "";
    [JsonIgnore] public DateTime? LastSync;
    [JsonIgnore] public string DisplayName => Name.Trim().Length > 0 ? Name.Trim() : "Calendar";
}

internal static class ModGoogleCalendar
{
    private const string LegacyKeyId = "6f1c2b9e4d7a4e0f9b3c8a5d2e7f1a64"; // single-link version; migrated to the first feed
    public static readonly string[] Palette = { "#99A6C3", "#DCC7AE", "#A7C4B5", "#C9A9C7", "#D7A6A0", "#B8C08F" };
    private static readonly IAssistantKeys keys = new AssistantKeys();   // link per feed: NabyScape/Assistant/<feed id>
    private static readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = TimeSpan.FromSeconds(30) };
    private static readonly string StorePath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NabyScape", "mod-calendars.json");
    private static List<ModCalendarFeed>? feeds;
    private static List<CalendarEvent> events = new();
    private static HashSet<string> allDay = new();
    private static DispatcherTimer? timer;

    public static IReadOnlyList<CalendarEvent> Events => events;
    public static IReadOnlyList<ModCalendarFeed> Feeds => Store;
    public static event Action? Changed;
    public static bool Syncing { get; private set; }
    public static bool Connected => Store.Count > 0;
    public static bool IsGoogle(CalendarEvent item) => item.Id.StartsWith("gcal:", StringComparison.Ordinal);
    public static bool IsAllDay(CalendarEvent item) => allDay.Contains(item.Id);

    public static ModCalendarFeed? FeedOf(CalendarEvent item)
    {
        if (!IsGoogle(item)) return null;
        int end = item.Id.IndexOf(':', 5);
        if (end < 0) return null;
        var id = item.Id[5..end];
        return Store.FirstOrDefault(f => f.Id == id);
    }
    public static string? ColorOf(CalendarEvent item) => FeedOf(item)?.Color;

    // ── feed list (names and colours only; links live in Credential Manager) ──
    private static List<ModCalendarFeed> Store
    {
        get
        {
            if (feeds != null) return feeds;
            feeds = new();
            try { if (System.IO.File.Exists(StorePath)) feeds = JsonSerializer.Deserialize<List<ModCalendarFeed>>(System.IO.File.ReadAllText(StorePath)) ?? new(); }
            catch { feeds = new(); }
            feeds.RemoveAll(f => !Guid.TryParseExact(f.Id, "N", out _));
            if (!System.IO.File.Exists(StorePath))
            {
                bool legacy; try { legacy = keys.Exists(LegacyKeyId); } catch { legacy = false; }
                if (legacy) { feeds.Add(new ModCalendarFeed { Id = LegacyKeyId, Name = "", Color = Palette[0] }); Save(); }
            }
            foreach (var f in feeds) if (!f.Color.StartsWith('#')) f.Color = Palette[0];
            return feeds;
        }
    }

    private static void Save()
    {
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(StorePath)!);
            System.IO.File.WriteAllText(StorePath, JsonSerializer.Serialize(Store, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private static void Rebuild()
    {
        var list = Store.SelectMany(f => f.Events).ToList();
        list.Sort((a, b) => a.Start.CompareTo(b.Start));
        events = list;
        allDay = Store.SelectMany(f => f.AllDay).ToHashSet();
    }

    private static string NextColor()
    {
        var used = Store.Select(f => f.Color).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Palette.FirstOrDefault(c => !used.Contains(c)) ?? Palette[Store.Count % Palette.Length];
    }

    public static void Rename(ModCalendarFeed feed, string name)
    {
        name = name.Trim(); if (name.Length > 60) name = name[..60];
        if (feed.Name == name) return;
        feed.Name = name; Save(); Changed?.Invoke();
    }

    public static void CycleColor(ModCalendarFeed feed)
    {
        int index = Array.FindIndex(Palette, c => c.Equals(feed.Color, StringComparison.OrdinalIgnoreCase));
        feed.Color = Palette[(index + 1) % Palette.Length]; Save(); Changed?.Invoke();
    }

    public static void Remove(ModCalendarFeed feed)
    {
        try { keys.Remove(feed.Id); } catch { }
        Store.Remove(feed); Save(); Rebuild(); Changed?.Invoke();
    }

    // ── status text ──
    public static string StatusText
    {
        get
        {
            if (!Connected) return "No calendars connected.";
            if (Syncing) return "Syncing…";
            int failed = Store.Count(f => f.Error.Length > 0);
            var last = Store.Select(f => f.LastSync).Where(d => d != null).DefaultIfEmpty(null).Max();
            string count = $"{Store.Count} calendar{(Store.Count == 1 ? "" : "s")} · {events.Count} event{(events.Count == 1 ? "" : "s")}";
            if (failed > 0) return $"{count} · {failed} couldn't sync";
            return last is DateTime when ? $"{count} · synced {Ago(when)}" : count;
        }
    }

    public static string FeedStatus(ModCalendarFeed feed) =>
        feed.Error.Length > 0 ? "Couldn't sync: " + feed.Error :
        feed.LastSync == null ? (Syncing ? "Syncing…" : "Not synced yet") :
        $"{feed.Events.Count} event{(feed.Events.Count == 1 ? "" : "s")}";

    private static string Ago(DateTime when)
    {
        var span = DateTime.Now - when;
        return span.TotalMinutes < 1 ? "just now" : span.TotalMinutes < 60 ? $"{(int)span.TotalMinutes} min ago" : when.ToString("HH:mm");
    }

    // Called once from the island when utilities start.
    public static void Start()
    {
        if (timer != null) return;
        timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
        timer.Tick += async (_, _) => await SyncAsync();
        timer.Start();
        _ = SyncAsync();
    }

    public static string? Normalize(string link, out Uri? uri)
    {
        link = link.Trim();
        if (link.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) link = "https://" + link["webcal://".Length..];
        if (!Uri.TryCreate(link, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps)
            return "Paste the full link. It starts with https://calendar.google.com/calendar/ical/…";
        return null;
    }

    // Adds a calendar. Returns null on success, otherwise a message for the user.
    public static async Task<string?> AddAsync(string link)
    {
        if (Normalize(link, out var uri) is string problem) return problem;
        foreach (var existing in Store)
        {
            string? saved; try { saved = keys.Read(existing.Id); } catch { saved = null; }
            if (saved != null && saved.Equals(uri!.AbsoluteUri, StringComparison.Ordinal)) return $"That calendar is already connected as \"{existing.DisplayName}\".";
        }
        var feed = new ModCalendarFeed { Id = Guid.NewGuid().ToString("N"), Color = NextColor() };
        try
        {
            Syncing = true; Changed?.Invoke();
            var parsed = await FetchAsync(uri!, feed.Id);
            keys.Write(feed.Id, uri!.AbsoluteUri);
            feed.Name = parsed.Name.Length > 0 ? parsed.Name : $"Calendar {Store.Count + 1}";
            if (feed.Name.Length > 60) feed.Name = feed.Name[..60];
            feed.Events = parsed.Events; feed.AllDay = parsed.AllDay; feed.LastSync = DateTime.Now;
            Store.Add(feed); Save(); Rebuild();
            return null;
        }
        catch (Exception ex) { return Friendly(ex); }
        finally { Syncing = false; Changed?.Invoke(); }
    }

    public static async Task SyncAsync()
    {
        if (Syncing || Store.Count == 0) return;
        Syncing = true; Changed?.Invoke();
        try
        {
            bool renamed = false;
            await Task.WhenAll(Store.ToList().Select(async feed =>
            {
                string? link; try { link = keys.Read(feed.Id); } catch { link = null; }
                if (string.IsNullOrEmpty(link) || !Uri.TryCreate(link, UriKind.Absolute, out var uri)) { feed.Error = "The saved link is missing. Remove this calendar and add it again."; return; }
                try
                {
                    var parsed = await FetchAsync(uri, feed.Id);
                    feed.Events = parsed.Events; feed.AllDay = parsed.AllDay; feed.LastSync = DateTime.Now; feed.Error = "";
                    if (feed.Name.Length == 0 && parsed.Name.Length > 0) { feed.Name = parsed.Name.Length > 60 ? parsed.Name[..60] : parsed.Name; renamed = true; }
                }
                catch (Exception ex) { feed.Error = Friendly(ex); }   // keep that calendar's last good events
            }));
            if (renamed) Save();
            Rebuild();
        }
        finally { Syncing = false; Changed?.Invoke(); }
    }

    private static string Friendly(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized } =>
            "Google didn't accept that link. Copy the \"Secret address in iCal format\" again (it changes if you reset it).",
        HttpRequestException => "No connection to Google right now.",
        TaskCanceledException => "Google took too long to answer.",
        FormatException f => f.Message,
        ArgumentException => "That link is too long to store.",
        _ => ex.Message
    };

    private static async Task<(List<CalendarEvent> Events, HashSet<string> AllDay, string Name)> FetchAsync(Uri uri, string feedId)
    {
        using var response = await http.GetAsync(uri);
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync();
        if (!text.TrimStart().StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
            throw new FormatException("That link isn't a calendar feed. Use the \"Secret address in iCal format\".");
        var from = DateTime.Today.AddDays(-60);
        return await Task.Run(() => IcsParser.Parse(text, from, from.AddDays(60 + 180), $"gcal:{feedId}:"));
    }
}

internal static class IcsParser
{
    private sealed record Prop(string Name, Dictionary<string, string> Params, string Value);
    private sealed class Raw
    {
        public string Uid = "", Summary = "", Url = "", Status = "";
        public Prop? Start, End, RecurrenceId; public string? Duration, RRule;
        public List<Prop> ExDates = new();
    }

    public static (List<CalendarEvent> Events, HashSet<string> AllDay, string Name) Parse(string text, DateTime windowStart, DateTime windowEnd, string idPrefix)
    {
        var raws = new List<Raw>();
        string name = "";
        Raw? current = null;
        foreach (var line in Unfold(text))
        {
            if (line.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase)) { current = new Raw(); continue; }
            if (line.Equals("END:VEVENT", StringComparison.OrdinalIgnoreCase)) { if (current != null) raws.Add(current); current = null; continue; }
            if (ParseLine(line) is not Prop prop) continue;
            if (current == null) { if (prop.Name == "X-WR-CALNAME") name = Unescape(prop.Value).Trim(); continue; }
            switch (prop.Name)
            {
                case "UID": current.Uid = prop.Value; break;
                case "SUMMARY": current.Summary = Unescape(prop.Value); break;
                case "DTSTART": current.Start = prop; break;
                case "DTEND": current.End = prop; break;
                case "DURATION": current.Duration = prop.Value; break;
                case "RRULE": current.RRule = prop.Value; break;
                case "EXDATE": current.ExDates.Add(prop); break;
                case "RECURRENCE-ID": current.RecurrenceId = prop; break;
                case "STATUS": current.Status = prop.Value.ToUpperInvariant(); break;
                case "X-GOOGLE-CONFERENCE": current.Url = prop.Value; break;
                case "URL": if (current.Url.Length == 0) current.Url = prop.Value; break;
            }
        }

        // Edited/cancelled single occurrences replace the generated one with the same original start.
        var overridden = new HashSet<(string, DateTimeOffset)>();
        foreach (var raw in raws.Where(r => r.RecurrenceId != null))
            if (ToInstant(raw.RecurrenceId!, out _) is DateTimeOffset original) overridden.Add((raw.Uid, original));

        var list = new List<CalendarEvent>();
        var allDay = new HashSet<string>();
        var windowStartOffset = new DateTimeOffset(windowStart);
        var windowEndOffset = new DateTimeOffset(windowEnd);
        foreach (var raw in raws)
        {
            if (raw.Status == "CANCELLED" || raw.Start == null) continue;
            if (ToInstant(raw.Start, out bool isDate) is not DateTimeOffset start) continue;
            TimeSpan length = raw.End != null && ToInstant(raw.End, out _) is DateTimeOffset end ? end - start
                : raw.Duration != null && TryDuration(raw.Duration, out var duration) ? duration
                : isDate ? TimeSpan.FromDays(1) : TimeSpan.FromHours(1);
            if (length <= TimeSpan.Zero) length = isDate ? TimeSpan.FromDays(1) : TimeSpan.FromMinutes(1);
            string title = raw.Summary.Trim().Length > 0 ? raw.Summary.Trim() : "(No title)";
            if (title.Length > 120) title = title[..120];
            string url = raw.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? raw.Url : "";

            IEnumerable<DateTimeOffset> starts = raw.RRule != null && raw.RecurrenceId == null
                ? Expand(raw, start, isDate, windowEndOffset, overridden)
                : new[] { start };
            foreach (var occurrence in starts)
            {
                var finish = occurrence + length;
                if (finish <= windowStartOffset || occurrence >= windowEndOffset) continue;
                var item = new CalendarEvent { Id = $"{idPrefix}{raw.Uid}:{occurrence.UtcTicks}", Title = title, Start = occurrence, End = finish, MeetingUrl = url };
                list.Add(item);
                if (isDate) allDay.Add(item.Id);
                if (list.Count >= 2000) break;
            }
        }
        list.Sort((a, b) => a.Start.CompareTo(b.Start));
        return (list, allDay, name);
    }

    // ── recurrence ─────────────────────────────────────────────────────────────
    private static IEnumerable<DateTimeOffset> Expand(Raw raw, DateTimeOffset first, bool isDate, DateTimeOffset windowEnd, HashSet<(string, DateTimeOffset)> overridden)
    {
        var rule = raw.RRule!.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0].ToUpperInvariant(), p => p[1].ToUpperInvariant());
        string freq = rule.GetValueOrDefault("FREQ", "");
        int interval = int.TryParse(rule.GetValueOrDefault("INTERVAL"), out var n) && n > 0 ? n : 1;
        int? count = int.TryParse(rule.GetValueOrDefault("COUNT"), out var c) ? c : null;
        DateTimeOffset? until = rule.TryGetValue("UNTIL", out var u) && ToInstant(new Prop("UNTIL", new(), u), out _) is DateTimeOffset untilValue ? untilValue : null;
        var byDay = rule.TryGetValue("BYDAY", out var days) ? days.Split(',').Select(ParseByDay).Where(d => d.Day != null).ToList() : new();
        var byMonthDay = rule.TryGetValue("BYMONTHDAY", out var md) ? md.Split(',').Select(v => int.TryParse(v, out var x) ? x : 0).Where(x => x != 0).ToList() : new();

        var zone = ZoneOf(raw.Start!, isDate);
        var wallStart = TimeZoneInfo.ConvertTime(first, zone).DateTime;
        var time = wallStart.TimeOfDay;
        var exdates = raw.ExDates.SelectMany(e => e.Value.Split(',').Select(v => ToInstant(e with { Value = v }, out _))).OfType<DateTimeOffset>().ToHashSet();

        int produced = 0;
        for (int period = 0; period < 5000; period++)
        {
            List<DateTime> dates = new();
            var anchor = wallStart.Date;
            switch (freq)
            {
                case "DAILY": dates.Add(anchor.AddDays((double)period * interval)); break;
                case "WEEKLY":
                {
                    var weekStart = anchor.AddDays(-(((int)anchor.DayOfWeek + 6) % 7)).AddDays(7.0 * period * interval);
                    var wanted = byDay.Count > 0 ? byDay.Select(d => d.Day!.Value) : new[] { anchor.DayOfWeek };
                    dates.AddRange(wanted.Select(d => weekStart.AddDays(((int)d + 6) % 7)).OrderBy(d => d));
                    break;
                }
                case "MONTHLY":
                {
                    var month = new DateTime(anchor.Year, anchor.Month, 1).AddMonths(period * interval);
                    if (byDay.Count > 0) dates.AddRange(byDay.SelectMany(d => NthWeekdays(month, d.Day!.Value, d.Ordinal)));
                    else foreach (var day in byMonthDay.Count > 0 ? byMonthDay : new List<int> { anchor.Day })
                    {
                        int last = DateTime.DaysInMonth(month.Year, month.Month);
                        int actual = day > 0 ? day : last + day + 1;
                        if (actual >= 1 && actual <= last) dates.Add(month.AddDays(actual - 1));
                    }
                    dates.Sort();
                    break;
                }
                case "YEARLY":
                {
                    int year = anchor.Year + period * interval;
                    if (anchor.Month != 2 || anchor.Day != 29 || DateTime.IsLeapYear(year)) dates.Add(new DateTime(year, anchor.Month, anchor.Day));
                    break;
                }
                default: yield return first; yield break;
            }
            foreach (var date in dates)
            {
                if (date < anchor) continue;
                var wall = date + time;
                if (zone.IsInvalidTime(wall)) wall = wall.AddHours(1);
                var occurrence = new DateTimeOffset(wall, zone.GetUtcOffset(wall));
                if (until is DateTimeOffset limit && occurrence > limit) yield break;
                if (count is int max && produced >= max) yield break;
                produced++;
                if (occurrence > windowEnd) yield break;
                if (exdates.Contains(occurrence) || overridden.Contains((raw.Uid, occurrence))) continue;
                yield return occurrence;
            }
        }
    }

    private static (DayOfWeek? Day, int Ordinal) ParseByDay(string value)
    {
        value = value.Trim();
        if (value.Length < 2) return (null, 0);
        DayOfWeek? day = value[^2..] switch { "MO" => DayOfWeek.Monday, "TU" => DayOfWeek.Tuesday, "WE" => DayOfWeek.Wednesday, "TH" => DayOfWeek.Thursday, "FR" => DayOfWeek.Friday, "SA" => DayOfWeek.Saturday, "SU" => DayOfWeek.Sunday, _ => null };
        int ordinal = value.Length > 2 && int.TryParse(value[..^2], out var o) ? o : 0;
        return (day, ordinal);
    }

    private static IEnumerable<DateTime> NthWeekdays(DateTime month, DayOfWeek day, int ordinal)
    {
        var all = Enumerable.Range(0, DateTime.DaysInMonth(month.Year, month.Month)).Select(i => month.AddDays(i)).Where(d => d.DayOfWeek == day).ToList();
        if (ordinal == 0) return all;
        int index = ordinal > 0 ? ordinal - 1 : all.Count + ordinal;
        return index >= 0 && index < all.Count ? new[] { all[index] } : Array.Empty<DateTime>();
    }

    // ── values ─────────────────────────────────────────────────────────────────
    private static IEnumerable<string> Unfold(string text)
    {
        var builder = new StringBuilder();
        foreach (var rawLine in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (rawLine.Length > 0 && (rawLine[0] == ' ' || rawLine[0] == '\t')) { builder.Append(rawLine, 1, rawLine.Length - 1); continue; }
            if (builder.Length > 0) yield return builder.ToString();
            builder.Clear().Append(rawLine);
        }
        if (builder.Length > 0) yield return builder.ToString();
    }

    private static Prop? ParseLine(string line)
    {
        int colon = -1; bool quoted = false;
        for (int i = 0; i < line.Length; i++) { if (line[i] == '"') quoted = !quoted; else if (line[i] == ':' && !quoted) { colon = i; break; } }
        if (colon <= 0) return null;
        var head = line[..colon].Split(';');
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in head.Skip(1)) { var kv = p.Split('=', 2); if (kv.Length == 2) parameters[kv[0]] = kv[1].Trim('"'); }
        return new Prop(head[0].ToUpperInvariant(), parameters, line[(colon + 1)..]);
    }

    private static string Unescape(string value) =>
        value.Replace("\\n", "\n").Replace("\\N", "\n").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\");

    private static TimeZoneInfo ZoneOf(Prop prop, bool isDate)
    {
        if (isDate || !prop.Params.TryGetValue("TZID", out var id)) return prop.Value.EndsWith("Z", StringComparison.OrdinalIgnoreCase) ? TimeZoneInfo.Utc : TimeZoneInfo.Local;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch
        {
            if (TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out var windows)) try { return TimeZoneInfo.FindSystemTimeZoneById(windows); } catch { }
            return TimeZoneInfo.Local;
        }
    }

    private static DateTimeOffset? ToInstant(Prop prop, out bool isDate)
    {
        var value = prop.Value.Trim();
        isDate = prop.Params.TryGetValue("VALUE", out var kind) && kind.Equals("DATE", StringComparison.OrdinalIgnoreCase) || value.Length == 8;
        if (isDate)
        {
            if (!DateTime.TryParseExact(value[..Math.Min(8, value.Length)], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return null;
            return new DateTimeOffset(date, TimeZoneInfo.Local.GetUtcOffset(date));
        }
        bool utc = value.EndsWith("Z", StringComparison.OrdinalIgnoreCase);
        if (!DateTime.TryParseExact(value.TrimEnd('Z', 'z'), new[] { "yyyyMMdd'T'HHmmss", "yyyyMMdd'T'HHmm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var wall)) return null;
        if (utc) return new DateTimeOffset(DateTime.SpecifyKind(wall, DateTimeKind.Unspecified), TimeSpan.Zero);
        var zone = ZoneOf(prop, false);
        if (zone.IsInvalidTime(wall)) wall = wall.AddHours(1);
        return new DateTimeOffset(wall, zone.GetUtcOffset(wall));
    }

    private static bool TryDuration(string value, out TimeSpan duration)
    {
        duration = TimeSpan.Zero;
        var match = System.Text.RegularExpressions.Regex.Match(value.Trim(), @"^([+-])?P(?:(\d+)W)?(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:(\d+)S)?)?$");
        if (!match.Success) return false;
        int Part(int i) => match.Groups[i].Success ? int.Parse(match.Groups[i].Value) : 0;
        duration = new TimeSpan(Part(2) * 7 + Part(3), Part(4), Part(5), Part(6));
        if (match.Groups[1].Value == "-") duration = -duration;
        return true;
    }
}

public sealed partial class OverlayWindow
{
    // Hooked from InitializeUtilities: refresh the calendar page when Google events change.
    private void ModStartGoogleCalendar()
    {
        ModGoogleCalendar.Changed += () => { if (!ModGoogleCalendar.Syncing) CalendarChanged(); };
        ModGoogleCalendar.Start();
    }

    // Hooked from CalendarAgendaEvent: Google events can't be deleted here, and all-day
    // events read "All day" instead of 00:00.
    private static void ModDecorateAgendaEvent(CalendarEvent item, TextBlock time, TextBlock range, FrameworkElement actions)
    {
        if (!ModGoogleCalendar.IsGoogle(item)) return;
        actions.Visibility = Visibility.Collapsed;
        var feed = ModGoogleCalendar.FeedOf(item);
        time.ToolTip = range.ToolTip = "From " + (feed?.DisplayName ?? "Google Calendar");
        if (feed != null && time.Parent is Grid row)
            foreach (var rail in row.Children.OfType<Border>().Where(b => Grid.GetColumn(b) == 1)) rail.Background = UI.Brush(feed.Color);
        if (ModGoogleCalendar.IsAllDay(item))
        {
            time.Text = "All day";
            var last = item.End.LocalDateTime.AddDays(-1).Date;
            range.Text = last <= item.Start.LocalDateTime.Date ? "All day" : $"{item.Start.LocalDateTime:MMM d} – {last:MMM d}";
        }
    }

    private static string ModEventTimes(CalendarEvent item) =>
        ModGoogleCalendar.IsAllDay(item) ? "All day" : item.Start.ToLocalTime().ToString("HH:mm") + " – " + item.End.ToLocalTime().ToString("HH:mm");
    private static string ModEventColor(CalendarEvent item) => ModGoogleCalendar.ColorOf(item) ?? CalendarAccent;
    private static string ModEventStart(CalendarEvent item) =>
        ModGoogleCalendar.IsAllDay(item) ? "All day" : item.Start.ToLocalTime().ToString("HH:mm");
}
