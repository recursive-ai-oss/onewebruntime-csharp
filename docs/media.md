# Media

`<video>`, `<audio>` and Media Source Extensions need a player from the host: `WebHost.Playback` (also `HeadlessOptions.Playback` and `WebPageOptions.Playback`), an `IMediaPlayback`. The library depends on no decoder. Without a player no format can be played.

The library does what the page sees: source selection, fetching, `preload`, autoplay, `play()` promises, events, `MediaSource` and `SourceBuffer`, and canvas reads. The player demultiplexes, decodes, keeps time and plays sound, with the states and events of the HTML media element; it is driven by `IMediaPlayer.Update` from the page's event loop.

- **Fetching.** A resource is fetched whole through `IResourceResolver` (`ResourceKind.Media`) before it opens: at most 256 MiB each and 384 MiB per document. There is no progressive or range playback yet; Media Source is the way to stream.
- **Autoplay.** `play()` with sound needs a user gesture unless `IMediaPlayback.AllowsAutoplayWithSound`.
- **Origins.** Media of another origin makes a canvas it is drawn on unreadable, unless it was requested with `crossorigin` and every response allowed that.
- **Limits.** 32 players per document; elements a page has removed and paused give theirs up.
- **Release.** A host that attaches its own document calls `ScriptingContext.ReleaseMedia` when the document goes away (`HeadlessPage` and `WebPage` do on dispose).
- **Text tracks.** `textTracks`, `addTextTrack`, `VTTCue` and `<track>` work with or without a player. A track element's WebVTT file is fetched once its mode is not `disabled` (the `default` attribute does that), at most 10 MiB and 50,000 cues; of another origin only when the media element has `crossorigin` and the server allows it. Cues become active and raise `enter`, `exit` and `cuechange` as the playback position passes them, to the 16 ms of the player's clock. Cues are not drawn, `getCueAsHTML` and regions are missing, `readyState` does not wait for tracks, and tracks inside the media resource are not listed.
- **Not done.** `srcObject`, audio and video track lists, `MediaSource` in workers, `ManagedMediaSource`, encrypted media. The OneRender layout paints the current frame where the factory has `Canvases`; a page the host made itself (`WebPage`, OneApp) shows none.
