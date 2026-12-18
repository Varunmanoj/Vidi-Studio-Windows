using System;
using System.Text.RegularExpressions;

namespace Vidi_Studio_Windows.Services;

public sealed record ImportIssueNotice(string Title, string Message, string? Token);

internal sealed class ProcessingException : Exception
{
    private const string DuplicateProjectDiagnostic = "This project already exists. Please continue with the existing project or delete the existing project before continuing.";
    private const string DurationPart = @"[0-9]+ (?:days?|hours?|minutes?|seconds?|milliseconds?)";
    private const string DurationLabel = DurationPart + "(?:, " + DurationPart + ")*";

    public string Diagnostic { get; }
    public bool IsDuplicateProject { get; }
    public ImportIssueNotice? ImportIssue { get; }
    public string? IssueTitle { get; }
    public bool IsMediaAccessFailure { get; }
    public bool IsOpenAIFailure { get; }
    public ProcessingException(string diagnostic, string? command = null,
        ImportIssueNotice? importIssue = null, string? failureKind = null, AiConnection? connection = null)
        : base(importIssue?.Message ?? AccessIssue(diagnostic, failureKind, connection, command)?.Message ?? UserMessage(diagnostic, command))
    {
        ImportIssue = importIssue;
        Diagnostic = diagnostic;
        IsDuplicateProject = IsDuplicateProjectFailure(diagnostic, command);
        IssueTitle = AccessIssue(diagnostic, failureKind, connection, command)?.Title;
        IsOpenAIFailure = failureKind?.StartsWith("openai-", StringComparison.Ordinal) == true;
        IsMediaAccessFailure = failureKind is "private-youtube-video" or "youtube-video-access" ||
            diagnostic == YouTubeVideo.PrivateAnalysisMessage || IsCloudVideoAccessFailure(diagnostic);
    }

    public string DisplayMessage(bool developerMode, string apiKey)
    {
        if (!developerMode || string.IsNullOrEmpty(Diagnostic)) return Message;
        var detail = string.IsNullOrEmpty(apiKey) ? Diagnostic : Diagnostic.Replace(apiKey, "[redacted]");
        return Message + "\n\nTechnical details:\n" + detail;
    }
    private static bool IsDuplicateProjectFailure(string diagnostic, string? command) =>
        command is ("import-video" or "import-youtube") && diagnostic == DuplicateProjectDiagnostic;

    private static bool IsCloudVideoAccessFailure(string diagnostic) =>
        diagnostic.Contains("storage.objects.get", StringComparison.OrdinalIgnoreCase) &&
        diagnostic.Contains("gcp-sa-aiplatform", StringComparison.OrdinalIgnoreCase);

    private static (string Title, string Message)? AccessIssue(string diagnostic, string? failureKind, AiConnection? connection, string? command)
    {
        if (failureKind?.StartsWith("openai-", StringComparison.Ordinal) == true)
        {
            // Never infer a Google connection problem from another provider's diagnostic.
            var message = failureKind switch
            {
                "openai-missing" or "openai-invalid" or "openai-unchecked" or "openai-format" => "Check the OpenAI API key in Settings → AI.",
                "openai-restricted" => "Check your OpenAI project permissions and model access.",
                "openai-quota" => "Check your OpenAI project billing and usage limits.",
                "openai-rateLimit" => "OpenAI reached a rate limit. Try again later.",
                "openai-unavailable" => "Reload OpenAI models in Settings → AI and choose an available model.",
                "openai-settings" => "Check OpenAI reasoning and output detail in Settings → AI.",
                "openai-voice" => "Choose an OpenAI voice in Settings → Narration.",
                "openai-connectivity" => "Check your internet connection and try again.",
                "openai-service" => "OpenAI is temporarily unavailable. Try again later.",
                "openai-size" or "openai-media" => "Try a shorter clip or a smaller request.",
                "openai-incomplete" => "OpenAI returned an incomplete result. Try again.",
                "openai-refusal" => "OpenAI declined this request. Review the content before trying again.",
                _ => "Check your OpenAI model and content, then try again."
            };
            return ("OpenAI Request Failed", message);
        }
        if (failureKind == "private-youtube-video" || diagnostic == YouTubeVideo.PrivateAnalysisMessage)
            return ("AI Analysis Unavailable", YouTubeVideo.PrivateAnalysisMessage);
        if (failureKind == "youtube-video-access")
            return ("AI Analysis Unavailable", "AI could not access this YouTube video. " + YouTubeVideo.PrivateAnalysisMessage);
        if (diagnostic == YouTubeVideo.PrivateVideoMessage && command == "update-youtube-metadata")
            return ("YouTube Details Could Not Be Refreshed", YouTubeVideo.PrivateRefreshMessage);
        if (diagnostic == YouTubeVideo.PrivateVideoMessage)
            return ("Video Unavailable", YouTubeVideo.PrivateVideoMessage);
        if (IsCloudVideoAccessFailure(diagnostic))
            return ("Vertex AI Needs Video Access", "Ask your Google Cloud administrator to grant the Vertex AI service agent read access to this video, then retry.");
        return VertexAccessIssue(diagnostic, connection);
    }

    internal static bool IsVertexApiDisabled(string diagnostic) =>
        diagnostic.StartsWith("The Vertex AI API is not enabled for ", StringComparison.Ordinal);

    internal static (string Title, string Message)? VertexAccessIssue(string diagnostic, AiConnection? connection)
    {
        if (IsVertexApiDisabled(diagnostic)) return ("Vertex AI API Not Enabled", diagnostic);
        var detail = diagnostic.ToLowerInvariant();
        if (!(detail.Contains("permission_denied") || detail.Contains("permission denied") || detail.Contains("unauthenticated") ||
              detail.StartsWith("401 ", StringComparison.Ordinal) || detail.StartsWith("403 ", StringComparison.Ordinal) || detail.Contains("api key"))) return null;
        return connection switch
        {
            AiConnection.GoogleSignIn => ("Vertex AI Access Needs Attention", "Check Google sign-in and your Vertex AI permissions for the Cloud project, then try again."),
            AiConnection.Express => ("Vertex AI Express Access Needs Attention", "Check your Vertex AI Express API key and its restrictions in Settings → AI, then try again."),
            _ => null
        };
    }

    private static string UserMessage(string diagnostic, string? command)
    {
        if (command == "attach-youtube-playback" && Regex.IsMatch(diagnostic,
            @"\APlayback video duration does not match\.\n\nYouTube duration: " + DurationLabel +
            @"\nLocal video duration: " + DurationLabel + @"\z"))
            return diagnostic;
        if (command == "generate-summary")
            return "The summary could not be created. Your transcript is safe. Please try again.";

        if (IsDuplicateProjectFailure(diagnostic, command))
            return command == "import-video"
                ? "A project with this video filename already exists. Open it from All Projects, or rename the file if it’s a different video."
                : "A project for this YouTube video already exists. Open it from All Projects.";

        if (command is "cloud-import" or "cloud-preview")
        {
            return diagnostic switch
            {
                "Google Cloud denied permission to download this video. Check Google sign-in and your access to the object." or
                "VidiStudio could not verify download permission. Check your connection and Google Cloud access, then retry." or
                "The selected file has changed. Refresh the file list and choose it again." or
                "The selected video is no longer available in Cloud Storage. Refresh the file list." or
                "Downloaded video checksum did not match Cloud Storage. Retry the import." or
                "Choose a supported Cloud Storage video." or
                "Video File projects support files up to 2 GB. Choose a smaller video or use Cloud Storage." or
                "This video is too large for Cloud Storage analysis. Choose a smaller video." or
                "The selected video exceeds the supported import size." or
                "Choose a bucket in the selected Google Cloud project." or
                "Use Google sign-in in Settings > AI to connect your account." => diagnostic,
                _ => "Check Google sign-in, your access to the selected video, and your connection. Then try again."
            };
        }
        if (command == "cloud-delete-project-video")
        {
            if (diagnostic.Contains("changed", StringComparison.OrdinalIgnoreCase) ||
                diagnostic.Contains("newer cloud video", StringComparison.OrdinalIgnoreCase))
                return "The cloud video changed. Refresh the project and check its video in Cloud Storage before trying again.";
            return "Couldn’t delete the cloud video. Check Google sign-in, the project and bucket, and your permission to delete the video. Then try again.";
        }

        // Only known validation messages can cross from engine diagnostics into UI.
        if (Regex.IsMatch(diagnostic, @"^AD segment \d+ takes [\d.]+s but has [\d.]+s\. Shorten its text or extend its gap\.$")) return diagnostic;
        foreach (var message in new[] {
            "AD segments must have finite, non-overlapping times inside the video duration.",
            "Transcript segments must have finite, non-overlapping times inside the video duration.",
            "Every AD segment needs description text.", "Every transcript segment needs text.",
            "An audio description overlaps spoken dialogue. Adjust its timing.",
            "Create audio description segments first.", "Synthesize all changed AD segments before exporting.",
            "Create and synthesize AD segments before exporting.",
            "Some descriptions have missing or outdated narration. Synthesize narration or confirm an incomplete export.",
            "The source video has no audio track to export.",
            "Choose Vertex AI with Google sign-in in Settings > AI to analyze this Cloud Storage video.",
            "Connect Vertex AI with Google sign-in in Settings > AI to analyze this Cloud Storage video.",
            "Connect Gemini Developer API or sign in to Google for Vertex AI in Settings > AI to generate Gemini narration.",
            "Connect an AI provider in Settings > AI.",
            "Choose a readable video file with a video track.",
            "Refresh YouTube Details before choosing a local playback video.",
            "Local playback copies are available for YouTube projects.",
            "Remove the original audio file before importing a local playback video.",
            "Remove the local playback video before importing original audio.",
            "Choose a matching local playback video before exporting this project.",
            "The local playback video changed. Reopen Choose What to Delete and try again.",
            "The original audio changed. Reopen Choose What to Delete and try again.",
            "Attach a local playback video before exporting audio or video.",
            "You can export transcript captions as SRT or WebVTT. Attach a local playback video for other exports.",
            "No edit history in this direction.", "No summary available to export.", "No text available to export."
        }) if (diagnostic == message) return message;
        if (diagnostic.StartsWith("Windows speech failed:", StringComparison.Ordinal) || diagnostic.StartsWith("Windows speech host is missing", StringComparison.Ordinal))
            return SpeechService.FriendlyMessage(diagnostic);
        if (diagnostic.StartsWith("The bundled Piper speech engine is missing", StringComparison.Ordinal) ||
            diagnostic.StartsWith("The selected Piper voice", StringComparison.Ordinal) ||
            diagnostic.StartsWith("The Piper voice folder", StringComparison.Ordinal) ||
            diagnostic.StartsWith("Choose a Piper voice", StringComparison.Ordinal) ||
            diagnostic.StartsWith("Piper could not create audio", StringComparison.Ordinal) ||
            diagnostic.StartsWith("Piper did not finish", StringComparison.Ordinal) ||
            diagnostic.StartsWith("This text has no words to read aloud", StringComparison.Ordinal))
            return diagnostic;
        if (diagnostic.Contains("Sarvam", StringComparison.OrdinalIgnoreCase)) return diagnostic;
        if (diagnostic.Contains("API_KEY_INVALID", StringComparison.OrdinalIgnoreCase) ||
            (diagnostic.Contains("invalid", StringComparison.OrdinalIgnoreCase) && diagnostic.Contains("API key", StringComparison.OrdinalIgnoreCase)))
            return "The Gemini API key is invalid or rejected by Google. Please enter a valid API key in Settings.";
        if (diagnostic.Contains("API key", StringComparison.OrdinalIgnoreCase)) return "Check your Gemini API key in Settings, save it, and retry. Existing results remain saved.";
        if (diagnostic.Contains("already", StringComparison.OrdinalIgnoreCase) && diagnostic.Contains("export", StringComparison.OrdinalIgnoreCase))
            return "An export of this type already exists. Select Replace existing in the Export dialog to replace it.";
        return "Processing could not finish. Completed results are saved. Check your settings and the diagnostic log, then retry.";
    }
}
