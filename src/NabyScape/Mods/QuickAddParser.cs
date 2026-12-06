// ─────────────────────────────────────────────────────────────────────────────
// MOD: parser for the calendar's quick-add box. Pure functions (no UI) so the
// rules are easy to test. Understands, in any order:
//   times    2:15 to 4pm · 2-4pm · 9–5 · 14:15 · 3pm · noon · from 10 till 11:30
//            "at 3" (bare numbers only after at/from or at the very start)
//            am/pm guessed: borrowed from the other end, else 1–6 pm, 7–11 am
//   length   for 30m · for 2h · for 1h30 · for 1.5 hours   (default 1 hour)
//   dates    today · tonight · tomorrow/tmr · fri · next tue · in 3 days ·
//            dec 25 · 25 dec · december 25th 2027 · 12/25 · 12/25/27 (month/day)
//            no date = the day selected in the calendar
//   repeats  every day · every weekday · every mon and wed · every other fri ·
//            daily · weekly · monthly   + until jan 30 · for 6 weeks
//   place    at studio · @ studio   (the last one; quote a title to keep "at": "Look at notes")
//   tasks    start with "-" or "todo" (e.g. "- buy strings fri at Guitar Center")
// No time at all = all-day event.
// ─────────────────────────────────────────────────────────────────────────────
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace NabyScape;

internal sealed class ModQuickResult
{
    public bool IsTask;
    public string Title = "", Location = "";
    public DateTime Day;
    public bool HasDate;
    public TimeSpan? Start, End, Duration;
    public string Repeat = "";              // "", daily, weekly, monthly
    public int Interval = 1;
    public List<DayOfWeek> RepeatDays = new();
    public DateTime? Until;
    public bool AllDay => Start == null;
    public DateTime StartTime => Day + (Start ?? TimeSpan.Zero);
    public DateTime EndTime =>
        Start is not TimeSpan start ? Day.AddDays(1) :
        End is TimeSpan end ? (end > start ? Day + end : Day.AddDays(1) + end) :
        Day + start + (Duration ?? TimeSpan.FromHours(1));
}

internal static class ModQuick
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Month = @"(?:jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|june?|july?|aug(?:ust)?|sept?(?:ember)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?)";
    private const string Weekday = @"(?:sun(?:day)?|mon(?:day)?|tue(?:s(?:day)?)?|wed(?:nesday)?|thu(?:r(?:s(?:day)?)?)?|fri(?:day)?|sat(?:urday)?)";
    private const string Time = @"(?<![\d/:.])(?:noon|midnight|\d{1,2}(?::\d{2})?(?:\s*(?:a\.?m\.?|p\.?m\.?|a|p)\b)?)(?![\d/:])";
    private const string Joiner = @"\s*(?:-|–|—|\bto\b|\btill\b|\btil\b|\buntil\b|\bthru\b)\s*";
    private static readonly string DatePattern =
        $@"(?:\b(?:on\s+)?(?:today|tonight|tomorrow|tmrw?|tmr)\b|\b(?:on\s+)?(?:next\s+|this\s+)?{Weekday}\b|\bin\s+\d+\s+(?:days?|weeks?)\b|" +
        $@"\b(?:on\s+)?{Month}\.?\s+\d{{1,2}}(?:st|nd|rd|th)?(?:,?\s+\d{{4}})?\b|\b(?:on\s+)?(?:the\s+)?\d{{1,2}}(?:st|nd|rd|th)?\s+(?:of\s+)?{Month}(?:,?\s+\d{{4}})?\b|" +
        @"(?<![\d:])\b(?:on\s+)?\d{1,2}/\d{1,2}(?:/\d{2,4})?\b)";

    private static readonly Regex TaskPrefix = new(@"^\s*(?:-|todo\b:?|task\b:?)\s*", Options);
    private static readonly Regex Quoted = new("[\"“”]([^\"“”]+)[\"“”]", Options);
    private static readonly Regex Repeat = new($@"\b(?:every\s+(?<other>other\s+)?(?<what>day|weekdays?|weekends?|week|month|{Weekday}(?:\s*(?:,|/|&|\band\b)\s*{Weekday})*)|(?<word>daily|weekly|monthly))\b", Options);
    private static readonly Regex Until = new($@"\buntil\s+(?<date>{DatePattern})|\bfor\s+(?<n>\d+)\s+(?<unit>weeks?|months?|days?)\b", Options);
    private static readonly Regex Date = new(DatePattern, Options);
    private static readonly Regex Length = new(@"\bfor\s+(?<n>\d+(?:\.\d+)?)\s*(?<unit>h|hrs?|hours?|m|mins?|minutes?)(?:\b|(?=\d))(?:\s*(?<m>\d+)\s*(?:m|mins?|minutes?)?\b)?", Options);
    private static readonly Regex Range = new($@"(?<lead>\b(?:from|at)\s+|@\s*)?(?<a>{Time}){Joiner}(?<b>{Time})", Options);
    private static readonly Regex Single = new($@"(?<lead>\b(?:at|from)\s+|@\s*)?(?<a>{Time})", Options);
    private static readonly Regex PlaceMark = new(@"(?:(?<=\s)|^)(?:@\s*|at\s+)", Options);

    // ── parse ──────────────────────────────────────────────────────────────────
    public static ModQuickResult Parse(string input, DateTime selectedDay, DateTime now)
    {
        var result = new ModQuickResult { Day = selectedDay.Date };
        var today = now.Date;
        string text = " " + input.Trim() + " ";

        // Quoted titles are kept literally.
        var quotes = new List<string>();
        text = Quoted.Replace(text, m => { quotes.Add(m.Groups[1].Value); return " \u0001" + (char)('A' + quotes.Count - 1) + " "; });

        var task = TaskPrefix.Match(text.TrimStart());
        if (task.Success)
        {
            result.IsTask = true;
            text = " " + text.TrimStart()[task.Length..];
        }

        bool tonight = Regex.IsMatch(text, @"\btonight\b", Options);

        if (!result.IsTask)
        {
            var repeat = Repeat.Match(text);
            if (repeat.Success)
            {
                ReadRepeat(repeat, result);
                text = Cut(text, repeat);
                var until = Until.Match(text);
                if (until.Success)
                {
                    if (until.Groups["date"].Success) result.Until = ReadDate(until.Groups["date"].Value, today);
                    else
                    {
                        int n = int.Parse(until.Groups["n"].Value);
                        string unit = until.Groups["unit"].Value.ToLowerInvariant();
                        result.Until = unit.StartsWith("week") ? today.AddDays(7 * n) : unit.StartsWith("month") ? today.AddMonths(n) : today.AddDays(n);
                    }
                    text = Cut(text, until);
                }
            }
        }

        // "SAT" in capitals is the exam, not Saturday.
        foreach (Match date in Date.Matches(text))
        {
            string word = Regex.Replace(date.Value, @"^\s*(?:on|next|this)\s+", "", Options).Trim();
            if (word.Length == 3 && word.All(char.IsUpper)) continue;
            if (ReadDate(date.Value, today) is not DateTime day) continue;
            result.Day = day; result.HasDate = true;
            text = Cut(text, date);
            break;
        }

        if (!result.IsTask)
        {
            var length = Length.Match(text);
            if (length.Success)
            {
                double n = double.Parse(length.Groups["n"].Value, CultureInfo.InvariantCulture);
                bool hours = length.Groups["unit"].Value.StartsWith("h", StringComparison.OrdinalIgnoreCase);
                var span = hours ? TimeSpan.FromHours(n) : TimeSpan.FromMinutes(n);
                if (hours && length.Groups["m"].Success) span += TimeSpan.FromMinutes(int.Parse(length.Groups["m"].Value));
                if (span > TimeSpan.Zero && span <= TimeSpan.FromHours(24)) result.Duration = span;
                text = Cut(text, length);
            }

            bool atStart(Match m) => text[..m.Index].Trim().Length == 0;
            foreach (Match range in Range.Matches(text))
            {
                var a = ReadClock(range.Groups["a"].Value); var b = ReadClock(range.Groups["b"].Value);
                if (a == null || b == null) continue;
                if (!(a.Value.Explicit || b.Value.Explicit || range.Groups["lead"].Success || atStart(range))) continue;
                (result.Start, result.End) = ResolveRange(a.Value, b.Value, tonight);
                text = Cut(text, range);
                break;
            }
            if (result.Start == null)
                foreach (Match single in Single.Matches(text))
                {
                    var a = ReadClock(single.Groups["a"].Value);
                    if (a == null) continue;
                    if (!(a.Value.Explicit || single.Groups["lead"].Success || atStart(single))) continue;
                    result.Start = ResolveSingle(a.Value, tonight);
                    text = Cut(text, single);
                    break;
                }
        }

        // The last "at …" / "@ …" is the place.
        var marks = PlaceMark.Matches(text);
        for (int i = marks.Count - 1; i >= 0; i--)
        {
            var mark = marks[i];
            string rest = text[(mark.Index + mark.Length)..].Trim().Trim(',', ';', '.');
            if (rest.Length == 0) continue;
            result.Location = Restore(rest, quotes).Trim();
            text = text[..mark.Index];
            break;
        }

        string title = Regex.Replace(text, @"\s+", " ").Trim();
        title = Regex.Replace(title, @"^(?:on|at|from|,|;|-|–)\s+|\s+(?:on|at|from|,|;|-|–)$|^[,;\-–]+|[,;\-–]+$", "", Options).Trim();
        result.Title = Restore(title, quotes).Trim();
        if (result.Title.Length > 120) result.Title = result.Title[..120];

        // Repeats start on the first matching day on/after the chosen day.
        if (result.Repeat == "weekly" && result.RepeatDays.Count > 0)
            for (int i = 0; i < 7 && !result.RepeatDays.Contains(result.Day.DayOfWeek); i++) result.Day = result.Day.AddDays(1);
        return result;
    }

    private static string Cut(string text, Match m) => text[..m.Index] + " " + text[(m.Index + m.Length)..];
    private static string Restore(string text, List<string> quotes) =>
        Regex.Replace(text, "\u0001([A-Z])", m => { int i = m.Groups[1].Value[0] - 'A'; return i < quotes.Count ? quotes[i] : ""; });

    private static void ReadRepeat(Match m, ModQuickResult result)
    {
        if (m.Groups["other"].Success) result.Interval = 2;
        string what = (m.Groups["what"].Success ? m.Groups["what"].Value : m.Groups["word"].Value).ToLowerInvariant();
        switch (what)
        {
            case "day": case "daily": result.Repeat = "daily"; break;
            case "week": case "weekly": result.Repeat = "weekly"; break;
            case "month": case "monthly": result.Repeat = "monthly"; break;
            case "weekday": case "weekdays": result.Repeat = "weekly"; result.RepeatDays.AddRange(new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }); break;
            case "weekend": case "weekends": result.Repeat = "weekly"; result.RepeatDays.AddRange(new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }); break;
            default:
                result.Repeat = "weekly";
                foreach (Match d in Regex.Matches(what, Weekday, Options)) if (DayOf(d.Value) is DayOfWeek w && !result.RepeatDays.Contains(w)) result.RepeatDays.Add(w);
                break;
        }
    }

    private static DayOfWeek? DayOf(string word) => word.Length < 2 ? null : word[..2].ToLowerInvariant() switch
    {
        "su" => DayOfWeek.Sunday, "mo" => DayOfWeek.Monday, "tu" => DayOfWeek.Tuesday, "we" => DayOfWeek.Wednesday,
        "th" => DayOfWeek.Thursday, "fr" => DayOfWeek.Friday, "sa" => DayOfWeek.Saturday, _ => null
    };

    private static int? MonthOf(string word)
    {
        string[] names = { "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec" };
        int i = Array.IndexOf(names, word.Length >= 3 ? word[..3].ToLowerInvariant() : "");
        return i >= 0 ? i + 1 : null;
    }

    // Reads one date expression (as matched by DatePattern).
    internal static DateTime? ReadDate(string value, DateTime today)
    {
        string v = Regex.Replace(value.Trim().ToLowerInvariant(), @"^on\s+|^the\s+", "").Trim();
        v = Regex.Replace(v, @"^the\s+", "");
        if (v is "today" or "tonight") return today;
        if (v is "tomorrow" or "tmr" or "tmrw" or "tmw") return today.AddDays(1);
        var rel = Regex.Match(v, @"^in\s+(\d+)\s+(day|week)");
        if (rel.Success) { int n = int.Parse(rel.Groups[1].Value); return n > 3650 ? null : today.AddDays(rel.Groups[2].Value == "week" ? 7 * n : n); }
        var wd = Regex.Match(v, $@"^(?:(next|this)\s+)?({Weekday})$", Options);
        if (wd.Success && DayOf(wd.Groups[2].Value) is DayOfWeek target)
        {
            int ahead = ((int)target - (int)today.DayOfWeek + 7) % 7;
            if (wd.Groups[1].Value == "next" && ahead == 0) ahead = 7;
            return today.AddDays(ahead);
        }
        int? month = null, day = null, year = null;
        var md = Regex.Match(v, $@"^({Month})\.?\s+(\d{{1,2}})(?:st|nd|rd|th)?(?:,?\s+(\d{{4}}))?$", Options);
        var dm = Regex.Match(v, $@"^(\d{{1,2}})(?:st|nd|rd|th)?\s+(?:of\s+)?({Month})(?:,?\s+(\d{{4}}))?$", Options);
        var num = Regex.Match(v, @"^(\d{1,2})/(\d{1,2})(?:/(\d{2,4}))?$");
        if (md.Success) { month = MonthOf(md.Groups[1].Value); day = int.Parse(md.Groups[2].Value); if (md.Groups[3].Success) year = int.Parse(md.Groups[3].Value); }
        else if (dm.Success) { month = MonthOf(dm.Groups[2].Value); day = int.Parse(dm.Groups[1].Value); if (dm.Groups[3].Success) year = int.Parse(dm.Groups[3].Value); }
        else if (num.Success) { month = int.Parse(num.Groups[1].Value); day = int.Parse(num.Groups[2].Value); if (num.Groups[3].Success) { year = int.Parse(num.Groups[3].Value); if (year < 100) year += 2000; } }
        if (month is not int mo || day is not int d || mo < 1 || mo > 12 || d < 1) return null;
        int y = year ?? today.Year;
        if (y < 1900 || y > 9998 || d > DateTime.DaysInMonth(y, mo)) return null;
        var date = new DateTime(y, mo, d);
        if (year == null && date < today && d <= DateTime.DaysInMonth(y + 1, mo)) date = new DateTime(y + 1, mo, d);   // "dec 1" in mid-December → next year
        return date;
    }

    // ── times ──────────────────────────────────────────────────────────────────
    internal readonly record struct Clock(int Hour, int Minute, char Meridiem, bool Colon, bool Explicit);

    private static Clock? ReadClock(string value)
    {
        string v = value.Trim().ToLowerInvariant().Replace(".", "").Replace(" ", "");
        if (v == "noon") return new Clock(12, 0, 'p', true, true);
        if (v == "midnight") return new Clock(0, 0, 'a', true, true);
        var m = Regex.Match(v, @"^(\d{1,2})(?::(\d{2}))?(am|pm|a|p)?$");
        if (!m.Success) return null;
        int hour = int.Parse(m.Groups[1].Value), minute = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
        char meridiem = m.Groups[3].Success ? m.Groups[3].Value[0] : ' ';
        if (minute > 59 || hour > 23 || meridiem != ' ' && (hour < 1 || hour > 12)) return null;
        bool twentyFour = hour == 0 || hour >= 13 || m.Groups[1].Value.Length == 2 && m.Groups[1].Value[0] == '0';
        return new Clock(hour, minute, twentyFour ? 'h' : meridiem, m.Groups[2].Success, meridiem != ' ' || m.Groups[2].Success || twentyFour);
    }

    private static TimeSpan With(Clock c, char meridiem)
    {
        int h = c.Hour;
        if (c.Meridiem == 'h') return new TimeSpan(h, c.Minute, 0);
        if (meridiem == 'p' && h < 12) h += 12;
        if (meridiem == 'a' && h == 12) h = 0;
        return new TimeSpan(h, c.Minute, 0);
    }

    private static char Guess(Clock c, bool tonight) => c.Meridiem != ' ' ? c.Meridiem : tonight ? 'p' : c.Hour == 12 || c.Hour <= 6 ? 'p' : 'a';

    private static TimeSpan ResolveSingle(Clock c, bool tonight) => With(c, Guess(c, tonight));

    private static (TimeSpan, TimeSpan) ResolveRange(Clock a, Clock b, bool tonight)
    {
        TimeSpan start, end;
        if (a.Meridiem == ' ' && b.Meridiem is 'a' or 'p')
        {
            end = With(b, b.Meridiem);
            start = With(a, b.Meridiem);
            if (start >= end) start = With(a, b.Meridiem == 'p' ? 'a' : 'p');
        }
        else
        {
            start = With(a, Guess(a, tonight));
            char m = a.Meridiem is 'a' or 'p' ? a.Meridiem : start.Hours >= 12 ? 'p' : 'a';
            end = With(b, b.Meridiem != ' ' ? b.Meridiem : m);
            if (end <= start && b.Meridiem == ' ' && end.Add(TimeSpan.FromHours(12)) > start && end.Hours < 12) end = end.Add(TimeSpan.FromHours(12));
        }
        return (start, end);
    }

    private static TimeSpan Wrap(TimeSpan time) => time.TotalHours >= 24 ? time - TimeSpan.FromHours(24) : time;

    internal static string FormatClock(TimeSpan time)
    {
        int h = time.Hours % 12; if (h == 0) h = 12;
        string suffix = time.Hours < 12 ? "am" : "pm";
        return time.Minutes == 0 ? $"{h}{suffix}" : $"{h}:{time.Minutes:00}{suffix}";
    }

    // ── prediction ─────────────────────────────────────────────────────────────
    // Text is a completion Tab can accept; a Hint is only a reminder of the format.
    internal readonly record struct Ghost(string Text, bool Hint);

    private static readonly string[] Keywords =
    {
        "today", "tonight", "tomorrow", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday",
        "january", "february", "march", "april", "june", "july", "august", "september", "october", "november", "december",
        "every", "until", "weekdays", "weekends", "daily", "weekly", "monthly", "next", "noon", "midnight", "minutes", "hours"
    };

    public static Ghost? Suggest(string text, DateTime selectedDay, DateTime now, IReadOnlyList<string> places, IReadOnlyList<string> titles)
    {
        if (text.Length == 0 || text.Count(c => c == '"') % 2 == 1) return null;
        bool space = text.EndsWith(' ');
        bool isTask = TaskPrefix.IsMatch(text) && text.TrimStart().Length > 1;

        // Completing a place after "at"/"@".
        var at = Regex.Match(text, @"(?:^|\s)(?:@\s*|at\s+)(?<partial>[^@\d][^@]*|)$", Options);
        if (at.Success)
        {
            string partial = at.Groups["partial"].Value;
            if (!Regex.IsMatch(partial, @"^\s*$") || text.EndsWith(" at ", StringComparison.OrdinalIgnoreCase) || text.TrimEnd().EndsWith("@"))
            {
                var place = places.FirstOrDefault(p => p.StartsWith(partial, StringComparison.OrdinalIgnoreCase) && p.Length > partial.Length);
                if (place != null) return new Ghost(place[partial.Length..], false);
                if (partial.Length == 0) return new Ghost("place", true);
                if (!space) return null;
            }
        }

        var parsed = Parse(text, selectedDay, now);

        // A start time just typed → suggest an end an hour later.
        if (!isTask && parsed.Start is TimeSpan start && parsed.End == null && parsed.Duration == null)
        {
            var trailing = Regex.Match(text, $@"(?<lead>(?:at|from)\s+|@\s*)?(?<a>{Time})\s*$", Options);
            if (trailing.Success && ReadClock(trailing.Groups["a"].Value) is Clock typed && (typed.Explicit || trailing.Groups["lead"].Success || text[..trailing.Index].Trim().Length == 0))
                return new Ghost((space ? "" : " ") + "to " + FormatClock(Wrap(start + TimeSpan.FromHours(1))), false);
        }
        // Waiting for the end: "2:15 to " → "3:15pm".
        var joiner = Regex.Match(text, $@"(?<a>{Time}){Joiner}$", Options);
        if (!isTask && joiner.Success && ReadClock(joiner.Groups["a"].Value) is Clock clock)
        {
            var begin = ResolveSingle(clock, false);
            return new Ghost((space || text.EndsWith("-") ? "" : " ") + FormatClock(Wrap(begin + TimeSpan.FromHours(1))), false);
        }

        // Completing a keyword: "tom" → "orrow".
        var last = Regex.Match(text, @"(?:^|\s)(?<word>[a-z]{3,})$", Options);
        if (last.Success)
        {
            string word = last.Groups["word"].Value;
            var key = Keywords.FirstOrDefault(k => k.StartsWith(word, StringComparison.OrdinalIgnoreCase) && k.Length > word.Length);
            if (key != null) return new Ghost(key[word.Length..], false);
        }

        // A title typed from history.
        if (parsed.Start == null && !parsed.HasDate && !space && text.Trim().Length >= 3)
        {
            string typed = text.TrimStart();
            var title = titles.FirstOrDefault(t => t.StartsWith(typed, StringComparison.OrdinalIgnoreCase) && t.Length > typed.Length);
            if (title != null) return new Ghost(title[typed.Length..], false);
        }

        if (!space) return null;
        if (parsed.Title.Length == 0) return isTask ? new Ghost("what to do", true) : new Ghost("title", true);
        if (parsed.Location.Length == 0)
        {
            if (!isTask && parsed.Start == null && !parsed.HasDate) return new Ghost("3pm, tomorrow, at place…", true);
            if (places.Count > 0) return new Ghost("at " + places[0], false);
            return new Ghost(isTask && !parsed.HasDate ? "fri, at place…" : "at place", true);
        }
        return null;
    }

    // One-line summary for the undo chip.
    internal static string Describe(ModQuickResult r, DateTime today)
    {
        var parts = new List<string> { r.Title };
        string day = r.Day == today ? "Today" : r.Day == today.AddDays(1) ? "Tomorrow" : r.Day.ToString("ddd MMM d", CultureInfo.CurrentCulture);
        if (r.IsTask) { if (r.HasDate) parts.Add("due " + day); }
        else
        {
            if (r.Repeat.Length > 0) parts.Add(RepeatText(r.Repeat, r.Interval, r.RepeatDays, r.Day));
            else parts.Add(day);
            parts.Add(r.AllDay ? "all day" : r.StartTime.ToString("HH:mm") + "–" + r.EndTime.ToString("HH:mm"));
        }
        if (r.Location.Length > 0) parts.Add(r.Location);
        return string.Join(" · ", parts);
    }

    internal static string RepeatText(string repeat, int interval, IReadOnlyList<DayOfWeek> days, DateTime first)
    {
        string other = interval > 1 ? "every other " : "every ";
        if (repeat == "daily") return interval > 1 ? "every other day" : "daily";
        if (repeat == "monthly") return other + "month";
        if (days.Count == 5 && !days.Contains(DayOfWeek.Saturday) && !days.Contains(DayOfWeek.Sunday)) return "weekdays";
        if (days.Count == 2 && days.Contains(DayOfWeek.Saturday) && days.Contains(DayOfWeek.Sunday)) return "weekends";
        var list = days.Count > 0 ? days : new[] { first.DayOfWeek };
        return other + string.Join(", ", list.OrderBy(d => ((int)d + 6) % 7).Select(d => CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedDayName(d)));
    }
}
