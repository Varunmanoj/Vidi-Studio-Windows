// Compile with the production Windows models. Read only, including on a Mac.
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Vidi_Studio_Windows.Models;

internal static class ProjectHistoryReader
{
    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidDataException(message);
    }

    public static void Main(string[] folders)
    {
        Require(AIModelDisplay.Name("models/gemini-3.5-transcribe") == "Gemini 3.5 Transcribe", "Gemini transcribe label");
        Require(AIModelDisplay.Name("gemini-2.5-flash-lite-preview-tts") == "Gemini 2.5 Flash-Lite TTS — Preview", "Earlier TTS label");
        Require(AIModelDisplay.Name("gpt-transcribe") == "GPT Transcribe", "Transcription label");
        Require(AIModelDisplay.Name("gpt-6.3-astra") == "GPT-6.3 Astra", "Video label");
        Require(AIModelDisplay.Name("gpt-realtime-2.1-mini") == "GPT Realtime 2.1 Mini", "Narration label");
        Require(AIModelDisplay.Name("My archived model") == "My archived model", "Preserve older custom labels");
        Require(AIModelDisplay.Active("Gemini", "gemini-3.5-transcribe") == "Gemini 3.5 Transcribe", "No duplicate provider");
        Require(AIModelDisplay.Active("OpenAI", "gpt-6.3-astra") == "OpenAI · GPT-6.3 Astra", "Active model");
        Require(AIModelDisplay.Label("openai", "gpt-6.3-astra", "gpt-6.3-astra", "marin") == "GPT-6.3 Astra · Marin", "Shared model and voice");
        var totals = new SegmentProcessingTotals();
        totals.Add("Gemini", "Gemini 3.5 Transcribe");
        totals.Add("OpenAI", "GPT Transcribe");
        totals.Add("OpenAI", "GPT-6.3 Astra");
        totals.Add("OpenAI", "GPT Transcribe");
        Require(totals.Title == "Gemini · 1 segment\nGemini 3.5 Transcribe\nOpenAI · 3 segments\n2 with GPT Transcribe\n1 with GPT-6.3 Astra", "Group each model under its own provider");
        var counts = (files: 0, saved: 0, drafts: 0, inherited: 0, labeled: 0, steps: 0, rows: 0);
        foreach (var folder in folders)
        {
            var manifest = Path.Combine(folder, "project.json");
            var before = File.ReadAllBytes(manifest);
            var project = StudioProject.Load(folder);
            var info = new ProjectVideoInformation(project);
            Require(new[] { info.FrameRate, info.Resolution, info.VideoCodec, info.VideoBitRate,
                    info.Color, info.Audio, info.Container }.All(field => !string.IsNullOrWhiteSpace(field)),
                "Every media row needs a value or a readable fallback, including on older projects");
            if (project.Width > 0 && project.Height > 0)
                Require(info.Resolution == $"{project.Width} × {project.Height}", "Original resolution");
            var cards = project.OverviewProcessing().ToArray();
            Require(cards.Where(row => !row.Label.EndsWith(" timing")).Select(row => row.Label).SequenceEqual(
                new[] { "Transcript text", "Summary", "Description text", "Narration audio" }), "Overview task order");
            Require(cards.All(row => !string.IsNullOrEmpty(row.Value) && !row.Value.Contains("gpt-") && !row.Value.Contains("gemini-")), "Readable Overview names");
            foreach (var version in project.SavedResults.Where(r => r.Kind is "transcript" or "summary" or "descriptions"))
            {
                if (version.State != "saved") { ++counts.drafts; continue; }
                ++counts.saved;
                var text = version.VersionFact("text");
                if (!(version.ProcessingSteps?.Count > 0))
                {
                    if (version.AIProcessing?.GetValueOrDefault("text") is { } saved)
                    {
                        if (!string.IsNullOrEmpty(saved.Provider) && saved.Provider != "unknown")
                            Require(text?.Provider == saved.Provider, "Existing provider changed");
                        Require(text?.Model == saved.Model, "Existing model changed");
                        ++counts.labeled;
                    }
                    else if (text?.Source == "legacy" && text.Provider == "gemini-developer") ++counts.inherited;
                }
                if (version.Kind == "summary" && version.Processing?.Text is string id)
                    Require(version.ProcessingSteps?.ContainsKey(id) == true, "Dangling summary reference");
                if (version.Payload.ValueKind != JsonValueKind.Object ||
                    !version.Payload.TryGetProperty(version.Kind == "transcript" ? "transcript" : "cues", out var raw) ||
                    raw.ValueKind != JsonValueKind.Array) continue;
                foreach (var row in raw.EnumerateArray())
                {
                    if (!row.TryGetProperty("processing", out var refs) || refs.ValueKind != JsonValueKind.Object) continue;
                    foreach (var channel in new[] { "text", "timing", "narration" })
                    {
                        if (!refs.TryGetProperty(channel, out var item) || item.ValueKind != JsonValueKind.String) continue;
                        var step = version.ProcessingSteps?.GetValueOrDefault(item.GetString()!);
                        Require(step != null && step.Channel == channel, "Dangling or mismatched row step");
                        ++counts.steps;
                    }
                }
            }
            foreach (var row in project.Transcript.Concat(project.Cues))
            {
                var filter = new SegmentFilter { TextProvider = row.TextProvider };
                if (row.IsDescription) filter.NarrationProvider = row.NarrationProvider;
                Require(filter.Clone().Matches(row, row.HasAudioFile), "A matching provider was filtered out");
                filter.TextProvider = row.TextProvider == "openai" ? "gemini-developer" : "openai";
                Require(!filter.Matches(row, row.HasAudioFile), "The opposite provider matched");
                filter.Clear();
                Require(!filter.IsActive && filter.Matches(row, row.HasAudioFile), "Provider filter did not reset");
                ++counts.rows;
            }
            Require(before.SequenceEqual(File.ReadAllBytes(manifest)), "Reading rewrote the project");
            ++counts.files;
        }
        Require(counts.files > 0, "Supply one or more project directories");
        Console.WriteLine($"PASS Windows reader: {counts.files} files, {counts.saved} saved versions, {counts.drafts} drafts, {counts.inherited} Gemini defaults, " +
            $"{counts.labeled} existing labels, {counts.steps} linked steps, {counts.rows} rows checked with filters");
    }
}
