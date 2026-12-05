# Publisher setup for YouTube details

The desktop app uses YouTube Data API v3 for public and unlisted video information. Restrict the publisher key to that API and keep it in the local, ignored `Config/youtube-release.json` as an `apiKey` field. The build emits only this field into `youtube-config.json`. No desktop OAuth client configuration or user token is required for this workflow.

Check a public or unlisted link with Fetch Details. Verify that the preview and inspector show title, channel, visibility, duration and caption availability. A missing key or unavailable link must not create a new project. Caption imports accept locally supplied SRT, VTT and TXT files. Linked YouTube playback does not download the source video, soundtrack, or caption track.
