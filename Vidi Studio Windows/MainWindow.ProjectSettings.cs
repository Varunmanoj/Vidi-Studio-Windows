using Microsoft.UI.Xaml;
using System;
using System.Linq;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using System.Threading.Tasks;
using Vidi_Studio_Windows.Models;
using Vidi_Studio_Windows.Services;

namespace Vidi_Studio_Windows;

public sealed partial class MainWindow
{
    internal bool CanUseProjectLanguageSettings => !Model.Busy && !HasUnsavedLanguageSummary;
    internal bool CanDeleteProjectSettingsContent => CanUseProjectLanguageSettings && Model.Project is { IntegrityPlaceholder: false };
    internal void AddProjectLanguageSetting(StackPanel group, StudioProject project, Action changed)
    {
        const string title = "Project Language";
        var supported = OutputLanguage.GenerationOptions(ProviderRouting.UsesOpenAIForOutputLanguage(Model.Settings.Data, project))
            .Select(language => language.Id).ToHashSet();
        var choices = OutputLanguage.Options.Where(language => supported.Contains(language.Id) || language.Id == project.SelectedLanguage)
            .Select(language => new OutputLanguage(language.Id, project.ViewingLanguageTitle(language.Id))).ToArray();
        var picker = new ComboBox
        {
            ItemsSource = choices, SelectedItem = choices.FirstOrDefault(language => language.Id == project.SelectedLanguage),
            DisplayMemberPath = "Title", HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = CanUseProjectLanguageSettings
        };
        AutomationProperties.SetName(picker, title);
        AutomationProperties.SetAutomationId(picker, "settings-project-language");
        Views.SettingsDialog.AttachLanguageChoices(picker);
        Views.SettingsDialog.CompactRow(group, title, picker, true);
        picker.SelectionChanged += async (_, _) =>
        {
            if (!picker.IsEnabled || !CanUseProjectLanguageSettings || Model.Project is not { } current || current.Id != project.Id ||
                picker.SelectedItem is not OutputLanguage choice || choice.Id == current.SelectedLanguage) return;
            await RunLanguageActionAsync("select-language", new[] { "--language", choice.Id });
            changed();
        };
    }

    internal StackPanel ProjectLanguageSettingsPanel(bool editing, Action<bool> setEditing, Action changed)
    {
        var panel = BuildLanguageResultsPanel(Model.Project!, true, editing, setEditing, changed);
        foreach (var picker in panel.Children.OfType<ComboBox>().ToArray()) {
            var index = panel.Children.IndexOf(picker);
            var title = picker.Header as string ?? "Language";
            panel.Children.RemoveAt(index);
            picker.Header = null;
            var rows = new StackPanel();
            Views.SettingsDialog.CompactRow(rows, title, picker, true);
            panel.Children.Insert(index, rows);
        }
        return panel;
    }

    internal async Task RunProjectSettingsActionAsync(string command)
    {
        if (!ready || Root.XamlRoot == null) {
            var loaded = new TaskCompletionSource<bool>();
            RoutedEventHandler? ready = null;
            ready = (_, _) => { Root.Loaded -= ready; loaded.TrySetResult(true); };
            Root.Loaded += ready;
            try { await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
            finally { Root.Loaded -= ready; }
        }
        if (Model.Busy || Model.Project is not { } project) return;
        switch (command) {
            case "import-transcript": await ImportExistingAssetsAsync(ImportScope.Transcript); break;
            case "import-summary": await ImportExistingAssetsAsync(ImportScope.Summary); break;
            case "import-descriptions": await ImportExistingAssetsAsync(ImportScope.Descriptions); break;
            case "import-ad-audio": await ImportExistingAssetsAsync(ImportScope.ADAudio); break;
            case "import-assets": await ImportExistingAssetsAsync(); break;
            case "youtube-details": await ShowYouTubeDetailsAsync(); break;
            case "import-original-audio": await ImportExistingAssetsAsync(ImportScope.OriginalAudio); break;
            case "choose-playback-video":
            case "remove-playback-video": await RunDesktopCommandAsync(command); break;
            case "delete-content": if (CanDeleteProjectSettingsContent) await ShowLanguageDeletionAsync(); break;
            case "review-audio-timing": await ImportOriginalAudioAsync(null); break;
            case "export": await ShowAudioExportAsync(); break;
            case "rename-project": await RenameProjectAsync(project); break;
        }
    }
}
