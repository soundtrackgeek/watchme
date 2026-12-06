using System.Diagnostics;
using Watchme.Core;

namespace Watchme.Cli;

/// <summary>
/// <c>watchme post [today|yesterday|YYYY-MM-DD] [--regenerate|-f] [--no-cover] [--model M] [--effort E] [--stdout] [--open]</c>,
/// <c>watchme post cover [today|yesterday|YYYY-MM-DD] [--regenerate|-f] [--model M] [--effort E] [--open]</c>,
/// and <c>watchme post list</c>.
/// </summary>
internal static class PostCommand
{
    private const string Usage = """
        Usage:
          watchme post [today|yesterday|YYYY-MM-DD] [options]
          watchme post cover [today|yesterday|YYYY-MM-DD] [options]
          watchme post list

        Options:
          -f, --regenerate    Write a fresh post (and cover) even if one already exists for that day
          --no-cover          Skip automatic magazine cover generation when writing a post
          --model MODEL       Model to pass to the configured CLI (e.g. gemini-4-neon-medium)
          --effort LEVEL      Reasoning effort (low, medium, high, xhigh)
          --stdout            Print only the Markdown post (no file path or status hints)
          --open              Open the saved Markdown file (or cover image for `post cover`) in the default app
        """;

    public static int Run(string[] args)
    {
        if (args.Length > 0 && args[0].Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Length > 1)
            {
                Console.Error.WriteLine("Usage: watchme post list");
                return 2;
            }
            return ListPosts();
        }

        if (args.Length > 0 && args[0].Equals("cover", StringComparison.OrdinalIgnoreCase))
            return RunCover(args[1..]);

        string? dayArg = null;
        var regenerate = false;
        var noCover = false;
        string? model = null;
        string? effort = null;
        var stdoutOnly = false;
        var open = false;

        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (a.ToLowerInvariant())
            {
                case "--regenerate" or "-f" or "--force":
                    regenerate = true;
                    break;
                case "--no-cover":
                    noCover = true;
                    break;
                case "--model":
                    model = Next();
                    if (string.IsNullOrWhiteSpace(model))
                        return Fail("--model needs a model name, like --model gemini-4-neon-medium.");
                    break;
                case "--effort":
                    effort = Next();
                    if (string.IsNullOrWhiteSpace(effort))
                        return Fail("--effort needs a level (low, medium, high, xhigh).");
                    break;
                case "--stdout":
                    stdoutOnly = true;
                    break;
                case "--open":
                    open = true;
                    break;
                case "-h" or "--help":
                    Console.WriteLine(Usage);
                    return 0;
                default:
                    if (a.StartsWith('-'))
                        return Fail($"Unknown option '{a}'.");
                    if (dayArg is not null)
                        return Fail($"Unexpected argument '{a}'. Pass at most one day.");
                    dayArg = a;
                    break;
            }
        }

        var today = DateOnly.FromDateTime(DateTime.Now);
        if (!ReportRange.TryDay(dayArg ?? "today", today, out var day))
            return Fail($"Expected today, yesterday or YYYY-MM-DD, got '{dayArg}'.");

        Paths.EnsureDataDir();
        var config = WatchmeConfig.Load(Paths.Config);
        var postsDir = Paths.ResolvePostsDir(config.PostsDir);

        if (!regenerate && DailyPostStore.TryRead(postsDir, day) is { } existing)
        {
            var existingCover = DailyPostStore.TryFindCoverPath(postsDir, day);
            PrintPost(existing, existingCover, stdoutOnly, alreadyExisted: true);
            if (open)
                OpenFile(existing.FilePath);
            return 0;
        }

        if (!File.Exists(Paths.Database))
        {
            Console.WriteLine($"No data yet ({Paths.Database} does not exist). Run 'watchme start' first.");
            return 0;
        }

        using var db = Database.Open(Paths.Database);
        var briefCheck = DailyBrief.Build(db, day);
        if (!briefCheck.HasActivity)
        {
            Console.WriteLine($"Nothing recorded for {day:yyyy-MM-dd}.");
            return 0;
        }

        var label = DailyPostGenerator.ModelDisplay(config, model, effort);
        Console.Error.WriteLine($"Writing post for {day:yyyy-MM-dd} with {config.PostCli}{(label is null ? "" : $" ({label})")}…");

        var result = DailyPostGenerator.GenerateAsync(
            db, config, day, regenerate, model, effort).GetAwaiter().GetResult();

        switch (result.Status)
        {
            case DailyPostGenerator.Status.Generated or DailyPostGenerator.Status.Existing when result.Post is { } post:
                string? coverPath = DailyPostStore.TryFindCoverPath(postsDir, day);
                if (!noCover && config.PostCoverEnabled)
                {
                    var magazineDate = DailyPost.FormatMagazineDate(day);
                    Console.Error.WriteLine($"Creating {magazineDate} magazine cover with {config.PostCoverCli}…");
                    var coverResult = DailyPostCoverGenerator.GenerateAsync(
                        config, post, regenerate).GetAwaiter().GetResult();
                    if (coverResult.Status is DailyPostCoverGenerator.Status.Generated or DailyPostCoverGenerator.Status.Existing)
                        coverPath = coverResult.CoverPath;
                    else
                        Console.Error.WriteLine($"warning: {coverResult.Error ?? "Could not generate the magazine cover."}");
                }
                PrintPost(post, coverPath, stdoutOnly, alreadyExisted: result.Status == DailyPostGenerator.Status.Existing);
                if (open)
                    OpenFile(post.FilePath);
                return 0;
            case DailyPostGenerator.Status.NoActivity:
                Console.WriteLine($"Nothing recorded for {day:yyyy-MM-dd}.");
                return 0;
            default:
                Console.Error.WriteLine($"error: {result.Error ?? "Could not generate the post."}");
                return 1;
        }
    }

    private static int RunCover(string[] args)
    {
        string? dayArg = null;
        var regenerate = false;
        string? model = null;
        string? effort = null;
        var open = false;

        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (a.ToLowerInvariant())
            {
                case "--regenerate" or "-f" or "--force":
                    regenerate = true;
                    break;
                case "--model":
                    model = Next();
                    if (string.IsNullOrWhiteSpace(model))
                        return Fail("--model needs a model name.");
                    break;
                case "--effort":
                    effort = Next();
                    if (string.IsNullOrWhiteSpace(effort))
                        return Fail("--effort needs a level (low, medium, high, xhigh).");
                    break;
                case "--open":
                    open = true;
                    break;
                case "-h" or "--help":
                    Console.WriteLine(Usage);
                    return 0;
                default:
                    if (a.StartsWith('-'))
                        return Fail($"Unknown option '{a}'.");
                    if (dayArg is not null)
                        return Fail($"Unexpected argument '{a}'. Pass at most one day.");
                    dayArg = a;
                    break;
            }
        }

        var today = DateOnly.FromDateTime(DateTime.Now);
        if (!ReportRange.TryDay(dayArg ?? "today", today, out var day))
            return Fail($"Expected today, yesterday or YYYY-MM-DD, got '{dayArg}'.");

        Paths.EnsureDataDir();
        var config = WatchmeConfig.Load(Paths.Config);
        var postsDir = Paths.ResolvePostsDir(config.PostsDir);

        var post = DailyPostStore.TryRead(postsDir, day);
        if (post is null)
        {
            Console.Error.WriteLine($"No post found for {day:yyyy-MM-dd}. Run 'watchme post {day:yyyy-MM-dd}' first.");
            return 1;
        }

        if (!regenerate && DailyPostStore.TryFindCoverPath(postsDir, day) is { } existing)
        {
            Console.WriteLine($"Cover: {existing}");
            Console.WriteLine("(Already exists — pass --regenerate to create a fresh one.)");
            if (open)
                OpenFile(existing);
            return 0;
        }

        var magazineDate = DailyPost.FormatMagazineDate(day);
        Console.Error.WriteLine($"Creating {magazineDate} magazine cover for {day:yyyy-MM-dd} with {config.PostCoverCli}…");
        var result = DailyPostCoverGenerator.GenerateAsync(
            config, post, regenerate, model, effort).GetAwaiter().GetResult();

        if (result.Status is DailyPostCoverGenerator.Status.Generated or DailyPostCoverGenerator.Status.Existing
            && result.CoverPath is { } coverPath)
        {
            Console.WriteLine($"Cover: {coverPath}");
            if (open)
                OpenFile(coverPath);
            return 0;
        }

        Console.Error.WriteLine($"error: {result.Error ?? "Could not generate the magazine cover."}");
        return 1;
    }

    private static int ListPosts()
    {
        Paths.EnsureDataDir();
        var config = WatchmeConfig.Load(Paths.Config);
        var postsDir = Paths.ResolvePostsDir(config.PostsDir);
        var posts = DailyPostStore.List(postsDir);
        Console.WriteLine($"Posts folder: {postsDir}");
        if (posts.Count == 0)
        {
            Console.WriteLine("No posts yet. Run 'watchme post' to write today's post.");
            return 0;
        }
        Console.WriteLine();
        foreach (var p in posts)
        {
            var hasCover = DailyPostStore.TryFindCoverPath(postsDir, p.Date) is not null;
            var tag = hasCover ? " [cover]" : "";
            Console.WriteLine($"  {p.Date:yyyy-MM-dd}  {p.Title}{tag}");
        }
        return 0;
    }

    private static void PrintPost(DailyPost post, string? coverPath, bool stdoutOnly, bool alreadyExisted)
    {
        if (stdoutOnly)
        {
            Console.Write(post.Markdown);
            if (!post.Markdown.EndsWith('\n'))
                Console.WriteLine();
            return;
        }

        Console.WriteLine($"Saved: {post.FilePath}");
        if (coverPath is not null)
            Console.WriteLine($"Cover: {coverPath}");
        if (alreadyExisted)
            Console.WriteLine("(Already exists — pass --regenerate to write a fresh one.)");
        Console.WriteLine();
        Console.Write(post.Markdown);
        if (!post.Markdown.EndsWith('\n'))
            Console.WriteLine();
    }

    private static void OpenFile(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Could not open {path}: {ex.Message}");
        }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        Console.Error.WriteLine(Usage);
        return 2;
    }
}
