using System;
using Vidi_Studio_Windows.Services;
using Vidi_Studio_Windows.Models;
using System.Text.Json.Nodes;
using System.Linq;
class Program {
 static void Main() {
    // Imported settings may still claim a valid key. Neither service is
    // authorized until this installation can verify the current credential.
    var disconnected = new JsonObject { ["apiKeyValid"] = true, ["openAIKeyValid"] = true };
    foreach (var provider in new[] { "gemini-developer", "openai" }) {
        disconnected["localAIProvider"] = provider;
        if (ProviderRouting.CanSelect(disconnected, "", provider))
            throw new Exception("An empty credential enabled the default provider");
        foreach (var task in ProviderRouting.Tasks.Select(x => x.Id).Append("tts_audio")) {
            if (ProviderRouting.CanSelect(disconnected, "", "default", task)
                || ProviderRouting.CanSelect(disconnected, "", provider, task))
                throw new Exception("Missing credential enabled " + provider + " for " + task);
        }
    }
    if (!ProviderRouting.CanSelect(disconnected, "", "windows-core", "tts_audio")
        || !ProviderRouting.CanSelect(disconnected, "", "piper", "tts_audio"))
        throw new Exception("No API key is required for local narration");
    var localTools = new StudioProject { SourceType = "local" };
    var toolsSettings = new JsonObject();
    if (!ProviderRouting.ShowsGeminiVideoTools(toolsSettings, localTools))
        throw new Exception("A legacy project must inherit Gemini.");
    toolsSettings["localAIProvider"] = "openai";
    toolsSettings["localProviderOverrides"] = new JsonObject { ["screen_text"] = "gemini-developer" };
    if (ProviderRouting.ShowsGeminiVideoTools(toolsSettings, localTools))
        throw new Exception("The on-screen text override must not expose Gemini video preparation.");
    toolsSettings["localProviderOverrides"]!["summary"] = "gemini-developer";
    if (!ProviderRouting.ShowsGeminiVideoTools(toolsSettings, localTools))
        throw new Exception("A Gemini summary override still uses Gemini video preparation.");
    localTools.VideoAnalysisProvider = "openai";
    if (ProviderRouting.ShowsGeminiVideoTools(toolsSettings, localTools))
        throw new Exception("A pinned OpenAI project must hide Gemini preparation.");
    localTools.VideoAnalysisProvider = "gemini-developer";
    if (!ProviderRouting.ShowsGeminiVideoTools(toolsSettings, localTools))
        throw new Exception("A pinned Gemini project must expose Gemini preparation.");
    if (!ProviderRouting.UsesOpenAIForOutputLanguage(toolsSettings) ||
        ProviderRouting.UsesOpenAIForOutputLanguage(toolsSettings, localTools))
        throw new Exception("The OpenAI app default must narrow new local choices, while a pinned Gemini project uses the Gemini catalog.");
    toolsSettings["localAIProvider"] = "gemini-developer";
    toolsSettings["localProviderOverrides"]!["summary"] = "openai";
    if (!ProviderRouting.UsesOpenAIForOutputLanguage(toolsSettings))
        throw new Exception("A mixed video pipeline must use common languages.");
    localTools.SourceType = "youtube";
    if (ProviderRouting.UsesOpenAIForOutputLanguage(toolsSettings, localTools))
        throw new Exception("YouTube language options must follow Gemini.");
    if (ProviderRouting.ShowsGeminiVideoTools(toolsSettings, localTools))
        throw new Exception("YouTube does not use local preparation.");
    var configured = new[] { AiConnection.Developer, AiConnection.GoogleSignIn, AiConnection.Express };
    bool Ready(AiConnection candidate, AiConnection active) => OnlineRequirements.Usable(candidate, active, true, false);
    if (Array.Exists(configured, c => Ready(c, AiConnection.GoogleSignIn))) throw new Exception("Disabled Vertex must block all fallback credentials");
    if (Ready(AiConnection.GoogleSignIn, AiConnection.Developer) || Ready(AiConnection.Express, AiConnection.Developer))
        throw new Exception("Switching to Developer without a usable key must keep AI disabled");
    if (!Ready(AiConnection.Developer, AiConnection.Developer) || OnlineRequirements.Supports(AiConnection.Developer, true, false))
        throw new Exception("Developer key restores supported sources only");
    if (!OnlineRequirements.Usable(AiConnection.GoogleSignIn, AiConnection.GoogleSignIn, false, false))
        throw new Exception("Re-enabled Vertex must restore AI");
    foreach (var local in new[] { "play", "prepare-video", "copy-results", "save-summary", "export-audio", "synthesize-tts" })
        if (OnlineRequirements.RequiresAIConnection(local, false)) throw new Exception("Local action gated: " + local);

    if (!OnlineRequirements.AcceptsHost("m.youtube.com",OnlineService.YouTube) || !OnlineRequirements.AcceptsHost("www.youtube.com",OnlineService.YouTube)
        || OnlineRequirements.AcceptsHost("youtube.com.portal.example",OnlineService.YouTube) || OnlineRequirements.AcceptsHost("login.example",OnlineService.YouTube)) throw new Exception("Service redirects");
    var settings = new SettingsStore();var project = new StudioProject();
    void Check(string command, OnlineService? service, params string[] args) {
        var actual = OnlineRequirements.Services(command, project, settings, args);
        if (actual.Length != (service == null ? 0 : 1) || (service != null && actual[0] != service)) throw new Exception(command);
    }
    foreach (var command in new[] {"import-video", "prepare-video", "save-summary", "export-audio", "export-subtitles", "doctor", "synthesize-tts"}) Check(command,null);
    Check("translate-results",OnlineService.Gemini);Check("copy-results",null);
    foreach (var command in OnlineRequirements.GeminiCommands) Check(command,OnlineService.Gemini);
    settings.Data["ttsMode"]="gemini";Check("synthesize-tts",OnlineService.Gemini);
    settings.Data["ttsMode"]="sarvam";Check("synthesize-tts",OnlineService.Sarvam);
    foreach(var provider in new[]{("gemini",OnlineService.Gemini),("sarvam",OnlineService.Sarvam),("elevenlabs",OnlineService.ElevenLabs),("openai",OnlineService.OpenAI)}) {
        if (OnlineRequirements.NarrationService(provider.Item1) != provider.Item2)
            throw new Exception("Narration connectivity mapped to the wrong provider.");
        foreach (var state in new[] { ConnectionState.Checking, ConnectionState.Offline, ConnectionState.Unreachable,
                     ConnectionState.Available, ConnectionState.Offline, ConnectionState.Available })
        {
            if (OnlineRequirements.NarrationAvailable(provider.Item1, s => s == provider.Item2 && state == ConnectionState.Available) !=
                (state == ConnectionState.Available) || OnlineRequirements.NarrationAvailable(provider.Item1, s => s != provider.Item2))
                throw new Exception("Incorrect online narration availability.");
            foreach (var local in new[] { "windows-core", "sapi5", "piper" })
                if (!OnlineRequirements.NarrationAvailable(local, _ => false))
                    throw new Exception("Local narration must work offline.");
        }
        var warning=new VoiceSelectionWarning();
        warning.NoteConnection(provider.Item2, ConnectionState.Offline);
        if (!warning.ShouldWarn(provider.Item2, ConnectionState.Offline))
            throw new Exception("Passive startup must leave the explicit warning available.");
        warning.NoteConnection(provider.Item2, ConnectionState.Unreachable);
        if (warning.ShouldWarn(provider.Item2, ConnectionState.Unreachable))
            throw new Exception("Passive rechecks must preserve dismissal.");
        warning.NoteConnection(provider.Item2, ConnectionState.Available);
        if(!warning.ShouldWarn(provider.Item2,ConnectionState.Offline)
            || warning.ShouldWarn(provider.Item2,ConnectionState.Offline)
            || warning.ShouldWarn(provider.Item2,ConnectionState.Checking)
            || warning.ShouldWarn(provider.Item2,ConnectionState.Unreachable)
            || warning.ShouldWarn(provider.Item2,ConnectionState.Available)
            || !warning.ShouldWarn(provider.Item2,ConnectionState.Offline)
            || warning.ShouldWarn(null,ConnectionState.Available)
            || !warning.ShouldWarn(provider.Item2,ConnectionState.Offline)) throw new Exception("Voice warning dismissal/recheck/recovery");
        settings.Data["ttsMode"]=provider.Item1;
        foreach(var command in new[]{"synthesize-tts","synthesize-speech","synthesize-changed","preview-tts"}) Check(command,provider.Item2);
    }
    Check("preview-sarvam-sample",null);
    settings.Data["ttsMode"]="piper";Check("synthesize-tts",null);
    foreach (var route in new[] {
        ("transcribe","transcript"), ("reanalyze-transcript-segment","transcript"),
        ("generate-summary","summary"), ("generate-ad-cues","audio_descriptions"),
        ("reanalyze-segment","audio_descriptions"), ("capture-frame","screen_text"),
        ("rewrite-cue","text_rewrite"), ("translate-results","text_rewrite"), ("align-imported-text","text_rewrite")
    }) {
        foreach (var id in new[] { "gemini-developer", "openai" }) {
            var selected = id == "openai" ? OnlineService.OpenAI : OnlineService.Gemini;
            var other = id == "openai" ? "gemini-developer" : "openai";
            settings.Data["localAIProvider"] = id;
            settings.Data["localProviderOverrides"] = new JsonObject();
            Check(route.Item1, selected);
            settings.Data["localProviderOverrides"] = new JsonObject { [route.Item2] = other };
            Check(route.Item1, selected == OnlineService.OpenAI ? OnlineService.Gemini : OnlineService.OpenAI);
            var previous = project.SourceType;
            project.SourceType = "youtube";
            Check(route.Item1, OnlineService.Gemini);
            project.SourceType = previous;
        }
    }
    settings.Data["localAIProvider"] = "openai";
    settings.Data["localProviderOverrides"] = new JsonObject { ["transcript"] = "gemini-developer" };
    Check("check-openai-key", OnlineService.OpenAI);
    Check("transcribe", OnlineService.Gemini);
    Check("reanalyze-segment", OnlineService.OpenAI);
    if (!OnlineRequirements.Services("analyze", project, settings).SequenceEqual(new[]{OnlineService.Gemini, OnlineService.OpenAI}))
        throw new Exception("Combined work needs both providers");
    Check("analyze", OnlineService.OpenAI, "--start-stage", "generate-summary");
    settings.Data["localProviderOverrides"] = new JsonObject();
    Check("analyze", OnlineService.OpenAI);
    settings.Data["youtubeNarration"] = new JsonObject { ["ttsMode"] = "openai" };
    Check("synthesize-tts",null);
    project.SourceType="youtube";
    foreach (var command in new[]{"transcribe","reanalyze-transcript-segment","generate-summary","generate-ad-cues",
        "reanalyze-segment","analyze","rewrite-cue","capture-frame","translate-results","align-imported-text"})
        Check(command, OnlineService.Gemini);
    Check("synthesize-tts",OnlineService.OpenAI);
    Check("prepare-video",OnlineService.YouTube);Check("export-original-audio",null);Check("combine-imported-audio",null);Check("export-audio",null);
    project.Duration=0;Check("inspect-original-audio",null);
    if (OnlineRequirements.Services("preview-tts",project,settings,null,"gemini").Length!=1) throw new Exception("Draft voice");
    Console.WriteLine("PASS: Windows online requirements and local source/provider overrides");
 }
}
