using System.Globalization;
using Watchme.Core;

namespace Watchme.Agent;

/// <summary>
/// Periodically checks whether yesterday has a Markdown blog post and writes one in the
/// background if missing, backing off for an hour after failures.
/// </summary>
internal sealed class DailyPostScheduler(string watchmeDbPath, WatchmeConfig config)
{
    public static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan FailureBackoff = TimeSpan.FromHours(1);

    private readonly Dictionary<DateOnly, DateTimeOffset> _lastFailure = [];

    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(StartupDelay, ct);
            using var timer = new PeriodicTimer(CheckInterval);
            do
            {
                await TryGenerateYesterdayAsync(
                    DateTimeOffset.Now,
                    runner: null,
                    ct);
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

    private static void SaveError(Database? db, string message)
    {
        if (db is null)
            return;
        try
        {
            db.SetMeta("post:last_error", message);
        }
        catch
        {
            // Never let meta bookkeeping crash the background loop.
        }
    }
}
