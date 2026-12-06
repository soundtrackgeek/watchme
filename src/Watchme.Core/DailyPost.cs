using System.Globalization;
using System.Text;

namespace Watchme.Core;

/// <summary>One generated (or hand-edited) daily Markdown blog post.</summary>
public sealed record DailyPost(
    DateOnly Date,
    string Title,
    string Body,
    string Markdown,
    string? Model,
    DateTimeOffset? Generated,
    string FilePath)
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static (string Title, string Body) ExtractTitleAndBody(string rawOutput, DateOnly day)
    {
        var text = UnwrapCodeFence(rawOutput.ReplaceLineEndings("\n").Trim());
        var lines = text.Split('\n');

        var start = 0;
        while (start < lines.Length && string.IsNullOrWhiteSpace(lines[start]))
            start++;

        if (start < lines.Length && TryParseH1(lines[start], out var heading))
        {
            var title = StripSurroundingQuotes(heading);
            var body = string.Join('\n', lines[(start + 1)..]).Trim();
            body = StripLeadingDateLine(body, day);
            if (title.Length > 0)
                return (title, body);
        }

        var fallbackTitle = DefaultTitle(day);
        var fallbackBody = StripLeadingDateLine(text, day);
        return (fallbackTitle, fallbackBody);
    }

    public static string FormatMarkdown(DateOnly date, string title, string body, string? model, DateTimeOffset generated)
    {
        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.Append("title: ").AppendLine(YamlQuote(title));
        sb.Append("date: ").AppendLine(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(model))
            sb.Append("model: ").AppendLine(YamlQuote(model));
        sb.Append("generated: ").AppendLine(generated.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture));
        sb.AppendLine("---");
        sb.AppendLine();
        sb.Append("# ").AppendLine(title);
        sb.AppendLine();
        sb.Append('*').Append(FormatDisplayDate(date)).AppendLine("*");

        var cleanBody = body.ReplaceLineEndings("\n").Trim();
        if (cleanBody.Length > 0)
        {
            sb.AppendLine();
            sb.AppendLine(cleanBody);
        }

        return sb.ToString();
    }

    public static DailyPost ParseMarkdown(string content, DateOnly fallbackDate, string filePath)
    {
        var normalized = content.TrimStart('\uFEFF').ReplaceLineEndings("\n");
        string? fmTitle = null;
        string? fmModel = null;
        DateOnly date = fallbackDate;
        DateTimeOffset? generated = null;
        var rest = normalized;

        if (TrySplitFrontmatter(normalized, out var frontmatter, out var after))
        {
            rest = after;
            foreach (var rawLine in frontmatter.Split('\n'))
            {
                var colon = rawLine.IndexOf(':');
                if (colon <= 0)
                    continue;
                var key = rawLine[..colon].Trim().ToLowerInvariant();
                var value = UnquoteYaml(rawLine[(colon + 1)..].Trim());
                switch (key)
                {
                    case "title" when value.Length > 0:
                        fmTitle = value;
                        break;
                    case "date" when DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d):
                        date = d;
                        break;
                    case "model" when value.Length > 0:
                        fmModel = value;
                        break;
                    case "generated" when DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var g):
                        generated = g;
                        break;
                }
            }
        }

        var trimmed = rest.Trim();
        var title = fmTitle;
        var body = trimmed;

        var lines = trimmed.Split('\n');
        if (lines.Length > 0 && TryParseH1(lines[0], out var h1))
        {
            if (title is null)
            {
                title = StripSurroundingQuotes(h1);
                body = string.Join('\n', lines[1..]).Trim();
            }
            else if (string.Equals(StripSurroundingQuotes(h1), title, StringComparison.OrdinalIgnoreCase))
            {
                body = string.Join('\n', lines[1..]).Trim();
            }
        }

        body = StripLeadingDateLine(body, date);
        title ??= DefaultTitle(date);

        return new DailyPost(date, title, body, content.TrimStart('\uFEFF'), fmModel, generated, filePath);
    }

    internal static string FormatDisplayDate(DateOnly date) =>
        date.ToDateTime(TimeOnly.MinValue).ToString("dddd, d MMMM yyyy", CultureInfo.InvariantCulture);

    public static string FormatMagazineDate(DateOnly date) =>
        date.ToDateTime(TimeOnly.MinValue).ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    internal static string DefaultTitle(DateOnly date) =>
        $"Daily log — {date.ToDateTime(TimeOnly.MinValue).ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}";

    private static string UnwrapCodeFence(string text)
    {
        var lines = text.Split('\n');
        if (lines.Length < 3)
            return text;

        var first = lines[0].Trim();
        var last = lines[^1].Trim();
        if (!first.StartsWith("```", StringComparison.Ordinal) || last != "```")
            return text;

        var tag = first[3..].Trim().ToLowerInvariant();
        if (tag is not ("" or "markdown" or "md"))
            return text;

        // Only strip the outer fence if no inner line closes it early.
        var inInnerFence = false;
        for (var i = 1; i < lines.Length - 1; i++)
        {
            if (lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal))
                inInnerFence = !inInnerFence;
        }
        if (inInnerFence)
            return text;

        return string.Join('\n', lines[1..^1]).Trim();
    }

    private static bool TryParseH1(string line, out string title)
    {
        var trimmed = line.Trim();
        if (trimmed.StartsWith("# ", StringComparison.Ordinal) && trimmed.Length > 2)
        {
            title = trimmed[2..].Trim().TrimEnd('#').Trim();
            return title.Length > 0;
        }
        title = "";
        return false;
    }

    private static string StripSurroundingQuotes(string text)
    {
        if (text.Length >= 2)
        {
            if ((text[0] == '"' && text[^1] == '"')
                || (text[0] == '\'' && text[^1] == '\'')
                || (text[0] == '“' && text[^1] == '”'))
                return text[1..^1].Trim();
        }
        return text;
    }

    private static string StripLeadingDateLine(string body, DateOnly day)
    {
        var lines = body.Split('\n');
        if (lines.Length == 0)
            return body;
        var first = lines[0].Trim();
        if (first.Length < 4)
            return body;
        var wrapped = (first[0] == '*' && first[^1] == '*') || (first[0] == '_' && first[^1] == '_');
        if (!wrapped)
            return body;

        var inner = first[1..^1].Trim();
        var iso = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var year = day.Year.ToString(CultureInfo.InvariantCulture);
        var month = day.ToDateTime(TimeOnly.MinValue).ToString("MMMM", CultureInfo.InvariantCulture);
        var display = FormatDisplayDate(day);
        if (inner.Equals(display, StringComparison.OrdinalIgnoreCase)
            || inner.Equals(iso, StringComparison.OrdinalIgnoreCase)
            || (inner.Contains(year, StringComparison.Ordinal) && inner.Contains(month, StringComparison.OrdinalIgnoreCase)))
        {
            return string.Join('\n', lines[1..]).Trim();
        }
        return body;
    }

    private static bool TrySplitFrontmatter(string text, out string frontmatter, out string body)
    {
        frontmatter = "";
        body = text;
        if (!text.StartsWith("---\n", StringComparison.Ordinal))
            return false;

        var close = text.IndexOf("\n---\n", 3, StringComparison.Ordinal);
        if (close >= 0)
        {
            frontmatter = text[4..close];
            body = text[(close + 5)..];
            return true;
        }
        if (text.EndsWith("\n---", StringComparison.Ordinal))
        {
            frontmatter = text[4..^4];
            body = "";
            return true;
        }
        return false;
    }

    private static string YamlQuote(string value)
    {
        var clean = value.ReplaceLineEndings(" ");
        return "\"" + clean.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }

    private static string UnquoteYaml(string value)
    {
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            var sb = new StringBuilder(value.Length - 2);
            for (var i = 1; i < value.Length - 1; i++)
            {
                if (value[i] == '\\' && i + 1 < value.Length - 1)
                {
                    var next = value[++i];
                    sb.Append(next switch
                    {
                        '\\' => '\\',
                        '"' => '"',
                        'n' => ' ',
                        _ => next,
                    });
                }
                else
                {
                    sb.Append(value[i]);
                }
            }
            return sb.ToString();
        }
        if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'')
            return value[1..^1].Replace("''", "'", StringComparison.Ordinal);
        return value;
    }

    internal static Encoding FileEncoding => Utf8NoBom;
}

/// <summary>Reads, lists, and atomically writes <c>YYYY-MM-DD.md</c> daily post files and their cover images.</summary>
public static class DailyPostStore
{
    public static readonly string[] CoverExtensions = [".png", ".jpg", ".jpeg", ".webp"];

    public static string PathFor(string postsDir, DateOnly day) =>
        Path.Combine(postsDir, $"{day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.md");

    public static string CoverPathFor(string postsDir, DateOnly day, string extension = ".png")
    {
        var ext = string.IsNullOrWhiteSpace(extension) ? ".png" : extension.ToLowerInvariant();
        if (!ext.StartsWith('.'))
            ext = "." + ext;
        return Path.Combine(postsDir, $"{day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}{ext}");
    }

    public static string? TryFindCoverPath(string postsDir, DateOnly day)
    {
        foreach (var ext in CoverExtensions)
        {
            var path = CoverPathFor(postsDir, day, ext);
            if (File.Exists(path))
                return path;
        }
        return null;
    }

    public static string SaveCover(string postsDir, DateOnly day, string sourceFilePath)
    {
        Directory.CreateDirectory(postsDir);
        var srcExt = Path.GetExtension(sourceFilePath).ToLowerInvariant();
        var ext = CoverExtensions.Contains(srcExt, StringComparer.OrdinalIgnoreCase) ? srcExt : ".png";
        var target = CoverPathFor(postsDir, day, ext);
        var tmp = Path.Combine(postsDir, $".{day:yyyy-MM-dd}.cover.{Guid.NewGuid():N}{ext}.tmp");
        try
        {
            File.Copy(sourceFilePath, tmp, overwrite: true);
            File.Move(tmp, target, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch (IOException) { }
            throw;
        }

        // Remove any older cover for the same day with a different image extension.
        foreach (var otherExt in CoverExtensions)
        {
            if (otherExt.Equals(ext, StringComparison.OrdinalIgnoreCase))
                continue;
            var stale = CoverPathFor(postsDir, day, otherExt);
            try
            {
                if (File.Exists(stale))
                    File.Delete(stale);
            }
            catch (IOException)
            {
            }
        }

        return target;
    }

    public static DailyPost? TryRead(string postsDir, DateOnly day)
    {
        var path = PathFor(postsDir, day);
        if (!File.Exists(path))
            return null;
        var text = File.ReadAllText(path, DailyPost.FileEncoding);
        return DailyPost.ParseMarkdown(text, day, path);
    }

    public static List<DailyPost> List(string postsDir)
    {
        if (!Directory.Exists(postsDir))
            return [];

        var posts = new List<DailyPost>();
        foreach (var file in Directory.EnumerateFiles(postsDir, "*.md"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (!DateOnly.TryParseExact(name, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                continue;
            try
            {
                var text = File.ReadAllText(file, DailyPost.FileEncoding);
                posts.Add(DailyPost.ParseMarkdown(text, day, file));
            }
            catch (IOException)
            {
            }
        }
        return posts.OrderByDescending(p => p.Date).ToList();
    }

    public static void Save(string postsDir, DailyPost post)
    {
        Directory.CreateDirectory(postsDir);
        var target = PathFor(postsDir, post.Date);
        var tmp = Path.Combine(postsDir, $".{post.Date:yyyy-MM-dd}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(tmp, post.Markdown, DailyPost.FileEncoding);
            File.Move(tmp, target, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch (IOException) { }
            throw;
        }
    }
}
