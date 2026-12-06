using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Watchme.Core;

namespace Watchme.Cli;

/// <summary>
/// <c>watchme dashboard</c>: serves charts of the recorded data on http://127.0.0.1 until Ctrl+C.
/// The page is embedded in watchme.exe and loads nothing from the internet. The tray icon runs it
/// without a window, with <c>--parent</c> set to the agent so it stops when the agent does.
/// </summary>
internal static class DashboardServer
{
    public const int DefaultPort = AgentIpc.DashboardPort;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly ConcurrentDictionary<DateOnly, byte> InFlightPosts = new();
    private static readonly ConcurrentDictionary<DateOnly, byte> InFlightCovers = new();

    public static int Run(string[] args)
    {
        var port = DefaultPort;
        var portGiven = false;
        var open = true;
        int? parent = null;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var p) && p is > 0 and < 65536:
                    port = p;
                    portGiven = true;
                    i++;
                    break;
                case "--no-open":
                    open = false;
                    break;
                case "--parent" when i + 1 < args.Length && int.TryParse(args[i + 1], out var pid):
                    parent = pid;
                    i++;
                    break;
                default:
                    Console.Error.WriteLine($"Unknown option '{args[i]}'. Usage: watchme dashboard [--port N] [--no-open]");
                    return 2;
            }
        }

        if (!File.Exists(Paths.Database))
        {
            Console.WriteLine($"No data yet ({Paths.Database} does not exist). Run 'watchme start' first.");
            return 0;
        }

        if (!portGiven)
            port = AgentIpc.FirstFreePort(port);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
        var app = builder.Build();

        // A page on any website can point a hostname of its own at 127.0.0.1 (DNS rebinding) and
        // read the API as same-origin. Only answering to the loopback names closes that door.
        app.Use(async (ctx, next) =>
        {
            var host = ctx.Request.Host.Host;
            if (host is not ("127.0.0.1" or "localhost"))
            {
                ctx.Response.StatusCode = StatusCodes.Status421MisdirectedRequest;
                return;
            }
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers["Cache-Control"] = "no-store";
            await next();
        });

        app.MapGet("/", async ctx =>
        {
            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.Headers["Content-Security-Policy"] =
                "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; img-src 'self' data:";
            await using var page = typeof(DashboardServer).Assembly.GetManifestResourceStream("Watchme.Cli.dashboard.html")
                ?? throw new InvalidOperationException("dashboard.html is missing from the build.");
            await page.CopyToAsync(ctx.Response.Body);
        });

        app.MapGet("/api/range", (HttpContext ctx) =>
        {
            var to = Date(ctx, "to") ?? DateOnly.FromDateTime(DateTime.Now);
            var from = Date(ctx, "from") ?? to.AddDays(-6);
            if (Math.Abs(to.DayNumber - from.DayNumber) > 366)
                return Results.BadRequest("Pick a range of at most a year.");
            using var db = Database.Open(Paths.Database);
            return Results.Json(Dashboard.Build(db, from, to), Json);
        });

        app.MapGet("/api/day", (HttpContext ctx) =>
        {
            var day = Date(ctx, "date") ?? DateOnly.FromDateTime(DateTime.Now);
            using var db = Database.Open(Paths.Database);
            return Results.Json(Dashboard.BuildDay(db, day), Json);
        });

        app.MapGet("/api/events", (HttpContext ctx) =>
        {
            var to = Date(ctx, "to") ?? DateOnly.FromDateTime(DateTime.Now);
            var from = Date(ctx, "from") ?? to;
            var q = ctx.Request.Query;
            long? before = long.TryParse(q["before"], out var b) ? b : null;
            long? after = long.TryParse(q["after"], out var a) ? a : null;
            var limit = int.TryParse(q["limit"], out var l) ? l : 100;
            using var db = Database.Open(Paths.Database);
            var rows = Dashboard.Events(db, Dashboard.DayStart(from), Dashboard.DayStart(to.AddDays(1)),
                q["source"], q["q"], before, limit, q["app"], after);
            return Results.Json(rows, Json);
        });

        app.MapGet("/api/ask", (HttpContext ctx) =>
        {
            var question = ctx.Request.Query["q"].ToString().Trim();
            if (question.Length == 0)
                return Results.BadRequest("Ask a question: pass q.");
            if (question.Length > 500)
                return Results.BadRequest("Ask a shorter question.");
            using var db = Database.Open(Paths.Database);
            return Results.Json(Ask.Run(db, question, DateTime.Now), Json);
        });

        app.MapGet("/api/status", () =>
        {
            using var db = Database.Open(Paths.Database);
            var report = AgentHealth.Build(db, AgentControl.IsRunning(), Clock.NowMs(), PauseState.FilePath);
            return Results.Json(new
            {
                report.Running,
                report.LastAlive,
                report.Pause,
                Problems = report.Problems.Select(p => new { p.Source, p.Name, Level = p.Level.ToString().ToLowerInvariant(), p.Message }),
            }, Json);
        });

        app.MapGet("/api/posts", () =>
        {
            var config = LoadConfig();
            var postsDir = Paths.ResolvePostsDir(config.PostsDir);
            var posts = DailyPostStore.List(postsDir);
            return Results.Json(new
            {
                postsDir,
                model = DailyPostGenerator.ModelDisplay(config),
                posts = posts.Select(p => new
                {
                    date = p.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    p.Title,
                    p.Model,
                    generated = p.Generated?.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
                    fileName = Path.GetFileName(p.FilePath),
                    hasCover = DailyPostStore.TryFindCoverPath(postsDir, p.Date) is not null,
                }),
            }, Json);
        });

        app.MapGet("/api/post", (HttpContext ctx) =>
        {
            var day = Date(ctx, "date") ?? DateOnly.FromDateTime(DateTime.Now);
            var config = LoadConfig();
            var postsDir = Paths.ResolvePostsDir(config.PostsDir);
            if (DailyPostStore.TryRead(postsDir, day) is { } post)
                return Results.Json(PostPayload(post, postsDir, config), Json);

            using var db = Database.Open(Paths.Database);
            var hasActivity = DailyBrief.Build(db, day).HasActivity;
            return Results.Json(new
            {
                exists = false,
                date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                hasActivity,
                configuredModel = DailyPostGenerator.ModelDisplay(config),
                coverEnabled = config.PostCoverEnabled,
                coverCli = config.PostCoverCli,
            }, Json);
        });

        app.MapGet("/api/post/cover", (HttpContext ctx) =>
        {
            var day = Date(ctx, "date");
            if (day is null)
                return Results.BadRequest("Pass date=YYYY-MM-DD.");
            var config = LoadConfig();
            var postsDir = Paths.ResolvePostsDir(config.PostsDir);
            var coverPath = DailyPostStore.TryFindCoverPath(postsDir, day.Value);
            if (coverPath is null || !File.Exists(coverPath))
                return Results.NotFound();
            var contentType = Path.GetExtension(coverPath).ToLowerInvariant() switch
            {
                ".jpg" or ".jpeg" => "image/jpeg",
                ".webp" => "image/webp",
                _ => "image/png",
            };
            return Results.File(coverPath, contentType);
        });

        app.MapPost("/api/post", async (HttpContext ctx) =>
        {
            if (!FromThisPage(ctx))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            var day = Date(ctx, "date") ?? DateOnly.FromDateTime(DateTime.Now);
            var regenerate = ctx.Request.Query["regenerate"] == "1";
            if (!InFlightPosts.TryAdd(day, 0))
                return Results.Conflict("Already writing a post for this day.");

            try
            {
                var config = LoadConfig();
                var postsDir = Paths.ResolvePostsDir(config.PostsDir);
                using var db = Database.Open(Paths.Database);
                var result = await DailyPostGenerator.GenerateAsync(db, config, day, regenerate, ct: ctx.RequestAborted);
                return result.Status switch
                {
                    DailyPostGenerator.Status.Generated or DailyPostGenerator.Status.Existing when result.Post is { } post =>
                        Results.Json(PostPayload(post, postsDir, config), Json),
                    DailyPostGenerator.Status.NoActivity =>
                        Results.BadRequest($"Nothing recorded for {day:yyyy-MM-dd}."),
                    _ =>
                        Results.Json(new { error = result.Error ?? "Could not generate the post." }, Json,
                            statusCode: StatusCodes.Status500InternalServerError),
                };
            }
            finally
            {
                InFlightPosts.TryRemove(day, out _);
            }
        });

        app.MapPost("/api/post/cover", async (HttpContext ctx) =>
        {
            if (!FromThisPage(ctx))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            var day = Date(ctx, "date") ?? DateOnly.FromDateTime(DateTime.Now);
            var regenerate = ctx.Request.Query["regenerate"] == "1";
            if (!InFlightCovers.TryAdd(day, 0))
                return Results.Conflict("Already creating a cover for this day.");

            try
            {
                var config = LoadConfig();
                var postsDir = Paths.ResolvePostsDir(config.PostsDir);
                var post = DailyPostStore.TryRead(postsDir, day);
                if (post is null)
                    return Results.BadRequest($"No blog post written for {day:yyyy-MM-dd} yet.");

                var result = await DailyPostCoverGenerator.GenerateAsync(config, post, regenerate, ct: ctx.RequestAborted);
                return result.Status switch
                {
                    DailyPostCoverGenerator.Status.Generated or DailyPostCoverGenerator.Status.Existing =>
                        Results.Json(PostPayload(post, postsDir, config), Json),
                    DailyPostCoverGenerator.Status.MissingPost =>
                        Results.BadRequest(result.Error ?? $"No blog post written for {day:yyyy-MM-dd} yet."),
                    _ =>
                        Results.Json(new { error = result.Error ?? "Could not generate the magazine cover." }, Json,
                            statusCode: StatusCodes.Status500InternalServerError),
                };
            }
            finally
            {
                InFlightCovers.TryRemove(day, out _);
            }
        });

        // Pause and resume change what is recorded, so unlike the GETs they must not be reachable
        // from other sites: a form on any page can POST to 127.0.0.1, but it can't add a custom
        // header without a CORS preflight, which this server never answers.
        app.MapPost("/api/pause", (HttpContext ctx) =>
        {
            if (!FromThisPage(ctx))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!PauseState.TryParseDuration(ctx.Request.Query["for"], DateTime.Now, out var duration, out var error))
                return Results.BadRequest(error);
            var now = Clock.NowMs();
            using var db = Database.Open(Paths.Database);
            return Results.Json(PauseState.Begin(db, PauseState.FilePath, now, now + (long)duration.TotalMilliseconds), Json);
        });

        app.MapPost("/api/resume", (HttpContext ctx) =>
        {
            if (!FromThisPage(ctx))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            var now = Clock.NowMs();
            var wasPaused = PauseState.Active(PauseState.FilePath, now) is not null;
            using var db = Database.Open(Paths.Database);
            // Also tidies away an ended pause the agent never removed.
            PauseState.End(db, PauseState.FilePath, now);
            return Results.Json(new { resumed = wasPaused }, Json);
        });

        // One event from the log's details: like `watchme forget --match`, a focus event keeps its time.
        app.MapPost("/api/forget", (HttpContext ctx) =>
        {
            if (!FromThisPage(ctx))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!long.TryParse(ctx.Request.Query["id"], out var id))
                return Results.BadRequest("Which event? Pass id.");
            var redact = ctx.Request.Query["redact"] == "1";
            using var db = Database.Open(Paths.Database);
            var plan = Forgetting.Apply(db, new Forgetting.Selection(null, null, [], EventId: id), redact, Clock.NowMs());
            return Results.Json(new { plan.Removed, Redacted = plan.RedactedCount }, Json);
        });

        var url = $"http://127.0.0.1:{port}/";
        try
        {
            app.Start();
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine($"Could not listen on {url}: {ex.Message}");
            return 1;
        }

        Console.WriteLine($"Watchme dashboard on {url}  (Ctrl+C to stop)");
        if (open)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { Console.Error.WriteLine($"Could not open a browser: {ex.Message}"); }
        }
        if (parent is { } parentPid)
            StopWithParent(app, parentPid);
        app.WaitForShutdown();
        return 0;
    }

    /// <summary>Stops the server when the process that started it exits (or is already gone).</summary>
    private static void StopWithParent(WebApplication app, int pid)
    {
        Process owner;
        try { owner = Process.GetProcessById(pid); }
        catch (ArgumentException)
        {
            app.Lifetime.StopApplication();
            return;
        }
        _ = owner.WaitForExitAsync().ContinueWith(_ => app.Lifetime.StopApplication(), TaskScheduler.Default);
    }

    /// <summary>A request the dashboard page itself made: it carries our header, and any Origin is ours.</summary>
    internal static bool FromThisPage(HttpContext ctx)
    {
        if (ctx.Request.Headers["X-Watchme"] != "1")
            return false;
        var origin = ctx.Request.Headers.Origin.ToString();
        if (origin.Length == 0)
            return true;
        return Uri.TryCreate(origin, UriKind.Absolute, out var o) && o.Scheme == "http" &&
               o.Host is ("127.0.0.1" or "localhost") && o.Port == ctx.Request.Host.Port;
    }

    private static DateOnly? Date(HttpContext ctx, string key) =>
        DateOnly.TryParseExact(ctx.Request.Query[key], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : null;

    private static WatchmeConfig LoadConfig() =>
        File.Exists(Paths.Config) ? WatchmeConfig.Load(Paths.Config) : new WatchmeConfig();

    private static object PostPayload(DailyPost post, string postsDir, WatchmeConfig config)
    {
        var dateStr = post.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var coverPath = DailyPostStore.TryFindCoverPath(postsDir, post.Date);
        var coverUrl = coverPath is not null
            ? $"/api/post/cover?date={dateStr}&v={File.GetLastWriteTimeUtc(coverPath).Ticks}"
            : null;
        return new
        {
            exists = true,
            date = dateStr,
            post.Title,
            post.Body,
            post.Markdown,
            post.Model,
            generated = post.Generated?.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
            path = post.FilePath,
            fileName = Path.GetFileName(post.FilePath),
            hasActivity = true,
            hasCover = coverPath is not null,
            coverUrl,
            coverPath,
            coverEnabled = config.PostCoverEnabled,
            coverCli = config.PostCoverCli,
        };
    }
}
