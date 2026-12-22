# Media

`<video>`, `<audio>` and Media Source Extensions need a player from the host: `WebHost.Playback` (also `HeadlessOptions.Playback` and `WebPageOptions.Playback`), an `IMediaPlayback`. The library depends on no decoder. Without a player no format can be played.

The library does what the page sees: source selection, fetching, `preload`, autoplay, `play()` promises, events, `MediaSource` and `SourceBuffer`, and canvas reads. The player demultiplexes, decodes, keeps time and plays sound, with the states and events of the HTML media element; it is driven by `IMediaPlayer.Update` from the page's event loop.

- **Fetching.** A resource is fetched whole through `IResourceResolver` (`ResourceKind.Media`) before it opens: at most 256 MiB each and 384 MiB per document. There is no progressive or range playback yet; Media Source is the way to stream.
- **Autoplay.** `play()` with sound needs a user gesture unless `IMediaPlayback.AllowsAutoplayWithSound`.
- **Origins.** Media of another origin makes a canvas it is drawn on unreadable, unless it was requested with `crossorigin` and every response allowed that.
- **Limits.** 75 players per document; elements a page has removed and paused give theirs up.
- **Release.** A host that attaches its own document calls `ScriptingContext.ReleaseMedia` when the document goes away (`HeadlessPage` and `WebPage` do on dispose).
- **Not done.** `srcObject`, text, audio and video track lists, `MediaSource` in workers, `ManagedMediaSource`, encrypted media. The layout does not paint video frames.
