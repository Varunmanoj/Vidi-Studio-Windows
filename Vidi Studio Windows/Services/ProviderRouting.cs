using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Windows.Storage;
using Vidi_Studio_Windows.Models;

namespace Vidi_Studio_Windows.Services;

// A verdict belongs to the key that actually completed validation, including across windows.
internal static class OpenAIKeyVerification
{
    private static string Fingerprint(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.Trim())));
    private static readonly string Slot = "VerifiedOpenAIKey-" + Fingerprint(SettingsStore.ConfigPath);
    internal static string Key => CredentialStore.OpenAI.Read() ?? "";
    internal static Guid Revision { get; private set; } = Guid.NewGuid();
    internal static Guid BeginCheck() => Revision = Guid.NewGuid();
    internal static bool Ready(JsonObject data) => SettingsStore.GetBool(data["openAIKeyValid"]) && Key.Length > 0 &&
        ApplicationData.Current.LocalSettings.Values[Slot] as string == Fingerprint(Key);
    internal static void Invalidate(JsonObject data)
    {
        Revision = Guid.NewGuid();
        ApplicationData.Current.LocalSettings.Values.Remove(Slot);
        data["openAIKeyValid"] = false;
        data["openAIModelIDs"] = new JsonArray();
        data.Remove("openAIVideoModels");
        App.RefreshAIAvailability();
    }
    internal static void Accept(JsonObject data, Guid revision, string key, JsonArray ids)
    {
        if (revision != Revision || key.Length == 0 || key != Key) return;
        data["openAIModelIDs"] = ids;
        data["openAIKeyValid"] = true;
        ApplicationData.Current.LocalSettings.Values[Slot] = Fingerprint(key);
    }
}

internal readonly record struct AIKeyNotice(AIKeyNotice.State Gemini, AIKeyNotice.State OpenAI)
{
    internal enum State { Ready, Missing, Invalid, Unchecked }

    internal static State Status(bool needed, bool present, bool verified, bool invalid = false) =>
        !present ? State.Missing : !needed ? State.Ready : invalid ? State.Invalid : verified ? State.Ready : State.Unchecked;

    private static string Describe(State state, string provider) => state switch
    {
        State.Missing => $"{provider} API key missing.",
        State.Invalid => $"{provider} API key invalid.",
        State.Unchecked => $"Verify your {provider} API key.",
        _ => ""
    };

    internal bool Invalid => Gemini == State.Invalid || OpenAI == State.Invalid;
    internal string Message => Gemini == State.Missing && OpenAI == State.Missing
        ? "Gemini and OpenAI API keys missing."
        : (Describe(Gemini, "Gemini") + " " + Describe(OpenAI, "OpenAI")).Trim();
}

internal static class ProviderRouting
{
    internal static readonly (string Id, string Label)[] Tasks = [
        ("transcript", "Transcription"), ("summary", "Video summaries"),
        ("audio_descriptions", "Audio descriptions"), ("screen_text", "On-screen text"),
        ("text_rewrite", "Rewrites, translation and alignment")
    ];
    internal static string[] ForCommand(string command, IEnumerable<string>? arguments = null)
    {
        var args = arguments?.ToArray() ?? [];
        var start = Array.IndexOf(args, "--start-stage");
        var stage = start >= 0 && start + 1 < args.Length ? args[start + 1] : "";
        return command switch
        {
            "transcribe" or "reanalyze-transcript-segment" => ["transcript"],
            "generate-summary" => ["summary"],
            "generate-ad-cues" or "reanalyze-segment" => ["audio_descriptions"],
            "rewrite-cue" or "translate-results" or "align-imported-text" => ["text_rewrite"],
            "capture-frame" => ["screen_text"],
            "analyze" or "analyze-video" when stage == "generate-summary" => ["summary", "audio_descriptions"],
            "analyze" or "analyze-video" when stage == "generate-ad-cues" => ["audio_descriptions"],
            "analyze" or "regenerate-all" or "analyze-video" => ["transcript", "summary", "audio_descriptions"],
            _ => []
        };
    }
    internal static bool Local(StudioProject? p) =>
        p != null && p.SourceType is (null or "upload" or "local" or "file") &&
        p.CloudVideo == null && string.IsNullOrEmpty(p.YoutubeURL) && string.IsNullOrEmpty(p.YoutubeVideoID);
    internal static bool OpenAI(JsonObject data, StudioProject? p, string task)
    {
        if (!Local(p)) return false;
        if (task is "transcript" or "summary" or "audio_descriptions" &&
            p!.VideoAnalysisProvider is "openai" or "gemini-developer")
            return p.VideoAnalysisProvider == "openai";
        return LocalOpenAI(data, task);
    }
    internal static string DefaultName(JsonObject data) =>
        ProviderDisplay.Inherited(SettingsStore.GetString(data["localAIProvider"], "gemini-developer"));

    internal static string AnalysisLabel(JsonObject data, StudioProject project, string kind)
    {
        if (!Local(project)) return "Gemini";
        var task = kind == "descriptions" ? "audio_descriptions" : kind;
        var name = OpenAI(data, project, task) ? "OpenAI" : "Gemini";
        if (project.VideoAnalysisProvider is "gemini-developer" or "openai") return name;
        return LocalOpenAI(data, task) != (SettingsStore.GetString(data["localAIProvider"]) == "openai")
            ? name + " (task override)" : DefaultName(data);
    }

    internal static bool NeedsGeminiCopy(JsonObject data, StudioProject project, string command, IEnumerable<string>? args)
    {
        if (!Local(project) || !OnlineRequirements.VideoAICommand(command) ||
            !ForCommand(command, args).Any(task => !OpenAI(data, project, task))) return false;
        try
        {
            if (!project.HasLocalSource || new System.IO.FileInfo(project.Resolve(project.Source)).Length <= Views.NewProjectDialog.MaximumLocalVideoBytes)
                return false;
            if (!project.HasAnalysisCopyFile) return true;
            var size = new System.IO.FileInfo(project.Resolve(project.AnalysisCopy!.Path)).Length;
            return size <= 0 || size > Views.NewProjectDialog.MaximumLocalVideoBytes;
        }
        catch (System.IO.IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
    internal static bool UsesOpenAIForLocalAnalysis(JsonObject data) =>
        ForCommand("analyze").All(task => LocalOpenAI(data, task));

    internal static bool UsesOpenAIForOutputLanguage(JsonObject data, StudioProject? project = null) =>
        ForCommand("analyze").Any(task => project == null ? LocalOpenAI(data, task) : OpenAI(data, project, task));
    private static bool LocalOpenAI(JsonObject data, string task)
    {
        var choice = SettingsStore.GetString(data["localProviderOverrides"]?[task]);
        if (choice is "" or "default") choice = SettingsStore.GetString(data["localAIProvider"], "gemini-developer");
        return choice == "openai";
    }
    internal static bool ShowsGeminiVideoTools(JsonObject data, StudioProject project) =>
        !project.IsYouTube && project.CloudVideo == null &&
        SettingsStore.GetString(data["aiProvider"]) != "vertex" && UsesGeminiVideo(data, project);

    internal static bool UsesGeminiVideo(JsonObject data, StudioProject project) =>
        ForCommand("analyze").Any(task => !OpenAI(data, project, task));
    internal static IEnumerable<string> Strings(JsonNode? values) =>
        (values as JsonArray ?? new JsonArray()).Select(value => SettingsStore.GetString(value)).Where(id => id.Length > 0);
    internal static IEnumerable<string> Choices(JsonObject data, string task) =>
        Strings(data["providerCatalog"]?["models"]?[task])
            .Concat(Strings(data["openAIVideoModels"]?[task]))
            .Intersect(Strings(data["openAIModelIDs"]));
    // A disabled saved choice stays in the project settings. Do not infer a
    // replacement provider from the other key or the current network status.
    internal static bool CanSelect(JsonObject data, string developerKey, string id, string? task = null)
    {
        if (id == "default") id = SettingsStore.GetString(data["localAIProvider"], "gemini-developer");
        return id switch
        {
            "gemini" or "gemini-developer" => DeveloperKeyVerification.Accepts(developerKey),
            "openai" => OpenAIKeyVerification.Ready(data) && (task == null ||
                Choices(data, task).Any() && (task != "transcript" || Choices(data, "local_video").Any())),
            _ => true // Local speech, independent voice services and non-AI labels.
        };
    }
    internal static bool Available(JsonObject data, string task, JsonObject? speech = null)
    {
        if (!OpenAIKeyVerification.Ready(data) || !ConnectivityService.Shared.Available(OnlineService.OpenAI)) return false;
        return (task == "transcript" ? new[] { "transcript", "local_video" } : new[] { task }).All(step =>
            Choices(data, step).Contains(SettingsStore.GetString(step == "tts_audio"
                ? (speech ?? data)["openAISpeechModel"] : data["openAIModels"]?[step])));
    }

    internal static JsonObject Speech(JsonObject data, StudioProject? p) =>
        p?.IsYouTube == true && data["youtubeNarration"] is JsonObject selected ? selected : data;
}
