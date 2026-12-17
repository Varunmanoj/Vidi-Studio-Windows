using System;
using System.IO;
using System.Text.Json.Nodes;

namespace Vidi_Studio_Windows.Services;

public sealed class SettingsStore
{
    public static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VidiStudio");
    public static string ConfigPath => Environment.GetEnvironmentVariable("VIDISTUDIO_CONFIG") ?? Path.Combine(DirectoryPath, "config.json");
    public JsonObject Data { get; private set; }
    internal Func<string?> ReadDeveloperKey { get; set; } = () => CredentialStore.Read();
    internal Func<bool> ReadGoogleSignIn { get; set; } = () => CredentialStore.HasGoogleSignIn;

    public SettingsStore()
    {
        var defaultsPath = Path.Combine(AppContext.BaseDirectory, "engine", "ai-defaults.json");
        Data = File.Exists(defaultsPath) ? JsonNode.Parse(File.ReadAllText(defaultsPath))!.AsObject() : new();
        if (File.Exists(ConfigPath))
        {
            var saved = JsonNode.Parse(File.ReadAllText(ConfigPath))!.AsObject();
            PromptDefaults.Upgrade(saved, Data);
            foreach (var key in new[] { "providerCatalog", "vertexModelPolicy", "openAIKey", "openAIApiKey" }) saved.Remove(key);
            Merge(Data, saved);
            ApplyOpenAIPreset(Data, Get("openAIProfile"));
        }
        if (Get("videoProcessing") == "standard") Set("videoProcessing", "static");
        if (Get("aiProvider") is "" or "vidi" or "vertex") Set("aiProvider", "developer");
        if (Get("ttsMode") is "" or "vidi" or "system") Set("ttsMode", "windows-core");
        if (Data["libraryPath"] == null) Set("libraryPath", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "VidiStudio Projects"));
        InitializeNarration();
        if (ClearOrphanedBucket() | NormalizeNarrationPlayback() | NormalizeSpeechEngine() | NormalizeSummaryVoice()) Save();
        Data["vertexConnected"] = false;
        if (Get("aiProvider") == "vertex") Data["aiProvider"] = "developer";
        if (MigrateApiKeyToCredentialStore() | NormalizeDeveloperMode()) Save();
    }
    /// <summary>
    /// One-time migration: move any plaintext key left in config.json into Windows Credential
    /// Manager and drop it from the file. Returns true when the file data changed.
    /// </summary>
    private bool MigrateApiKeyToCredentialStore()
    {
        if (Data["apiKey"] == null) return false;
        var legacy = GetString(Data["apiKey"]);
        // Keep the plaintext value in place rather than lose the key if the store is unavailable.
        if (!string.IsNullOrWhiteSpace(legacy) && !CredentialStore.Write(legacy)) return false;
        Data.Remove("elevenlabsApiKey");
        Data.Remove("sarvamApiKey");
        Data.Remove("apiKey");
        return true;
    }
    internal static void ApplyOpenAIPreset(JsonObject settings, string profile)
    {
        if (settings["providerCatalog"]?["presets"]?[profile] is not JsonObject preset) return;
        settings["openAIModels"] = preset["models"]!.DeepClone();
        settings["openAIReasoning"] = GetString(preset["reasoning"]);
        settings["openAIDetail"] = GetString(preset["detail"]);
    }

    private static void Merge(JsonObject target, JsonObject source)
    {
        foreach (var item in source)
            if (item.Value is JsonObject child && target[item.Key] is JsonObject existing) Merge(existing, child);
            else target[item.Key] = item.Value?.DeepClone();
    }
    private bool ClearOrphanedBucket()
    {
        if (!string.IsNullOrWhiteSpace(Get("vertexProject")) || Get("vertexBucket").Length == 0) return false;
        Data["vertexBucket"] = "";
        return true;
    }
    public bool HasDeveloperKey => !string.IsNullOrWhiteSpace(Get("apiKey"));
    public bool HasPersonalGeminiKey => HasDeveloperKey;
    public bool DeveloperKeyInvalid => HasDeveloperKey && (Get("apiKeyValid", "") == "false" || Get("apiPlan", "") == "invalid");
    public string ApiPlan => Get("apiPlan", "auto");
    public void Reload()
    {
        var defaultsPath = Path.Combine(AppContext.BaseDirectory, "engine", "ai-defaults.json");
        Data = File.Exists(defaultsPath) ? JsonNode.Parse(File.ReadAllText(defaultsPath))!.AsObject() : new();
        if (File.Exists(ConfigPath))
        {
            var saved = JsonNode.Parse(File.ReadAllText(ConfigPath))!.AsObject();
            PromptDefaults.Upgrade(saved, Data);
            foreach (var key in new[] { "providerCatalog", "vertexModelPolicy", "openAIKey", "openAIApiKey" }) saved.Remove(key);
            Merge(Data, saved);
            ApplyOpenAIPreset(Data, Get("openAIProfile"));
        }
        if (Get("aiProvider") is "" or "vidi" or "vertex") Set("aiProvider", "developer");
        if (Get("ttsMode") is "" or "vidi" or "system") Set("ttsMode", "windows-core");
        if (Data["libraryPath"] == null) Set("libraryPath", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "VidiStudio Projects"));
        InitializeNarration();
        if (ClearOrphanedBucket() | NormalizeNarrationPlayback() | NormalizeSpeechEngine() | NormalizeSummaryVoice()) Save();
        Data["vertexConnected"] = false;
        if (Get("aiProvider") == "vertex") Data["aiProvider"] = "developer";
        if (MigrateApiKeyToCredentialStore() | NormalizeDeveloperMode()) Save();
    }
    public static string GetString(JsonNode? node, string fallback = "")
    {
        if (node == null) return fallback;
        if (node is JsonValue val)
        {
            if (val.TryGetValue<string>(out var str)) return str;
            if (val.TryGetValue<bool>(out var b)) return b ? "true" : "false";
            if (val.TryGetValue<double>(out var d)) return d.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (val.TryGetValue<long>(out var l)) return l.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (val.TryGetValue<int>(out var i)) return i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return val.ToString();
        }
        return node.ToJsonString();
    }
    public static double GetDouble(JsonNode? node, double fallback = 1)
    {
        if (node == null) return fallback;
        if (node is JsonValue val)
        {
            if (val.TryGetValue<double>(out var d)) return d;
            if (val.TryGetValue<long>(out var l)) return l;
            if (val.TryGetValue<int>(out var i)) return i;
            if (val.TryGetValue<string>(out var str) && double.TryParse(str, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed)) return parsed;
        }
        return fallback;
    }
    public static bool GetBool(JsonNode? node, bool fallback = false)
    {
        if (node == null) return fallback;
        if (node is JsonValue val)
        {
            if (val.TryGetValue<bool>(out var b)) return b;
            if (val.TryGetValue<string>(out var str))
            {
                if (bool.TryParse(str, out var parsed)) return parsed;
                if (string.Equals(str, "true", StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals(str, "false", StringComparison.OrdinalIgnoreCase)) return false;
            }
            if (val.TryGetValue<long>(out var l)) return l != 0;
            if (val.TryGetValue<int>(out var i)) return i != 0;
        }
        return fallback;
    }
    /// <summary>
    /// The Gemini API key is owned by Windows Credential Manager, never config.json, so reads
    /// and writes for "apiKey" are routed to the OS credential store.
    /// </summary>
    public string Get(string key, string fallback = "") => key switch
    {
        "apiKey" => ReadDeveloperKey() ?? fallback,
        "sarvamApiKey" => CredentialStore.Sarvam.Read() ?? fallback,
        "elevenlabsApiKey" => CredentialStore.ElevenLabs.Read() ?? fallback,
        _ => GetString(Data[key], fallback)
    };
    public bool GetBool(string key, bool fallback = false) =>
        GetBool(Data[key], fallback) && (key != "developerMode" || HasPersonalGeminiKey || OpenAIKeyVerification.Ready(Data));

    private bool NormalizeDeveloperMode()
    {
        if (!GetBool(Data["developerMode"]) || HasPersonalGeminiKey || OpenAIKeyVerification.Ready(Data)) return false;
        Data["developerMode"] = false;
        return true;
    }
    public void Set(string key, string value)
    {
        if (key == "elevenlabsApiKey") { if (!CredentialStore.ElevenLabs.Write(value)) throw new IOException("Credential storage failed."); Data.Remove(key); Data["elevenlabsKeyStatus"]="unverified"; return; }
        if (key == "sarvamApiKey") { if (!CredentialStore.Sarvam.Write(value)) throw new IOException("Credential storage failed."); Data.Remove(key); Data["sarvamKeyStatus"] = "unverified"; return; }
        if (key == "apiKey")
        {
            CredentialStore.Write(value);
            Data.Remove("elevenlabsApiKey");
        Data.Remove("sarvamApiKey");
        Data.Remove("apiKey");
            return;
        }
        Data[key] = value;
        if (key is "ttsMode" or "narrationPlayback") NormalizeNarrationPlayback();
    }
    public void Set(string key, bool value) => Data[key] = value;
    public void Set(string key, double value) => Data[key] = value;
    /// <summary>
    /// Moves legacy engine choices to a supported local engine. Natural voices used to be a
    /// separate "windows-natural" engine but are SAPI 5 voices, and Azure Voices was removed.
    /// </summary>
    private bool NormalizeSpeechEngine()
    {
        var changed = false;
        if (Get("ttsMode") == "windows-natural")
        {
            Data["ttsMode"] = "sapi5";
            var natural = Get("windowsNaturalVoice", Get("systemVoice"));
            // Unbridged Narrator packages were listed as "natural-package:" and can never speak.
            if (natural.StartsWith("natural-package:", StringComparison.Ordinal)) natural = "";
            Data["sapi5Voice"] = natural; Data["systemVoice"] = natural;
            Data.Remove("windowsNaturalVoice");
            changed = true;
        }
        if (Get("ttsMode") == "azure")
        {
            Data["ttsMode"] = "windows-core";
            Data.Remove("azureVoice");
            Data.Remove("azureSpeechRegion");
            Data.Remove("azureSpeechKey");
            changed = true;
        }
        return changed;
    }
    /// <summary>The summary now always uses the narration voice; drop the removed Azure option.</summary>
    private bool NormalizeSummaryVoice()
    {
        if (Get("summaryReadbackVoice", "narration") != "azure") return false;
        Data["summaryReadbackVoice"] = "narration";
        return true;
    }
    private bool NormalizeNarrationPlayback() => NormalizeNarrationPlayback(Data);
    internal static readonly string[] SpeechFields = [
        "ttsMode", "narrationPlayback", "systemVoice", "sapi5Voice", "windowsCoreVoice", "piperVoice",
        "sapiHostPath", "systemSpeechRate", "systemSpeechPitch", "systemSpeechVolume",
        "geminiVoice", "geminiVoiceName", "openAISpeechModel", "openAIVoice", "summarySpeech",
        "openAISpeechRate", "openAISpeechPitch", "openAISpeechVolume",
        "sarvamSpeech", "elevenlabsSpeech"
    ];
    internal bool YouTubeProject { get; set; }
    internal JsonObject Speech => YouTubeProject && Data["youtubeNarration"] is JsonObject profile ? profile : Data;
    internal string SpeechValue(string key, string fallback = "") => GetString(Speech[key], fallback);
    internal double SpeechNumber(string key, double fallback = 1) => GetDouble(Speech[key], fallback);
    internal static JsonObject CopySpeech(JsonObject data)
    {
        var result = new JsonObject();
        foreach (var field in SpeechFields)
            if (data.ContainsKey(field)) result[field] = data[field]?.DeepClone();
        return result;
    }
    private void InitializeNarration()
    {
        if (Data["youtubeNarration"] is not JsonObject)
        {
            var copy = CopySpeech(Data);
            if (GetString(copy["ttsMode"]) == "openai") copy["ttsMode"] = "windows-core";
            Data["youtubeNarration"] = copy;
        }
        NormalizeNarrationPlayback(Data["youtubeNarration"]!.AsObject());
    }

    public static bool NormalizeNarrationPlayback(JsonObject data)
    {
        var playback = GetString(data["narrationPlayback"], "generated");
        if (GetString(data["ttsMode"]) is "gemini" or "sarvam" or "elevenlabs" or "openai")
        {
            if (playback == "generated") return false;
            data["narrationPlayback"] = "generated";
            return true;
        }
        if (playback != "device") return false;
        data["narrationPlayback"] = "ondevice";
        return true;
    }
    public double Number(string key, double fallback = 1) => GetDouble(Data[key], fallback);
    public void Save()
    {
        NormalizeDeveloperMode();
        NormalizeNarrationPlayback();
        // The Gemini key lives only in Windows Credential Manager; never persist it here.
        Data.Remove("elevenlabsApiKey");
        Data.Remove("sarvamApiKey");
        Data.Remove("apiKey");
        Data.Remove("azureSpeechKey");
        Data.Remove("openAIKey");
        Data.Remove("openAIApiKey");
        if (Data["youtubeNarration"] is JsonObject speech)
        {
            Data["youtubeNarration"] = CopySpeech(speech);
            NormalizeNarrationPlayback(Data["youtubeNarration"]!.AsObject());
        }
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        var temporary = ConfigPath + "." + Guid.NewGuid() + ".tmp";
        try { File.WriteAllText(temporary, Data.ToJsonString(Models.Json.Options)); File.Move(temporary, ConfigPath, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
