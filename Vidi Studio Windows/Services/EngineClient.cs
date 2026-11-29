using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Vidi_Studio_Windows.Services;

public sealed record EngineEvent(string Message, double? Progress, JsonElement Data);

public sealed class EngineClient
{
    private readonly SettingsStore settings;
    private readonly SemaphoreSlim gate = new(1, 1);
    public EngineClient(SettingsStore settings) => this.settings = settings;
    public string SpeechHost
    {
        get
        {
            const string executable = "VidiStudio.SpeechHost.exe";
            var sharedRuntimeHost = Path.Combine(AppContext.BaseDirectory, executable);
            return File.Exists(sharedRuntimeHost) ? sharedRuntimeHost : Path.Combine(AppContext.BaseDirectory, "speech", executable);
        }
    }

    internal async Task<List<EngineEvent>> RunCloudSettingsQueryAsync(string[] arguments, string? project,
        CancellationToken cancellation = default)
    {
        string? config = null;
        try {
            if (project != null) {
                config = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
                File.WriteAllText(config, JsonSerializer.Serialize(new { aiProvider = "vertex", vertexAuth = "signin", vertexProject = project }));
            }
            return await RunAsync(arguments, cancellation: cancellation, configPath: config);
        } finally { if (config != null) File.Delete(config); }
    }

    public async Task<List<EngineEvent>> RunAsync(IEnumerable<string> arguments, IProgress<EngineEvent>? progress = null,
        CancellationToken cancellation = default, string? configPath = null, string? apiKey = null, string? secretInput = null)
    {
        var requestArguments = new List<string>(arguments);
        var projectIndex = requestArguments.IndexOf("--project");
        var project = projectIndex >= 0 && projectIndex + 1 < requestArguments.Count ? Models.StudioProject.TryLoad(requestArguments[projectIndex + 1]) : null;
        string? narrationProvider = null;
        var aiProvider = settings.Get("aiProvider");
        var vertexAuth = settings.Get("vertexAuth");
        if (configPath != null && File.Exists(configPath)) {
            using var draft = JsonDocument.Parse(File.ReadAllText(configPath));
            if (draft.RootElement.TryGetProperty("ttsMode", out var provider)) narrationProvider = provider.GetString();
            if (draft.RootElement.TryGetProperty("aiProvider", out var ai)) aiProvider = ai.GetString() ?? aiProvider;
            if (draft.RootElement.TryGetProperty("vertexAuth", out var auth)) vertexAuth = auth.GetString() ?? vertexAuth;
        }
        var geminiKey = (apiKey ?? settings.Get("apiKey")).Trim();
        var vertexKey = aiProvider == "vertex" && vertexAuth == "express" ? CredentialStore.Vertex.Read() : null;
        var snapshot = configPath == null && OnlineRequirements.RequiresAIConnection(requestArguments[0],
            (narrationProvider ?? settings.Get("ttsMode")) == "gemini") ? settings.Data.DeepClone().AsObject() : null;
        var required = OnlineRequirements.Services(requestArguments[0], project, settings, requestArguments, narrationProvider);
        foreach (var service in required) ConnectivityService.Shared.Require(service);
        await gate.WaitAsync(cancellation);
        string? cancellationFile = null;
        string? temporaryConfig = null;
        try
        {
            foreach (var service in required) ConnectivityService.Shared.Require(service);
            var frozen = Path.Combine(AppContext.BaseDirectory, "engine-bin", "vidistudio-engine.exe");
            var python = settings.Get("pythonPath", "python.exe");
            var start = new ProcessStartInfo(File.Exists(frozen) ? frozen : python)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                RedirectStandardInput = secretInput != null, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = AppContext.BaseDirectory
            };
            if (!File.Exists(frozen)) start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "engine", "vidistudio_engine.py"));
            foreach (var argument in requestArguments) start.ArgumentList.Add(argument);
            if (snapshot != null)
            {
                foreach (var key in new[] { "apiKey", "elevenlabsApiKey", "sarvamApiKey", "azureSpeechKey" }) snapshot.Remove(key);
                Directory.CreateDirectory(SettingsStore.DirectoryPath);
                temporaryConfig = Path.Combine(SettingsStore.DirectoryPath, "ai-request-" + Guid.NewGuid() + ".json");
                File.WriteAllText(temporaryConfig, snapshot.ToJsonString(Models.Json.Options));
            }
            start.Environment["VIDISTUDIO_CONFIG"] = configPath ?? temporaryConfig ?? SettingsStore.ConfigPath;
            // The Gemini key is held in Windows Credential Manager and handed to the engine per
            // process in the environment; it is never written to the config file on disk.
            if (geminiKey.Length > 0) start.Environment["VIDISTUDIO_API_KEY"] = geminiKey;
            start.Environment.Remove("VIDISTUDIO_YOUTUBE_OWNER_SUBJECT");
            var metadataIndex = requestArguments.IndexOf("--youtube-metadata");
            if (metadataIndex >= 0 && metadataIndex + 1 < requestArguments.Count)
            {
                using var metadata = JsonDocument.Parse(File.ReadAllText(requestArguments[metadataIndex + 1]));
                if (metadata.RootElement.TryGetProperty("visibility", out var visibility) && visibility.GetString() == "private" &&
                    metadata.RootElement.TryGetProperty("channelID", out var channel) && channel.GetString() is { } channelId &&
                    YouTubeService.Shared.PrivateConnection(channelId, settings) is { } owner)
                    start.Environment["VIDISTUDIO_YOUTUBE_OWNER_SUBJECT"] = owner.Subject;
            }
            start.Environment.Remove("VIDISTUDIO_VERTEX_KEY");
            if (vertexKey is { Length: > 0 })
                start.Environment["VIDISTUDIO_VERTEX_KEY"] = vertexKey;
            var sarvamKey = settings.Get("sarvamApiKey").Trim();
            var elevenlabsKey = settings.Get("elevenlabsApiKey").Trim();
            if (sarvamKey.Length > 0) start.Environment["VIDISTUDIO_SARVAM_API_KEY"] = sarvamKey;
            start.Environment.Remove("VIDISTUDIO_ELEVENLABS_API_KEY");
            if (settings.Get("ttsMode") == "elevenlabs") start.Environment["VIDISTUDIO_ELEVENLABS_API_KEY"] = settings.Get("elevenlabsApiKey");
            start.Environment["VIDISTUDIO_SPEECH_HOST"] = SpeechHost;
            start.Environment["VIDISTUDIO_PIPER_PATH"] = PiperService.RuntimePath;
            start.Environment["VIDISTUDIO_PIPER_VOICES"] = PiperService.VoicesPath;
            start.Environment["PYTHONUTF8"] = "1";
            start.Environment["VIDISTUDIO_NETWORK_EVENTS"] = "1";
            start.Environment["VIDISTUDIO_YOUTUBE_AVAILABLE"] = ConnectivityService.Shared.Available(OnlineService.YouTube) ? "1" : "0";
            Directory.CreateDirectory(SettingsStore.DirectoryPath);
            cancellationFile = Path.Combine(SettingsStore.DirectoryPath, Guid.NewGuid() + ".cancel");
            start.Environment["VIDISTUDIO_CANCEL_FILE"] = cancellationFile;
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start processing engine.");
            if (secretInput != null)
            {
                await process.StandardInput.WriteAsync(secretInput);
                process.StandardInput.Close();
            }
            using var connectionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            using var connectionWatch = new ConnectionRecoveryWatch(connectionCancellation.Cancel);
            using var registration = connectionCancellation.Token.Register(() =>
            {
                try { File.WriteAllText(cancellationFile, "cancel"); }
                catch (Exception) { try { process.Kill(true); } catch (InvalidOperationException) { } }
                _ = StopUnresponsiveProcessAsync(process);
            });
            var errors = process.StandardError.ReadToEndAsync();
            var events = new List<EngineEvent>();
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement.Clone();
                    if (root.TryGetProperty("elevenlabsKeyStatus",out var elevenStatus) && elevenlabsKey == settings.Get("elevenlabsApiKey").Trim()) { settings.Set("elevenlabsKeyStatus",elevenStatus.GetString() ?? "unavailable");settings.Save(); }
                    if (root.TryGetProperty("narrationProvider", out var provider) && provider.GetString() == "sarvam" && sarvamKey == settings.Get("sarvamApiKey").Trim() && root.TryGetProperty("sarvamKeyStatus", out var status)) { settings.Set("sarvamKeyStatus", status.GetString() ?? "unverified"); settings.Save(); }
                    var message = root.TryGetProperty("message", out var m) ? m.GetString() ?? "Processing" : "Processing";
                    double? value = root.TryGetProperty("progress", out var p) && p.TryGetDouble(out var number) ? number : null;
                    connectionWatch.Consume(root);
                    if (root.TryGetProperty("networkActive", out _)) continue;
                    var evt = new EngineEvent(message, value, root);
                    events.Add(evt);
                    // Error payloads contain diagnostics; do not display them as status text.
                    if (!root.TryGetProperty("error", out _)) progress?.Report(evt);
                }
                catch (JsonException) { /* Third-party stdout is not UI content. */ }
            }
            await process.WaitForExitAsync();
            if (connectionWatch.Interrupted) throw new ConnectivityException("The connection did not recover within 30 seconds. Connect to the internet and try again. Completed results remain saved.");
            cancellation.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
            {
                var stderr = await errors;
                Log(string.Join(Environment.NewLine, events.ConvertAll(e => e.Message)) + Environment.NewLine + stderr);
                var errDiagnostic = events.Count > 0 && !string.IsNullOrWhiteSpace(events[^1].Message)
                    ? events[^1].Message
                    : (!string.IsNullOrWhiteSpace(stderr) ? stderr : "");
                var recovery = events.Exists(e => e.Data.TryGetProperty("recovery", out var action)
                    && action.ValueKind == JsonValueKind.String && action.GetString() == "choose-original-audio")
                    ? "choose-original-audio" : null;
                if (events.Exists(e => e.Data.TryGetProperty("failureKind", out var kind) && kind.GetString() == "connectivity"))
                    { ConnectivityService.Shared.Check(); throw new ConnectivityException("Connection interrupted. Check your internet connection and try again. Completed results remain saved."); }
                ImportIssueNotice? importIssue = null;
                foreach (var item in events)
                    if (item.Data.TryGetProperty("importIssue", out var issue) && issue.ValueKind == JsonValueKind.Object &&
                        issue.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String &&
                        issue.TryGetProperty("message", out var messageText) && messageText.ValueKind == JsonValueKind.String)
                        importIssue = new(title.GetString()!, messageText.GetString()!,
                            issue.TryGetProperty("token", out var token) && token.ValueKind == JsonValueKind.String ? token.GetString() : null);
                var failureKind = events.Count > 0 && events[^1].Data.TryGetProperty("aiFailureKind", out var failure)
                    && failure.ValueKind == JsonValueKind.String ? failure.GetString() : null;
                var command = requestArguments[0];
                var connection = command switch
                {
                    "check-api-key" => AiConnection.Developer,
                    "vertex-check" => OnlineRequirements.Connection("vertex", vertexAuth),
                    _ when Array.Exists(required, service => service == OnlineService.Gemini) => OnlineRequirements.Connection(aiProvider, vertexAuth),
                    _ => (AiConnection?)null
                };
                throw new ProcessingException(errDiagnostic, recovery, command, importIssue, failureKind, connection);
            }
            return events;
        }
        finally
        {
            try { if (temporaryConfig != null && File.Exists(temporaryConfig)) File.Delete(temporaryConfig); } catch { }
            try { if (cancellationFile != null) File.Delete(cancellationFile); }
            finally { gate.Release(); }
        }
    }

    private static async Task StopUnresponsiveProcessAsync(Process process)
    {
        await Task.Delay(3000);
        try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { }
    }

    public void Log(string detail)
    {
        var key = settings.Get("apiKey");
        if (!string.IsNullOrEmpty(key)) detail = detail.Replace(key, "[redacted]");
        var sarvamKey = settings.Get("sarvamApiKey");
        if (!string.IsNullOrEmpty(sarvamKey)) detail = detail.Replace(sarvamKey, "[redacted]");
        var elevenlabsKey = settings.Get("elevenlabsApiKey");
        if (!string.IsNullOrEmpty(elevenlabsKey)) detail = detail.Replace(elevenlabsKey,"[redacted]");
        Directory.CreateDirectory(SettingsStore.DirectoryPath);
        File.AppendAllText(Path.Combine(SettingsStore.DirectoryPath, "diagnostics.log"), $"{DateTimeOffset.Now:u} {detail}{Environment.NewLine}");
    }
}
