using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;

namespace Vidi_Studio_Windows;

public sealed partial class MainWindow
{
    private void CaptionOverlayItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: string mode }) SetCaptionMode(mode);
    }

    private void UpdateCaptionOverlayButton(string mode)
    {
        if (CaptionOverlayButton == null || CaptionOverlayIcon == null) return;
        var label = mode switch
        {
            "transcript" => "Transcript",
            "combined" => "AD Transcript",
            "descriptions" => "Descriptions",
            _ => "Off"
        };
        var name = $"Transcript overlay: {label}";
        if (Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(CaptionOverlayButton) != name)
        {
            CaptionOverlayButton.Opacity = mode == "off" ? .55 : 1;
            var tooltip = $"{name}. Open the menu to choose Off, Transcript, or AD Transcript.";
            SetShortcutTooltip(CaptionOverlayButton, "caption-cycle", tooltip + " Cycle the overlay");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(CaptionOverlayButton, name);
        }
        SetItem(CaptionOffItem, mode == "off");
        SetItem(CaptionTranscriptItem, mode == "transcript");
        SetItem(CaptionADTranscriptItem, mode == "combined");
    }

    private static void SetItem(MenuFlyoutItem item, bool selected)
    {
        var glyph = selected ? "\uE73E" : "\uE7F4";
        if (item != null && (item.Icon as FontIcon)?.Glyph != glyph)
            item.Icon = new FontIcon { Glyph = glyph };
    }
}
