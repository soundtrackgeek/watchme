# Changelog

All notable changes to this project are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses
[Semantic Versioning](https://semver.org/).

## [0.29.0] - 2026-12-06

### Added

- Automatic 1980s-style magazine cover generation for daily blog posts via your local `codex` CLI
  and its built-in ChatGPT image generation (`image_generation`), saved alongside each post as
  `%LOCALAPPDATA%\Watchme\posts\YYYY-MM-DD.png`.
- Automatic issue date formatting from each post's date (`2026-12-05` → `December 2026`,
  `2027-01-01` → `January 2027`), with `{date}` placeholder support in custom `postCoverPrompt`
  templates.
- CLI: `watchme post` automatically generates the magazine cover when writing or regenerating a
  post (skip with `--no-cover`); `watchme post cover [DAY] [--regenerate|-f] [--model M] [--effort E] [--open]`
  creates or opens just the cover; `watchme post list` and `watchme status` show cover counts and
  any cover errors (`post:cover_last_error`).
- Background agent (`DailyPostScheduler`): automatically generates yesterday's magazine cover once
  yesterday's post exists on disk, with independent hourly failure backoff.
- Dashboard: displays each post's magazine cover next to the article (click to enlarge), adds
  **Create cover** / **Regenerate cover**, and automatically generates the cover after writing or
  regenerating a post via `/api/post/cover`.
- Config: `postCoverEnabled`, `postCoverCli`, `postCoverModel`, `postCoverEffort`,
  `postCoverTimeoutSeconds`, and `postCoverPrompt`.
- Native Windows `codex.exe` resolution in `DailyPostGenerator.ResolveExecutable` (and `.cmd`/`.bat`
  handling) so background agent invocations do not depend on interactive shell `PATH`/Node shims.

## [0.28.0] - 2026-12-04

### Added

- Daily blog posts (`watchme post [DAY|list]`, `--regenerate`, `--model`, `--effort`, `--stdout`,
  `--open`): turns all of a day's recorded activity (including top window titles, T3 Code prompts,
  full git commit messages and Capsule journal notes) into a first-person Markdown post saved as
  `%LOCALAPPDATA%\Watchme\posts\YYYY-MM-DD.md` with YAML frontmatter, title and date.
- Uses your local `agy` CLI with `gemini-4-neon-medium` (Gemini 4 Neon (Medium)) by default, and
  also supports `claude` and `codex` via `postCli`.
- Automatic yesterday post generation in `Watchme.Agent` (`DailyPostScheduler`, with hourly
  failure backoff and error reporting in `watchme status`), plus **Open posts folder** in the tray
  icon menu.
- Dashboard: a **Daily post** card under the day timeline that renders the selected day's Markdown
  post, lets you browse saved posts, copy Markdown, and click **Write post** / **Regenerate**.
- Config: `postEnabled`, `postsDir`, `postCli`, `postModel`, `postEffort`, `postTimeoutSeconds`
  and `postPrompt`.

## [0.27.1] - 2026-11-28

### Fixed

- Total Commander scraper no longer stops for good on a group of folder lines with no file
  operation in it (a multi-disc album with an empty `CD1` folder: `NewFolder album`,
  `NewFolder album\CD1`, then nothing). It threw "Sequence contains no elements" on every run
  and recorded nothing after that point; the stuck lines are picked up on the next run.

## [0.27.0] - 2026-11-27

### Added

- Capsule scraper: what you write in Capsule's journal, not just that its window was open.
  `capsule/entry` for each new entry (words, mood, tags, title or first words, place and
  weather, photos, the thread it continues), `capsule/edit` for each save that changed one
  (`+12 words`, `mood ok → good`, `tags +work −ai`), worked out from Capsule's own history, and
  `capsule/delete`. Hidden entries are recorded without their title or text. The journal is
  found through Capsule's own path settings; `capsuleEnabled` and `capsuleDb` in `config.json`.
- Report: one Capsule line per entry, with the saves that followed it within 30 minutes and how
  long Capsule was in front while you wrote it.
- `watchme ask` understands questions about the journal (*How many journal entries did I write
  this week?*), and the dashboard and range report count journal entries and words.

## [0.26.0] - 2026-11-23

### Added

- `watchme ask "QUESTION"`: questions in plain English, answered from the whole history, on
  your computer and without an AI service. *What did I do yesterday between 14 and 15?* sums up
  that hour (apps, timeline, activity in apps); *Did I listen to a-ha in the last 2 weeks?* says
  yes or no, how many listens and how long, and lists them; *What git repos did I create in the
  last month?* lists the new repos. It understands days, ranges and times of day (*last week*,
  *the past 3 days*, *on Friday*, *between 14 and 15*, *this morning*), the shape of answer wanted
  (*did I*, *how many*, *when did I last/first*, *how long*) and what the question is about
  (listens, ratings, searches, pages, commands, commits, new repos, prompts, file operations,
  downloads, album and tag changes). Each answer says how the question was read.
- Dashboard: an **Ask** box at the top that answers the same questions. Rows with a time open
  that day's timeline with the activity list set to that time.

## [0.25.0] - 2026-11-23

### Changed

- Search ignores accents and case for every letter: `tiesto` and `TIËSTO` find Tiësto,
  `reggaeton` finds Reggaetón and `oya` finds Øya. This applies to `watchme search`, the
  dashboard's event log and `watchme forget --match`, and highlighted matches follow it.
- Searches go through a full-text index (SQLite FTS5, trigrams) instead of reading every event,
  so they stay fast as history grows. Words still match inside longer words, and only the values
  in an event's data count, not its field names. Words shorter than three letters are matched
  the old way. The index is built once when the database is first opened (database schema 4,
  about half a second for 40,000 events) and makes the file about 70% bigger.

## [0.24.0] - 2026-11-23

### Added

- `watchme forget`: takes events out afterwards, for when you forgot to pause.
  `watchme forget 15m` or `14:10..14:35` (`--day` for another day) removes a stretch of time
  from every source, stops it counting as active, and leaves out app history from that time that
  is read later. `--match WORDS` removes only the events holding the words (window titles are
  blanked instead, so their time stays), `--source` keeps to one source, and `--redact` keeps the
  events without titles and text. It shows what it will do and asks first (`--yes` skips that).
- Removed app history is never read back in: Edge, PowerShell, plays and the rest stay forgotten
  even though the apps still have them (database schema 3).
- The report says `Forgot 14:10–14:35`, and the dashboard's day timeline marks forgotten time.
- Dashboard: **Forget this event** and **Keep without title and text** in an event's details.
- Tray icon: **Forget the last 15 minutes…**.

## [0.23.1] - 2026-11-23

### Fixed

- When the agent stops (`watchme stop`, `watchme update`), it waits for the dashboard the tray
  icon started to exit, so the update never finds `watchme.exe` in use.
- The tray icon disappears when the agent stops even while its *Quit Watchme* dialog is open.

## [0.23.0] - 2026-11-23

### Added

- A tray icon while the agent runs. It shows whether Watchme is recording (blue eye) or paused
  (grey, with the end time and time left in its tooltip), and a badge when a source needs a look
  (amber) or is failing (red). Its menu pauses for 15 minutes to 2 hours, resumes, lists the
  sources that need a look (click to open `agent.log`) and opens the dashboard without a terminal
  window (also on double-click). It also copies today's report to the clipboard, opens
  `config.json` and the data folder, and quits the agent. `"trayIcon": false` in `config.json`
  turns it off.
- Dashboard: **⏸ Pause** in the header (15 minutes to 2 hours) and **▶ Resume now** in the pause
  banner. Only the dashboard page itself can pause or resume, not other sites.

## [0.22.0] - 2026-11-23

### Added

- Dashboard: a time slider over the day timeline's *Activity in apps* list (00:00–24:00, in
  15-minute steps) shows only what you did in part of the day, such as 17:00–19:30. Grouped lines
  that overlap the range stay in. The range is outlined on the timeline and kept in the page's
  address; **Show the whole day** clears it.
- Dashboard: clicking an hour in *When*, or a bar in a single day's *Activity in apps* charts,
  opens that day with the activity list set to that hour. Before, a click opened the whole day
  and only worked for ranges of more than one day.

## [0.21.0] - 2026-11-23

### Added

- Background use for apps you control without focusing them, such as Aurora NG with global
  hotkeys. `watchme report` (a day or a range) shows a line under the app with *hands-on* time
  (skips and rating or Love changes less than 2 minutes apart, as one stretch), the number of
  skips and ratings, and the time tracks played. It is never added to Active. Apps with
  background use stay listed even with little or no focus, and days without focus time show an
  *In the background* section.
- Dashboard: a Hands-on column in the Apps table, rows for apps used only in the background, and
  their background use in the app's details.

## [0.20.0] - 2026-11-23

### Added

- `watchme pause [30m|2h|1h30m|14:30]` and `watchme resume`: record nothing for a while (30
  minutes by default, at most 24 hours), then carry on by itself. Focus and processes stop at
  once, and events apps log during the pause (Edge history, PowerShell, plays, file operations)
  are left out when they are read, even later. The report and the dashboard timeline show
  pauses.
- `watchme status` lists every source with when it was last read, its newest event, its events
  in the last 7 days, and what is wrong when something is: a failing read, a source that stopped
  being read, or why there was nothing to read (missing file, Total Commander's log off,
  PowerShell hook not installed). It also says when a stopped agent was last seen.
- Dashboard: a banner when the agent isn't running, while paused, and when a source needs a
  look.

## [0.19.0] - 2026-11-23

### Added

- `watchme search WORDS...`: finds events in the whole history by title, app, kind and data
  (URLs, commands, folders, artists, prompts), newest first and grouped by day. Shows the data
  field that matched when the title does not, highlights matches, and takes `--source`,
  `--days`, `--from`, `--to` and `--limit`.
- `watchme report` takes ranges: `7d` (any number of days), `week`, `last-week`, `month`,
  `last-month` and `FROM..TO`. A range prints focus time per day (per week past 31 days), the top
  apps, and highlights per app, with the same numbers as the dashboard.

## [0.18.0] - 2026-11-23

### Added

- Dashboard: click a day in *Focus time per day*, *When* or *Activity in apps* to open it in the
  day timeline; the chosen day is highlighted in the charts.
- Dashboard: click an app in the Apps table to see its window titles by focus time, and to show
  only that app's events in the event log (an app chip in the log clears the filter).
- Dashboard: click an event log row to see everything recorded with it (URL, command, folder,
  album, prompt and so on); web addresses open as links.
- Dashboard: a Refresh button, and an Auto option that refreshes every minute while the range
  includes today, adding new events to the top of the log.

### Changed

- Dashboard: the event log search also matches each event's data, not only its title, app and
  kind. The app filter is kept in the address with the range and day.

## [0.17.1] - 2026-11-23

### Fixed

- `watchme start` and `watchme update` no longer hang when their output is piped or captured (a
  script, a scheduled task): the agent was started with Watchme's output handles and kept them
  open.

## [0.17.0] - 2026-11-23

### Added

- Dashboard: the Music card shows tracks loved and Love taken away in Aurora NG next to the
  ratings given.

### Fixed

- Dashboard: loving a track no longer counts as a star rating in the ratings histogram (a Love
  change carries the track's unchanged rating).

## [0.16.0] - 2026-11-23

### Added

- Flipside and Forever scrapers: read the activity log both apps keep in
  `logs\activity.YYYY-MM-DD.jsonl` (Flipside 0.17.0 and Forever 0.0.98 onwards) as
  `flipside/*` and `forever/*` events: `search` (the catalog, Soulseek, or one user's shares),
  `browse` (whose shares you opened), `wanted_add`, `download_queued` and `download` (which
  service and which Soulseek users, files and size). Background work (Forever's Wanted checks
  and relay searches, Flipside's Auto-get searches) is not in the log.
- The report shows one line per app and sitting for searches, browsed users, Wanted additions and
  finished downloads. The dashboard has a Downloads tile.
- Config: `flipsideEnabled`, `flipsideDataDir`, `foreverEnabled`, `foreverDataDir`.

## [0.15.0] - 2026-11-23

### Added

- `watchme update [repo]`: builds Watchme from the repo it was built from (stamped into the build)
  or the one given, into a staging folder; then stops the agent, replaces the installed files and
  restarts the agent with the new version. Files in use (`watchme.exe` itself, a running
  dashboard) are moved aside as `*.old` and removed by a later update. A failed build leaves the
  installed copy unchanged.

## [0.14.0] - 2026-11-23

### Added

- Web dashboard: `watchme dashboard [--port N] [--no-open]` serves charts and tables of the
  recorded data on `http://127.0.0.1:7317` and opens them in the browser: totals, focus time per
  day by app, an hour-of-day grid, a day timeline with the report's activity lines, an apps
  table, events per source, music, web, code, PowerShell and file summaries, and a searchable
  event log. The page is embedded in `watchme.exe` and loads nothing from the internet; requests
  not addressed to the loopback host are refused.

## [0.13.0] - 2026-11-22

### Added

- Edge web apps: windows of installed web apps (Google Chat, X, Reddit...) are recorded under the
  app's own name instead of `msedge.exe`, found from the window's app id.
- Edge history: every Edge profile's `History` is read as `edge/visit` events (title, host,
  address without query string, search terms), leaving out frames and redirect hops. Hosts in
  `edgePrivateSites` keep only the host. The report shows one line per browsing sitting with
  sites by page count and what they were about, and one for the searches.

### Changed

- Edge window titles lose the ` and N more pages - <profile> - Microsoft Edge` tail.

## [0.12.0] - 2026-11-22

### Added

- Tag changes: reads tag changes from Music Library's `library_updates` log (genre, year, album
  artist, album title, publisher, track count...) as `musiclibrary/tag_change` events; the report
  shows one line per album, leaving out changes Aurora already reported.

## [0.11.0] - 2026-11-22

### Added

- Added albums: reads albums added to Music Library (its `library_updates` log) as
  `musiclibrary/album_added` events; the report shows one line per import with the source folder
  and the albums per artist.

### Changed

- Report: Aurora's `album_added` events for albums Music Library also logged are left out, so an
  import is shown once.
- Report: a day without focus time (the agent was not running) still shows the activity apps
  logged that day, instead of "Nothing recorded".
- Report: a grouped line whose start and end fall in the same minute shows one time.

## [0.10.0] - 2026-11-22

### Added

- Removed albums: reads albums removed from Music Library (its `library_updates` log) as
  `musiclibrary/album_removed` events, so albums deleted in Aurora show up in the report, one
  line per clean-up with the albums listed per artist.

## [0.9.0] - 2026-11-22

### Added

- PowerShell commands: `watchme powershell install|uninstall|status` adds a hook to your
  PowerShell 7 profile that logs every command (text, folder, timing, success, exit code) to
  Watchme's inbox; the agent reads it as `powershell/command` events. Commands starting with a
  space or mentioning secrets are logged as `[hidden]`.
- Report: PowerShell commands are one line per tab and sitting, with folder, failures and the
  programs used most.
- Config: `powerShellEnabled`.

### Changed

- `watchme install` refreshes an installed PowerShell hook; `watchme uninstall` removes it.

## [0.8.0] - 2026-11-22

### Added

- Aurora NG ratings: reads Aurora NG's rating log (0.27.0 and newer) as `aurora_ng/rating` events
  naming the track and its rating or Love before and after.
- Report: Aurora NG ratings are one line per album sitting with the stars given, and Music
  Library's album totals for the same album are added to that line instead of shown twice.

### Changed

- Config: `auroraNgHistoryDb` is replaced by `auroraNgDataDir` (the folder holding both files).

## [0.7.0] - 2026-11-22

### Added

- Aurora NG scraper: tracks played in Aurora NG, from its own listening history file, which
  Aurora only sees through OneDrive (so they were missing before).
- Music Library scraper: rating changes from Music Library's `rating_events`, whichever app made
  them; the report shows one line per album rated in one sitting.
- Config: `auroraNgEnabled`, `auroraNgHistoryDb`, `musicLibraryEnabled`, `musicLibraryDb`.

### Changed

- Listens are grouped per album folder, so tracks with guest artists no longer split an album
  into several lines.

## [0.6.0] - 2026-11-22

### Added

- Git scraper: reads the reflogs of repos under `gitRoots` (and their worktrees) without running
  git, and records commits, pushes, pulls, merges, checkouts, resets, rebases and clones with
  the branch they happened on. Also records new repos and new folders in those roots.
- Report: commits to one branch close together become one line with the push that followed;
  a new folder turned into a repo shows as "Created folder X and started a git repo".
- Config: `gitEnabled`, `gitRoots`.

## [0.5.0] - 2026-11-22

### Added

- T3 Code scraper: one event per finished run (prompt) for every provider (Claude Code, Codex,
  Antigravity, ACP agents) with model, effort, fast mode, project, thread, branch, duration,
  status, subagent flag and the start of the prompt.
- Report groups runs into thread sessions: prompts, models, agent working time and the time
  that thread's window was in front of you.
- Config: `t3Enabled`, `t3StateDb`.

### Fixed

- README scrapers table was split in two by a blank line.

## [0.4.0] - 2026-11-22

### Added

- Total Commander scraper: reads the file operation log (location from `wincmd.ini`, including
  rotated copies) and records copies, moves, renames, deletes and folder changes. Related lines
  are grouped into one action, e.g. a whole folder copy; errors are called out in the title.
- Config: `totalCommanderEnabled`, `totalCommanderIni`.
- Report shows friendly source names (e.g. "Total Commander").

### Fixed

- Scrapers no longer re-send (and log) events they already sent this session when re-reading
  an overlapping window.

## [0.3.0] - 2026-11-22

### Added

- App scrapers: a framework that reads apps' own data on an interval, with duplicate-safe
  re-reads through a new `ext_id` column (schema v2, migrated automatically).
- Aurora scraper: listens (with play/skip outcome), tag edits grouped per album with
  before → after values, and album additions. Imports the last 7 days on first run.
- Report section "Activity in apps"; consecutive listens to one album collapse into one line.
- Config: `auroraEnabled`, `auroraDataDir`, `scrapeBackfillDays`.

### Changed

- The report no longer hides short use: apps under 30 seconds are summed into an `other`
  line, and timeline blocks under a minute into a `shorter visits` line.

## [0.2.0] - 2026-11-22

### Added

- `watchme install` adds the install folder to the user PATH, and `watchme uninstall` removes it.
  Existing `%VAR%` entries in PATH are preserved unexpanded, and the change is broadcast so new
  terminals pick it up.
- `watchme status` shows whether watchme is on the PATH.

## [0.1.0] - 2026-11-22

### Added

- Background agent (`Watchme.Agent.exe`) that records, into a local SQLite database:
  foreground window changes and stable title changes, idle periods (backdated to the last
  input), lock/unlock, sleep/resume, logoff/shutdown, and process starts/exits in the user session.
- UWP apps are attributed to the hosted app instead of ApplicationFrameHost.exe.
- `focus_spans` and `events_local` views; durations are derived, not stored.
- Heartbeat and unclean-shutdown recovery so a crash or power loss does not inflate the last span.
- Title redaction for password managers and private browsing windows; configurable ignore lists.
- `watchme` CLI: `report`, `status`, `start`, `stop`, `install` (logon via the HKCU Run key), `uninstall`.
