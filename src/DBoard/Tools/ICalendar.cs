using System.Globalization;
using System.Text;

namespace DBoard;

/// <summary>One event read from an iCalendar (.ics) file, as Google Calendar's "secret address in iCal format" gives.</summary>
internal sealed class IcsEvent
{
    public string Uid = "";
    public string Title = "";
    /// <summary>The start as written (wall-clock time in <see cref="Zone"/>); all-day events start at midnight.</summary>
    public DateTime Start;
    public DateTime? End;
    public bool AllDay;
    /// <summary>The time zone the times are written in; null: the computer's own time.</summary>
    public TimeZoneInfo? Zone;
    public string Rule = "";
    public readonly List<DateTime> Excluded = [];
    /// <summary>A changed occurrence of a repeating event: the local start of the occurrence it replaces.</summary>
    public DateTime? ReplacesStart;
    public bool Cancelled;
}

/// <summary>One event on one day of the calendar, in the computer's own time.</summary>
internal readonly record struct IcsOccurrence(DateTime Start, DateTime End, bool AllDay, string Title);

/// <summary>
/// Reads the events of an iCalendar file (RFC 5545) and spreads repeating events over a span of days.
/// Covers what calendars export in practice: all-day and timed events, time zones, DAILY / WEEKLY / MONTHLY / YEARLY
/// repeats with INTERVAL, COUNT, UNTIL, BYDAY and BYMONTHDAY, removed occurrences (EXDATE) and changed ones (RECURRENCE-ID).
/// </summary>
internal static class ICalendar
{
    public static List<IcsEvent> Parse(string text)
    {
        var events = new List<IcsEvent>();
        IcsEvent? current = null;
        int nested = 0; // VALARM and the like inside an event
        foreach (var line in Unfold(text))
        {
            if (!Split(line, out var name, out var parameters, out var value)) continue;
            if (name == "BEGIN")
            {
                if (current is not null) nested++;
                else if (value.Equals("VEVENT", StringComparison.OrdinalIgnoreCase)) current = new IcsEvent();
                continue;
            }
            if (name == "END")
            {
                if (current is null) continue;
                if (nested > 0) { nested--; continue; }
                if (value.Equals("VEVENT", StringComparison.OrdinalIgnoreCase) && current.Start != default) events.Add(current);
                current = null;
                continue;
            }
            if (current is null || nested > 0) continue;
            switch (name)
            {
                case "UID": current.Uid = value; break;
                case "SUMMARY": current.Title = Unescape(value); break;
                case "STATUS": current.Cancelled = value.Equals("CANCELLED", StringComparison.OrdinalIgnoreCase); break;
                case "RRULE": current.Rule = value; break;
                case "DTSTART":
                    if (ParseTime(value, parameters, out var start, out bool allDay, out var zone))
                    {
                        current.Start = start;
                        current.AllDay = allDay;
                        current.Zone = zone;
                    }
                    break;
                case "DTEND":
                    if (ParseTime(value, parameters, out var end, out _, out var endZone))
                        current.End = endZone == current.Zone ? end : Convert(ToLocal(end, endZone), current.Zone);
                    break;
                case "DURATION":
                    if (current.Start != default && ParseDuration(value) is { } length) current.End = current.Start + length;
                    break;
                case "EXDATE":
                    foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        if (ParseTime(part, parameters, out var excluded, out bool day, out var exZone))
                            current.Excluded.Add(day ? excluded.Date : ToLocal(excluded, exZone));
                    break;
                case "RECURRENCE-ID":
                    if (ParseTime(value, parameters, out var replaced, out bool replacedDay, out var replacedZone))
                        current.ReplacesStart = replacedDay ? replaced.Date : ToLocal(replaced, replacedZone);
                    break;
            }
        }
        return events;
    }

    /// <summary>Every occurrence that touches [from, to), in the computer's own time.</summary>
    public static List<IcsOccurrence> Expand(IReadOnlyList<IcsEvent> events, DateTime from, DateTime to)
    {
        var shown = new List<IcsOccurrence>();
        // Changed occurrences replace the ones they name; cancelled ones just take them away.
        var replaced = new HashSet<(string, DateTime)>();
        foreach (var e in events)
            if (e.ReplacesStart is { } at) replaced.Add((e.Uid, at));
        foreach (var e in events)
        {
            if (e.Cancelled) continue;
            var length = Length(e);
            if (e.Rule.Length == 0 || e.ReplacesStart is not null)
            {
                Add(e, e.Start, length);
                continue;
            }
            foreach (var start in Repeat(e, to))
            {
                var key = e.AllDay ? start.Date : ToLocal(start, e.Zone);
                if (replaced.Contains((e.Uid, key)) || e.Excluded.Contains(key)) continue;
                Add(e, start, length);
            }
        }
        shown.Sort((a, b) => a.AllDay != b.AllDay ? (a.AllDay ? -1 : 1) : a.Start.CompareTo(b.Start));
        return shown;

        void Add(IcsEvent e, DateTime start, TimeSpan length)
        {
            var localStart = e.AllDay ? start : ToLocal(start, e.Zone);
            var localEnd = e.AllDay ? start + length : ToLocal(start + length, e.Zone);
            if (localStart < to && (localEnd > from || (localEnd == localStart && localStart >= from)))
                shown.Add(new IcsOccurrence(localStart, localEnd, e.AllDay, e.Title.Length > 0 ? e.Title : "(" + Texts.Get("CalendarNoTitle") + ")"));
        }
    }

    private static TimeSpan Length(IcsEvent e)
    {
        if (e.End is { } end && end > e.Start) return end - e.Start;
        return e.AllDay ? TimeSpan.FromDays(1) : TimeSpan.Zero;
    }

    /// <summary>The starts of a repeating event, as written (in its own time zone), up to <paramref name="to"/>.</summary>
    private static IEnumerable<DateTime> Repeat(IcsEvent e, DateTime to)
    {
        var parts = e.Rule.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .Where(p => p.Length == 2)
            .GroupBy(p => p[0].Trim().ToUpperInvariant())
            .ToDictionary(g => g.Key, g => g.First()[1].Trim());
        string freq = parts.GetValueOrDefault("FREQ", "").ToUpperInvariant();
        int interval = int.TryParse(parts.GetValueOrDefault("INTERVAL"), out int i) && i > 0 ? i : 1;
        int count = int.TryParse(parts.GetValueOrDefault("COUNT"), out int c) && c > 0 ? c : int.MaxValue;
        DateTime? until = null;
        if (parts.TryGetValue("UNTIL", out var untilText) && ParseTime(untilText, [], out var u, out bool untilDay, out var untilZone))
            until = untilDay ? u.Date.AddDays(1).AddTicks(-1) : Convert(ToLocal(u, untilZone), e.Zone);
        var byDay = parts.TryGetValue("BYDAY", out var days) ? days.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];
        var byMonthDay = parts.TryGetValue("BYMONTHDAY", out var monthDays)
            ? monthDays.Split(',').Select(d => int.TryParse(d, out int n) ? n : 0).Where(n => n != 0).ToArray()
            : [];
        // The last start worth looking at, in the event's own time.
        var last = Convert(to, e.Zone).AddDays(1);
        if (until is { } limit && limit < last) last = limit;
        var time = e.Start.TimeOfDay;
        int made = 0;

        IEnumerable<DateTime> Candidates()
        {
            switch (freq)
            {
                case "DAILY":
                    for (var d = e.Start; ; d = d.AddDays(interval)) yield return d;
                case "WEEKLY":
                {
                    var weekdays = byDay.Select(ParseWeekday).Where(d => d is not null).Select(d => d!.Value.Day).Distinct().ToList();
                    if (weekdays.Count == 0) weekdays.Add(e.Start.DayOfWeek);
                    // Weeks start on Monday (WKST=MO, the default).
                    weekdays.Sort((a, b) => ((int)a + 6) % 7 - ((int)b + 6) % 7);
                    var monday = e.Start.Date.AddDays(-(((int)e.Start.DayOfWeek + 6) % 7));
                    for (var week = monday; ; week = week.AddDays(7 * interval))
                        foreach (var day in weekdays)
                            yield return week.AddDays(((int)day + 6) % 7) + time;
                }
                case "MONTHLY":
                    for (var month = new DateTime(e.Start.Year, e.Start.Month, 1); ; month = month.AddMonths(interval))
                    {
                        var inMonth = new List<DateTime>();
                        int length = DateTime.DaysInMonth(month.Year, month.Month);
                        if (byMonthDay.Length > 0)
                            foreach (int n in byMonthDay)
                            {
                                int day = n > 0 ? n : length + n + 1;
                                if (day >= 1 && day <= length) inMonth.Add(month.AddDays(day - 1) + time);
                            }
                        else if (byDay.Length > 0)
                        {
                            foreach (var text in byDay)
                                if (ParseWeekday(text) is { } wd)
                                    inMonth.AddRange(NthWeekdays(month, wd.Day, wd.Nth).Select(d => d + time));
                        }
                        else if (e.Start.Day <= length) inMonth.Add(month.AddDays(e.Start.Day - 1) + time);
                        inMonth.Sort();
                        foreach (var d in inMonth.Distinct()) yield return d;
                    }
                case "YEARLY":
                    for (int year = e.Start.Year; ; year += interval)
                        if (e.Start.Day <= DateTime.DaysInMonth(year, e.Start.Month))
                            yield return new DateTime(year, e.Start.Month, e.Start.Day) + time;
                        else if (year > 9000) yield break;
                default:
                    yield return e.Start;
                    yield break;
            }
        }

        int looked = 0;
        foreach (var start in Candidates())
        {
            if (++looked > 200_000 || start > last || start.Year > 9000) yield break;
            if (start < e.Start) continue;
            if (made++ >= count) yield break;
            yield return start;
        }
    }

    /// <summary>"MO", "2TU", "-1FR": the weekday and which one in the month (0: every one).</summary>
    private static (DayOfWeek Day, int Nth)? ParseWeekday(string text)
    {
        text = text.Trim().ToUpperInvariant();
        if (text.Length < 2) return null;
        DayOfWeek? day = text[^2..] switch
        {
            "SU" => DayOfWeek.Sunday, "MO" => DayOfWeek.Monday, "TU" => DayOfWeek.Tuesday, "WE" => DayOfWeek.Wednesday,
            "TH" => DayOfWeek.Thursday, "FR" => DayOfWeek.Friday, "SA" => DayOfWeek.Saturday, _ => null,
        };
        if (day is null) return null;
        int nth = text.Length > 2 && int.TryParse(text[..^2], out int n) ? n : 0;
        return (day.Value, nth);
    }

    private static IEnumerable<DateTime> NthWeekdays(DateTime month, DayOfWeek day, int nth)
    {
        var all = new List<DateTime>();
        for (var d = month; d.Month == month.Month; d = d.AddDays(1))
            if (d.DayOfWeek == day) all.Add(d);
        if (nth == 0) return all;
        int index = nth > 0 ? nth - 1 : all.Count + nth;
        return index >= 0 && index < all.Count ? [all[index]] : [];
    }

    public static DateTime ToLocal(DateTime wall, TimeZoneInfo? zone)
    {
        if (zone is null) return wall;
        try { return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(wall, DateTimeKind.Unspecified), zone, TimeZoneInfo.Local); }
        catch (ArgumentException) { return wall; }
    }

    private static DateTime Convert(DateTime local, TimeZoneInfo? zone)
    {
        if (zone is null) return local;
        try { return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), TimeZoneInfo.Local, zone); }
        catch (ArgumentException) { return local; }
    }

    /// <summary>"20261218" (a day), "20261218T090000Z" (UTC), "20261218T090000" with TZID (that zone) or without (local).</summary>
    private static bool ParseTime(string value, Dictionary<string, string> parameters, out DateTime time, out bool allDay, out TimeZoneInfo? zone)
    {
        value = value.Trim();
        zone = null;
        allDay = false;
        if (value.Length == 8 && DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out time))
        {
            allDay = true;
            return true;
        }
        bool utc = value.EndsWith('Z');
        if (!DateTime.TryParseExact(utc ? value[..^1] : value, ["yyyyMMdd'T'HHmmss", "yyyyMMdd'T'HHmm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out time))
            return false;
        if (utc) zone = TimeZoneInfo.Utc;
        else if (parameters.TryGetValue("TZID", out var id)) zone = FindZone(id.Trim('"'));
        return true;
    }

    private static readonly Dictionary<string, TimeZoneInfo?> zones = [];

    private static TimeZoneInfo? FindZone(string id)
    {
        lock (zones)
        {
            if (zones.TryGetValue(id, out var known)) return known;
            // Google writes IANA names ("Asia/Seoul"); Windows finds them too through ICU, or by its own names.
            TimeZoneInfo? zone = TimeZoneInfo.TryFindSystemTimeZoneById(id, out var found) ? found
                : TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out var windows) && TimeZoneInfo.TryFindSystemTimeZoneById(windows, out var byWindows) ? byWindows
                : null;
            if (zone is not null && zone.Id == TimeZoneInfo.Local.Id) zone = null;
            zones[id] = zone;
            return zone;
        }
    }

    /// <summary>"P1D", "PT1H30M", "P2W".</summary>
    private static TimeSpan? ParseDuration(string text)
    {
        text = text.Trim().ToUpperInvariant();
        bool negative = text.StartsWith('-');
        text = text.TrimStart('+', '-');
        if (!text.StartsWith('P')) return null;
        var total = TimeSpan.Zero;
        int number = 0;
        foreach (char ch in text[1..])
        {
            if (char.IsAsciiDigit(ch)) { number = number * 10 + (ch - '0'); continue; }
            total += ch switch
            {
                'W' => TimeSpan.FromDays(7 * number),
                'D' => TimeSpan.FromDays(number),
                'H' => TimeSpan.FromHours(number),
                'M' => TimeSpan.FromMinutes(number),
                'S' => TimeSpan.FromSeconds(number),
                _ => TimeSpan.Zero,
            };
            number = 0;
        }
        return negative ? -total : total;
    }

    /// <summary>Joins folded lines (a continuation starts with a space or a tab).</summary>
    private static IEnumerable<string> Unfold(string text)
    {
        var line = new StringBuilder();
        foreach (var raw in text.Split('\n'))
        {
            var part = raw.TrimEnd('\r');
            if (part.Length > 0 && (part[0] == ' ' || part[0] == '\t')) { line.Append(part, 1, part.Length - 1); continue; }
            if (line.Length > 0) yield return line.ToString();
            line.Clear().Append(part);
        }
        if (line.Length > 0) yield return line.ToString();
    }

    /// <summary>"DTSTART;TZID=Asia/Seoul:20261218T090000" → name, parameters, value (a colon inside quotes is not the split).</summary>
    private static bool Split(string line, out string name, out Dictionary<string, string> parameters, out string value)
    {
        parameters = [];
        name = value = "";
        bool quoted = false;
        int colon = -1;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') quoted = !quoted;
            else if (line[i] == ':' && !quoted) { colon = i; break; }
        }
        if (colon <= 0) return false;
        value = line[(colon + 1)..];
        var head = line[..colon].Split(';');
        name = head[0].Trim().ToUpperInvariant();
        foreach (var p in head.Skip(1))
        {
            var kv = p.Split('=', 2);
            if (kv.Length == 2) parameters[kv[0].Trim().ToUpperInvariant()] = kv[1].Trim();
        }
        return true;
    }

    private static string Unescape(string text)
    {
        var result = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '\\' || i + 1 >= text.Length) { result.Append(text[i]); continue; }
            char next = text[++i];
            result.Append(next is 'n' or 'N' ? ' ' : next);
        }
        return result.ToString().Trim();
    }
}
