using System.Text.Json;
using System.Text.Json.Serialization;

namespace Watchme.Core;

/// <summary>User settings, stored as JSON in the data directory. Created with defaults on first run.</summary>
public sealed class WatchmeConfig
{
    /// <summary>No keyboard or mouse input for this long marks you as idle.</summary>
    public int IdleThresholdSeconds { get; set; } = 300;

    /// <summary>A window title must stay the same this long before it is recorded (filters "Copying 45%" noise).</summary>
    public int TitleStableSeconds { get; set; } = 2;

    public int ProcessPollSeconds { get; set; } = 5;

    /// <summary>Apps whose window titles are never stored (only that they had focus).</summary>
    public List<string> RedactTitleApps { get; set; } =
        ["KeePass.exe", "KeePassXC.exe", "1Password.exe", "Bitwarden.exe"];

    /// <summary>Any title containing one of these (case-insensitive) is not stored.</summary>
    public List<string> RedactTitlePatterns { get; set; } =
        ["InPrivate", "Incognito", "Private Browsing"];

    /// <summary>Helper processes left out of process start/exit events.</summary>
    public List<string> IgnoreProcesses { get; set; } =
    [
        "conhost.exe", "dllhost.exe", "RuntimeBroker.exe", "backgroundTaskHost.exe",
        "SearchProtocolHost.exe", "SearchFilterHost.exe", "WerFault.exe", "smartscreen.exe",
        "taskhostw.exe", "WmiPrvSE.exe", "audiodg.exe", "consent.exe",
    ];

    /// <summary>Read plays, tag edits and album additions from Aurora's own databases.</summary>
    public bool AuroraEnabled { get; set; } = true;

    /// <summary>Aurora's data folder; null means %APPDATA%\com.soundtrackgeek.aurora.</summary>
    public string? AuroraDataDir { get; set; }

    /// <summary>Read the tracks you play and rate in Aurora NG from its listening history and rating log.</summary>
    public bool AuroraNgEnabled { get; set; } = true;

    /// <summary>Aurora NG's data folder; null means %LOCALAPPDATA%\aurora_ng.</summary>
    public string? AuroraNgDataDir { get; set; }

    /// <summary>Read rating changes (from any app) from Music Library's catalog.</summary>
    public bool MusicLibraryEnabled { get; set; } = true;

    /// <summary>Music Library's catalog; null means %APPDATA%\com.local.musiclibrary\music-library.sqlite3.</summary>
    public string? MusicLibraryDb { get; set; }

    /// <summary>Read file operations from Total Commander's log file (enable it under Configuration → Log file).</summary>
    public bool TotalCommanderEnabled { get; set; } = true;

    /// <summary>Path to wincmd.ini, where the log file location is read from; null means %APPDATA%\GHISLER\wincmd.ini.</summary>
    public string? TotalCommanderIni { get; set; }

    /// <summary>Read T3 Code runs (prompts, models, timing) for Claude Code, Codex, Antigravity...</summary>
    public bool T3Enabled { get; set; } = true;

    /// <summary>T3's state database; null means %USERPROFILE%\.t3\userdata\statev2.sqlite.</summary>
    public string? T3StateDb { get; set; }

    /// <summary>Read commits, checkouts, pulls, pushes... from the reflogs of repos under <see cref="GitRoots"/>.</summary>
    public bool GitEnabled { get; set; } = true;

    /// <summary>
    /// Folders holding your repos (looked for up to two levels down). New folders directly inside
    /// them are recorded too. Environment variables are expanded; missing folders are skipped.
    /// </summary>
    public List<string> GitRoots { get; set; } =
        [@"C:\_code", @"C:\code", @"%USERPROFILE%\source\repos", @"%USERPROFILE%\code"];

    /// <summary>Read the pages you visit and searches you make in Edge from its History database.</summary>
    public bool EdgeEnabled { get; set; } = true;

    /// <summary>Edge's "User Data" folder (all profiles in it are read); null means %LOCALAPPDATA%\Microsoft\Edge\User Data.</summary>
    public string? EdgeUserDataDir { get; set; }

    /// <summary>
    /// Sites recorded without page titles or addresses, only that you were there: a site matches
    /// when its host contains one of these (case-insensitive). Searches are never kept for them.
    /// </summary>
    public List<string> EdgePrivateSites { get; set; } =
    [
        "bank", "bankid", "paypal", "vipps", "klarna", "altinn", "skatteetaten", "nav.no", "helsenorge",
        "login.", "signin.", "auth.", "accounts.", "account.", "accountsettings.", "pay.", "checkout",
        "secure.", "id.", "sso.",
    ];

    /// <summary>Read the commands you run in PowerShell, logged by the hook from <c>watchme powershell install</c>.</summary>
    public bool PowerShellEnabled { get; set; } = true;

    /// <summary>Read your searches and downloads (Deezer, Usenet, Soulseek) from Flipside's activity log.</summary>
    public bool FlipsideEnabled { get; set; } = true;

    /// <summary>Flipside's data folder; null means %APPDATA%\com.soundtrackgeek.flipside.</summary>
    public string? FlipsideDataDir { get; set; }

    /// <summary>Read your searches, browsed users, Wanted additions and downloads from Forever's activity log.</summary>
    public bool ForeverEnabled { get; set; } = true;

    /// <summary>Forever's data folder; null means %APPDATA%\com.soundtrackgeek.forever.</summary>
    public string? ForeverDataDir { get; set; }

    /// <summary>Read the journal entries you write, edit and delete in Capsule from its database.</summary>
    public bool CapsuleEnabled { get; set; } = true;

    /// <summary>Capsule's journal; null means the one Capsule uses (its path settings, else %USERPROFILE%\.capsule\capsule.db).</summary>
    public string? CapsuleDb { get; set; }

    /// <summary>Show the agent in the notification area (pause, resume, dashboard, source problems).</summary>
    public bool TrayIcon { get; set; } = true;

    /// <summary>On first run, scrapers import this many days of history from apps.</summary>
    public int ScrapeBackfillDays { get; set; } = 7;

    /// <summary>Write yesterday's daily blog post automatically in the background agent.</summary>
    public bool PostEnabled { get; set; } = true;

    /// <summary>Folder where daily Markdown posts (<c>YYYY-MM-DD.md</c>) are saved; null means %LOCALAPPDATA%\Watchme\posts.</summary>
    public string? PostsDir { get; set; }

    /// <summary>CLI executable used to write daily posts (<c>agy</c>, <c>claude</c>, or <c>codex</c>).</summary>
    public string PostCli { get; set; } = "agy";

    /// <summary>Model passed to <see cref="PostCli"/>; defaults to Gemini 4 Neon (Medium).</summary>
    public string? PostModel { get; set; } = "gemini-4-neon-medium";

    /// <summary>Optional reasoning effort passed when the CLI and model take a separate <c>--effort</c> flag.</summary>
    public string? PostEffort { get; set; }

    /// <summary>How long to wait for the CLI to finish writing a daily post.</summary>
    public int PostTimeoutSeconds { get; set; } = 300;

    /// <summary>Optional custom instructions for the daily blog post; null uses the built-in prompt.</summary>
    public string? PostPrompt { get; set; }

    /// <summary>Automatically generate a magazine cover image for each daily blog post.</summary>
    public bool PostCoverEnabled { get; set; } = true;

    /// <summary>CLI executable used to generate magazine covers (defaults to <c>codex</c> with built-in image generation).</summary>
    public string PostCoverCli { get; set; } = "codex";

    /// <summary>Optional model override passed to <see cref="PostCoverCli"/>; null uses the CLI's own default model.</summary>
    public string? PostCoverModel { get; set; }

    /// <summary>Optional reasoning effort override passed to <see cref="PostCoverCli"/>.</summary>
    public string? PostCoverEffort { get; set; }

    /// <summary>How long to wait for <see cref="PostCoverCli"/> to finish generating a magazine cover image.</summary>
    public int PostCoverTimeoutSeconds { get; set; } = 300;

    /// <summary>
    /// Optional custom prompt template for magazine cover generation; <c>{date}</c> is replaced with the
    /// issue month and year (for example <c>December 2026</c>). Null uses the built-in 1980s magazine cover prompt.
    /// </summary>
    public string? PostCoverPrompt { get; set; }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>Loads the config, writing the defaults to disk if the file does not exist yet.</summary>
    public static WatchmeConfig Load(string path)
    {
        if (File.Exists(path))
            return JsonSerializer.Deserialize<WatchmeConfig>(File.ReadAllText(path), JsonOptions) ?? new();

        var config = new WatchmeConfig();
        File.WriteAllText(path, JsonSerializer.Serialize(config, JsonOptions));
        return config;
    }

    public bool ShouldRedactTitle(string? app, string? title)
    {
        if (string.IsNullOrEmpty(title))
            return false;
        if (app is not null && RedactTitleApps.Contains(app, StringComparer.OrdinalIgnoreCase))
            return true;
        return RedactTitlePatterns.Any(p => title.Contains(p, StringComparison.OrdinalIgnoreCase));
    }
}
