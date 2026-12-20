using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace Vidi_Studio_Windows.Services;

internal sealed class YouTubeConfigurationException : InvalidOperationException
{
    public YouTubeConfigurationException() : base("YouTube video details have not been configured for this build. Contact the VidiStudio publisher.") { }
}

internal sealed class PrivateYouTubeAccessException : InvalidOperationException
{
    public PrivateYouTubeAccessException() : base(YouTubeVideo.PrivateVideoMessage) { }
}

public sealed record YouTubeVideo(JsonObject Data)
{
    public string Id => Data["videoID"]?.GetValue<string>() ?? "";
    public string Title => Data["title"]?.GetValue<string>() ?? "Unavailable video";
    public string Visibility => Data["visibility"]?.GetValue<string>() ?? "unknown";
    public double Duration => Data["duration"]?.GetValue<double>() ?? 0;
    public string Url => "https://www.youtube.com/watch?v=" + Id;
    public string Published => Data["publishedAt"]?.GetValue<string>() ?? "";
    public string Channel => Data["channelTitle"]?.ToString() ?? "";
    public string DurationAnnouncement => "Duration: " + Models.NarrationTimeFormat.SpokenProjectDuration(Duration);
    public string DurationLabel => Models.NarrationTimeFormat.ProjectDuration(Duration);
    public string PublishedLabel => DateTimeOffset.TryParse(Published, out var date) ? date.LocalDateTime.ToString("d") : Published;
    public string ViewsLabel => Data["viewCount"]?.ToString() ?? "Unavailable";
    public string LikesLabel => Data["likeCount"]?.ToString() ?? "Unavailable";
    public string CommentsLabel => Data["commentCount"]?.ToString() ?? "Unavailable";
    public string CaptionsLabel => Data["captionsAvailable"]?.GetValue<bool>() == true ? "Available" : "Not reported";
    public string StatisticsLabel => "Published: " + PublishedLabel + " · Views: " + ViewsLabel + " · Likes: " + LikesLabel + " · Comments: " + CommentsLabel;
    public string Thumbnail => Data["thumbnailURL"]?.GetValue<string>() ?? "";
    public static Uri? SafeThumbnailUri(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.Host.EndsWith(".ytimg.com", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(uri.UserInfo)
            ? uri : null;
    public override string ToString() => Title + " · " + Visibility + " · " + DurationLabel + " · " + Data["channelTitle"];
    public string ChannelId => Data["channelID"]?.ToString() ?? "";
    internal const string PrivateVideoMessage = "Private YouTube videos are not supported.";
    internal const string PrivateOpenTitle = "Open Private YouTube Video?";
    internal const string PrivateAnalysisMessage = "Private YouTube video analysis is not supported.";
    internal const string PrivateRefreshMessage = "YouTube details are unavailable while this video is private or inaccessible. Saved details were kept.";

    public void RequireAvailable()
    {
        if (Visibility == "private") throw new PrivateYouTubeAccessException();
        if (Duration <= 0 || Data["liveStatus"]?.ToString() is "live" or "upcoming" || Data["uploadStatus"]?.ToString() is "uploaded" or "failed" or "rejected" or "deleted")
            throw new InvalidOperationException("This video is live, scheduled, or has not finished processing on YouTube. Try again when a completed video is available.");
    }
    public static YouTubeVideo Parse(JsonNode item)
    {
        var s = item["snippet"]; var c = item["contentDetails"]; var status = item["status"]; var stats = item["statistics"];
        double duration = 0; try { duration = XmlConvert.ToTimeSpan(c?["duration"]?.ToString() ?? "PT0S").TotalSeconds; } catch (FormatException) { }
        return new(new JsonObject {
            ["videoID"] = item["id"]?.ToString(), ["title"] = s?["title"]?.ToString(), ["description"] = s?["description"]?.ToString() ?? "",
            ["channelID"] = s?["channelId"]?.ToString(), ["channelTitle"] = s?["channelTitle"]?.ToString(), ["duration"] = duration,
            ["visibility"] = status?["privacyStatus"]?.ToString() ?? "unknown", ["publishedAt"] = s?["publishedAt"]?.ToString() ?? "",
            ["thumbnailURL"] = (s?["thumbnails"]?["medium"] ?? s?["thumbnails"]?["default"])?["url"]?.ToString() ?? "",
            ["captionsAvailable"] = c?["caption"]?.ToString() == "true", ["tags"] = s?["tags"]?.DeepClone() ?? new JsonArray(),
            ["language"] = s?["defaultLanguage"]?.ToString(), ["audioLanguage"] = s?["defaultAudioLanguage"]?.ToString(),
            ["categoryID"] = s?["categoryId"]?.ToString(), ["embeddable"] = status?["embeddable"]?.DeepClone(),
            ["uploadStatus"] = status?["uploadStatus"]?.ToString(), ["liveStatus"] = s?["liveBroadcastContent"]?.ToString(),
            ["viewCount"] = stats?["viewCount"]?.ToString(), ["likeCount"] = stats?["likeCount"]?.ToString(), ["commentCount"] = stats?["commentCount"]?.ToString(),
            ["fetchedAt"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        });
    }
}
internal sealed class YouTubeLinkIssueException(string message) : InvalidOperationException(message)
{
    internal const string UnavailableMessage = "YouTube couldn’t find an accessible video at this link. Check the URL.";
}

public sealed class YouTubeService
{
    public static string? ProjectWatchURL(string? source) {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri)) return null;
        var host = uri.Host.ToLowerInvariant(); string? id = null;
        if (host == "youtu.be") id = uri.AbsolutePath.Trim('/').Split('/')[0];
        else if (host is "youtube.com" or "www.youtube.com" or "m.youtube.com" or "youtube-nocookie.com" or "www.youtube-nocookie.com") {
            id = uri.Query.TrimStart('?').Split('&').FirstOrDefault(item => item.StartsWith("v="))?[2..];
            if (id == null) { var parts = uri.AbsolutePath.Trim('/').Split('/'); if (parts.Length == 2 && parts[0] is "shorts" or "embed" or "live") id = parts[1]; }
        }
        return id is { Length: 11 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? "https://www.youtube.com/watch?v=" + id : null;
    }
    public static YouTubeService Shared { get; } = new();
    public static void ExpireCaches(string library) {
        var executable = Path.Combine(AppContext.BaseDirectory, "engine-bin", "vidistudio-engine.exe");
        if (!File.Exists(executable)) return;
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("expire-youtube-cache"); start.ArgumentList.Add("--library"); start.ArgumentList.Add(library);
        try { Process.Start(start)?.Dispose(); } catch (System.ComponentModel.Win32Exception) { }
    }

    private readonly HttpClient http;
    private readonly string apiKey;

    internal YouTubeService(HttpClient client, string key)
    {
        http = client;
        apiKey = key.Trim();
    }

    public YouTubeService()
    {
        http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(45) };
        var file = Path.Combine(AppContext.BaseDirectory, "youtube-config.json");
        try
        {
            apiKey = JsonNode.Parse(File.ReadAllText(file)) is JsonObject config &&
                config["apiKey"] is JsonValue value && value.TryGetValue<string>(out var key) ? key.Trim() : "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // A broken resource must not prevent launch or local project use.
            apiKey = "";
        }
    }

    internal async Task<YouTubeVideo> RefreshedProjectVideoAsync(string id, Models.StudioProject project, CancellationToken ct = default)
    {
        try { return await VideoAsync(id, ct); }
        catch (YouTubeLinkIssueException) when (project.RequiresLocalYouTubePlayback)
        { throw new YouTubeLinkIssueException(YouTubeVideo.PrivateRefreshMessage); }
    }

    public async Task<YouTubeVideo> VideoAsync(string id, CancellationToken ct = default)
    {
        if (apiKey.Length == 0) throw new YouTubeConfigurationException();
        var endpoint = "https://www.googleapis.com/youtube/v3/videos?part=snippet,contentDetails,status,statistics&id=" +
            Uri.EscapeDataString(id);
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Headers.Add("X-Goog-Api-Key", apiKey);
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new YouTubeLinkIssueException(YouTubeLinkIssueException.UnavailableMessage);
        var data = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            JsonNode? body = null;
            try { body = JsonNode.Parse(data); } catch (System.Text.Json.JsonException) { }
            var reason = body?["error"]?["errors"]?[0]?["reason"]?.ToString();
            if (reason is "quotaExceeded" or "dailyLimitExceeded")
                throw new InvalidOperationException("VidiStudio’s YouTube allowance has been reached. Try again later.");
            throw new InvalidOperationException("YouTube information is unavailable. Check the connection and try an available public or unlisted video.");
        }
        var result = JsonNode.Parse(data);
        var item = (result?["items"] as JsonArray)?.FirstOrDefault(value => value?["id"]?.ToString() == id);
        if (item == null) throw new YouTubeLinkIssueException(YouTubeLinkIssueException.UnavailableMessage);
        var video = YouTubeVideo.Parse(item);
        if (video.Visibility == "private") throw new YouTubeLinkIssueException(YouTubeVideo.PrivateVideoMessage);
        video.RequireAvailable();
        return video;
    }
}
