using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Watchme.Core;

/// <summary>
/// Generates a 1980s-style magazine cover image for a daily blog post by invoking the configured
/// local AI CLI (defaults to <c>codex</c> with its built-in ChatGPT image generation tool).
/// </summary>
public static class DailyPostCoverGenerator
{
    public const string DefaultPrompt = """
        Make a magazine cover inspired by this blog post below. Make the aesthetic of the magazine like it was released in the 1980s, but put the date on the magazine to {date}:

        Art direction: Design it like a packed, authentic 1980s newsstand computer, gaming, and music magazine cover with weathered glossy print texture, subtle paper creases, and edge wear. Include:
        - A top tagline banner, a bold 1980s extruded masthead, the issue date ({date}), an issue number, and a retro cover price in the top corner.
        - A punchy main cover headline inspired by the blog post title, plus a left-hand column of 5–6 specific cover-line teasers pulled directly from the highlights, projects, albums, tools, and stories in the post.
        - A bright starburst promo badge, a bottom highlight strip naming standout artists, games, or projects from the post, and a classic newsstand barcode in the bottom-right corner.
        - A richly detailed central 1980s editorial illustration weaving together multiple concrete elements from the post (e.g. a retro CRT showing multiple apps/games, vinyl sleeves or cassettes, labeled floppy disks, handwritten notes, warm lighting, and seasonal or personal details from the day).
        """;

    internal const string OutputFileName = "cover.png";

    public enum Status { Generated, Existing, MissingPost, Failed }

    public sealed record GenerateResult(Status Status, string? CoverPath, string? Error = null);

    public static Task<GenerateResult> GenerateAsync(
        WatchmeConfig config,
        DateOnly day,
        bool regenerate = false,
        string? modelOverride = null,
        string? effortOverride = null,
        DailyPostGenerator.CliRunner? runner = null,
        string? codexHomeOverride = null,
        CancellationToken ct = default)
    {
        var postsDir = Paths.ResolvePostsDir(config.PostsDir);
        var post = DailyPostStore.TryRead(postsDir, day);
        if (post is null)
            return Task.FromResult(new GenerateResult(Status.MissingPost, null, $"No blog post found for {day:yyyy-MM-dd}."));

        return GenerateAsync(config, post, regenerate, modelOverride, effortOverride, runner, codexHomeOverride, ct);
    }

    public static async Task<GenerateResult> GenerateAsync(
        WatchmeConfig config,
        DailyPost post,
        bool regenerate = false,
        string? modelOverride = null,
        string? effortOverride = null,
        DailyPostGenerator.CliRunner? runner = null,
        string? codexHomeOverride = null,
        CancellationToken ct = default)
    {
        var postsDir = Paths.ResolvePostsDir(config.PostsDir);
        if (!regenerate && DailyPostStore.TryFindCoverPath(postsDir, post.Date) is { } existing)
            return new GenerateResult(Status.Existing, existing);

        var workDir = Path.Combine(Path.GetTempPath(), $"watchme-cover-{post.Date:yyyy-MM-dd}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workDir);

        try
        {
            var cli = string.IsNullOrWhiteSpace(config.PostCoverCli) ? "codex" : config.PostCoverCli.Trim();
            var prompt = BuildPrompt(config, post, OutputFileName);
            var (args, stdin) = BuildInvocation(config, cli, workDir, prompt, modelOverride, effortOverride);

            var timeout = TimeSpan.FromSeconds(Math.Clamp(config.PostCoverTimeoutSeconds, 30, 3600));
            var exe = DailyPostGenerator.ResolveExecutable(cli);
            var request = new DailyPostGenerator.CliRequest(exe, args, stdin, workDir, timeout);

            DailyPostGenerator.CliResult result;
            try
            {
                result = await (runner ?? DailyPostGenerator.RunProcessAsync)(request, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new GenerateResult(Status.Failed, null, $"Could not start '{exe}': {ex.Message}");
            }

            if (result.TimedOut)
                return new GenerateResult(Status.Failed, null, $"{cli} timed out after {(int)timeout.TotalSeconds}s.");

            var parsed = ParseCodexOutput(result.Stdout);
            var generatedFile = FindGeneratedImage(workDir, OutputFileName, parsed.ThreadId, codexHomeOverride);
            if (generatedFile is not null)
            {
                var savedPath = DailyPostStore.SaveCover(postsDir, post.Date, generatedFile);
                return new GenerateResult(Status.Generated, savedPath);
            }

            var err = parsed.Error
                ?? FirstLine(result.Stderr)
                ?? (result.ExitCode != 0 ? $"exited with code {result.ExitCode}" : null)
                ?? "did not produce a cover image.";
            return new GenerateResult(Status.Failed, null, $"{cli} failed: {err}");
        }
        finally
        {
            try
            {
                if (Directory.Exists(workDir))
                    Directory.Delete(workDir, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    public static string BuildPrompt(WatchmeConfig config, DailyPost post, string outputFileName = OutputFileName)
    {
        var magazineDate = DailyPost.FormatMagazineDate(post.Date);
        var template = string.IsNullOrWhiteSpace(config.PostCoverPrompt)
            ? DefaultPrompt
            : config.PostCoverPrompt.Trim();

        string header;
        if (template.Contains("{date}", StringComparison.OrdinalIgnoreCase))
        {
            header = template.Replace("{date}", magazineDate, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            header = $"{template}\n\nPut the date on the magazine to {magazineDate}.";
        }

        var postContent = FormatPostForPrompt(post);
        var sb = new StringBuilder();
        sb.AppendLine(header);
        sb.AppendLine();
        sb.AppendLine(postContent);
        sb.AppendLine();
        sb.Append($"Use your built-in image_gen tool (not the fallback CLI) to generate a portrait magazine cover image and save the generated image as {outputFileName} in the current working directory.");
        return sb.ToString();
    }

    internal static string FormatPostForPrompt(DailyPost post)
    {
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(post.Title);
        sb.AppendLine();
        sb.Append('*').Append(DailyPost.FormatDisplayDate(post.Date)).AppendLine("*");
        var body = post.Body.ReplaceLineEndings("\n").Trim();
        if (body.Length > 0)
        {
            sb.AppendLine();
            sb.Append(body);
        }
        return sb.ToString();
    }

    internal static (List<string> Args, string Stdin) BuildInvocation(
        WatchmeConfig config,
        string cli,
        string workDir,
        string prompt,
        string? modelOverride,
        string? effortOverride)
    {
        var kind = DailyPostGenerator.CliKind(cli);
        var model = string.IsNullOrWhiteSpace(modelOverride) ? config.PostCoverModel : modelOverride.Trim();
        var effort = string.IsNullOrWhiteSpace(effortOverride) ? config.PostCoverEffort : effortOverride.Trim();

        switch (kind)
        {
            case "codex":
            {
                var args = new List<string>
                {
                    "exec",
                    "--ephemeral",
                    "--skip-git-repo-check",
                    "--enable",
                    "image_generation",
                    "--json",
                    "-s",
                    "workspace-write",
                    "-C",
                    workDir,
                };
                if (!string.IsNullOrWhiteSpace(model))
                {
                    args.Add("-m");
                    args.Add(model);
                }
                if (!string.IsNullOrWhiteSpace(effort))
                {
                    args.Add("-c");
                    args.Add($"model_reasoning_effort={effort}");
                }
                args.Add("-");
                return (args, prompt);
            }
            default:
            {
                var args = new List<string> { "-p" };
                if (!string.IsNullOrWhiteSpace(model))
                {
                    args.Add("--model");
                    args.Add(model);
                }
                if (!string.IsNullOrWhiteSpace(effort))
                {
                    args.Add("--effort");
                    args.Add(effort);
                }
                args.Add(prompt);
                return (args, "");
            }
        }
    }

    internal static (string? ThreadId, string? Error) ParseCodexOutput(string stdout)
    {
        string? threadId = null;
        string? turnError = null;
        string? itemError = null;

        var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines)
        {
            if (!line.StartsWith('{'))
                continue;
            try
            {
                if (JsonNode.Parse(line) is not JsonObject obj)
                    continue;
                var type = obj["type"]?.GetValue<string>();
                if (type == "thread.started")
                {
                    threadId = obj["thread_id"]?.GetValue<string>();
                }
                else if (type == "turn.failed")
                {
                    turnError = obj["error"]?["message"]?.GetValue<string>()
                        ?? obj["message"]?.GetValue<string>();
                }
                else if (type == "error")
                {
                    var msg = obj["message"]?.GetValue<string>();
                    if (!IsIgnorableCodexNotice(msg))
                        turnError ??= msg;
                }
                else if (type == "item.completed" && obj["item"] is JsonObject item
                    && item["type"]?.GetValue<string>() == "error")
                {
                    var msg = item["message"]?.GetValue<string>();
                    if (!IsIgnorableCodexNotice(msg))
                        itemError = msg;
                }
            }
            catch (JsonException)
            {
            }
        }

        return (threadId, turnError ?? itemError);
    }

    private static bool IsIgnorableCodexNotice(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return true;
        return message.Contains("is deprecated", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Under-development features enabled", StringComparison.OrdinalIgnoreCase);
    }

    internal static string? FindGeneratedImage(
        string workDir,
        string preferredFileName,
        string? threadId,
        string? codexHomeOverride = null)
    {
        var preferred = Path.Combine(workDir, preferredFileName);
        if (IsNonEmptyFile(preferred))
            return preferred;

        if (FindNewestImageInDir(workDir) is { } inWorkDir)
            return inWorkDir;

        if (!string.IsNullOrWhiteSpace(threadId))
        {
            var codexHome = !string.IsNullOrWhiteSpace(codexHomeOverride)
                ? codexHomeOverride
                : Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } envHome
                    ? envHome
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            var generatedDir = Path.Combine(codexHome, "generated_images", threadId);
            if (FindNewestImageInDir(generatedDir) is { } inCodexDir)
                return inCodexDir;
        }

        return null;
    }

    private static string? FindNewestImageInDir(string dir)
    {
        if (!Directory.Exists(dir))
            return null;

        try
        {
            return Directory.EnumerateFiles(dir)
                .Where(f => DailyPostStore.CoverExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .Where(IsNonEmptyFile)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static bool IsNonEmptyFile(string path)
    {
        try
        {
            return File.Exists(path) && new FileInfo(path).Length > 0;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static string? FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
}
