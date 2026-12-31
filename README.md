# CloudDrive Player

CloudDrive Player is a Windows-first WPF music player MVP for CloudDrive2's standard WebDAV endpoint. It indexes only a configured WebDAV directory, filters a fixed audio-extension allowlist and same-name `.lrc` files, and uses HTTP Range requests for audio metadata and playback.

## Current MVP status

The solution avoids third-party decoder runtimes. It contains a WPF UI, WebDAV scanner and incremental cache, bounded MP3/FLAC/M4A/WAV metadata and artwork parsing, LRC support, DPAPI credentials, lifecycle-safe private and opt-in loopback Range outputs, an offline integration harness, native SMTC integration with fallback, update-manifest validation, Windows SQLite persistence and configurable storage paths.

This is an MVP, not full feature parity with every acceptance item:

- The library uses Windows' built-in `winsqlite3.dll` through a small P/Invoke boundary, with WAL mode and transactional full-catalog replacement. It avoids an extra package but requires Windows 10 or later.
- WPF `MediaPlayer` uses Windows Media Foundation. It can play formats supported by the installed Windows codecs; MP3 and WAV are the most reliable baseline. FLAC support depends on Windows codec availability. M4A/AAC availability varies. OGG/Opus is not guaranteed. Add LibVLCSharp (with a packaged VLC runtime) or another audited streaming decoder to guarantee the requested format matrix. NuGet access was unavailable in the implementation environment, so no such runtime was bundled.
- The player uses a Core playback contract backed by Windows Media Foundation and publishes Windows SMTC metadata and transport state where the native API is available.
- Settings offer shared semantic light/dark/system palettes and Windows high-contrast colors. Local cached cover accents are used only when text/outline contrast thresholds pass; otherwise the fixed accent is used.
- MP3 ID3v2/ID3v1, basic MPEG fields, FLAC STREAMINFO/Vorbis Comment/PICTURE, M4A `covr` and WAV technical headers are parsed from bounded byte windows. Artwork is size-capped and cached by content hash; online scraping remains off. Late metadata outside the bounded read window is not found.
- Playback uses a lazy, private ephemeral loopback Range listener. A separately configurable local output listener is opt-in and issues opaque track-specific addresses.
- The app and catalog store run on Windows only. Core targets .NET 8 but uses system `winsqlite3.dll`; credentials use Windows DPAPI. Native SMTC uses the first-party Windows SDK projection and degrades to no-op where unavailable.

## Technology selection

C# with .NET 8 and WPF was selected over Rust/Tauri because Windows desktop input, UI accessibility, deployment and Media Foundation integration are first-party, while the core can remain a small dependency-free .NET library. Rust/Tauri would give a lighter custom UI process but would require more Windows-specific bridge work for SMTC and codec integration, plus an embedded web UI. The main trade-off is WPF's Windows-only UI and dependence on installed Media Foundation codecs. This MVP intentionally avoids extra packages because NuGet access was unavailable; a production codec layer should use a pinned, audited LibVLC runtime.

## Requirements and assumptions

1. CloudDrive2 must expose a standard WebDAV URL and permit `PROPFIND` with `Depth: 1` plus `GET` with `Range`.
2. The configured root is the complete allowed scan scope. The scanner does not inspect parent directories and never descends outside that root; configured child directory names can be excluded.
3. Only `.mp3`, `.flac`, `.m4a`, `.aac`, `.wav`, `.ogg`, `.opus`, and same-name `.lrc` files are included. Other files are ignored without GET requests.
4. The initial metadata read requests at most bytes `0-262143` with HTTP Range. If the server ignores Range, metadata extraction is skipped rather than deliberately reading the complete audio object.
5. HTTP Basic authentication is supported. Use HTTPS for credentials over the network. Password bytes are encrypted with Windows DPAPI and are not written into JSON settings.
6. Automatic update checks wait eight seconds after startup, then obey a configurable interval. With no custom URL configured, updates come from this repository's GitHub Releases API; an HTTPS manifest URL is optional. The app validates the stable release tag, exact release and x64 installer URLs, and GitHub's SHA-256 asset digest, then only shows a prompt—it never downloads or executes an installer.
7. Storage defaults are located beneath `%LOCALAPPDATA%\CloudDrivePlayer`. In Settings, choose one storage root to map the database, cache, logs, temporary files, artwork, lyrics, streams, update manifest and credentials together, or keep customizing individual paths. Saving migrates changed paths as one batch using staging copies, SHA-256 verification and rollback; existing targets are never overwritten.

## Architecture

```text
CloudDrivePlayer.App (WPF shell)
  MainWindow / SettingsWindow / playback state / search / list and lyric views
  WindowsPlaybackOutput / MediaPlayer (Windows Media Foundation) <- private loopback Range proxy
  WindowsSystemMediaControls -> native SMTC (with no-op fallback)
  DPAPI credential boundary

CloudDrivePlayer.Core
  WebDavClient -> PROPFIND + bounded Range GET + LRC GET
  LibraryScanner -> root-scoped BFS + extension allowlist + ETag/size/Last-Modified cache
  MetadataReader -> MP3 ID3v2/v1, MPEG, FLAC comments/PICTURE, M4A covr and WAV fields
  ArtworkCache -> size-capped content-addressed local cover files
  LrcParser / LyricsCache -> decode, timestamp parsing and version-keyed cache
  LibraryStore -> built-in winsqlite3, WAL + transactional record replacement
  SettingsStore -> JSON, temp write + atomic replacement
  StorageMigrator / StorageMigrationBatch -> staging copy, SHA-256 validation, rollback
  UpdateService / VersionPolicy -> bounded HTTPS manifest fetch, SemVer prompt policy
  StreamProxy -> 127.0.0.1 random-token endpoint with upstream Range forwarding

CloudDrivePlayer.Tests
  Package-free executable tests with a local mock WebDAV/HTTP server
```

### Data flow

1. Startup loads the local catalog before any network call.
2. User starts a scan; the scanner uses `PROPFIND` on the configured root and each discovered child directory, only entering allowed collections.
3. For each audio response, matching `size + ETag + Last-Modified` preserves cached metadata. Changed objects trigger one bounded `Range: bytes=0-262143` request. Audio bytes are not enumerated into files.
4. For MP3 only, a separate exact 128-byte tail Range is requested for the ID3v1 footer. Other formats do not receive a tail read. Only `.lrc` entries with the same base filename and parent are associated; LRC reads are capped at 2 MiB and cached by URL + ETag + Last-Modified.
5. Playback opens a loopback URL. The proxy requests ranged content upstream and copies response bytes with backpressure, rather than downloading a whole track first.
6. Settings changes stage copies, verify hashes, then update the settings file atomically. The old storage directory is intentionally retained as rollback/recovery material.
7. Update checking runs off the UI path after a delay. It only presents a prompt; it does not download or install executables.

### Library record

Each SQLite row stores indexed fields alongside a JSON payload for forward-compatible record reconstruction:

| Field | Meaning |
|---|---|
| `Id` | Stable normalized WebDAV URL key |
| `Url`, `RelativePath`, `FileName` | Remote source and root-relative location |
| `Title`, `Artist`, `Album`, `Format` | Display metadata |
| `Size`, `LastModified`, `ETag` | Incremental scan validators |
| `DurationMilliseconds`, `Bitrate`, `SampleRate` | Best-effort technical fields |
| `LyricsUrl`, `LyricsETag`, `LyricsLastModified` | Same-name LRC association and cache validators |
| `IsFavorite`, `LastPlayed` | Local user state |

## Build and run

```powershell
cd CloudDrivePlayer
 dotnet restore CloudDrivePlayer.sln
 dotnet build CloudDrivePlayer.sln
 dotnet run --project CloudDrivePlayer.App
```

The app targets `net8.0-windows10.0.19041.0` and requires the Windows Desktop Runtime. Its first-party Windows SDK projection must be available from the configured NuGet feed/cache. The core library and test runner target `net8.0`.

Run offline tests after restore:

```powershell
dotnet run --project CloudDrivePlayer.Tests --no-build
```

For a clean test build without NuGet connectivity, the tests project has no package references:

```powershell
dotnet restore CloudDrivePlayer.Tests/CloudDrivePlayer.Tests.csproj --ignore-failed-sources
dotnet run --project CloudDrivePlayer.Tests
```

## GitHub build and installer release

The GitHub Actions workflow in `.github/workflows/release.yml` builds and tests on pushes and pull requests to `main`. Pushing a stable semantic-version tag such as `v0.1.6` publishes a self-contained x64 Windows app, builds an Inno Setup installer, computes SHA-256, and creates a GitHub Release with the installer and checksum file attached. Release builds use the GitHub-hosted Windows runner and require no repository secrets.

To create a release from a clean checkout:

```powershell
git tag -a v0.1.6 -m "CloudDrive Player 0.1.6"
git push origin v0.1.6
```

The release workflow must finish successfully before the installer is available in the release assets. The installer is unsigned; Windows SmartScreen may show an unrecognized publisher warning.

## CloudDrive2 WebDAV configuration

In CloudDrive2, enable its standard WebDAV service and use the server's displayed WebDAV endpoint. Enter that endpoint in **Settings → WebDAV connection**, then configure:

- Server URL: for example `https://your-cloud.example/dav/` (use the exact endpoint shown by CloudDrive2)
- Root directory: click **Browse…** beside the root path, use the WebDAV directory browser, and choose the music folder to index
- Username/password: the WebDAV credentials; the password is stored using DPAPI
- Timeout/retry/concurrency: default 30 seconds, 2 retries, 3 concurrent metadata reads
- Excluded child folders: comma-separated names relative to the selected root, such as `Podcast, Archive`

Do not include credentials in the URL. Avoid plain HTTP except on a trusted local network.

## Update manifest schema

Serve a small JSON document over HTTPS. Example:

```json
{
  "version": "0.2.0",
  "releasePage": "https://example.invalid/releases/0.2.0",
  "downloadPage": "https://example.invalid/releases/0.2.0/CloudDrivePlayer-0.2.0.zip",
  "changelog": "Added broader codec support and SMTC integration.",
  "publishedAt": "2026-12-26T00:00:00Z",
  "minimumSupportedVersion": "0.1.0",
  "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
}
```

The checker rejects malformed SemVer (including leading zeroes in numeric prerelease identifiers), requires HTTPS links, a non-empty changelog, a parseable non-future publication date, a valid minimum supported version, a syntactically valid SHA-256, and a non-ignored newer version compatible with the minimum. Official stable releases additionally require an exact GitHub release and matching x64 installer URL plus GitHub's SHA-256 asset digest. Automatic checks are delayed/throttled and silent on errors; the user can ignore a version or remind later; manual errors are shown. The app does not download, verify a local package hash/signature, or install executables. Custom-manifest SHA-256 is not cryptographically verified against downloaded bytes; signed manifests are not implemented.

## Storage layout and migration

Default paths are under `%LOCALAPPDATA%\CloudDrivePlayer\Data`:

- `library.sqlite3` — local catalog (SQLite WAL mode; SQLite `-wal`/`-shm` sidecars may exist while the app is running)
- `cache` — cache base
- `logs` — reserved log directory
- `temp` — reserved temporary directory
- `covers` — bounded cache of embedded artwork
- `lyrics` — fetched LRC cache
- `streams` — reserved stream-buffer path (the current proxy streams directly)
- `update-manifest.json` — reserved manifest cache path

Path changes are saved after a successful migration. The settings dialog provides native folder/file pickers for local storage paths, and the migration helper rejects non-empty targets and nested source/destination paths, preflights destination write access and total source-file bytes against available volume space, stages files, verifies SHA-256, and keeps the old source. The app serializes SQLite calls, checkpoints/truncates the WAL before copying the catalog, then atomically replaces settings after all staging succeeds. This is process-level quiescence only: settings are disabled while scans run, but there is no cross-process lock or durable migration journal. A crash between destination staging and settings replacement can leave orphan staging/destination files; sources are deliberately retained for manual recovery/restart validation. The SQLite schema is currently created lazily with `CREATE TABLE IF NOT EXISTS`; there is no `user_version`/schema migration framework yet. Existing JSON track payloads remain forward-compatible for added optional fields, but future structural SQL changes need an explicit versioned migration before release. The UI can switch between Chinese and English from the settings dialog. Remote WebDAV roots are selected through the built-in directory browser. Local storage paths can be customized one by one or mapped together under a selected storage root, then migrated as a verified batch. Click **Check for updates** in the left navigation to check the official GitHub Release immediately without configuring a URL. An optional custom HTTPS manifest URL can be entered in Settings to use a different update source; automatic checks use the same source. UTF-8 percent-encoded WebDAV filenames are decoded for readable track titles and lyrics matching.

## Playback and optional local output

Windows Media Foundation is the built-in backend; supported codecs depend on Windows. Select a track and press Enter or double-click to play. Ctrl+F focuses search; Shift+F10 opens the selected track menu. Shuffle plays unplayed entries in the active queue. Repeat cycles through off, all, and one. Press Escape to cancel opening; press Play to retry after a playback failure. The player uses Windows system media controls when available and uses cached cover artwork without fetching remote images.

Playback uses a private ephemeral loopback Range listener because Windows Media Foundation needs a seekable URL; it is created on demand and closed when the track is replaced or stopped. The separate **Settings → Playback & output** option is off by default. Enable it, optionally enter a port (0 chooses an ephemeral port), then choose **Copy local stream address** from a track menu. The output binds only to 127.0.0.1 and stops when settings change or the app exits. A copied URL grants local access to that track while valid; do not share it. Both transports use bounded WebDAV Range requests and bounded retries before writing each chunk.

## Tests currently included

- LRC timestamp sorting, repeated timestamps, UTF-8 and GBK decoding
- SemVer comparison, ignored-version behavior, update URL and hash policy
- SQLite catalog save/load and transactional empty-library replacement
- Storage migration success, occupied-target protection, rollback on settings failure, and preservation after a post-commit progress callback failure
- Remote Basic-auth HTTPS enforcement, malformed/multiple Range rejection, and case-sensitive WebDAV root confinement
- Exact-length streaming for oversized/chunked and truncated upstream bodies
- Local fake WebDAV scan: only audio and matching LRC, bounded audio Range, no full-audio request
- Rescan cache hit: no second audio metadata read when size/ETag/Last-Modified match
- Silent automatic update failure, valid cached-manifest prompt, and malformed-manifest handling

## Roadmap

1. Add catalog schema versioning, query indexes, and large-library paging tests.
2. Add LibVLCSharp streaming decoder after NuGet package/runtime packaging is approved.
3. Expand native SMTC interoperability checks across physical keyboards and Windows Quick Settings.
4. Implement FLAC/Vorbis/MP4 tag reads using bounded tail/header ranges, with codec-specific fixtures.
5. Make each storage path migration independently selectable, show progress/cancel, and persist a migration journal for crash recovery.
6. Expand accessibility checks and visual regression snapshots.
7. Add an explicit opt-in HTTP endpoint setting and broader interoperability tests.
8. Add a manual/automatic update dialog with later reminder scheduling and signed manifest verification.
