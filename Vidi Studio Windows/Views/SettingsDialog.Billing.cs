using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using System;

namespace Vidi_Studio_Windows.Views;

public sealed partial class SettingsDialog
{
    private void BuildBilling(StackPanel panel)
    {
        var profile = new StackPanel();
        panel.Children.Add(profile);
        var profileRows = CompactGroup(profile, "Profile");
        var name = ValueRow(profileRows, "Name", "billing-account-name");
        var email = ValueRow(profileRows, "Email", "billing-account-email");
        var phone = ValueRow(profileRows, "Phone number", "billing-account-phone");

        var usage = new StackPanel();
        panel.Children.Add(usage);
        var credits = CompactGroup(usage, "Credits and usage");
        var summary = ValueRow(credits, "Available credits", "billing-account-balance");
        var analysis = ValueRow(credits, "AI analysis", "billing-account-analysis");
        var narration = ValueRow(credits, "Narration", "billing-account-narration");
        var details = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var balanceActions = CompactActions(
            AccountAction("Refresh", "account-dashboard"),
            AccountAction("Open account dashboard", "account-web"));
        credits.Children.Add(balanceActions);
        credits.Children.Add(details);

        var management = CompactGroup(panel, "Manage account");
        var signIn = AccountAction("Sign in", "account-sign-in");
        var signOut = AccountAction("Sign out", "account-sign-out");
        var delete = AccountAction("Request account deletion", "account-delete");
        management.Children.Add(CompactActions(signIn, signOut, delete));

        void RenderDetails()
        {
            profile.Visibility = model.BillingSignedIn ? Visibility.Visible : Visibility.Collapsed;
            name.Text = model.BillingDisplayName.Length > 0 ? model.BillingDisplayName : "Not added";
            email.Text = model.BillingEmail.Length > 0 ? model.BillingEmail : "Unavailable";
            phone.Text = model.BillingPhone.Length > 0 ? model.BillingPhone : "Not added";
            summary.Text = model.BillingSummary;
            var providers = model.BillingProviderNames;
            analysis.Text = providers.Analysis;
            narration.Text = providers.Narration;
            details.Text = model.BillingDetails;
            signIn.Visibility = model.BillingSignedIn ? Visibility.Collapsed : Visibility.Visible;
            usage.Visibility = signOut.Visibility = delete.Visibility = profile.Visibility;
        }

        Button AccountAction(string title, string command)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            content.Children.Add(MenuIcons.Create(title));
            content.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
            var button = new Button { Content = content };
            if (command == "account-sign-out") ApplySignOutColors(button);
            AutomationProperties.SetName(button, title);
            var action = new MenuFlyoutItem { Text = title, Icon = MenuIcons.Create(title) };
            var menu = new MenuFlyout();
            menu.Items.Add(action);
            menu.Opening += (_, _) => action.IsEnabled = button.IsEnabled && !model.BillingBusy;
            button.ContextFlyout = menu;
            async void Invoke(object sender, RoutedEventArgs args)
            {
                if (model.BillingBusy || button.Visibility != Visibility.Visible) return;
                if (command != "account-sign-in" && !model.BillingSignedIn) return;
                button.IsEnabled = false;
                try
                {
                    await model.BillingCommandAsync(command);
                    if (command == "account-sign-in" && model.BillingSignedIn && !closed)
                        PresentFrom(owner);
                }
                finally { button.IsEnabled = true; }
            }
            button.Click += Invoke;
            action.Click += Invoke;
            return button;
        }

        void UpdateBalance(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(model.BillingSummary)) RenderDetails();
        }
        model.PropertyChanged += UpdateBalance;
        credits.Unloaded += (_, _) => model.PropertyChanged -= UpdateBalance;
        RenderDetails();
        _ = model.BillingCommandAsync("account-dashboard");
    }

    private static void ApplySignOutColors(Button button)
    {
        var colors = (ResourceDictionary)XamlReader.Load("""
            <ResourceDictionary
                xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <ResourceDictionary.ThemeDictionaries>
                    <ResourceDictionary x:Key="Default">
                        <SolidColorBrush x:Key="ButtonBackground" Color="#AA2029"/>
                        <SolidColorBrush x:Key="ButtonBackgroundPointerOver" Color="#951C25"/>
                        <SolidColorBrush x:Key="ButtonBackgroundPressed" Color="#801820"/>
                        <SolidColorBrush x:Key="ButtonForeground" Color="White"/>
                        <SolidColorBrush x:Key="ButtonForegroundPointerOver" Color="White"/>
                        <SolidColorBrush x:Key="ButtonForegroundPressed" Color="White"/>
                        <SolidColorBrush x:Key="ButtonBorderBrush" Color="#E07179"/>
                        <SolidColorBrush x:Key="ButtonBorderBrushPointerOver" Color="#E07179"/>
                        <SolidColorBrush x:Key="ButtonBorderBrushPressed" Color="#E07179"/>
                    </ResourceDictionary>
                    <ResourceDictionary x:Key="HighContrast">
                        <SolidColorBrush x:Key="ButtonBackground" Color="{ThemeResource SystemColorButtonFaceColor}"/>
                        <SolidColorBrush x:Key="ButtonBackgroundPointerOver" Color="{ThemeResource SystemColorHighlightColor}"/>
                        <SolidColorBrush x:Key="ButtonBackgroundPressed" Color="{ThemeResource SystemColorHighlightColor}"/>
                        <SolidColorBrush x:Key="ButtonForeground" Color="{ThemeResource SystemColorButtonTextColor}"/>
                        <SolidColorBrush x:Key="ButtonForegroundPointerOver" Color="{ThemeResource SystemColorHighlightTextColor}"/>
                        <SolidColorBrush x:Key="ButtonForegroundPressed" Color="{ThemeResource SystemColorHighlightTextColor}"/>
                        <SolidColorBrush x:Key="ButtonBorderBrush" Color="{ThemeResource SystemColorButtonTextColor}"/>
                        <SolidColorBrush x:Key="ButtonBorderBrushPointerOver" Color="{ThemeResource SystemColorHighlightColor}"/>
                        <SolidColorBrush x:Key="ButtonBorderBrushPressed" Color="{ThemeResource SystemColorHighlightColor}"/>
                    </ResourceDictionary>
                </ResourceDictionary.ThemeDictionaries>
            </ResourceDictionary>
            """);
        button.Resources.MergedDictionaries.Add(colors);
    }

    private static TextBlock ValueRow(StackPanel rows, string label, string id)
    {
        var value = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        AutomationProperties.SetAutomationId(value, id);
        CompactRow(rows, label, value, stretch: true);
        return value;
    }
}
