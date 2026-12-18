using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Vidi_Studio_Windows.Services;

// One refresh per saved provider per process, independent of editor and Settings lifetimes.
internal static class ProviderCatalogRefresh
{
    private static bool started;

    internal static void Start(SettingsStore settings)
    {
        if (started) return;
        started = true;
        Schedule(OnlineService.Gemini, settings.Get("apiKey"), DeveloperKeyVerification.Revision);
        Schedule(OnlineService.OpenAI, OpenAIKeyVerification.Key, OpenAIKeyVerification.Revision);

        void Schedule(OnlineService service, string key, Guid revision)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            var network = ConnectivityService.Shared;
            var gemini = service == OnlineService.Gemini;
            bool Current() => gemini
                ? revision == DeveloperKeyVerification.Revision && key == settings.Get("apiKey")
                : revision == OpenAIKeyVerification.Revision && key == OpenAIKeyVerification.Key;
            void WhenOnline(object? sender, EventArgs args)
            {
                if (Current() && !network.Available(service)) return;
                network.Changed -= WhenOnline;
                if (Current()) _ = RefreshAsync(settings, gemini, key, revision, Current);
            }
            network.Changed += WhenOnline;
            WhenOnline(null, EventArgs.Empty);
        }
    }

    private static async Task RefreshAsync(SettingsStore settings, bool gemini, string key, Guid revision, Func<bool> current)
    {
        // The engine may save plan information. Keep those writes away from live user preferences.
        var scratch = Path.Combine(SettingsStore.DirectoryPath, Guid.NewGuid() + ".json");
        try
        {
            await Task.Yield();
            if (!current()) return;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var events = await new EngineClient(settings).RunAsync(
                [gemini ? "check-api-key" : "check-openai-key"], configPath: scratch, cancellation: timeout.Token);
            var result = events.LastOrDefault(item => item.Data.TryGetProperty("keyStatus", out _));
            if (!current() || result == null) return;
            var state = result.Data.GetProperty("keyStatus").GetString();
            var invalid = state == "invalid";
            if (gemini)
            {
                if (invalid) DeveloperKeyVerification.Invalidate();
                else if (DeveloperKeyVerification.HasVerifiedCatalog(result))
                    DeveloperKeyVerification.Accept(key, revision, result);
                else return;
                App.SharedSettingsWindow?.ApplyLaunchGeminiCatalog(invalid);
                var plan = invalid ? "invalid" : result.Data.TryGetProperty("plan", out var value) ? value.GetString() : "free";
                settings.Reload();
                if (settings.GetBool("apiKeyValid") != !invalid || settings.Get("apiPlan") != plan)
                {
                    settings.Data["apiKeyValid"] = !invalid;
                    settings.Data["apiPlan"] = plan;
                    settings.Save();
                    App.ApplySettingsChanges(["apiKeyValid", "apiPlan"]);
                }
                return;
            }

            if (!invalid && state != "valid") return;
            settings.Reload();
            if (!current()) return;
            if (invalid) OpenAIKeyVerification.Invalidate(settings.Data);
            else if (result.Data.TryGetProperty("openAIModelIDs", out var available)
                     && JsonNode.Parse(available.GetRawText()) is JsonArray ids)
            {
                settings.Data["openAIVideoModels"] = result.Data.TryGetProperty("openAIVideoModels", out var video)
                    ? JsonNode.Parse(video.GetRawText()) : null;
                OpenAIKeyVerification.Accept(settings.Data, revision, key, ids);
            }
            else return;
            settings.Save();
            App.ApplySettingsChanges(["openAIKeyValid", "openAIModelIDs", "openAIVideoModels"]);
            App.SharedSettingsWindow?.ApplyLaunchOpenAICatalog(settings.Data, invalid);
        }
        catch (Exception)
        {
            // A transient catalog failure is not a rejected credential.
            System.Diagnostics.Debug.WriteLine("Startup model refresh incomplete for " + (gemini ? "Gemini" : "OpenAI"));
        }
        finally
        {
            try { File.Delete(scratch); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
