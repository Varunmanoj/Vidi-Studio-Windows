using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.Storage;

namespace Vidi_Studio_Windows.Services;

// Accessed on the UI thread. A Cloud service is enabled per project, across accounts and editor windows.
internal static class VertexProjectAvailability
{
    private static readonly ApplicationDataContainer Storage = ApplicationData.Current.LocalSettings
        .CreateContainer("DisabledVertexAPIProjects", ApplicationDataCreateDisposition.Always);
    private static readonly HashSet<string> Disabled = new(Storage.Values.Keys);
    private static readonly Dictionary<string, Guid> Checking = new();

    internal static bool Blocks(string project) => Disabled.Contains(project) || Checking.ContainsKey(project);

    internal static Guid Begin(string project)
    {
        var id = Guid.NewGuid();
        Checking[project] = id;
        App.RefreshAIAvailability();
        return id;
    }

    internal static void Finish(string project, Guid id, bool? enabled)
    {
        if (!Checking.TryGetValue(project, out var latest) || latest != id) return;
        Checking.Remove(project);
        if (enabled == false && Disabled.Add(project)) Storage.Values[project] = true;
        if (enabled == true && Disabled.Remove(project)) Storage.Values.Remove(project);
        App.RefreshAIAvailability();
    }

    internal static async Task<string[]> CheckAsync(SettingsStore settings, string project, Func<string, Task<string[]>>? probe = null)
    {
        var id = Begin(project);
        bool? enabled = null;
        try
        {
            string[] catalog;
            if (probe != null) catalog = await probe(project);
            else
            {
                var events = await new EngineClient(settings).RunCloudSettingsQueryAsync(new[] { "vertex-check" }, project);
                var result = events.LastOrDefault(e => e.Data.TryGetProperty("vertexModels", out _));
                if (result == null)
                    throw new InvalidOperationException("Google did not return a Vertex AI model catalog.");
                catalog = result.Data.GetProperty("vertexModels").EnumerateArray().Select(m => m.GetProperty("name").GetString()!).ToArray();
            }
            enabled = true;
            return catalog;
        }
        catch (ProcessingException ex) when (ProcessingException.IsVertexApiDisabled(ex.Diagnostic))
        {
            enabled = false;
            throw;
        }
        finally { Finish(project, id, enabled); }
    }

    internal static async Task CheckOnLaunchAsync(SettingsStore settings)
    {
        var project = settings.Get("vertexProject");
        if (settings.Get("aiProvider") != "vertex" || settings.Get("vertexAuth") == "express" ||
            project.Length == 0 || !settings.ReadGoogleSignIn()) return;
        try { await CheckAsync(settings, project); }
        catch (Exception) { /* Settings reports the diagnostic. Only a confirmed service result changes the saved verdict. */ }
    }
}
