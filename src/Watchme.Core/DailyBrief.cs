using System.Text;
using System.Text.Json.Nodes;

namespace Watchme.Core;

/// <summary>
/// Compiles everything Watchme recorded on one day into a structured text brief for an LLM to
/// turn into a blog post: the full <see cref="DailyReport"/> plus extra narrative context (top
/// window titles, T3 prompts, untruncated git commit messages, and Capsule journal notes).
/// Keeps every recorded source.
/// </summary>
public static class DailyBrief
{
    public const int DefaultMaxChars = 40_000;

    public sealed record Result(DateOnly Day, bool HasActivity, string Text);

    private sealed record DetailEvent(long Ts, string Source, string Kind, string? App, string? Title, JsonObject? Data);

    public static Result Build(Database db, DateOnly day, int maxChars = DefaultMaxChars)
    {
        var from = Dashboard.DayStart(day);
        var to = Dashboard.DayStart(day.AddDays(1));
        var spans = DailyReport.LoadSpans(db, from, to);
        var activity = DailyReport.LoadActivity(db, from, to, spans);
        if (spans.Count == 0 && activity.Count == 0)
            return new Result(day, false, "");

        var sb = new StringBuilder();
        using (var writer = new StringWriter(sb))
            DailyReport.Print(db, day, writer);

        AppendExtraDetails(db, from, to, spans, sb);

        var text = sb.ToString().TrimEnd();
        if (text.Length > maxChars)
            text = TruncateLines(text, maxChars);

        return new Result(day, true, text);
    }

    private static void AppendExtraDetails(Database db, long fromMs, long toMs, IReadOnlyList<Span> spans, StringBuilder sb)
    {
        var details = new StringBuilder();

        AppendTopWindowTitles(spans, details);

        var events = LoadScrapedEvents(db, fromMs, toMs);
        AppendT3Prompts(events, details);
        AppendGitCommits(events, details);
        AppendCapsuleNotes(events, details);

        if (details.Length == 0)
            return;

        sb.AppendLine();
        sb.AppendLine("Extra details");
        sb.Append(details);
    }

    private static void AppendTopWindowTitles(IReadOnlyList<Span> spans, StringBuilder sb)
    {
        var topApps = spans
            .Where(s => !string.IsNullOrWhiteSpace(s.Title))
            .GroupBy(s => s.App, StringComparer.OrdinalIgnoreCase)
            .Select(g => new
            {
                App = g.Key,
                TotalMs = g.Sum(s => s.DurationMs),
                Titles = g.GroupBy(s => s.Title!)
                    .Select(t => (Title: t.Key, Ms: t.Sum(x => x.DurationMs)))
                    .OrderByDescending(t => t.Ms)
                    .Take(5)
                    .ToList(),
            })
            .Where(a => a.Titles.Count > 0)
            .OrderByDescending(a => a.TotalMs)
            .Take(5)
            .ToList();

        if (topApps.Count == 0)
            return;

        sb.AppendLine("  Top window titles by app:");
        foreach (var app in topApps)
        {
            sb.AppendLine($"    {app.App} ({DailyReport.Duration(app.TotalMs)}):");
            foreach (var (title, ms) in app.Titles)
                sb.AppendLine($"      - {DailyReport.Duration(ms)}: {title}");
        }
    }

    private static List<DetailEvent> LoadScrapedEvents(Database db, long fromMs, long toMs)
    {
        using var cmd = db.Connection.CreateCommand();
        var builtin = string.Join(", ", EventSources.Builtin.Select(s => $"'{s}'"));
        cmd.CommandText = $"""
            SELECT ts, source, kind, app, title, data FROM events
            WHERE source NOT IN ({builtin}) AND ts >= $from AND ts < $to
            ORDER BY ts, id;
            """;
        cmd.Parameters.AddWithValue("$from", fromMs);
        cmd.Parameters.AddWithValue("$to", toMs);

        var list = new List<DetailEvent>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            JsonObject? data = null;
            if (!r.IsDBNull(5))
            {
                try { data = JsonNode.Parse(r.GetString(5)) as JsonObject; }
                catch (System.Text.Json.JsonException) { }
            }
            list.Add(new DetailEvent(r.GetInt64(0), r.GetString(1), r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), data));
        }
        return list;
    }

    private static void AppendT3Prompts(List<DetailEvent> events, StringBuilder sb)
    {
        var runs = events
            .Where(e => e.Source == EventSources.T3 && e.Kind == "run"
                        && e.Data?["subagent"]?.GetValue<bool>() != true
                        && !string.IsNullOrWhiteSpace(Str(e.Data, "prompt")))
            .Take(20)
            .ToList();
        if (runs.Count == 0)
            return;

        sb.AppendLine("  T3 Code prompts:");
        foreach (var group in runs.GroupBy(r =>
        {
            var project = Str(r.Data, "project");
            var thread = Str(r.Data, "thread") ?? "?";
            return project is null ? thread : $"{project} / {thread}";
        }))
        {
            sb.AppendLine($"    {group.Key}:");
            foreach (var r in group)
                sb.AppendLine($"      - [{Time(r.Ts)}] {Str(r.Data, "prompt")}");
        }
    }

    private static void AppendGitCommits(List<DetailEvent> events, StringBuilder sb)
    {
        var commits = events
            .Where(e => e.Source == EventSources.Git && e.Kind == "commit" && !string.IsNullOrWhiteSpace(Str(e.Data, "message")))
            .ToList();
        if (commits.Count == 0)
            return;

        sb.AppendLine("  Git commit messages:");
        foreach (var group in commits.GroupBy(c => $"{Str(c.Data, "repo") ?? "?"} ({Str(c.Data, "branch") ?? "?"})"))
        {
            sb.AppendLine($"    {group.Key}:");
            foreach (var c in group)
                sb.AppendLine($"      - [{Time(c.Ts)}] {Str(c.Data, "message")}");
        }
    }

    private static void AppendCapsuleNotes(List<DetailEvent> events, StringBuilder sb)
    {
        var entries = events
            .Where(e => e.Source == EventSources.Capsule && e.Kind == "entry"
                        && e.Data?["hidden"]?.GetValue<bool>() != true)
            .ToList();
        if (entries.Count == 0)
            return;

        sb.AppendLine("  Capsule journal entries:");
        foreach (var e in entries)
        {
            var label = JournalText.Label(e.Data);
            var meta = new List<string>();
            if (e.Data?["words"] is JsonValue w && w.TryGetValue<int>(out var words))
                meta.Add($"{words} words");
            if (Str(e.Data, "mood") is { Length: > 0 } mood)
                meta.Add($"mood: {mood}");
            if (e.Data?["tags"] is JsonArray tags && tags.Count > 0)
                meta.Add(string.Join(" ", tags.Select(t => "#" + t?.ToString())));
            if (Str(e.Data, "place") is { Length: > 0 } place)
                meta.Add($"at {place}");
            if (Str(e.Data, "weather") is { Length: > 0 } weather)
                meta.Add(weather);

            var excerpt = Str(e.Data, "excerpt");
            var header = meta.Count > 0 ? $"{label} ({string.Join(", ", meta)})" : label;
            sb.AppendLine($"    - [{Time(e.Ts)}] {header}");
            if (!string.IsNullOrWhiteSpace(excerpt) && !header.Contains(excerpt, StringComparison.Ordinal))
                sb.AppendLine($"      {excerpt}");
        }
    }

    private static string TruncateLines(string text, int maxChars)
    {
        const string marker = "\n… (truncated for length)";
        var budget = Math.Max(0, maxChars - marker.Length);
        if (budget == 0)
            return text[..Math.Min(text.Length, maxChars)];
        var cut = text.LastIndexOf('\n', Math.Min(budget, text.Length - 1));
        if (cut <= 0)
            cut = budget;
        return text[..cut].TrimEnd() + marker;
    }

    private static string? Str(JsonObject? obj, string key) =>
        obj?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static string Time(long ms) =>
        DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime.ToString("HH:mm");
}
