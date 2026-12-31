# Release notes

## v0.1.7 — 2026-12-31

- Redesign the WPF player layout and add persistent theme accent selection.
- Add a multi-resolution-ready branded CloudDrive Player icon and use it for the application and installer.
- Publish through the stable GitHub Release workflow so the in-app update checker can validate the matching x64 installer asset and SHA-256 digest.

## v0.1.5 — 2026-12-27

Incremental stability and metadata improvements on top of v0.1.4:

- Read MP3 ID3v1 title/artist/album through a separate exact 128-byte tail HTTP Range; unchanged files still use ETag/Last-Modified/size cache without audio reads.
- Guard asynchronous playback and lyric-loading callbacks with a generation token so stale work cannot overwrite a newer track; invalidate pending work on app close.
- Defer creation of the loopback streaming proxy until playback starts.
- Add Core contracts for pluggable playback and optional local Range output, without adding a decoder/runtime dependency.
- Add light/dark/system-derived theme choices (the palette remains partial and some XAML colors remain fixed).
- Correct documentation to state codec, SMTC, artwork, and optional-output limitations accurately.

### Known limitations

- Default playback uses WPF MediaPlayer / Windows Media Foundation. MP3/WAV are the reliable baseline; FLAC and M4A depend on installed codecs; OGG/Opus are not guaranteed.
- The new playback/output interfaces are extension seams only; the WPF player is not yet implemented as an adapter. No native SMTC session, media-key adapter, artwork extraction, contrast-checked palette, or separately configurable output service is included.
- FLAC Vorbis comments/PICTURE and M4A covr parsing remain unimplemented.
- Storage migration remains settings-commit transactional copy/verify/rollback; SQLite quiescence/checkpoint and crash-recovery journaling are not fully implemented.

No new third-party package was added. The release workflow builds a self-contained x64 Windows installer and publishes it after CI succeeds.

## v0.1.6 — 2026-12-31

Integrated playback, metadata, UI and storage/update improvements on top of v0.1.5:

- Add a lifecycle-safe WPF playback adapter, generation/cancellation protection, seek/queue controls, bounded retry and an opt-in loopback-only Range output; keep the private ephemeral WMF transport lazy.
- Add native Windows SMTC publication and transport routing with no-op fallback; expose title/artist/album, local artwork and playback state. Physical media keys/Quick Settings were not hardware-tested.
- Add semantic light/dark/system/high-contrast palettes and contrast-checked local cover accents; no online scraping.
- Add bounded FLAC Vorbis Comment/PICTURE and M4A covr parsing, MP3 artwork/ID3 text and a size-capped content-addressed cover cache. Header reads are capped at 256 KiB, MP3 tail reads at 128 bytes, artwork default is 4 MiB and maximum is 32 MiB. A lost cover cache requires explicit refresh.
- Harden scanner containment and validator caching: a synthetic 1,000-track regression confirms no second-scan audio GET, and servers ignoring Range do not cause full-body reads.
- Serialize SQLite WAL checkpoint and in-process catalog access before storage migration; preflight destination write access/space, stage and hash copies, atomically commit settings and roll back on failure.
- Tighten SemVer and HTTPS manifest policy, throttle/remind/ignore behavior, silent automatic failures and manual error reporting. No installer is downloaded or executed.
- Fix concurrent/repeated StreamProxy start/disposal races; add shared lifecycle handling and 128-race tests.

### Known limitations

- Media Foundation codec support varies by Windows installation; OGG/Opus is not guaranteed. Native SMTC hardware-key and Quick Settings behavior was not physically verified. The Windows SDK projection is first-party but requires the SDK package from a configured NuGet feed/cache for clean restore.
- Metadata discovery remains bounded to the 256 KiB prefix (and MP3 footer); late metadata outside that window is not found. Cover-cache deletion is not auto-rebuilt until explicit refresh.
- SQLite has no schema-version migration framework, cross-process migration lock or crash journal; interrupted migration can leave orphan staging/target copies while original sources remain.
- Custom manifest hashes are syntax-checked only; signed manifests and downloaded-package digest/signature verification are not implemented. The app does not download or execute installers.
- Validation was offline/mock based; no separate v0.1.4 checkout build, live WebDAV service test, physical media-key test or installer/package verification was performed.
