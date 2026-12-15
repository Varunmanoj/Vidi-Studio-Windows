using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Vidi_Studio_Windows.Models;

// Presentation only. Never use a friendly label as an API or saved model ID.
internal static class AIModelDisplay
{
    internal static string Name(string identifier)
    {
        var key = identifier.Trim();
        var leaf = key.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? key;
        var lower = leaf.ToLowerInvariant();
        if (!lower.StartsWith("gemini-", StringComparison.Ordinal) && !lower.StartsWith("gpt-", StringComparison.Ordinal)) return key;
        var parts = lower.Replace("flash-lite", "flashlite").Replace("custom-tools", "customtools")
            .Split('-', StringSplitOptions.RemoveEmptyEntries);
        var gemini = parts[0] == "gemini";
        var name = gemini ? "Gemini" : "GPT";
        var index = 1;
        if (!gemini && parts.Length > index && char.IsDigit(parts[index][0])) name += "-" + parts[index++];
        var qualifiers = new List<string>();
        var text = CultureInfo.InvariantCulture.TextInfo;
        for (; index < parts.Length; ++index)
        {
            var token = parts[index];
            switch (token)
            {
                case "preview": case "latest": qualifiers.Add(text.ToTitleCase(token)); break;
                case "exp": case "experimental": qualifiers.Add("Experimental"); break;
                case "customtools": qualifiers.Add("Custom Tools"); break;
                case "flashlite": name += " Flash-Lite"; break;
                case "tts": case "stt": case "api": name += " " + token.ToUpperInvariant(); break;
                default: name += " " + (char.IsDigit(token[0]) ? token : text.ToTitleCase(token)); break;
            }
        }
        return qualifiers.Count == 0 ? name : name + " — " + string.Join(", ", qualifiers);
    }

    internal static string Label(string provider, string? model, string? returned, string? voice)
    {
        var names = new[] { model, returned }.OfType<string>().Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(Name).Distinct(StringComparer.Ordinal).ToList();
        if (!string.IsNullOrWhiteSpace(voice))
            names.Add(provider == "openai" ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(voice) : voice);
        return string.Join(" · ", names);
    }

    internal static string Active(string provider, string? model)
    {
        if (string.IsNullOrWhiteSpace(model)) return provider;
        var title = Name(model);
        return title.StartsWith(provider + " ", StringComparison.Ordinal) ? title : provider + " · " + title;
    }
}

// Count current segment contributions to one channel, independently of previous attempts.
internal sealed class SegmentProcessingTotals
{
    private readonly SortedDictionary<string, Dictionary<string, int>> counts = new(StringComparer.Ordinal);

    internal void Add(string provider, string model)
    {
        if (!counts.TryGetValue(provider, out var models)) counts[provider] = models = new(StringComparer.Ordinal);
        models[model] = models.GetValueOrDefault(model) + 1;
    }

    internal string Title
    {
        get
        {
            var lines = new List<string>();
            foreach (var (provider, models) in counts)
            {
                var total = models.Values.Sum();
                lines.Add($"{provider} · {total} {(total == 1 ? "segment" : "segments")}");
                foreach (var (name, count) in models.OrderByDescending(item => item.Value).ThenBy(item => item.Key, StringComparer.Ordinal))
                {
                    if (name.Length == 0)
                    {
                        if (models.Count > 1) lines.Add($"{count} without a recorded model");
                    }
                    else lines.Add(models.Count > 1 ? $"{count} with {name}" : name);
                }
            }
            return string.Join("\n", lines);
        }
    }
}

// Presentation only. The stored provider, model identifiers and spoken labels remain plain.
internal static class ProviderDisplay
{
    internal const string Gemini = "✦";
    internal const string OpenAI = "◎";
    internal static string Inherited(string id) => id == "openai" ? "Use default (OpenAI)" : "Use default (Gemini)";
    internal static string Marked(string label) => string.Join("\n", label.Split('\n').Select(line =>
    {
        foreach (var (name, icon) in new[] { ("Gemini", Gemini), ("OpenAI", OpenAI) })
        {
            var index = line.IndexOf(name, StringComparison.Ordinal);
            if (index >= 0) line = line.Insert(index, icon + " ");
        }
        return line;
    }));
}
