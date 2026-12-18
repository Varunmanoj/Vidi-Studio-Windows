using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Vidi_Studio_Windows.Views;

/// <summary>Fluent icon and label content shared by the Piper voice action buttons.</summary>
internal static class IconButtonContent
{
    /// <summary>High-contrast red used for destructive voice actions.</summary>
    internal static readonly Windows.UI.Color Destructive = Windows.UI.Color.FromArgb(255, 229, 43, 50);

    internal static void Set(Button button, string text, Symbol symbol)
    {
        var content = new Grid { ColumnSpacing = 6 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = new SymbolIcon(symbol) { VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(icon, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        content.Children.Add(icon);
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(label, 1);
        content.Children.Add(label);
        button.Content = content;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, text);
    }

    /// <summary>Colors a destructive action red and restores the normal label color otherwise.</summary>
    internal static void SetDestructive(Button button, bool destructive)
    {
        if (destructive) button.Foreground = new SolidColorBrush(Destructive);
        else button.ClearValue(Control.ForegroundProperty);
    }
}
