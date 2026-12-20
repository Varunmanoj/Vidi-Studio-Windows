# Publisher setup for YouTube details

The desktop app uses YouTube Data API v3 for public and unlisted video information. Restrict the publisher key to that API and keep it in the local, ignored `Config/youtube-release.json` as an `apiKey` field. The build emits only this field into `youtube-config.json`. No desktop OAuth client configuration or user token is required for this workflow.

Check a public or unlisted link with Fetch Details. Verify that the preview and inspector show title, channel, visibility, duration and caption availability. A missing key or unavailable link must not create a new project. Caption imports accept locally supplied SRT, VTT and TXT files. Linked YouTube playback does not download the source video, soundtrack, or caption track.

## Packaging and release checks

Configure a restricted publisher key in the ignored file above or set `VIDISTUDIO_YOUTUBE_CONFIG` to the absolute path of a protected JSON file. Set this path explicitly when staging from tracked files. Never put the key itself in a command, project, build log, release note or test fixture. YouTube metadata access is independent of Gemini and OpenAI.

Run `python3 script/youtube_release.py` before building. Release builds require a valid publisher configuration. Only a local debug build can omit the file. The build writes only the trimmed `apiKey` to the application resource. Run `python3 script/youtube_release.py --verify <artifact>` on the signed Mac app’s `Contents/Resources/youtube-config.json`, the Mac ZIP and mounted disk image resource, and on every Windows direct ZIP and Store `.msixupload`. The check opens the application package inside each archive and compares its resource with the publisher input. It rejects missing, empty, malformed, stale or extra fields.

A format and equality check cannot detect a revoked key or exhausted quota. Before publication, use Fetch Details with a known public video in each release build. Check the preview and confirm the app needs no user API key. If a build lacks publisher configuration, rebuild and replace its packages. Store listing edits cannot change an uploaded binary.

To repeat the live release test, set `VIDISTUDIO_TEST_YOUTUBE_PACKAGES` to a list of artifact paths separated by the system path separator. Use a semicolon on Windows or a colon on macOS. Run `python3 -m unittest tests.test_youtube_release.PublishedPackageTests` from the checkout. Each artifact supplies its own configuration for a public YouTube metadata request. This test needs internet access and uses publisher API quota. Offline unit tests use artificial keys.
