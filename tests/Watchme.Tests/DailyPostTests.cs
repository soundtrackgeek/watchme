using System.Text.Json.Nodes;
using Watchme.Agent;
using Watchme.Core;

namespace Watchme.Tests;

public sealed class DailyPostTests : IDisposable
{
    private const long Min = 60_000;
    private static readonly DateOnly Day = new(2026, 12, 3);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "watchme-post-tests-" + Guid.NewGuid().ToString("N"));

    public DailyPostTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static long At(int hour, int minute = 0, int dayOffset = 0) =>
        Dashboard.DayStart(Day.AddDays(dayOffset)) + (hour * 60 + minute) * Min;

    [Fact]
    public void Brief_has_no_activity_on_empty_day()
    {
        using var db = Database.Open(":memory:");
        var brief = DailyBrief.Build(db, Day);
        Assert.False(brief.HasActivity);
        Assert.Equal("", brief.Text);
    }

    [Fact]
    public void Brief_includes_all_sources_and_extra_narrative_details()
    {
        using var db = Database.Open(":memory:");
        db.Insert([
            new WatchEvent(At(9, 0), EventSources.Agent, "start"),
            new WatchEvent(At(9, 0), EventSources.Focus, "foreground") { App = "Code.exe", Title = "DailyPost.cs - watchme" },
            new WatchEvent(At(9, 45), EventSources.Focus, "foreground") { App = "msedge.exe", Title = "Tiësto - Rate Your Music" },
            new WatchEvent(At(10, 0), EventSources.Agent, "stop"),
            new WatchEvent(At(9, 10), EventSources.T3, "run")
            {
                ExtId = "t3-1",
                Data = """{"thread_id":"th1","thread":"Blog reports","project":"watchme","model_label":"Neon (Medium)","duration_s":120,"status":"completed","subagent":false,"prompt":"Write a daily blog post feature using agy"}""",
            },
            new WatchEvent(At(9, 11), EventSources.T3, "run")
            {
                ExtId = "t3-sub",
                Data = """{"thread_id":"th2","thread":"Sub","project":"watchme","model_label":"Neon (Medium)","duration_s":30,"status":"completed","subagent":true,"prompt":"Should be omitted from prompts"}""",
            },
            new WatchEvent(At(9, 20), EventSources.Git, "commit")
            {
                ExtId = "git-1",
                Title = "Committed to watchme (master): Add full daily post pipeline",
                Data = """{"repo":"watchme","branch":"master","message":"Add full daily post pipeline with dashboard integration"}""",
            },
            new WatchEvent(At(9, 30), EventSources.Capsule, "entry")
            {
                ExtId = "cap-1",
                Title = "Wrote “Morning thoughts”",
                Data = """{"uuid":"u1","title":"Morning thoughts","excerpt":"Finished coffee and planned the daily blog feature.","words":42,"mood":"good","tags":["coding","coffee"],"place":"Oslo","weather":"clear 2C","hidden":false}""",
            },
            new WatchEvent(At(9, 40), EventSources.Capsule, "entry")
            {
                ExtId = "cap-hidden",
                Title = "Wrote a hidden entry",
                Data = """{"uuid":"u2","words":10,"hidden":true}""",
            },
            new WatchEvent(At(9, 50), EventSources.AuroraNg, "listen")
            {
                ExtId = "aur-1",
                Title = "Tiësto – Just Be",
                Data = """{"artist":"Tiësto","album":"Just Be","listened_s":240,"play":true}""",
            },
        ]);

        var brief = DailyBrief.Build(db, Day);
        Assert.True(brief.HasActivity);
        Assert.Contains("DailyPost.cs - watchme", brief.Text);
        Assert.Contains("Write a daily blog post feature using agy", brief.Text);
        Assert.DoesNotContain("Should be omitted from prompts", brief.Text);
        Assert.Contains("Add full daily post pipeline with dashboard integration", brief.Text);
        Assert.Contains("Finished coffee and planned the daily blog feature.", brief.Text);
        Assert.Contains("a hidden entry", brief.Text);
        Assert.Contains("Tiësto – Just Be", brief.Text);
    }

    [Fact]
    public void Extract_title_and_body_handles_h1_fences_quotes_and_fallback()
    {
        var (t1, b1) = DailyPost.ExtractTitleAndBody("# Coding and Trance\n\n*Thursday, 3 December 2026*\n\nWrote code all morning.", Day);
        Assert.Equal("Coding and Trance", t1);
        Assert.Equal("Wrote code all morning.", b1);

        var fenced = """
            ```markdown
            # "Wrapped Title"

            Here is a snippet:
            ```csharp
            var x = 1;
            ```
            Done.
            ```
            """;
        var (t2, b2) = DailyPost.ExtractTitleAndBody(fenced, Day);
        Assert.Equal("Wrapped Title", t2);
        Assert.Contains("```csharp", b2);
        Assert.EndsWith("Done.", b2);

        var (t3, b3) = DailyPost.ExtractTitleAndBody("Just a plain paragraph without a heading.", Day);
        Assert.Equal("Daily log — 3 December 2026", t3);
        Assert.Equal("Just a plain paragraph without a heading.", b3);
    }

    [Fact]
    public void Format_and_parse_markdown_roundtrips_frontmatter_and_handles_plain_files()
    {
        var when = new DateTimeOffset(2026, 12, 3, 19, 15, 0, TimeSpan.FromHours(1));
        var title = "Tiësto, \"Quoted\": Notes \\ Paths";
        var body = "First paragraph.\n\n## Music\n\nSpinning classics.";
        var md = DailyPost.FormatMarkdown(Day, title, body, "Gemini 4 Neon (Medium)", when);
        var path = DailyPostStore.PathFor(_dir, Day);

        var parsed = DailyPost.ParseMarkdown(md, Day, path);
        Assert.Equal(Day, parsed.Date);
        Assert.Equal(title, parsed.Title);
        Assert.Equal("Gemini 4 Neon (Medium)", parsed.Model);
        Assert.Equal(when, parsed.Generated);
        Assert.Equal(body, parsed.Body);
        Assert.Equal(md, parsed.Markdown);

        var plain = DailyPost.ParseMarkdown("# Hand-edited Note\n\nSimple thoughts.", Day, path);
        Assert.Equal("Hand-edited Note", plain.Title);
        Assert.Equal("Simple thoughts.", plain.Body);
        Assert.Null(plain.Model);
    }

    [Fact]
    public void Store_saves_lists_newest_first_and_overwrites()
    {
        var day1 = new DateOnly(2026, 12, 1);
        var day2 = new DateOnly(2026, 12, 3);
        var when = DateTimeOffset.Now;

        DailyPostStore.Save(_dir, new DailyPost(day1, "First", "Body 1", DailyPost.FormatMarkdown(day1, "First", "Body 1", "m", when), "m", when, DailyPostStore.PathFor(_dir, day1)));
        DailyPostStore.Save(_dir, new DailyPost(day2, "Second", "Body 2", DailyPost.FormatMarkdown(day2, "Second", "Body 2", "m", when), "m", when, DailyPostStore.PathFor(_dir, day2)));
        DailyPostStore.Save(_dir, new DailyPost(day2, "Second v2", "Body 2b", DailyPost.FormatMarkdown(day2, "Second v2", "Body 2b", "m", when), "m", when, DailyPostStore.PathFor(_dir, day2)));

        File.WriteAllText(Path.Combine(_dir, "notes.md"), "# Ignored non-date file");

        var list = DailyPostStore.List(_dir);
        Assert.Equal([day2, day1], list.Select(p => p.Date));
        Assert.Equal("Second v2", DailyPostStore.TryRead(_dir, day2)!.Title);
        Assert.Null(DailyPostStore.TryRead(_dir, new DateOnly(2026, 12, 2)));
    }

    [Fact]
    public async Task Generator_invokes_agy_with_expected_flags_and_stdin_and_respects_existing_and_errors()
    {
        using var db = Database.Open(":memory:");
        var config = new WatchmeConfig { PostsDir = _dir };

        // Empty day: never invokes CLI.
        var called = false;
        var emptyResult = await DailyPostGenerator.GenerateAsync(db, config, Day, runner: (_, _) =>
        {
            called = true;
            return Task.FromResult(new DailyPostGenerator.CliResult(0, "", "", false));
        });
        Assert.Equal(DailyPostGenerator.Status.NoActivity, emptyResult.Status);
        Assert.False(called);

        db.Insert([
            new WatchEvent(At(10), EventSources.Agent, "start"),
            new WatchEvent(At(10), EventSources.Focus, "foreground") { App = "Code.exe", Title = "Program.cs" },
            new WatchEvent(At(10, 30), EventSources.Agent, "stop"),
        ]);

        DailyPostGenerator.CliRequest? captured = null;
        var streamOutput = """
            {"event":"init","conversation_id":"c1"}
            {"event":"step_update","step_update":{"step_type":"agent_response","text_delta":"# Code Morning\n\n"}}
            {"event":"result","result":{"status":"SUCCESS","response":"# Code Morning\n\nSpent thirty minutes in Program.cs."}}
            """;

        var ok = await DailyPostGenerator.GenerateAsync(db, config, Day, runner: (req, _) =>
        {
            captured = req;
            return Task.FromResult(new DailyPostGenerator.CliResult(0, streamOutput, "", false));
        });

        Assert.Equal(DailyPostGenerator.Status.Generated, ok.Status);
        Assert.NotNull(ok.Post);
        Assert.Equal("Code Morning", ok.Post!.Title);
        Assert.Equal("Gemini 4 Neon (Medium)", ok.Post.Model);
        Assert.True(File.Exists(ok.Post.FilePath));

        Assert.NotNull(captured);
        Assert.Equal(["--model", "gemini-4-neon-medium", "--input-format", "stream-json", "--output-format", "stream-json", "--disable-slash-commands", "--print-timeout", "300s", "-p", ""], captured!.Args);
        var stdinObj = JsonNode.Parse(captured.Stdin.Trim())!.AsObject();
        Assert.Equal("user", stdinObj["event"]!.GetValue<string>());
        Assert.Contains("Program.cs", stdinObj["message"]!["content"]!.GetValue<string>());

        // Existing post is returned without invoking CLI unless regenerate = true.
        called = false;
        var cached = await DailyPostGenerator.GenerateAsync(db, config, Day, regenerate: false, runner: (_, _) =>
        {
            called = true;
            return Task.FromResult(new DailyPostGenerator.CliResult(0, "", "", false));
        });
        Assert.Equal(DailyPostGenerator.Status.Existing, cached.Status);
        Assert.False(called);

        // Failure on regenerate leaves the existing post intact.
        var failed = await DailyPostGenerator.GenerateAsync(db, config, Day, regenerate: true, runner: (_, _) =>
            Task.FromResult(new DailyPostGenerator.CliResult(1, """{"event":"result","result":{"status":"ERROR","error":"quota exceeded"}}""", "", false)));
        Assert.Equal(DailyPostGenerator.Status.Failed, failed.Status);
        Assert.Contains("quota exceeded", failed.Error);
        Assert.Equal("Code Morning", DailyPostStore.TryRead(_dir, Day)!.Title);

        // Timeout reports cleanly.
        var timedOut = await DailyPostGenerator.GenerateAsync(db, config, Day, regenerate: true, runner: (_, _) =>
            Task.FromResult(new DailyPostGenerator.CliResult(-1, "", "", TimedOut: true)));
        Assert.Equal(DailyPostGenerator.Status.Failed, timedOut.Status);
        Assert.Contains("timed out", timedOut.Error);
    }

    [Fact]
    public async Task Scheduler_writes_yesterday_and_backs_off_after_failure()
    {
        var dbPath = Path.Combine(_dir, "watchme.db");
        using (var db = Database.Open(dbPath))
        {
            db.Insert([
                new WatchEvent(At(11), EventSources.Agent, "start"),
                new WatchEvent(At(11), EventSources.Focus, "foreground") { App = "Code.exe", Title = "Tests" },
                new WatchEvent(At(11, 20), EventSources.Agent, "stop"),
            ]);
        }

        var config = new WatchmeConfig { PostsDir = Path.Combine(_dir, "posts") };
        var scheduler = new DailyPostScheduler(dbPath, config);
        var todayMorning = new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.FromHours(1));

        // First attempt fails -> recorded in meta and triggers backoff.
        var calls = 0;
        var r1 = await scheduler.TryGenerateYesterdayAsync(todayMorning, (_, _) =>
        {
            calls++;
            return Task.FromResult(new DailyPostGenerator.CliResult(1, "", "auth expired", false));
        }, CancellationToken.None);
        Assert.Equal(DailyPostGenerator.Status.Failed, r1!.Status);
        Assert.Equal(1, calls);
        using (var db = Database.Open(dbPath))
            Assert.Contains("auth expired", db.GetMeta("post:last_error"));

        // 10 minutes later: skipped because of 1h backoff.
        var r2 = await scheduler.TryGenerateYesterdayAsync(todayMorning.AddMinutes(10), (_, _) =>
        {
            calls++;
            return Task.FromResult(new DailyPostGenerator.CliResult(0, "", "", false));
        }, CancellationToken.None);
        Assert.Null(r2);
        Assert.Equal(1, calls);

        // After 1h+: retries, succeeds, and clears post:last_error.
        var r3 = await scheduler.TryGenerateYesterdayAsync(todayMorning.AddMinutes(65), (_, _) =>
        {
            calls++;
            return Task.FromResult(new DailyPostGenerator.CliResult(0, """{"event":"result","result":{"status":"SUCCESS","response":"# Yesterday\n\nGood day."}}""", "", false));
        }, CancellationToken.None);
        Assert.Equal(DailyPostGenerator.Status.Generated, r3!.Status);
        Assert.Equal(2, calls);
        using (var db = Database.Open(dbPath))
            Assert.Equal("", db.GetMeta("post:last_error"));

        // Subsequent check sees the file on disk and skips without calling CLI.
        var r4 = await scheduler.TryGenerateYesterdayAsync(todayMorning.AddMinutes(80), (_, _) =>
        {
            calls++;
            return Task.FromResult(new DailyPostGenerator.CliResult(0, "", "", false));
        }, CancellationToken.None);
        Assert.Null(r4);
        Assert.Equal(2, calls);
    }
}
