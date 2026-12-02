using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Threading.Tasks;
using Vidi_Studio_Windows.Services;

namespace Vidi_Studio_Windows.Views;

public sealed partial class SettingsDialog
{
    private Action? updateGeminiFilesSettings;

    private string? GeminiFilesDraftKey()
    {
        var key = SettingsStore.GetString(draft["apiKey"]).Trim();
        return GeminiFilesReader.CanBrowse(SettingsStore.GetString(draft["aiProvider"]), key) ? key : null;
    }

    private void AddGeminiFilesSettings(StackPanel panel)
    {
        var group = new StackPanel { Visibility = Visibility.Collapsed };
        var card = AddGeminiGroup(group, "Gemini Files");
        var rows = new StackPanel();
        var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
        var browse = new Button();
        IconButtonContent.Set(browse, GeminiFilesReader.BrowseTitle, Symbol.Document);
        AutomationProperties.SetAutomationId(browse, "browse-gemini-files");
        Task OpenAsync() => GeminiFilesBrowser.ShowAsync(this, model.Engine, GeminiFilesDraftKey);
        browse.Click += async (_, _) => await OpenAsync();
        var menuItem = new MenuFlyoutItem { Text = GeminiFilesReader.BrowseTitle, Icon = new SymbolIcon(Symbol.Document) };
        menuItem.Click += async (_, _) => await OpenAsync();
        browse.ContextFlyout = new MenuFlyout { Items = { menuItem } };
        card.Children.Add(rows);
        card.Children.Add(feedback);
        card.Children.Add(browse);
        panel.Children.Add(group);

        Guid? displayedRevision = null;
        async Task UpdateAsync()
        {
            var key = GeminiFilesDraftKey();
            group.Visibility = key == null ? Visibility.Collapsed : Visibility.Visible;
            if (key == null) { displayedRevision = null; rows.Children.Clear(); return; }
            var revision = DeveloperKeyVerification.Revision;
            if (displayedRevision == revision) return;
            displayedRevision = revision;
            rows.Children.Clear();
            feedback.Text = "Checking Files quota…";
            try
            {
                var quota = await GeminiFilesReader.LoadAsync(model.Engine, key, lifetime.Token);
                if (closed || displayedRevision != revision || GeminiFilesDraftKey() != key ||
                    DeveloperKeyVerification.Revision != revision) return;
                feedback.Text = "";
                foreach (var (label, value) in quota.Rows)
                    AddGeminiRow(rows, label, new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap });
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (!closed && displayedRevision == revision && GeminiFilesDraftKey() == key &&
                    DeveloperKeyVerification.Revision == revision) feedback.Text = GeminiFilesReader.Message(error);
            }
        }
        void RefreshAfterDeletion()
        {
            displayedRevision = null;
            _ = UpdateAsync();
        }
        group.Loaded += (_, _) => App.GeminiFilesChanged += RefreshAfterDeletion;
        group.Unloaded += (_, _) => App.GeminiFilesChanged -= RefreshAfterDeletion;
        updateGeminiFilesSettings = () => { _ = UpdateAsync(); };
        updateGeminiFilesSettings();
    }
}
