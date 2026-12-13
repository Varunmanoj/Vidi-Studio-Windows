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
                     'SarvamSpeech', 'ProviderRouting', 'ProjectFolderIdentity', 'ProjectListVisibility'),
    }.items():
        for name in names:
            shutil.copyfile(APP / group / (name + '.cs'), folder / (name + '.cs'))
    services = APP / 'Services'
    youtube = (services / 'YouTubeService.cs').read_text()
    (folder / 'YouTubeVideo.cs').write_text(youtube[:youtube.index('public sealed class YouTubeService')])
    speech = (services / 'SpeechService.cs').read_text()
    message = speech[speech.index('    private const string GenericVoiceFailure'):speech.index('    public static Task SynthesizeAsync')]
    states = '\n'.join(line for line in (services / 'ConnectivityService.cs').read_text().splitlines()
                       if line.startswith(('public enum OnlineService', 'public enum ConnectionState')))
    (folder / 'Platform.cs').write_text('''using System;
using System.Collections.Generic;

namespace Windows.Storage {
    sealed class ApplicationData {
        public static ApplicationData Current { get; } = new();
        public ApplicationData LocalSettings => this;
        public Dictionary<string, object> Values { get; } = new();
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
