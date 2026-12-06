using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Watchme.Core;

/// <summary>Generates a daily Markdown blog post by invoking the configured local AI CLI (<c>agy</c>, <c>claude</c>, or <c>codex</c>).</summary>
public static class DailyPostGenerator
{
    public const string DefaultPrompt = """
        Write a casual, engaging first-person daily blog post ("what I got up to today" style — warm, observant, readable, not corporate or overly dramatic).
        Stay strictly faithful to the recorded Watchme activity brief below; never invent events, times, projects, or details not in the log.
        Weave together coding and projects, web browsing and searches, music listening and ratings, file or library work, and journal moods naturally into short narrative paragraphs (with optional ## subheadings if the day had distinct chapters; aim for ~300–600 words depending on how busy the day was).
        Output format: Start directly on line 1 with a catchy, natural Markdown H1 title (`# Title`, without the date in the title), followed by a blank line and the Markdown post body. No preamble, no meta-commentary, and no wrapping code fences. Do not run any tools or read or write any files.
        """;

    public enum Status { Generated, Existing, NoActivity, Failed }

    public sealed record CliRequest(
        string Executable,
        IReadOnlyList<string> Args,
        string Stdin,
        string WorkingDirectory,
        TimeSpan Timeout);

    public sealed record CliResult(int ExitCode, string Stdout, string Stderr, bool TimedOut);

    public delegate Task<CliResult> CliRunner(CliRequest request, CancellationToken ct);

    public sealed record GenerateResult(Status Status, DailyPost? Post, string? Error = null);

    public static async Task<GenerateResult> GenerateAsync(
        Database db,
        WatchmeConfig config,
        DateOnly day,
        bool regenerate = false,
        string? modelOverride = null,
        string? effortOverride = null,
        CliRunner? runner = null,
        DateTimeOffset? now = null,
        CancellationToken ct = default)
    {
        var postsDir = Paths.ResolvePostsDir(config.PostsDir);
        if (!regenerate && DailyPostStore.TryRead(postsDir, day) is { } existing)
            return new GenerateResult(Status.Existing, existing);

        var brief = DailyBrief.Build(db, day);
        if (!brief.HasActivity)
            return new GenerateResult(Status.NoActivity, null);

        var promptHeader = BuildPromptHeader(config, day);
        var fullPrompt = $"{promptHeader}\n\nActivity log:\n\n{brief.Text}\n";
        var (args, stdin) = BuildInvocation(config, promptHeader, brief.Text, fullPrompt, modelOverride, effortOverride);

        var workDir = Path.Combine(Path.GetTempPath(), "watchme-post-work");
        Directory.CreateDirectory(workDir);

        var timeout = TimeSpan.FromSeconds(Math.Clamp(config.PostTimeoutSeconds, 15, 3600));
        var exe = ResolveExecutable(config.PostCli);
        var request = new CliRequest(exe, args, stdin, workDir, timeout);

        CliResult result;
        try
        {
            result = await (runner ?? RunProcessAsync)(request, ct);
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
            return new GenerateResult(Status.Failed, null, $"{config.PostCli} timed out after {(int)timeout.TotalSeconds}s.");

        var cliKind = CliKind(config.PostCli);
        if (!TryExtractOutput(cliKind, result.Stdout, out var outputText, out var parsedError))
        {
            var err = parsedError ?? FirstLine(result.Stderr) ?? $"exited with code {result.ExitCode}";
            return new GenerateResult(Status.Failed, null, $"{config.PostCli} failed: {err}");
        }

        if (result.ExitCode != 0)
        {
            var err = parsedError ?? FirstLine(result.Stderr) ?? FirstLine(result.Stdout) ?? $"exited with code {result.ExitCode}";
            return new GenerateResult(Status.Failed, null, $"{config.PostCli} exited with code {result.ExitCode}: {err}");
        }

        if (string.IsNullOrWhiteSpace(outputText))
            return new GenerateResult(Status.Failed, null, $"{config.PostCli} returned an empty response.");

        var (title, body) = DailyPost.ExtractTitleAndBody(outputText, day);
        var modelLabel = ModelDisplay(config, modelOverride, effortOverride);
        var generated = now ?? DateTimeOffset.Now;
        var markdown = DailyPost.FormatMarkdown(day, title, body, modelLabel, generated);
        var filePath = DailyPostStore.PathFor(postsDir, day);
        var post = new DailyPost(day, title, body, markdown, modelLabel, generated, filePath);
        DailyPostStore.Save(postsDir, post);
        return new GenerateResult(Status.Generated, post);
    }

    internal static string BuildPromptHeader(WatchmeConfig config, DateOnly day)
    {
        var instructions = string.IsNullOrWhiteSpace(config.PostPrompt) ? DefaultPrompt.Trim() : config.PostPrompt.Trim();
        return $"{instructions}\n\nTarget date: {day:yyyy-MM-dd} ({DailyPost.FormatDisplayDate(day)}).";
    }

    internal static (List<string> Args, string Stdin) BuildInvocation(
        WatchmeConfig config,
        string promptHeader,
        string briefText,
        string fullPrompt,
        string? modelOverride,
        string? effortOverride)
    {
        var cli = CliKind(config.PostCli);
        var model = string.IsNullOrWhiteSpace(modelOverride) ? config.PostModel : modelOverride.Trim();
        var effort = string.IsNullOrWhiteSpace(effortOverride) ? config.PostEffort : effortOverride.Trim();
        var timeoutSeconds = Math.Clamp(config.PostTimeoutSeconds, 15, 3600);

        switch (cli)
        {
            case "agy":
            {
                var args = new List<string>();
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
                args.Add("--input-format");
                args.Add("stream-json");
                args.Add("--output-format");
                args.Add("stream-json");
                args.Add("--disable-slash-commands");
                args.Add("--print-timeout");
                args.Add($"{timeoutSeconds}s");
                args.Add("-p");
                args.Add("");

                var payload = JsonSerializer.Serialize(new
                {
                    @event = "user",
                    message = new { content = fullPrompt },
                });
                return (args, payload + "\n");
            }
            case "claude":
            {
                var args = new List<string> { "-p", "--tools", "", "--no-session-persistence" };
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
                args.Add(promptHeader);
                return (args, briefText);
            }
            case "codex":
            {
                var args = new List<string> { "exec", "--ephemeral", "--skip-git-repo-check", "-s", "read-only" };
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
                return (args, fullPrompt);
            }
            default:
            {
                var args = new List<string> { "-p" };
                if (!string.IsNullOrWhiteSpace(model))
                {
                    args.Add("--model");
                    args.Add(model);
                }
                args.Add(promptHeader);
                return (args, briefText);
            }
        }
    }

    public static string? ModelDisplay(WatchmeConfig config, string? modelOverride = null, string? effortOverride = null)
    {
        var model = string.IsNullOrWhiteSpace(modelOverride) ? config.PostModel : modelOverride.Trim();
        var effort = string.IsNullOrWhiteSpace(effortOverride) ? config.PostEffort : effortOverride.Trim();
        if (string.IsNullOrWhiteSpace(model))
            return config.PostCli;

        var label = FormatModelLabel(model);
        if (!string.IsNullOrWhiteSpace(effort) && !label.Contains($"({effort})", StringComparison.OrdinalIgnoreCase))
            label = $"{label} ({CultureInfo.InvariantCulture.TextInfo.ToTitleCase(effort.ToLowerInvariant())})";
        return label;
    }

    internal static string FormatModelLabel(string model) => model.ToLowerInvariant() switch
    {
        "gemini-4-neon-low" => "Gemini 4 Neon (Low)",
        "gemini-4-neon-medium" => "Gemini 4 Neon (Medium)",
        "gemini-4-neon-high" => "Gemini 4 Neon (High)",
        "gemini-4-neon-xhigh" => "Gemini 4 Neon (XHigh)",
        "gemini-4-carbon-low" => "Gemini 4 Carbon (Low)",
        "gemini-4-carbon-medium" => "Gemini 4 Carbon (Medium)",
        "gemini-4-carbon-high" => "Gemini 4 Carbon (High)",
        "gemini-4-hydrogen-low" => "Gemini 4 Hydrogen (Low)",
        "gemini-4-hydrogen-medium" => "Gemini 4 Hydrogen (Medium)",
        "gemini-4-hydrogen-high" => "Gemini 4 Hydrogen (High)",
        "gemini-4-hydrogen-xhigh" => "Gemini 4 Hydrogen (XHigh)",
        _ => model,
    };

    internal static string CliKind(string cli)
    {
        var name = Path.GetFileNameWithoutExtension(cli.Trim());
        return name.ToLowerInvariant();
    }

    internal static string ResolveExecutable(string cli)
    {
        if (string.IsNullOrWhiteSpace(cli))
            cli = "agy";

        if (Path.IsPathRooted(cli) || cli.Contains('\\') || cli.Contains('/'))
            return cli;

        var kind = CliKind(cli);
        if (kind == "agy")
        {
            // Check %LOCALAPPDATA%\agy\bin\agy.exe if agy isn't on the service/agent PATH.
            var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agy", "bin", "agy.exe");
            if (FindOnPath("agy", [".exe"]) is null && File.Exists(fallback))
                return fallback;
        }
        else if (kind == "codex" && OperatingSystem.IsWindows())
        {
            if (FindOnPath("codex", [".exe"]) is { } exeOnPath)
                return exeOnPath;

            // Prefer the native codex.exe bundled in @openai/codex so background agent runs do not depend on node/fnm PATH.
            if (FindBundledWindowsCodexExe() is { } nativeExe)
                return nativeExe;

            if (FindOnPath("codex", [".cmd", ".bat"]) is { } cmdOnPath)
                return cmdOnPath;

            var npmCmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "codex.cmd");
            if (File.Exists(npmCmd))
                return npmCmd;
        }
        else if (OperatingSystem.IsWindows())
        {
            if (FindOnPath(cli, [".exe", ".cmd", ".bat"]) is { } resolved)
                return resolved;
        }
        return cli;
    }

    private static string? FindBundledWindowsCodexExe()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
            return null;

        var codexRoot = Path.Combine(appData, "npm", "node_modules", "@openai", "codex");
        var targets = RuntimeInformation.OSArchitecture == Architecture.Arm64
            ? new[]
            {
                ("@openai\\codex-win32-arm64", "aarch64-pc-windows-msvc"),
                ("@openai\\codex-win32-x64", "x86_64-pc-windows-msvc"),
            }
            : new[]
            {
                ("@openai\\codex-win32-x64", "x86_64-pc-windows-msvc"),
                ("@openai\\codex-win32-arm64", "aarch64-pc-windows-msvc"),
            };

        foreach (var (pkg, triple) in targets)
        {
            var nested = Path.Combine(codexRoot, "node_modules", pkg, "vendor", triple, "bin", "codex.exe");
            if (File.Exists(nested))
                return nested;

            var direct = Path.Combine(codexRoot, "vendor", triple, "bin", "codex.exe");
            if (File.Exists(direct))
                return direct;
        }
        return null;
    }

    private static string? FindOnPath(string command, string[] exts)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        var hasExt = Path.HasExtension(command);
        var candidates = hasExt ? [""] : exts;
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var ext in candidates)
            {
                try
                {
                    var full = Path.Combine(dir.Trim('"'), command + ext);
                    if (File.Exists(full))
                        return full;
                }
                catch (ArgumentException) { }
            }
        }
        return null;
    }

    internal static bool TryExtractOutput(string cliKind, string stdout, out string text, out string? error)
    {
        text = stdout.Trim();
        error = null;
        if (cliKind != "agy")
            return true;

        // Parse agy stream-json NDJSON lines when present; fall back to plain text if not JSON.
        var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var sawJson = false;
        string? resultResponse = null;
        string? resultStatus = null;
        string? resultError = null;
        var deltas = new StringBuilder();

        foreach (var line in lines)
        {
            if (!line.StartsWith('{'))
                continue;
            try
            {
                if (JsonNode.Parse(line) is not JsonObject obj)
                    continue;
                var ev = obj["event"]?.GetValue<string>();
                if (ev is null)
                    continue;
                sawJson = true;

                if (ev == "step_update" && obj["step_update"] is JsonObject step
                    && step["step_type"]?.GetValue<string>() == "agent_response"
                    && step["text_delta"]?.GetValue<string>() is { } delta)
                {
                    deltas.Append(delta);
                }
                else if (ev == "result" && obj["result"] is JsonObject res)
                {
                    resultStatus = res["status"]?.GetValue<string>();
                    resultResponse = res["response"]?.GetValue<string>();
                    resultError = res["error"]?.GetValue<string>();
                }
            }
            catch (JsonException)
            {
            }
        }

        if (!sawJson)
            return true;

        if (!string.IsNullOrEmpty(resultError) || string.Equals(resultStatus, "ERROR", StringComparison.OrdinalIgnoreCase))
        {
            error = resultError ?? "unknown error";
            text = "";
            return false;
        }

        text = (!string.IsNullOrWhiteSpace(resultResponse) ? resultResponse : deltas.ToString()).Trim();
        return true;
    }

    public static async Task<CliResult> RunProcessAsync(CliRequest request, CancellationToken ct)
    {
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var isBatch = OperatingSystem.IsWindows()
            && (request.Executable.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
                || request.Executable.EndsWith(".bat", StringComparison.OrdinalIgnoreCase));
        var info = new ProcessStartInfo(isBatch ? "cmd.exe" : request.Executable)
        {
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = utf8NoBom,
            StandardOutputEncoding = utf8NoBom,
            StandardErrorEncoding = utf8NoBom,
        };
        if (isBatch)
        {
            info.ArgumentList.Add("/d");
            info.ArgumentList.Add("/c");
            info.ArgumentList.Add(request.Executable);
        }
        foreach (var arg in request.Args)
            info.ArgumentList.Add(arg);

        // When invoked from an IDE/ACP agent shell, clear harness env vars that override agy auth/storage.
        var hadAgentEnv = info.Environment.ContainsKey("ANTIGRAVITY_AGENT");
        foreach (var key in info.Environment.Keys.Where(k =>
            k.Equals("AGY_ACP_FORCE_FILE_STORAGE", StringComparison.OrdinalIgnoreCase)
            || k.Equals("GEMINI_HOME", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("ANTIGRAVITY_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            info.Environment.Remove(key);
        }
        if (hadAgentEnv)
            info.Environment.Remove("SSH_CONNECTION");

        using var process = Process.Start(info) ?? throw new InvalidOperationException($"Failed to start {request.Executable}.");
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(request.Timeout);

        var stdoutTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);

        try
        {
            if (request.Stdin.Length > 0)
                await process.StandardInput.WriteAsync(request.Stdin.AsMemory(), timeoutCts.Token);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // Process exited before reading all of stdin; let WaitForExit capture its error output.
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryKill(process);
            return new CliResult(-1, await SafeRead(stdoutTask), await SafeRead(stderrTask), TimedOut: true);
        }

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryKill(process);
            return new CliResult(-1, await SafeRead(stdoutTask), await SafeRead(stderrTask), TimedOut: true);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }

        return new CliResult(process.ExitCode, await stdoutTask, await stderrTask, TimedOut: false);

        static void TryKill(Process p)
        {
            try { p.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }

        static async Task<string> SafeRead(Task<string> task)
        {
            try { return await task.WaitAsync(TimeSpan.FromSeconds(2)); }
            catch { return ""; }
        }
    }

    private static string? FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
}
