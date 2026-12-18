"""Compile the real portable Windows models and settings without loading WinUI.
No stored credentials, network responses or access to user's app storage.
"""
from pathlib import Path
import shutil

APP = Path(__file__).resolve().parents[1] / 'Vidi Studio Windows'


def stage(folder):
    folder = Path(folder)
    for group, names in {
        'Models': ('StudioProject', 'LanguageResult', 'AIModelDisplay', 'ProcessingHistory', 'AudioSources',
                   'NarrationTimeFormat', 'ProjectIntegrity'),
        'Services': ('SettingsStore', 'PromptDefaults', 'ProcessingException', 'OnlineRequirements',
                     'SarvamSpeech', 'DeveloperKeyVerification', 'ProviderRouting', 'ProjectFolderIdentity', 'ProjectListVisibility'),
    }.items():
        for name in names:
            shutil.copyfile(APP / group / (name + '.cs'), folder / (name + '.cs'))
    # ProviderRouting uses the import dialog's byte limit. Compile that exact
    # declaration so the portable reader follows the app without loading WinUI.
    dialog = (APP / "Views/NewProjectDialog.cs").read_text(encoding="utf-8-sig")
    limit, = (line.strip() for line in dialog.splitlines()
              if line.strip().startswith("internal const long MaximumLocalVideoBytes ="))
    (folder / "VideoImportLimit.cs").write_text(
        "namespace Vidi_Studio_Windows.Views;\n"
        "internal static class NewProjectDialog { " + limit + " }\n", encoding="utf-8")
    services = APP / 'Services'
    # Key verification uses the engine event type. Import its declaration
    # without linking the WinUI engine launcher or inventing a response.
    event = next(line for line in (services / 'EngineClient.cs').read_text().splitlines()
                 if line.startswith('public sealed record EngineEvent('))
    (folder / 'EngineEvent.cs').write_text('using System.Text.Json;\nnamespace Vidi_Studio_Windows.Services;\n' + event)
    youtube = (services / 'YouTubeService.cs').read_text()
    (folder / 'YouTubeVideo.cs').write_text(youtube[:youtube.index('public sealed class YouTubeService')])
    speech = (services / 'SpeechService.cs').read_text()
    message = speech[speech.index('    private const string GenericVoiceFailure'):speech.index('    public static Task SynthesizeAsync')]
    states = '\n'.join(line for line in (services / 'ConnectivityService.cs').read_text().splitlines()
                       if line.startswith(('public enum OnlineService', 'public enum ConnectionState')))
    (folder / 'Platform.cs').write_text('''using System;
using System.Collections.Generic;

namespace Windows.Storage {
    // WinRT local settings return null on a missing entry. A Dictionary
    // indexer would throw before a fresh installation could check a key.
    sealed class LocalValues : Dictionary<string, object?> {
        public new object? this[string key] {
            get => TryGetValue(key, out var value) ? value : null;
            set => base[key] = value;
        }
    }
    sealed class ApplicationData {
        public static ApplicationData Current { get; } = new();
        public ApplicationData LocalSettings => this;
        public LocalValues Values { get; } = new();
    }
}
namespace Vidi_Studio_Windows { static class App { public static void RefreshAIAvailability() {} } }
namespace Vidi_Studio_Windows.Services {
    ''' + states + '''
    static class SpeechService {
''' + message + '''
    }
    sealed class ConnectivityService {
        public static ConnectivityService Shared { get; } = new();
        public bool Available(OnlineService service) => throw new InvalidOperationException("Offline tests cannot make provider requests.");
    }
    sealed class EmptySlot {
        public string? Read() => null;
        public bool Write(string value) => throw new InvalidOperationException("Credentials must stay outside the test.");
        public bool ContainsValue() => false;
    }
    static class CredentialStore {
        public static bool HasGoogleSignIn => false;
        public static string? Read() => null;
        public static bool Write(string value) => throw new InvalidOperationException("Credentials must stay outside the test.");
        public static readonly EmptySlot Sarvam = new(), ElevenLabs = new(), OpenAI = new();
    }
}
''')
