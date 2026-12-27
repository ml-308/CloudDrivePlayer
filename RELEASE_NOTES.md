# Release notes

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
