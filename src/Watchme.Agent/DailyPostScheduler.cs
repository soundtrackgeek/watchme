using System.Globalization;
using Watchme.Core;

namespace Watchme.Agent;

/// <summary>
/// Periodically checks whether yesterday has a Markdown blog post (and magazine cover image) and
/// generates them in the background if missing, backing off for an hour after failures.
/// </summary>
internal sealed class DailyPostScheduler(string watchmeDbPath, WatchmeConfig config)
{
    public static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan FailureBackoff = TimeSpan.FromHours(1);

    private readonly Dictionary<DateOnly, DateTimeOffset> _lastFailure = [];
    private readonly Dictionary<DateOnly, DateTimeOffset> _lastCoverFailure = [];

    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(StartupDelay, ct);
            using var timer = new PeriodicTimer(CheckInterval);
            do
            {
                if (config.PostEnabled)
                    await TryGenerateYesterdayAsync(DateTimeOffset.Now, runner: null, ct);
                if (config.PostCoverEnabled)
                    await TryGenerateYesterdayCoverAsync(DateTimeOffset.Now, runner: null, ct);
            } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException)
        {
        }
    }

    internal async Task<DailyPostGenerator.GenerateResult?> TryGenerateYesterdayAsync(
        DateTimeOffset now,
        DailyPostGenerator.CliRunner? runner,
        CancellationToken ct)
    {
        var yesterday = DateOnly.FromDateTime(now.LocalDateTime).AddDays(-1);
        var postsDir = Paths.ResolvePostsDir(config.PostsDir);

        if (DailyPostStore.TryRead(postsDir, yesterday) is not null)
            return null;

        if (_lastFailure.TryGetValue(yesterday, out var failedAt) && now - failedAt < FailureBackoff)
            return null;

        if (!File.Exists(watchmeDbPath) && watchmeDbPath != ":memory:")
            return null;

        Database? db = null;
        try
        {
            db = Database.Open(watchmeDbPath);
            var result = await DailyPostGenerator.GenerateAsync(
                db, config, yesterday, regenerate: false, runner: runner, now: now, ct: ct);

            switch (result.Status)
            {
                case DailyPostGenerator.Status.Generated when result.Post is { } post:
                    _lastFailure.Remove(yesterday);
                    SaveError(db, "");
                    Log.Info($"Daily post written for {yesterday:yyyy-MM-dd}: {post.Title} ({post.FilePath})");
                    break;
                case DailyPostGenerator.Status.Existing:
                    _lastFailure.Remove(yesterday);
                    SaveError(db, "");
                    break;
                case DailyPostGenerator.Status.NoActivity:
                    _lastFailure.Remove(yesterday);
                    break;
                case DailyPostGenerator.Status.Failed:
                    _lastFailure[yesterday] = now;
                    var msg = result.Error ?? "unknown error";
                    SaveError(db, $"{yesterday:yyyy-MM-dd} ({now.LocalDateTime:HH:mm}): {msg}");
                    Log.Error($"Daily post for {yesterday:yyyy-MM-dd} failed: {msg}");
                    break;
            }
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _lastFailure[yesterday] = now;
            SaveError(db, $"{yesterday:yyyy-MM-dd} ({now.LocalDateTime:HH:mm}): {ex.Message}");
            Log.Error($"Daily post scheduler failed for {yesterday:yyyy-MM-dd}", ex);
            return new DailyPostGenerator.GenerateResult(DailyPostGenerator.Status.Failed, null, ex.Message);
        }
        finally
        {
            db?.Dispose();
        }
    }

    internal async Task<DailyPostCoverGenerator.GenerateResult?> TryGenerateYesterdayCoverAsync(
        DateTimeOffset now,
        DailyPostGenerator.CliRunner? runner,
        CancellationToken ct)
    {
        if (!config.PostCoverEnabled)
            return null;

        var yesterday = DateOnly.FromDateTime(now.LocalDateTime).AddDays(-1);
        var postsDir = Paths.ResolvePostsDir(config.PostsDir);

        var post = DailyPostStore.TryRead(postsDir, yesterday);
        if (post is null)
            return null;

        if (DailyPostStore.TryFindCoverPath(postsDir, yesterday) is not null)
            return null;

        if (_lastCoverFailure.TryGetValue(yesterday, out var failedAt) && now - failedAt < FailureBackoff)
            return null;

        Database? db = null;
        try
        {
            if (File.Exists(watchmeDbPath) || watchmeDbPath == ":memory:")
                db = Database.Open(watchmeDbPath);

            var result = await DailyPostCoverGenerator.GenerateAsync(
                config, post, regenerate: false, runner: runner, ct: ct);

            switch (result.Status)
            {
                case DailyPostCoverGenerator.Status.Generated when result.CoverPath is { } coverPath:
                    _lastCoverFailure.Remove(yesterday);
                    SaveMeta(db, "post:cover_last_error", "");
                    Log.Info($"Daily post cover created for {yesterday:yyyy-MM-dd}: {coverPath}");
                    break;
                case DailyPostCoverGenerator.Status.Existing:
                    _lastCoverFailure.Remove(yesterday);
                    SaveMeta(db, "post:cover_last_error", "");
                    break;
                case DailyPostCoverGenerator.Status.Failed:
                    _lastCoverFailure[yesterday] = now;
                    var msg = result.Error ?? "unknown error";
                    SaveMeta(db, "post:cover_last_error", $"{yesterday:yyyy-MM-dd} ({now.LocalDateTime:HH:mm}): {msg}");
                    Log.Error($"Daily post cover for {yesterday:yyyy-MM-dd} failed: {msg}");
                    break;
            }
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _lastCoverFailure[yesterday] = now;
            SaveMeta(db, "post:cover_last_error", $"{yesterday:yyyy-MM-dd} ({now.LocalDateTime:HH:mm}): {ex.Message}");
            Log.Error($"Daily post cover scheduler failed for {yesterday:yyyy-MM-dd}", ex);
            return new DailyPostCoverGenerator.GenerateResult(DailyPostCoverGenerator.Status.Failed, null, ex.Message);
        }
        finally
        {
            db?.Dispose();
        }
    }

    private static void SaveError(Database? db, string message) =>
        SaveMeta(db, "post:last_error", message);

    private static void SaveMeta(Database? db, string key, string message)
    {
        if (db is null)
            return;
        try
        {
            db.SetMeta(key, message);
        }
        catch
        {
            // Never let meta bookkeeping crash the background loop.
        }
    }
}
