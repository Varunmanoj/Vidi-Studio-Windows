using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Vidi_Studio_Windows.Models;

public sealed class ProcessingRefs
{
    public string? Text { get; set; }
    public string? Timing { get; set; }
    public string? Narration { get; set; }
    public string[]? History { get; set; }
    internal string? IdFor(string channel) => channel switch
    {
        "text" => Text, "timing" => Timing, "narration" => Narration, _ => null
    };
}

public sealed class ProcessingInput
{
    public string Language { get; set; } = "auto";
    public int Version { get; set; }
    public SavedAIProcessing[] Contributors { get; set; } = [];
    internal string Title => string.Join("\n", new[] { $"Version {Version} · {OutputLanguage.Label(Language)}" }
        .Concat(Contributors.Select(fact => (fact.Channel == "timing" ? "Timing · " : "") + fact.Title)));
}

public sealed class ProcessingStep : SavedAIProcessing
{
    public double CreatedAt { get; set; }
    public string Operation { get; set; } = "";
    public Dictionary<string, ProcessingInput>? SourceProcessing { get; set; }
    public Dictionary<string, string>? SourceResultIDs { get; set; }
    public string[]? SegmentIDs { get; set; }
    public Dictionary<string, string[]>? ParentIDs { get; set; }
    internal string ActionLabel => (Operation switch
    {
        "earlier-version" => "Earlier result",
        "recover-speech" => "Speech recovered",
        "align-transcript" or "align-imported-text" => "Aligned",
        "reanalyze-segment" or "reanalyze-transcript-segment" => "Re-analysed",
        "rewrite-cue" => "Rewritten",
        "translate-results" => "Translated",
        "transcribe" => "Transcribed",
        "save-segments" or "save-cues" or "save-summary" => "Edited",
        _ => Operation.StartsWith("import-", StringComparison.Ordinal) ? "Imported" : "Generated"
    }) + " · " + (Channel switch { "timing" => "Timing", "narration" => "Narration", _ => "Text" });

    internal string Detail(string? id)
    {
        if (Operation == "earlier-version") return Title;
        var linked = id == null ? 0 : ParentIDs?.GetValueOrDefault(id)?.Length ?? 0;
        var date = CreatedAt is > 0 and < 253402300799
            ? DateTimeOffset.FromUnixTimeSeconds((long)CreatedAt).LocalDateTime.ToString("G") : "";
        return Title + "\n" + date + (linked == 0 ? "" : $"\nLinked source segments · {linked}");
    }
}

internal static class SegmentProvider
{
    internal static string FilterId(string provider) =>
        provider is "gemini" or "vertex-ai" or "vertex-express" ? "gemini-developer" : provider;

    internal static string Title(string provider) => provider switch
    {
        "gemini" or "gemini-developer" => "Gemini",
        "all" => "All providers",
        "manual" => "Manual",
        "imported" => "Imported",
        "missing" => "Missing audio",
        "system" or "local" or "windows-core" or "sapi5" or "apple" => "On-device",
        "piper" => "Piper",
        "elevenlabs" => "ElevenLabs",
        "sarvam" => "Sarvam",
        _ => SavedAIProcessing.ProviderTitle(provider)
    };
}

public sealed partial class LanguageResult
{
    public Dictionary<string, ProcessingStep>? ProcessingSteps { get; set; }
    public Dictionary<string, ProcessingInput>? SourceProcessing { get; set; }
    public Dictionary<string, SavedAIProcessing>? PreviousAIProcessing { get; set; }
    public ProcessingRefs? Processing { get; set; }
    public int? ProcessingHistoryVersion { get; set; }

    private static SavedAIProcessing Legacy(string provider, SavedAIProcessing? old = null) =>
        new() { Provider = provider, Source = "legacy", Model = old?.Model,
            ReturnedModel = old?.ReturnedModel, Voice = old?.Voice };

    private string EarlierAuthor(string? origin)
    {
        if (origin == "manual") return "manual";
        if (origin is "imported" or "imported_modified" ||
            (origin is not ("ai" or "ai_modified") && (SourceAsset.ValueKind == JsonValueKind.Object ||
            Field("youtubeCaptionSource").ValueKind == JsonValueKind.Object ||
            Field("importedADTranscript").ValueKind == JsonValueKind.Object))) return "imported";
        return "gemini-developer";
    }

    // Read earlier Store, portable and Mac manifests without touching the files
    // or using current key validation, provider choices or available models.
    internal SavedAIProcessing? VersionFact(string channel)
    {
        if (AIProcessing?.GetValueOrDefault(channel) is { } saved)
        {
            if (string.IsNullOrWhiteSpace(saved.Provider) || (saved.Provider == "unknown" && saved.Source != "assigned"))
                return Legacy("gemini-developer", saved);
            return saved;
        }
        if (channel != "text" || ProcessingHistoryVersion != null || ProcessingSteps?.Count > 0 ||
            State != "saved" || Kind is not ("transcript" or "summary" or "descriptions")) return null;
        var fallback = Kind == "summary" ? ReadString(Payload, "summaryOrigin") ?? Origin : Origin;
        if (Kind == "summary") return Legacy(EarlierAuthor(fallback));
        var authors = Rows(Kind == "transcript" ? "transcript" : "cues")
            .Select(row => EarlierAuthor(ReadString(row, "origin") ?? fallback)).DefaultIfEmpty(EarlierAuthor(fallback)).ToHashSet();
        if (authors.Contains("gemini-developer")) return Legacy("gemini-developer");
        return authors.Count == 1 ? Legacy(authors.First()) : null;
    }

    internal SavedAIProcessing? EarlierFact(Segment row, string channel)
    {
        if (channel == "narration")
        {
            if (string.IsNullOrWhiteSpace(row.Audio)) return null;
            if (row.AudioOrigin == "imported") return Legacy("imported");
            if (ProcessingHistoryVersion != null && PreviousAIProcessing == null) return null;
            var saved = PreviousAIProcessing?.GetValueOrDefault(channel) ?? VersionFact(channel);
            var engine = row.ResolvedAudioEngine ?? ReadString(Payload, "narrationEngine");
            var engineId = engine == "gemini" ? "gemini-developer" : engine;
            var parts = row.AudioSettings?.Split('|');
            if (engineId != null && engineId != "gemini-developer" && saved?.Provider != engineId) saved = null;
            return new SavedAIProcessing
            {
                Provider = saved?.Provider ?? engineId ?? "gemini-developer", Source = saved?.Source ?? "legacy",
                Model = parts is { Length: >= 3 } && parts[0] is "gemini" or "openai" ? parts[2] : saved?.Model,
                ReturnedModel = saved?.ReturnedModel,
                Voice = row.ResolvedAudioVoice ?? ReadString(Payload, "narrationVoice") ?? saved?.Voice,
            };
        }
        var author = EarlierAuthor(row.Origin ?? Origin);
        if (author != "gemini-developer") return Legacy(author);
        if (PreviousAIProcessing?.GetValueOrDefault("text") is { } previous)
            return previous.Source == "assigned" ? null : previous;
        if (ProcessingHistoryVersion != null || ProcessingSteps?.Count > 0) return null;
        return AIProcessing?.ContainsKey("text") == true ? VersionFact("text") : Legacy("gemini-developer");
    }

    internal IEnumerable<string> AnalysisProviders()
    {
        if (State != "saved" || Kind is not ("transcript" or "descriptions" or "summary")) yield break;
        if (ProcessingSteps is not { Count: > 0 })
        {
            if (AnalysisProvider != null) yield return AnalysisProvider;
            yield break;
        }
        var refs = new HashSet<string>();
        bool unrecorded = false;
        if (Kind == "summary" || Processing?.Text != null)
        {
            if (Processing?.Text is string id) refs.Add(id);
        }
        else if (Payload.ValueKind == JsonValueKind.Object &&
            Payload.TryGetProperty(Kind == "transcript" ? "transcript" : "cues", out var rows) &&
            rows.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object) continue;
                row.TryGetProperty("processing", out var recording);
                var text = recording.ValueKind == JsonValueKind.Object ? ReadString(recording, "text") : null;
                if (text != null && ProcessingSteps.ContainsKey(text)) refs.Add(text);
                else if (ReadString(row, "origin") is not ("manual" or "imported")) unrecorded = true;
                if (recording.ValueKind == JsonValueKind.Object && ReadString(recording, "timing") is string timing)
                    refs.Add(timing);
            }
        }
        foreach (var id in refs)
            if (ProcessingSteps.GetValueOrDefault(id)?.Provider is string provider &&
                SavedAIProcessing.ProviderChoices.Contains(SegmentProvider.FilterId(provider))) yield return SegmentProvider.FilterId(provider);
        if (unrecorded)
        {
            var prior = PreviousAIProcessing?.GetValueOrDefault("text") ?? AIProcessing?.GetValueOrDefault("text");
            yield return prior != null && SavedAIProcessing.ProviderChoices.Contains(prior.Provider) ? prior.Provider : "unknown";
        }
    }

    private ProcessingStep? Step(Segment row, string channel) =>
        row.Processing?.IdFor(channel) is string id ? ProcessingSteps?.GetValueOrDefault(id) : null;

    private string Contributor(Segment row, string channel)
    {
        var actor = Step(row, channel)?.Provider ?? EarlierFact(row, channel)?.Provider ?? "unknown";
        return SegmentProvider.FilterId(actor);
    }

    internal void ApplyProviders(StudioProject project, IEnumerable<Segment> rows)
    {
        foreach (var row in rows)
        {
            row.TextProvider = Contributor(row, "text");
            row.RecordedNarrationVoice = Step(row, "narration")?.Voice ?? EarlierFact(row, "narration")?.Voice;
            row.NarrationProvider = string.IsNullOrWhiteSpace(row.Audio) || !File.Exists(project.Resolve(row.Audio))
                ? "missing" : Contributor(row, "narration");
        }
    }

    internal string? ProviderSummary(string channel, StudioProject project)
    {
        if (Kind == "summary" || Payload.ValueKind != JsonValueKind.Object ||
            !Payload.TryGetProperty(Kind == "transcript" ? "transcript" : "cues", out var raw) ||
            raw.ValueKind != JsonValueKind.Array || raw.GetArrayLength() == 0) return null;
        var totals = new SegmentProcessingTotals();
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in raw.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var id = item.TryGetProperty("processing", out var refs) && refs.ValueKind == JsonValueKind.Object
                ? ReadString(refs, channel) : null;
            var step = id == null ? null : ProcessingSteps?.GetValueOrDefault(id);
            var audio = ReadString(item, "audio");
            var missing = channel == "narration" && (string.IsNullOrWhiteSpace(audio) || !File.Exists(project.Resolve(audio)));
            SavedAIProcessing? fact = step;
            if (fact == null && !missing)
            {
                fact = EarlierFact(new Segment { Origin = ReadString(item, "origin") ?? "unknown", Audio = audio,
                    AudioOrigin = ReadString(item, "audioOrigin"), AudioEngine = ReadString(item, "audioEngine"),
                    AudioSettings = ReadString(item, "audioSettings"), AudioVoice = ReadString(item, "audioVoice") }, channel);
            }
            var actor = missing ? "missing" : SegmentProvider.FilterId(fact?.Provider ?? "unknown");
            string label = "";
            if (!missing && fact != null)
            {
                if (id != null && step != null)
                    label = labels.GetValueOrDefault(id) ?? (labels[id] = step.ModelLabel);
                else label = fact.ModelLabel;
            }
            totals.Add(SegmentProvider.Title(actor), label);
        }
        return totals.Title;
    }

    internal string TimingLabel => Kind == "transcript" ? "Transcript timing" : "Description timing";

    internal string SavedProcessing(string channel, StudioProject project) =>
        ProviderSummary(channel, project) ?? VersionFact(channel)?.Title ?? "Not recorded";
}

internal static class ProjectProcessing
{
    internal static LanguageResult? ProcessingResult(this StudioProject project, string kind, string language)
    {
        var id = project.ActiveResultID(kind, language);
        return project.SavedResults.FirstOrDefault(result => result.Id == id && result.Kind == kind &&
            result.Language == language && result.State == "saved");
    }

    // Only saved work from the displayed language belongs in the Overview card.
    internal static IEnumerable<(string Label, string Value)> OverviewProcessing(this StudioProject project)
    {
        foreach (var (kind, label) in new[] { ("transcript", "Transcript text"), ("summary", "Summary"), ("descriptions", "Description text") })
        {
            var result = project.ProcessingResult(kind, project.OverviewLanguageCode);
            yield return (label, result?.SavedProcessing("text", project) ?? "No saved result");
            if (result?.ProcessingSteps != null && result.ProviderSummary("timing", project) is string timing)
                yield return (result.TimingLabel, timing);
            if (kind == "descriptions")
                yield return ("Narration audio", result?.ShowsNarrationProvider == true ? result.SavedProcessing("narration", project) : "No saved result");
        }
    }
}
