using System;
using Vidi_Studio_Windows.Services;
using Vidi_Studio_Windows.Models;
namespace Vidi_Studio_Windows.Services {
    public enum ConnectionState { Checking, Available, Offline, Unreachable }
    public enum OnlineService { Gemini, YouTube, Voices, Sarvam, ElevenLabs }
    public sealed class SettingsStore { public string Mode = "windows-core"; public string Get(string key, string fallback) => Mode; }
}
namespace Vidi_Studio_Windows.Models {
    public sealed class AudioSourceSettings { public string Export = "youtube"; }
    public sealed class ImportedAudioDescription { public string Mode = "narration"; }
    public sealed class StudioProject { public bool IsYouTube; public string? LocalYouTubePlaybackPath { get; set; } public bool UsesStandaloneYouTubeAudio => IsYouTube && LocalYouTubePlaybackPath == null; public double Duration = 10; public AudioSourceSettings? AudioSources; public ImportedAudioDescription? ImportedAudioDescription; }
}
class Program {
 static void Main() {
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
    settings.Mode="gemini";Check("synthesize-tts",OnlineService.Gemini);
    settings.Mode="sarvam";Check("synthesize-tts",OnlineService.Sarvam);
    foreach(var provider in new[]{("gemini",OnlineService.Gemini),("sarvam",OnlineService.Sarvam),("elevenlabs",OnlineService.ElevenLabs)}) {
        var warning=new VoiceSelectionWarning();
        if(!warning.ShouldWarn(provider.Item2,ConnectionState.Offline)
            || warning.ShouldWarn(provider.Item2,ConnectionState.Offline)
            || warning.ShouldWarn(provider.Item2,ConnectionState.Checking)
            || warning.ShouldWarn(provider.Item2,ConnectionState.Unreachable)
            || warning.ShouldWarn(provider.Item2,ConnectionState.Available)
            || !warning.ShouldWarn(provider.Item2,ConnectionState.Offline)
            || warning.ShouldWarn(null,ConnectionState.Available)
            || !warning.ShouldWarn(provider.Item2,ConnectionState.Offline)) throw new Exception("Voice warning dismissal/recheck/recovery");
        settings.Mode=provider.Item1;
        foreach(var command in new[]{"synthesize-tts","synthesize-speech","synthesize-changed","preview-tts"}) Check(command,provider.Item2);
    }
    Check("preview-sarvam-sample",null);
    settings.Mode="piper";Check("synthesize-tts",null);
    project.IsYouTube=true;Check("prepare-video",OnlineService.YouTube);Check("export-youtube-original-audio",OnlineService.YouTube);
    project.AudioSources=new AudioSourceSettings { Export="imported" };Check("export-youtube-original-audio",null);
    Check("export-youtube-original-audio",OnlineService.YouTube,"--soundtrack-source","youtube");
    project.AudioSources=null;project.ImportedAudioDescription=new ImportedAudioDescription { Mode="fullMix" };
    Check("combine-imported-audio",null);Check("export-youtube-described-audio",null,"--ad-source","imported");
    Check("export-youtube-described-audio",OnlineService.YouTube,"--ad-source","generated");Check("export-audio",null);
    project.Duration=0;Check("inspect-original-audio",null);
    if (OnlineRequirements.Services("preview-tts",project,settings,null,"gemini").Length!=1) throw new Exception("Draft voice");
    Console.WriteLine("PASS: Windows online requirements and local source/provider overrides");
 }
}
