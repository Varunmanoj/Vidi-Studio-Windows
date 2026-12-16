using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Vidi_Studio_Windows.Services;

namespace Vidi_Studio_Windows.Models;

// Read the original probe once per presentation, independently of the preview
// and analysis-copy selections. Earlier projects may have no probe at all.
internal sealed class ProjectVideoInformation
{
    private const string Missing = "Not available";
    internal string FrameRate { get; } = Missing;
    internal string Resolution { get; }
    internal string VideoCodec { get; }
    internal string VideoBitRate { get; } = "Not reported";
    internal string Color { get; }
    internal string Audio { get; }
    internal string Container { get; }
    internal long? SourceSize { get; }
    internal double Duration { get; }
    internal string DurationLabel => Duration > 0 ? NarrationTimeFormat.ProjectDuration(Duration) : Missing;
    internal string SpokenDuration => Duration > 0 ? NarrationTimeFormat.SpokenProjectDuration(Duration) : Missing;

    internal static string? YouTubeID(StudioProject project)
    {
        var id = SharedYouTubeLink.VideoId(project.YoutubeURL);
        if (id is null && project.YouTubeMetadata is { ValueKind: JsonValueKind.Object } metadata &&
            metadata.TryGetProperty("videoID", out var savedID) && savedID.ValueKind == JsonValueKind.String)
            id = savedID.GetString()?.Trim();
        return id;
    }

    private static JsonDocument? Probe(StudioProject project)
    {
        try
        {
            var path = project.Resolve("metadata/probe.json");
            if (!File.Exists(path)) return null;
            using var file = File.OpenRead(path);
            return JsonDocument.Parse(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidDataException)
        {
            return null;
        }
    }

    private static JsonElement Field(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) ? value : default;

    private static string? Text(JsonElement obj, string key)
    {
        var value = Field(obj, key);
        return value.ValueKind is JsonValueKind.String or JsonValueKind.Number && value.ToString().Trim() is { Length: > 0 } s ? s : null;
    }

    private static long Integer(JsonElement obj, string key) =>
        long.TryParse(Text(obj, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static double Positive(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) && n > 0 ? n : 0;

    private static double Rate(string? value)
    {
        if (value == null) return 0;
        var parts = value.Split('/');
        if (parts.Length == 1) return Positive(value);
        if (parts.Length != 2) return 0;
        var denominator = Positive(parts[1]);
        if (denominator <= 0) return 0;
        var fps = Positive(parts[0]) / denominator;
        return double.IsFinite(fps) ? fps : 0;
    }

    private static string? Codec(JsonElement stream) =>
        Text(stream, "codec_long_name") ?? Text(stream, "codec_name")?.ToUpperInvariant();

    private static string DescribeColor(JsonElement video)
    {
        if (video.ValueKind != JsonValueKind.Object) return "Not reported";
        var sideData = Field(video, "side_data_list");
        var dolby = sideData.ValueKind == JsonValueKind.Array && sideData.EnumerateArray().Any(item =>
            Text(item, "side_data_type") is string type &&
            (type.Contains("dovi", StringComparison.OrdinalIgnoreCase) || type.Contains("dolby vision", StringComparison.OrdinalIgnoreCase)));
        var primaries = Text(video, "color_primaries");
        var range = dolby ? "Dolby Vision HDR" : Text(video, "color_transfer") switch
        {
            "smpte2084" => "HDR (PQ)",
            "arib-std-b67" => "HDR (HLG)",
            _ => primaries == "bt2020" ? "BT.2020 wide color" : "SDR or not reported"
        };
        return string.Join(", ", new[] { range, Text(video, "pix_fmt"), primaries }.OfType<string>());
    }

    internal ProjectVideoInformation(StudioProject project)
    {
        using var probe = Probe(project);
        var root = probe?.RootElement ?? default;
        var format = Field(root, "format");
        var streams = Field(root, "streams");
        JsonElement Stream(string kind) => streams.ValueKind == JsonValueKind.Array
            ? streams.EnumerateArray().FirstOrDefault(s => Text(s, "codec_type") == kind) : default;
        var video = Stream("video");
        var audio = Stream("audio");
        Duration = double.IsFinite(project.Duration) && project.Duration > 0 ? project.Duration : Positive(Text(format, "duration"));
        if (Duration <= 0) Duration = Positive(Text(video, "duration"));
        var width = project.Width > 0 ? project.Width : Integer(video, "width");
        var height = project.Height > 0 ? project.Height : Integer(video, "height");
        Resolution = width > 0 && height > 0 ? $"{width} × {height}" : Missing;
        var fps = Rate(Text(video, "avg_frame_rate"));
        if (fps <= 0) fps = Rate(Text(video, "r_frame_rate"));
        if (fps > 0) FrameRate = Math.Abs(Math.Round(fps) - fps) < 0.005 ? $"{fps:F0} fps" : $"{fps:F2} fps";
        VideoCodec = Codec(video) ?? Missing;
        var rate = Integer(video, "bit_rate");
        if (rate > 0) VideoBitRate = rate >= 1_000_000 ? $"{rate / 1_000_000d:F1} Mbps" : $"{rate / 1_000d:F0} kbps";
        Color = DescribeColor(video);
        Audio = audio.ValueKind == JsonValueKind.Object ? Codec(audio) ?? "Audio track" : project.HasAudio ? "Present" : "No audio track";
        var channels = Integer(audio, "channels");
        if (channels > 0) Audio += $", {channels} ch";
        Container = Text(format, "format_long_name") ?? Text(format, "format_name")?.Replace(",", ", ")
            ?? (project.IsYouTube ? "YouTube stream" : Missing);
        if (project.IsYouTube) return;
        var bytes = Integer(format, "size");
        if (bytes > 0) SourceSize = bytes;
        try
        {
            if (project.HasLocalSource) SourceSize = new FileInfo(project.Resolve(project.Source)).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            // A removable volume can disappear between selecting and displaying a project.
        }
    }
}
