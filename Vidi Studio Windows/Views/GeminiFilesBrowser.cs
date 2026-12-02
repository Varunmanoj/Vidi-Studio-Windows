using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Vidi_Studio_Windows.Services;

namespace Vidi_Studio_Windows.Views;

internal sealed record GeminiFileRecord(string Id, string Title, string Mime, string State, string Source,
    long? SizeBytes, string? CreatedAt, string? ExpiresAt)
{
    public string Status => State switch { "ACTIVE" => "Ready", "PROCESSING" => "Processing", "FAILED" => "Failed", _ => "Unknown" };
    public string Origin => Source switch { "UPLOADED" => "Uploaded", "REGISTERED" => "Registered", "GENERATED" => "Generated", _ => "Unknown" };
    public string Size => GeminiFileQuota.Size(SizeBytes);
    public string Expiry => GeminiFileQuota.Date(ExpiresAt, "No expiry reported");
    public string Label => $"{Title}, {Size}, {Status}, expiry {Expiry}";
    public string Summary => $"{Size} · {Status} · Expires {Expiry}";
    public string Glyph => Mime.StartsWith("video/", StringComparison.Ordinal) ? "\uE714" : "\uE8A5";
}

internal sealed record GeminiFileQuota(GeminiFileRecord[] Files, long PerFileBytes, long ProjectBytes,
    long? UsedBytes, long? AvailableBytes, int RetentionHours, string? NextExpiry, string CheckedAt)
{
    internal static string Size(long? bytes) => bytes switch
    {
        null => "Unavailable", 0 => "0 bytes",
        >= (1L << 30) => $"{bytes.Value / (double)(1L << 30):0.##} GiB",
        >= 1_000_000 => $"{bytes.Value / 1_000_000d:0.##} MB",
        >= 1_000 => $"{bytes.Value / 1_000d:0.##} KB",
        _ => $"{bytes.Value:N0} bytes"
    };

    internal static string Date(string? value, string fallback = "Unavailable") =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) : fallback;

    internal (string Label, string Value)[] Rows => new[]
    {
        ("Local video limit", $"{PerFileBytes / 1_000_000_000d:0.##} GB"),
        ("Standard project quota", Size(ProjectBytes)),
        ("Stored uploads", Size(UsedBytes)),
        ("Estimated space remaining", Size(AvailableBytes)),
        ("File records", Files.Length.ToString("N0")),
        ("Uploaded file retention", $"{RetentionHours} hours"),
        ("Next reported expiry", Date(NextExpiry, "None reported")),
        ("Last checked", Date(CheckedAt))
    };
}

internal static class GeminiFilesReader
{
    internal const string BrowseTitle = "Browse Gemini Files…";

    internal static bool CanBrowse(string provider, string key) =>
        provider == "developer" && DeveloperKeyVerification.Accepts(key);

    internal static async Task<GeminiFileQuota> LoadAsync(EngineClient engine, string key, CancellationToken token)
    {
        var events = await engine.RunAsync(new[] { "gemini-files" }, cancellation: token, apiKey: key);
        foreach (var item in events)
        {
            if (item.Data.TryGetProperty("geminiFilesError", out var failed) && failed.ValueKind == JsonValueKind.True)
                throw new InvalidOperationException(item.Message);
            if (item.Data.TryGetProperty("geminiFiles", out var data) && data.Deserialize<GeminiFileQuota>(Models.Json.Options) is { } quota)
                return quota;
        }
        throw new InvalidOperationException("Could not load Gemini Files. Try again.");
    }

    internal static async Task DeleteAsync(EngineClient engine, string key, string id, CancellationToken token)
    {
        var events = await engine.RunAsync(new[] { "gemini-files-delete", "--name", id }, cancellation: token, apiKey: key);
        foreach (var item in events)
        {
            if (item.Data.TryGetProperty("geminiFilesError", out var failed) && failed.ValueKind == JsonValueKind.True)
                throw new InvalidOperationException(item.Message);
            if (item.Data.TryGetProperty("geminiFileDeleted", out var removed) && removed.ValueKind == JsonValueKind.True)
                return;
        }
        throw new InvalidOperationException("Could not delete the Gemini file. Try again.");
    }

    internal static string Message(Exception error) => error is InvalidOperationException
        ? error.Message : "Could not load Gemini Files. Try again.";
}

internal sealed class GeminiFilesBrowser : ContentDialog
{
    private readonly EngineClient engine;
    private readonly string key;
    private readonly Func<string?> activeKey;
    private readonly CancellationTokenSource lifetime = new();
    private readonly ListView files = new() { MaxHeight = 380, MinHeight = 150 };
    private readonly TextBox search = new() { PlaceholderText = "Search files", MinWidth = 125 };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock detail = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly Button refresh = new();
    private readonly SymbolIcon refreshIcon = new(Symbol.Refresh);
    private readonly ProgressRing refreshRing = new() { Width = 16, Height = 16, Visibility = Visibility.Collapsed };
    private readonly Button delete = new() { Visibility = Visibility.Collapsed };
    private readonly Button doneButton = new() { Content = "Done" };
    private readonly TextBlock emptyText = new() { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = 16 };
    private readonly StackPanel empty = new() {
        Spacing = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed
    };
    internal Window? CompanionWindow { private get; set; }
    private readonly ToggleButton listView = new();
    private readonly ToggleButton tableView = new();
    private readonly DropDownButton actions = new() { Content = "Actions" };
    private readonly MenuFlyoutItem deleteItem = new() { Text = "Delete", Icon = new SymbolIcon(Symbol.Delete) };
    private readonly MenuFlyoutItem refreshItem = new() { Text = "Refresh", Icon = new SymbolIcon(Symbol.Refresh) };
    private readonly ToggleMenuFlyoutItem listItem = new() { Text = "List View", Icon = new SymbolIcon(Symbol.List) };
    private readonly ToggleMenuFlyoutItem tableItem = new() { Text = "Table View", Icon = new SymbolIcon(Symbol.ViewAll) };
    private readonly Grid columnHeadings = new() { ColumnSpacing = 8 };
    private readonly DataTemplate rowTemplate;
    private readonly DataTemplate tableTemplate;
    private GeminiFileQuota? quota;
    private bool loading;
    private bool table;
    private bool revoked;
    private bool confirming;
    private bool deleting;

    private bool CanDelete(GeminiFileRecord? file) => file != null && !loading && !deleting && !confirming && !revoked &&
        activeKey() == key && quota?.Files.Any(entry => entry.Id == file.Id) == true;

    internal GeminiFilesBrowser(EngineClient engine, string key, Func<string?> activeKey)
    {
        this.engine = engine;
        this.key = key;
        this.activeKey = activeKey;
        Title = "Gemini Files";
        MaxWidth = 900;
        Resources["ContentDialogMinWidth"] = 820d;
        var escape = new KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape };
        escape.Invoked += (_, args) => { args.Handled = true; Hide(); };
        KeyboardAccelerators.Add(escape);
        AutomationProperties.SetName(search, "Search files");
        AutomationProperties.SetAutomationId(search, "gemini-files-search");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(files, "gemini-files-results");
        AutomationProperties.SetName(refresh, "Refresh");
        AutomationProperties.SetAccessibilityView(refreshIcon, AccessibilityView.Raw);
        AutomationProperties.SetAccessibilityView(refreshRing, AccessibilityView.Raw);
        AutomationProperties.SetAutomationId(refreshRing, "gemini-files-refresh-progress");
        var refreshGlyph = new Grid { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
        refreshGlyph.Children.Add(refreshIcon);
        refreshGlyph.Children.Add(refreshRing);
        refresh.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = {
            refreshGlyph, new TextBlock { Text = "Refresh", VerticalAlignment = VerticalAlignment.Center }
        } };
        IconButtonContent.Set(delete, "Delete", Symbol.Delete);
        IconButtonContent.SetDestructive(delete, true);
        AutomationProperties.SetAutomationId(delete, "gemini-files-delete");
        var actionLabel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var actionIcon = new FontIcon { Glyph = "\uE712", FontSize = 16 };
        AutomationProperties.SetAccessibilityView(actionIcon, AccessibilityView.Raw);
        actionLabel.Children.Add(actionIcon);
        actionLabel.Children.Add(new TextBlock { Text = "Actions" });
        actions.Content = actionLabel;
        AutomationProperties.SetName(actions, "Actions");
        listView.Content = "List View";
        tableView.Content = "Table View";
        listView.Click += (_, _) => SetLayout(false);
        tableView.Click += (_, _) => SetLayout(true);
        refresh.Click += async (_, _) => await ReloadAsync();
        refreshItem.Click += async (_, _) => await ReloadAsync();
        delete.Click += async (_, _) => await ConfirmDeleteAsync(files.SelectedItem as GeminiFileRecord);
        deleteItem.Click += async (_, _) => await ConfirmDeleteAsync(files.SelectedItem as GeminiFileRecord);
        doneButton.Click += (_, _) => Hide();
        listItem.Click += (_, _) => SetLayout(false);
        tableItem.Click += (_, _) => SetLayout(true);
        search.TextChanged += (_, _) => Filter();
        files.SelectionChanged += (_, _) => UpdateDetail();
        files.ContainerContentChanging += (_, args) =>
        {
            if (args.ItemContainer is not ListViewItem container || container.ContextFlyout != null) return;
            var item = new MenuFlyoutItem { Text = "Delete", Icon = new SymbolIcon(Symbol.Delete) };
            item.Click += async (_, _) => await ConfirmDeleteAsync(files.ItemFromContainer(container) as GeminiFileRecord);
            var menu = new MenuFlyout { Items = { item } };
            menu.Opening += (_, _) => item.IsEnabled = CanDelete(files.ItemFromContainer(container) as GeminiFileRecord);
            container.ContextFlyout = menu;
        };

        var searchItem = new MenuFlyoutItem { Text = "Search files", Icon = new SymbolIcon(Symbol.Find) };
        searchItem.Click += (_, _) => search.Focus(FocusState.Keyboard);
        var done = new MenuFlyoutItem { Text = "Done", Icon = new SymbolIcon(Symbol.Cancel) };
        done.Click += (_, _) => Hide();
        actions.Flyout = new MenuFlyout { Items = { searchItem, refreshItem, deleteItem, new MenuFlyoutSeparator(),
            listItem, tableItem, new MenuFlyoutSeparator(), done } };
        var find = new KeyboardAccelerator { Key = Windows.System.VirtualKey.F, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        find.Invoked += (_, args) => { if (!revoked) { search.Focus(FocusState.Keyboard); args.Handled = true; } };
        KeyboardAccelerators.Add(find);
        var reload = new KeyboardAccelerator { Key = Windows.System.VirtualKey.R, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        reload.Invoked += async (_, args) => { args.Handled = true; await ReloadAsync(); };
        KeyboardAccelerators.Add(reload);

        var top = new Grid { ColumnSpacing = 8 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(refresh, 1);
        Grid.SetColumn(doneButton, 2);
        top.Children.Add(search);
        top.Children.Add(refresh);
        top.Children.Add(doneButton);
        var layout = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = {
            new TextBlock { Text = "Files layout", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,6,0) },
            listView, tableView
        } };
        var controls = new Grid { ColumnSpacing = 8 };
        controls.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        controls.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(actions, 1);
        controls.Children.Add(layout);
        controls.Children.Add(actions);
        controls.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        controls.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        controls.SizeChanged += (_, _) =>
        {
            var narrow = controls.ActualWidth < 360;
            Grid.SetColumn(actions, narrow ? 0 : 1);
            Grid.SetRow(actions, narrow ? 1 : 0);
            actions.HorizontalAlignment = HorizontalAlignment.Right;
            controls.RowSpacing = narrow ? 8 : 0;
        };
        var headers = new[] { "File", "Size", "Status", "Expires" };
        var widths = new[] { 2.4, 1, 1, 1.5 };
        for (var i = 0; i < headers.Length; i++)
        {
            columnHeadings.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(widths[i], GridUnitType.Star) });
            var heading = ScreenReaderHeading.Mark(new TextBlock { Text = headers[i], TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(heading, i);
            columnHeadings.Children.Add(heading);
        }
        const string xaml = "<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">";
        rowTemplate = (DataTemplate)XamlReader.Load(xaml +
            "<StackPanel Orientation=\"Horizontal\" Spacing=\"8\" Padding=\"0,4\" AutomationProperties.Name=\"{Binding Label}\">" +
            "<FontIcon Glyph=\"{Binding Glyph}\" AutomationProperties.AccessibilityView=\"Raw\"/>" +
            "<StackPanel><TextBlock Text=\"{Binding Title}\" TextWrapping=\"Wrap\"/>" +
            "<TextBlock Text=\"{Binding Summary}\" TextWrapping=\"Wrap\" Opacity=\"0.75\"/></StackPanel></StackPanel></DataTemplate>");
        tableTemplate = (DataTemplate)XamlReader.Load(xaml +
            "<Grid ColumnSpacing=\"8\" MinHeight=\"36\" AutomationProperties.Name=\"{Binding Label}\">" +
            "<Grid.ColumnDefinitions><ColumnDefinition Width=\"2.4*\"/><ColumnDefinition Width=\"*\"/>" +
            "<ColumnDefinition Width=\"*\"/><ColumnDefinition Width=\"1.5*\"/></Grid.ColumnDefinitions>" +
            "<TextBlock Text=\"{Binding Title}\" TextWrapping=\"Wrap\" Grid.Column=\"0\"/>" +
            "<TextBlock Text=\"{Binding Size}\" TextWrapping=\"Wrap\" Grid.Column=\"1\"/>" +
            "<TextBlock Text=\"{Binding Status}\" TextWrapping=\"Wrap\" Grid.Column=\"2\"/>" +
            "<TextBlock Text=\"{Binding Expiry}\" TextWrapping=\"Wrap\" Grid.Column=\"3\"/></Grid></DataTemplate>");
        var container = new Style(typeof(ListViewItem));
        container.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        files.ItemContainerStyle = container;
        var emptyIcon = new FontIcon { Glyph = "\uE8A5", FontSize = 44, HorizontalAlignment = HorizontalAlignment.Center, Opacity = .62 };
        AutomationProperties.SetAccessibilityView(emptyIcon, AccessibilityView.Raw);
        empty.Children.Add(emptyIcon);
        empty.Children.Add(emptyText);
        AutomationProperties.SetAutomationId(empty, "gemini-files-empty");
        AutomationProperties.SetLiveSetting(emptyText, AutomationLiveSetting.Polite);
        var results = new Grid { MinHeight = 260, Children = { files, empty } };
        AutomationProperties.SetAutomationId(results, "gemini-files-viewport");
        var footer = new Grid { ColumnSpacing = 8 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(delete, 1);
        footer.Children.Add(detail);
        footer.Children.Add(delete);
        Content = new StackPanel { Spacing = 10, Children = { top, controls, status, columnHeadings, results, footer } };
        SetLayout(false);
        UpdateDetail();
        Opened += async (_, _) => await ReloadAsync();
    }

    internal static async Task ShowAsync(Window owner, EngineClient engine, Func<string?> activeKey)
    {
        if (activeKey() is not { } key) return;
        var browser = new GeminiFilesBrowser(engine, key, activeKey);
        App.AIAvailabilityChanged += browser.Recheck;
        try { await WindowedDialog.ShowAsync(browser, owner, 900, 660); }
        finally
        {
            App.AIAvailabilityChanged -= browser.Recheck;
            browser.lifetime.Cancel();
            browser.lifetime.Dispose();
        }
    }

    private void Recheck()
    {
        if (activeKey() == key || revoked) return;
        revoked = true;
        lifetime.Cancel();
        quota = null;
        files.ItemsSource = null;
        detail.Text = "";
        status.Text = "Personal Gemini key unavailable";
        empty.Visibility = Visibility.Collapsed;
        delete.Visibility = Visibility.Collapsed;
        search.IsEnabled = refresh.IsEnabled = listView.IsEnabled = tableView.IsEnabled = actions.IsEnabled = false;
        SetRefreshProgress(false);
    }

    private void SetLayout(bool asTable)
    {
        if (revoked) return;
        table = asTable;
        listView.IsChecked = listItem.IsChecked = !table;
        tableView.IsChecked = tableItem.IsChecked = table;
        columnHeadings.Visibility = table && files.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        files.ItemTemplate = table ? tableTemplate : rowTemplate;
        AutomationProperties.SetName(files, table ? "Gemini Files table" : "Gemini Files list");
    }

    private void Filter()
    {
        if (quota == null || revoked) return;
        var selection = (files.SelectedItem as GeminiFileRecord)?.Id;
        var query = search.Text.Trim();
        var matches = quota.Files.Where(file => file.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            file.Id.Contains(query, StringComparison.OrdinalIgnoreCase) || file.Mime.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(file => file.CreatedAt, StringComparer.Ordinal)
            .ThenBy(file => file.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
        files.ItemsSource = matches;
        files.SelectedItem = matches.FirstOrDefault(file => file.Id == selection);
        status.Text = $"{quota.Files.Length:N0} file records · {GeminiFileQuota.Size(quota.UsedBytes)} of {GeminiFileQuota.Size(quota.ProjectBytes)} in listed uploads";
        emptyText.Text = quota.Files.Length == 0 ? "No Gemini files" : "No matching files";
        empty.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        files.Visibility = matches.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        columnHeadings.Visibility = table && matches.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateDetail();
    }

    private void UpdateDetail()
    {
        var file = files.SelectedItem as GeminiFileRecord;
        detail.Text = file != null
            ? $"{file.Id}\n{file.Mime} · {file.Origin} · Created {GeminiFileQuota.Date(file.CreatedAt)} · Expires {file.Expiry}" : "";
        delete.Visibility = file == null ? Visibility.Collapsed : Visibility.Visible;
        delete.IsEnabled = deleteItem.IsEnabled = CanDelete(file);
    }

    private async Task ConfirmDeleteAsync(GeminiFileRecord? file)
    {
        if (file == null || !CanDelete(file) || CompanionWindow is not { } owner) return;
        confirming = true;
        UpdateDetail();
        ContentDialogResult answer;
        try
        {
            var confirmation = new ContentDialog {
                Title = "Delete Gemini File?",
                Content = new TextBlock {
                    Text = $"{file.Title} will be removed from Gemini Files. Any analysis using this file may fail.",
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = "Delete", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
            };
            answer = await WindowedDialog.ShowAsync(confirmation, owner, 490, 260);
        }
        finally
        {
            confirming = false;
            UpdateDetail();
        }
        Recheck();
        if (answer != ContentDialogResult.Primary || !CanDelete(file)) return;
        deleting = true;
        refresh.IsEnabled = refreshItem.IsEnabled = false;
        UpdateDetail();
        status.Text = "Deleting Gemini file…";
        try
        {
            await GeminiFilesReader.DeleteAsync(engine, key, file.Id, lifetime.Token);
            Recheck();
            if (revoked || lifetime.IsCancellationRequested) return;
            files.SelectedItem = null;
            App.NotifyGeminiFilesChanged();
        }
        catch (OperationCanceledException) { return; }
        catch (Exception error)
        {
            if (!revoked && !lifetime.IsCancellationRequested) status.Text = GeminiFilesReader.Message(error);
            return;
        }
        finally
        {
            deleting = false;
            if (!revoked && !lifetime.IsCancellationRequested) refresh.IsEnabled = refreshItem.IsEnabled = true;
            UpdateDetail();
        }
        await ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        Recheck();
        if (loading || deleting || confirming || revoked || lifetime.IsCancellationRequested) return;
        loading = true;
        refresh.IsEnabled = refreshItem.IsEnabled = false;
        SetRefreshProgress(true);
        empty.Visibility = Visibility.Collapsed;
        UpdateDetail();
        status.Text = "Loading Gemini Files…";
        status.DispatcherQueue.TryEnqueue(() =>
        {
            if (loading && !revoked && status.IsLoaded)
                FrameworkElementAutomationPeer.CreatePeerForElement(status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        });
        try
        {
            var result = await GeminiFilesReader.LoadAsync(engine, key, lifetime.Token);
            Recheck();
            if (!revoked && !lifetime.IsCancellationRequested) { quota = result; Filter(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!revoked && !lifetime.IsCancellationRequested)
            {
                quota = null;
                files.ItemsSource = null;
                status.Text = GeminiFilesReader.Message(error);
            }
        }
        finally
        {
            loading = false;
            SetRefreshProgress(false);
            if (!revoked && !lifetime.IsCancellationRequested) refresh.IsEnabled = refreshItem.IsEnabled = true;
            UpdateDetail();
        }
    }

    private void SetRefreshProgress(bool active)
    {
        refreshIcon.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        refreshRing.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        refreshRing.IsActive = active;
    }
}
