using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.UI.ViewManagement;

namespace Vidi_Studio_Windows.Views;

/// <summary>The system material used behind a window's content and caption.</summary>
internal enum WindowMaterial
{
    None,
    Mica,
    Acrylic
}

/// <summary>
/// Applies the Windows material system consistently to every Vidi Studio window.
/// Windows 11 uses Mica; Windows 10 uses Desktop Acrylic; when neither material is
/// available (or high contrast is on) the window falls back to an opaque Fluent surface.
/// </summary>
internal static class WindowAppearance
{
    // Values mirror WinUI's LayerFillColorDefault so code-created windows match XAML surfaces.
    private static readonly Windows.UI.Color LightSurface = Windows.UI.Color.FromArgb(0x80, 255, 255, 255);
    private static readonly Windows.UI.Color DarkSurface = Windows.UI.Color.FromArgb(0x4C, 0x3A, 0x3A, 0x3A);
    private static readonly ConditionalWeakTable<Window, MaterialState> Materials = new();

    private sealed class MaterialState
    {
        internal WindowMaterial Kind { get; set; }
        internal MaterialBackdrop? Backdrop { get; set; }
    }

    internal static WindowMaterial ApplyMaterial(Window window)
    {
        var state = Materials.GetOrCreateValue(window);
        if (state.Kind != WindowMaterial.None && window.SystemBackdrop is not null) return state.Kind;

        state.Kind = WindowMaterial.None;
        state.Backdrop = null;
        // System backdrops are disabled in high contrast; keep the system colors instead.
        if (!HighContrast)
        {
            try
            {
                if (MicaController.IsSupported())
                {
                    var backdrop = new MaterialBackdrop(WindowMaterial.Mica);
                    window.SystemBackdrop = backdrop;
                    state.Backdrop = backdrop;
                    state.Kind = WindowMaterial.Mica;
                }
                else if (DesktopAcrylicController.IsSupported())
                {
                    var backdrop = new MaterialBackdrop(WindowMaterial.Acrylic);
                    window.SystemBackdrop = backdrop;
                    state.Backdrop = backdrop;
                    state.Kind = WindowMaterial.Acrylic;
                }
                if (state.Backdrop is { } attached)
                    window.Activated += (_, args) => attached.SetInputActive(args.WindowActivationState != WindowActivationState.Deactivated);
            }
            catch
            {
                // Missing composition support or a disabled DWM falls back to the solid surface.
            }
        }

        if (state.Kind == WindowMaterial.None) window.SystemBackdrop = null;
        return state.Kind;
    }

    internal static WindowMaterial MaterialFor(Window window) =>
        Materials.TryGetValue(window, out var state) ? state.Kind : WindowMaterial.None;

    internal static void ApplyIcon(Window window)
    {
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (!File.Exists(icon)) throw new FileNotFoundException("The Vidi Studio window icon is missing.", icon);
        window.AppWindow.SetIcon(icon);
    }

    internal static void ApplyTheme(Window window, FrameworkElement content, ElementTheme theme)
    {
        content.RequestedTheme = theme;
        var actual = theme == ElementTheme.Default ? content.ActualTheme : theme;
        ApplySurface(window, content, actual);
        UpdateTitleBar(window, actual);
    }

    /// <summary>
    /// Paints the app surface with a translucent Fluent layer so the system material is
    /// visible, or an opaque base color when the backdrop is unavailable.
    /// </summary>
    internal static void ApplySurface(Window window, FrameworkElement content, ElementTheme theme)
    {
        var brush = new SolidColorBrush(SurfaceColor(window, theme));
        switch (content)
        {
            case Panel panel: panel.Background = brush; break;
            case Border border: border.Background = brush; break;
            case Control control: control.Background = brush; break;
        }
    }

    /// <summary>
    /// Keeps the caption and menu strip transparent over the material while the content
    /// below uses the readable Fluent layer. Without a backdrop the whole window receives
    /// the opaque base color so the extended title bar is never left unpainted.
    /// </summary>
    internal static void ApplyWindowSurface(Window window, Panel root, FrameworkElement surface, ElementTheme theme)
    {
        root.Background = new SolidColorBrush(MaterialFor(window) == WindowMaterial.None
            ? BaseColor(theme)
            : Microsoft.UI.Colors.Transparent);
        ApplySurface(window, surface, theme);
    }

    internal static void Refresh(Window window, FrameworkElement content)
    {
        var actual = content.ActualTheme == ElementTheme.Default ? ElementTheme.Light : content.ActualTheme;
        ApplySurface(window, content, actual);
        UpdateTitleBar(window, actual);
    }

    /// <summary>
    /// Keeps the standard caption buttons over the material. On Mica the title bar and
    /// button backgrounds are transparent; on Windows 10 Acrylic the non-client frame
    /// cannot show the backdrop, so it gets the matching Fluent base color.
    /// </summary>
    internal static void UpdateTitleBar(Window window, ElementTheme theme)
    {
        if (Materials.TryGetValue(window, out var state)) state.Backdrop?.UpdateTheme(theme);
        if (window.AppWindow?.TitleBar is not { } titleBar || !AppWindowTitleBar.IsCustomizationSupported()) return;

        if (HighContrast)
        {
            var system = new UISettings();
            var systemBackground = system.GetColorValue(UIColorType.Background);
            var systemForeground = system.GetColorValue(UIColorType.Foreground);
            var subtle = Windows.UI.Color.FromArgb(40, systemForeground.R, systemForeground.G, systemForeground.B);
            titleBar.BackgroundColor = systemBackground;
            titleBar.InactiveBackgroundColor = systemBackground;
            titleBar.ForegroundColor = systemForeground;
            titleBar.InactiveForegroundColor = systemForeground;
            titleBar.ButtonBackgroundColor = systemBackground;
            titleBar.ButtonInactiveBackgroundColor = systemBackground;
            titleBar.ButtonForegroundColor = systemForeground;
            titleBar.ButtonInactiveForegroundColor = systemForeground;
            titleBar.ButtonHoverBackgroundColor = subtle;
            titleBar.ButtonHoverForegroundColor = systemForeground;
            titleBar.ButtonPressedBackgroundColor = subtle;
            titleBar.ButtonPressedForegroundColor = systemForeground;
            return;
        }

        var dark = theme == ElementTheme.Dark;
        var materialChrome = window.ExtendsContentIntoTitleBar && MaterialFor(window) != WindowMaterial.None;
        ApplyCaptionTheme(window, dark);
        var background = materialChrome ? Microsoft.UI.Colors.Transparent : BaseColor(theme);
        // A fully transparent button background makes DWM skip the caption glyphs on some
        // Windows 11 builds. A one-step alpha keeps the material visible and the buttons drawn.
        var captionBackground = materialChrome ? Windows.UI.Color.FromArgb(1, 255, 255, 255) : background;
        var foreground = dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        var inactive = dark ? Windows.UI.Color.FromArgb(255, 160, 160, 160) : Windows.UI.Color.FromArgb(255, 96, 96, 96);
        // DWM ignores alpha in caption hover/pressed fills on supported Windows builds.
        // Supply the composited opaque colours so light captions cannot turn black.
        var hover = dark ? Windows.UI.Color.FromArgb(255, 55, 55, 55) : Windows.UI.Color.FromArgb(255, 229, 229, 229);
        var pressed = dark ? Windows.UI.Color.FromArgb(255, 68, 68, 68) : Windows.UI.Color.FromArgb(255, 213, 213, 213);

        titleBar.BackgroundColor = background;
        titleBar.InactiveBackgroundColor = background;
        titleBar.ForegroundColor = foreground;
        titleBar.InactiveForegroundColor = inactive;
        titleBar.ButtonBackgroundColor = captionBackground;
        titleBar.ButtonInactiveBackgroundColor = captionBackground;
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonInactiveForegroundColor = inactive;
        titleBar.ButtonHoverBackgroundColor = hover;
        titleBar.ButtonHoverForegroundColor = foreground;
        titleBar.ButtonPressedBackgroundColor = pressed;
        titleBar.ButtonPressedForegroundColor = foreground;
    }

    internal static Windows.UI.Color SurfaceColor(Window window, ElementTheme theme)
    {
        if (HighContrast || MaterialFor(window) == WindowMaterial.None) return BaseColor(theme);
        return theme == ElementTheme.Dark ? DarkSurface : LightSurface;
    }

    internal static Windows.UI.Color BaseColor(ElementTheme theme)
    {
        if (HighContrast)
        {
            try { return new UISettings().GetColorValue(UIColorType.Background); } catch { }
        }
        return theme == ElementTheme.Dark
            ? Windows.UI.Color.FromArgb(255, 32, 32, 32)
            : Windows.UI.Color.FromArgb(255, 243, 243, 243);
    }

    private static bool HighContrast
    {
        get
        {
            try { return new AccessibilitySettings().HighContrast; }
            catch { return false; }
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private static void ApplyCaptionTheme(Window window, bool dark)
    {
        try
        {
            var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
            if (handle == IntPtr.Zero) return;
            var enabled = dark ? 1 : 0;
            // DWMWA_USE_IMMERSIVE_DARK_MODE. Windows 10 20H1+ uses 20; earlier builds use 19.
            if (DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)) != 0)
                DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
        }
        catch
        {
            // The caption keeps the system theme when DWM customization is unavailable.
        }
    }
}

/// <summary>
/// A theme-aware Mica or Desktop Acrylic backdrop. The built-in XAML backdrops take
/// their theme from the application, which cannot change after startup; this controller
/// follows the per-window light/dark preview instead.
/// </summary>
internal sealed class MaterialBackdrop : SystemBackdrop
{
    private readonly WindowMaterial kind;
    private MicaController? mica;
    private DesktopAcrylicController? acrylic;
    private SystemBackdropConfiguration? configuration;
    private ElementTheme theme = ElementTheme.Default;
    private bool inputActive = true;

    internal MaterialBackdrop(WindowMaterial kind) => this.kind = kind;

    internal void UpdateTheme(ElementTheme value)
    {
        theme = value;
        ApplyConfigurationTheme();
    }

    internal void SetInputActive(bool active)
    {
        inputActive = active;
        if (configuration is not null) configuration.IsInputActive = active;
    }

    private void ApplyConfigurationTheme()
    {
        if (configuration is null) return;
        configuration.Theme = theme == ElementTheme.Dark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;
    }

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);
        configuration = GetDefaultSystemBackdropConfiguration(connectedTarget, xamlRoot);
        configuration.IsInputActive = inputActive;
        ApplyConfigurationTheme();
        if (kind == WindowMaterial.Mica)
        {
            mica = new MicaController { Kind = MicaKind.Base };
            mica.AddSystemBackdropTarget(connectedTarget);
            mica.SetSystemBackdropConfiguration(configuration);
        }
        else if (kind == WindowMaterial.Acrylic)
        {
            acrylic = new DesktopAcrylicController();
            acrylic.AddSystemBackdropTarget(connectedTarget);
            acrylic.SetSystemBackdropConfiguration(configuration);
        }
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        if (mica is not null)
        {
            mica.RemoveSystemBackdropTarget(disconnectedTarget);
            mica.Dispose();
            mica = null;
        }
        if (acrylic is not null)
        {
            acrylic.RemoveSystemBackdropTarget(disconnectedTarget);
            acrylic.Dispose();
            acrylic = null;
        }
        configuration = null;
        base.OnTargetDisconnected(disconnectedTarget);
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        // The base implementation asks for a fresh default configuration, which can be
        // invalid while a window is activating or closing. Our configuration is stable;
        // only its theme needs to follow the preview.
        ApplyConfigurationTheme();
    }
}

/// <summary>
/// Shows a WinUI content dialog as a native Vidi Studio window. The dialog content fills the
/// window on the same Mica-backed Fluent surface as the rest of the app instead of floating as
/// a bordered card over a dimmed smoke layer.
/// </summary>
internal static class WindowedDialog
{
    // Height of the extended title bar; the dialog content starts below its caption buttons.
    private const double TitleBarHeight = 32;
    private const double ContentTopInset = 36;
    private static readonly ConditionalWeakTable<Border, object> FlatCards = new();
#if DEBUG
    internal static event Action<ContentDialog, Window>? Preparing;
    internal static event Action<ContentDialog, Window>? ReadyToShow;
#endif

    internal static async Task<bool> ConfirmVoiceDeletionAsync(Window? owner, string name)
    {
        if (owner == null) return false;
        var review = new ContentDialog {
            Title = "Delete downloaded voice?", Content = name,
            PrimaryButtonText = "Delete Voice", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
        };
        return await ShowAsync(review, owner, 480, 260) == ContentDialogResult.Primary;
    }

    internal static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog, Window owner, int width = 680, int height = 460,
        string? announcement = null)
    {
        CompactDialogLayout.PrepareDialog(dialog);
        var window = new Window { Title = dialog.Title?.ToString() ?? "Vidi Studio" };
        if (dialog is GeminiFilesBrowser files) files.CompanionWindow = window;
        if (dialog is PiperVoicesDialog catalog) catalog.CompanionWindow = window;
        if (dialog is PiperDeleteVoicesDialog downloaded) downloaded.CompanionWindow = window;
        var newProject = dialog as NewProjectDialog;
        if (newProject != null) newProject.CompanionWindow = window;
        var importAssets = dialog as ImportAssetsDialog;
        if (importAssets != null) importAssets.CompanionWindow = window;
#if DEBUG
        Preparing?.Invoke(dialog, window);
#endif
        var root = new Grid();
        window.Content = root;
        WindowAppearance.ApplyIcon(window);
        WindowAppearance.ApplyMaterial(window);
        if (window.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
        {
            // A dialog is a fixed-size companion; only the system Close button belongs in its caption.
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsResizable = false;
        }
        // Flatten the ContentDialog chrome. The window surface is the dialog surface, so there is
        // no smoke layer, card fill, border, divider, or floating card inside the window.
        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        // Set local control values as well as template resources. Otherwise theme/style bindings
        // can restore an opaque, rounded card above the window's own Fluent surface.
        dialog.Background = transparent;
        dialog.BorderBrush = transparent;
        dialog.BorderThickness = new Thickness(0);
        dialog.CornerRadius = new CornerRadius(0);
        dialog.Resources["ContentDialogSmokeFill"] = transparent;
        dialog.Resources["ContentDialogTopOverlay"] = transparent;
        dialog.Resources["ContentDialogBackground"] = transparent;
        dialog.Resources["ContentDialogBorderBrush"] = transparent;
        dialog.Resources["ContentDialogBorderWidth"] = new Thickness(0);
        dialog.Resources["ContentDialogSeparatorThickness"] = new Thickness(0);
        if (!dialog.Resources.ContainsKey("ContentDialogPadding"))
            dialog.Resources["ContentDialogPadding"] = new Thickness(24, ContentTopInset, 24, 24);
        // Allow wide editors to use the requested width instead of the 548 px ContentDialog default,
        // leaving room for the card's 24 px side padding and an optional scrollbar. Dialogs that
        // deliberately cap themselves with their own resource keep that cap.
        var scale = (owner.Content as FrameworkElement)?.XamlRoot?.RasterizationScale ?? 1;
        var ownerWidth = Math.Max(240, owner.AppWindow.ClientSize.Width / scale - 24);
        var availableCardWidth = Math.Max(240, Math.Min(width - 24.0, ownerWidth));
        // MaxWidth may come from WinUI's narrow default style. Preserve only an explicit
        // caller cap; retaining the style cap would clip wide browsers and editors.
        var explicitCap = dialog.ReadLocalValue(FrameworkElement.MaxWidthProperty) is double cap
            ? cap : double.PositiveInfinity;
        dialog.MaxWidth = Math.Min(explicitCap,availableCardWidth);
        dialog.MinWidth = Math.Min(dialog.MinWidth,availableCardWidth);
        dialog.Width = double.NaN;
        // ContainsKey also searches global theme resources. Enumerate the caller's entries
        // so the system's 548 px card cap is not mistaken for a deliberate local override.
        static double? LocalSize(ResourceDictionary resources, string key)
        {
            foreach (var entry in resources)
                if (entry.Key is string name && name == key && entry.Value is double value) return value;
            return null;
        }
        if (LocalSize(dialog.Resources,"ContentDialogMinWidth") is double minimum)
            dialog.Resources["ContentDialogMinWidth"] = Math.Min(minimum,availableCardWidth);
        else
            dialog.Resources["ContentDialogMinWidth"] = Math.Min(520.0, availableCardWidth);
        if (LocalSize(dialog.Resources,"ContentDialogMaxWidth") is double existingCap)
            dialog.Resources["ContentDialogMaxWidth"] = Math.Min(existingCap,availableCardWidth);
        else
            dialog.Resources["ContentDialogMaxWidth"] = availableCardWidth;
        // InPlace requires a live visual parent. Unlike Popup placement, it never creates the
        // separate smoke popup that dims this entire companion window (including its caption).
        // That popup is outside the dialog's visual tree, so clearing template rectangles could
        // not reliably remove it. Keep WinUI's native buttons, focus cycle, and async result.
        dialog.Loaded += (_, _) => ScreenReaderHeading.MarkDialogTitle(dialog);
        root.Children.Add(dialog);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetIsDialog(dialog, true);
        // Extend the app surface into the caption so the window has the same material as the app
        // and the dialog title is shown once, inside the content, rather than twice.
        window.ExtendsContentIntoTitleBar = true;
        var titleBarDrag = new Border
        {
            Height = TitleBarHeight,
            VerticalAlignment = VerticalAlignment.Top,
            Background = transparent
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(titleBarDrag, "Dialog title bar");
        root.Children.Add(titleBarDrag);
        window.SetTitleBar(titleBarDrag);
        void ApplyTheme(string theme)
        {
            var requested = theme switch { "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default };
            WindowAppearance.ApplyTheme(window, root, requested);
            dialog.RequestedTheme = requested;
            FlattenDialogSurface(dialog);
        }
        void OnActualThemeChanged(FrameworkElement sender, object args)
        {
            WindowAppearance.Refresh(window, root);
            FlattenDialogSurface(dialog);
        }
        root.ActualThemeChanged += OnActualThemeChanged;
        App.ThemeChanged += ApplyTheme;
        ApplyTheme(App.ActiveTheme ?? ((owner.Content as FrameworkElement)?.ActualTheme == ElementTheme.Dark ? "dark" : "light"));

        // Template resources can be resolved before local overrides; flatten only the native
        // card chrome, leaving content brushes and Fluent control states untouched.
        void OnDialogLoaded(object sender, RoutedEventArgs args) => FlattenDialogSurface(dialog);
        dialog.Loaded += OnDialogLoaded;
        var area = owner.AppWindow;
        // AppWindow uses physical pixels; dialog measurements and requested sizes use XAML pixels.
        width = Math.Min((int)Math.Ceiling(width * scale), Math.Max(400, area.Size.Width - 24));
        height = Math.Min((int)Math.Ceiling(height * scale), Math.Max(320, area.Size.Height - 24));
        window.AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
        window.AppWindow.Move(new Windows.Graphics.PointInt32(
            area.Position.X + Math.Max(0, (area.Size.Width - width) / 2),
            area.Position.Y + Math.Max(0, (area.Size.Height - height) / 2)));
        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnRootLoaded(object sender, RoutedEventArgs args) => loaded.TrySetResult(true);
        root.Loaded += OnRootLoaded;
        using var layout = new DialogWindowLayout(dialog, window, root, owner);
        var closed = false;
        void OnClosed(object sender, WindowEventArgs args)
        {
            closed = true;
            layout.Dispose();
            loaded.TrySetResult(false);
            dialog.Hide();
        }
        void OnOwnerClosed(object sender, WindowEventArgs args) { if (!closed) window.Close(); }
        window.Closed += OnClosed;
        owner.Closed += OnOwnerClosed;
        // Escape cancels the dialog, matching the Mac sheet's Cancel action. The accelerator is
        // scoped to both the window and the dialog so it works wherever focus sits.
        var dialogVisible = false;
        void OnDialogOpened(ContentDialog sender, ContentDialogOpenedEventArgs args) => dialogVisible = true;
        void OnDialogClosed(ContentDialog sender, ContentDialogClosedEventArgs args) => dialogVisible = false;
        dialog.Opened += OnDialogOpened;
        dialog.Closed += OnDialogClosed;
        Microsoft.UI.Xaml.Input.KeyboardAccelerator AddEscapeAccelerator(UIElement scope)
        {
            // Escape still cancels, but the accelerator must not draw a key-tip badge in the
            // dialog; native Windows dialogs do not advertise their Escape shortcut.
            scope.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
            var accelerator = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape };
            accelerator.Invoked += (_, args) => { args.Handled = true; if (dialogVisible) dialog.Hide(); };
            scope.KeyboardAccelerators.Add(accelerator);
            return accelerator;
        }
        var rootEscape = AddEscapeAccelerator(root);
        var dialogEscape = AddEscapeAccelerator(dialog);
        try
        {
            if (!await loaded.Task || closed) return ContentDialogResult.None;
            dialog.XamlRoot = root.XamlRoot;
            layout.MeasureHiddenWindow();
            dialog.ApplyTemplate();
            FlattenDialogSurface(dialog);
            var showing = dialog.ShowAsync(ContentDialogPlacement.InPlace);
            FlattenDialogSurface(dialog);
            // Loaded handlers and native template preparation run while this single window is
            // still hidden. Do not activate a large staging window and resize it on screen.
            await layout.PrepareAsync();
            if (closed || showing.Status != Windows.Foundation.AsyncStatus.Started) return await showing;
#if DEBUG
            ReadyToShow?.Invoke(dialog, window);
#endif
            window.Activate();
            if (announcement != null)
            {
                root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    var announcementSource = dialog.Content as FrameworkElement ?? dialog;
                    if (closed || showing.Status != Windows.Foundation.AsyncStatus.Started || !announcementSource.IsLoaded ||
                        Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(announcementSource) is not { } peer)
                        return;
                    peer.RaiseNotificationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.Other,
                        Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.ImportantAll,
                        announcement, "dialog-confirmation");
                });
            }
            layout.ObserveContentChanges();
            return await showing;
        }
        finally
        {
            App.ThemeChanged -= ApplyTheme;
            owner.Closed -= OnOwnerClosed;
            root.ActualThemeChanged -= OnActualThemeChanged;
            root.Loaded -= OnRootLoaded;
            dialog.Loaded -= OnDialogLoaded;
            dialog.Opened -= OnDialogOpened;
            dialog.Closed -= OnDialogClosed;
            root.KeyboardAccelerators.Remove(rootEscape);
            dialog.KeyboardAccelerators.Remove(dialogEscape);
            layout.Dispose();
            dialog.Hide();
            root.Children.Remove(dialog);
            if (newProject != null) newProject.CompanionWindow = null;
            if (importAssets != null) importAssets.CompanionWindow = null;
            window.Closed -= OnClosed;
            if (!closed) window.Close();
        }
    }

    /// <summary>
    /// Measures and fits the one native window before it is shown. Once visible, only genuine
    /// content changes (such as loading a media preview) can request another fit.
    /// </summary>
    private sealed class DialogWindowLayout : IDisposable
    {
        private readonly Window window;
        private readonly Grid root;
        private readonly Window owner;
        private readonly FrameworkElement? content;
        private readonly FrameworkElement? inner;
        private readonly bool keepsSize;
        private Border? card;
        private bool disposed;
        private bool observing;
        private bool fitQueued;

        internal DialogWindowLayout(ContentDialog dialog, Window window, Grid root, Window owner)
        {
            this.window = window;
            this.root = root;
            this.owner = owner;
            content = dialog.Content as FrameworkElement;
            inner = (dialog.Content as ScrollViewer)?.Content as FrameworkElement;
            keepsSize = dialog is NewProjectDialog;
        }

        internal void MeasureHiddenWindow()
        {
            // A hidden WinUI window loads its tree but does not automatically arrange its root.
            // Give it the real client bounds at the monitor DPI, never a visible/off-screen host.
            var scale = root.XamlRoot?.RasterizationScale ?? 1;
            var client = window.AppWindow.ClientSize;
            var size = new Windows.Foundation.Size(Math.Max(1, client.Width / scale), Math.Max(1, client.Height / scale));
            root.Width = size.Width;
            root.Height = size.Height;
            root.Measure(size);
            root.Arrange(new Windows.Foundation.Rect(0, 0, size.Width, size.Height));
            root.UpdateLayout();
        }

        internal async Task PrepareAsync()
        {
            // Let Loaded/template handlers settle through dispatcher layout turns, not a timed
            // delay. Keep every measurement and resize hidden, including wide/scrolling editors.
            for (var pass = 0; pass < 6 && !disposed; pass++)
            {
                await NextLayoutTurnAsync();
                if (disposed) return;
                MeasureHiddenWindow();
                if (keepsSize)
                {
                    // Keep the title and action buttons anchored to the window as the form changes.
                    card ??= content is null ? null : FindCard(content, root);
                    if (card is null) continue;
                    card.Width = Math.Min(card.MaxWidth, root.Width - card.Margin.Left - card.Margin.Right);
                    card.Height = Math.Min(card.MaxHeight, root.Height - card.Margin.Top - card.Margin.Bottom);
                    if (FindTemplateElement<Grid>(card, "CommandSpace") is { } commands)
                        commands.Width = card.Width;
                    break;
                }
                if (!FitToContent() && pass > 0) break;
            }
            if (disposed) return;
            MeasureHiddenWindow();
            root.ClearValue(FrameworkElement.WidthProperty);
            root.ClearValue(FrameworkElement.HeightProperty);
        }

        private Task NextLayoutTurnAsync()
        {
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                () => completion.TrySetResult(true))) completion.TrySetResult(false);
            return completion.Task;
        }

        private bool FitToContent()
        {
            if (disposed || content is null) return false;
            card ??= FindCard(content, root);
            if (card is null) return false;
            // The content is measured with an unbounded height, so its desired height is the full
            // dialog height even when a short initial window clipped it. An inner scroll viewer that
            // sets MaxHeight deliberately stays scrollable instead of growing the window past it.
            var contentHeight = Math.Max(content.DesiredSize.Height, content.ActualHeight);
            if (content is ScrollViewer scroller && scroller.ExtentHeight > 0)
            {
                contentHeight = scroller.ExtentHeight;
                if (!double.IsInfinity(scroller.MaxHeight) && scroller.MaxHeight > 0)
                    contentHeight = Math.Min(contentHeight, scroller.MaxHeight);
            }
            // Add the card chrome (title, padding, and buttons) that surrounds the content.
            var chromeHeight = Math.Max(0, card.ActualHeight - content.ActualHeight);
            var cardHeight = contentHeight + chromeHeight;
            if (!double.IsInfinity(card.MaxHeight) && card.MaxHeight > 0)
                cardHeight = Math.Min(cardHeight, card.MaxHeight);
            if (cardHeight <= 0 || card.ActualWidth <= 0) return false;
            var scale = root.XamlRoot?.RasterizationScale ?? 1;
            var area = owner.AppWindow;
            var logicalWidth = card.ActualWidth + card.Margin.Left + card.Margin.Right + 2;
            var logicalHeight = cardHeight + card.Margin.Top + card.Margin.Bottom + 2;
            var pixelWidth = (int)Math.Ceiling(Math.Min(logicalWidth * scale, area.Size.Width - 24));
            var pixelHeight = (int)Math.Ceiling(Math.Min(logicalHeight * scale, area.Size.Height - 24));
            // AppWindow sizes are physical pixels. Scale the logical minimums too; using an
            // unscaled 480/240 px minimum shrank high-DPI dialogs below their XAML content
            // width/height, which clipped wrapped messages and lower list rows.
            var minPixelWidth = (int)Math.Ceiling(480 * scale);
            var minPixelHeight = (int)Math.Ceiling(240 * scale);
            var targetWidth = Math.Min(Math.Max(minPixelWidth, pixelWidth), Math.Max(400, area.Size.Width - 24));
            var targetHeight = Math.Min(Math.Max(minPixelHeight, pixelHeight), Math.Max(220, area.Size.Height - 24));
            if (Math.Abs(targetWidth - window.AppWindow.ClientSize.Width) < 4 && Math.Abs(targetHeight - window.AppWindow.ClientSize.Height) < 4) return false;
            window.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(targetWidth, targetHeight));
            var bounds = window.AppWindow.Size;
            window.AppWindow.Move(new Windows.Graphics.PointInt32(
                area.Position.X + Math.Max(0, (area.Size.Width - bounds.Width) / 2),
                area.Position.Y + Math.Max(0, (area.Size.Height - bounds.Height) / 2)));
            return true;
        }

        internal void ObserveContentChanges()
        {
            if (keepsSize || disposed || observing) return;
            observing = true;
            if (content is not null) content.SizeChanged += ContentSizeChanged;
            if (inner is not null) inner.SizeChanged += ContentSizeChanged;
        }

        private void ContentSizeChanged(object sender, SizeChangedEventArgs args)
        {
            if (disposed || fitQueued) return;
            fitQueued = root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                fitQueued = false;
                if (!disposed) FitToContent();
            });
        }

        public void Dispose()
        {
            disposed = true;
            if (content is not null) content.SizeChanged -= ContentSizeChanged;
            if (inner is not null) inner.SizeChanged -= ContentSizeChanged;
        }
    }

    /// <summary>
    /// Removes the instantiated ContentDialog's card chrome. The dialog window
    /// already paints the app's Fluent surface, so the template only needs to supply the title,
    /// content, and buttons.
    /// </summary>
    private static void FlattenDialogSurface(ContentDialog dialog)
    {
        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        // A separate native window already has its own opening/closing animation. Do not also
        // zoom a ContentDialog card inside it, or wait for that animation before fitting it.
        if (FindTemplateElement<Border>(dialog, "Container") is { } container)
            foreach (var group in VisualStateManager.GetVisualStateGroups(container))
                if (group.Name == "DialogShowingStates") group.Transitions.Clear();
        if (FindTemplateElement<Border>(dialog, "BackgroundElement") is { } card)
        {
            card.Background = transparent;
            card.BorderThickness = new Thickness(0);
            card.CornerRadius = new CornerRadius(0);
            // WinUI can prepare content again after fitting/loading, reapplying ThemeShadow and
            // 128 px elevation without another Opened event. Keep this one template part flat at
            // the property boundary, rather than relying on event timing or a per-frame sweep.
            FlatCards.GetValue(card, static element =>
            {
                element.RegisterPropertyChangedCallback(UIElement.ShadowProperty,
                    static (sender, _) => ClearDialogElevation((UIElement)sender));
                return new object();
            });
            ClearDialogElevation(card);
        }
        if (FindTemplateElement<Grid>(dialog, "DialogSpace") is { } dialogSpace)
            dialogSpace.CornerRadius = new CornerRadius(0);
        if (FindTemplateElement<Grid>(dialog, "CommandSpace") is { } commands)
        {
            commands.Background = transparent;
            if (dialog is NewProjectDialog)
                commands.Padding = new Thickness(commands.Padding.Left, 12, commands.Padding.Right, commands.Padding.Bottom);
        }
        if (FindTemplateElement<ScrollViewer>(dialog, "ContentScrollViewer") is { } contentScroller)
        {
            // New Project supplies its own scrolling form. Keep the template's title stationary.
            if (dialog is NewProjectDialog)
            {
                contentScroller.VerticalScrollMode = ScrollMode.Disabled;
                contentScroller.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                contentScroller.VerticalContentAlignment = VerticalAlignment.Stretch;
            }
            if (contentScroller.Content is Grid contentGrid)
            {
                contentGrid.Background = transparent;
                // Remove the title/content separator that the template would otherwise draw.
                contentGrid.BorderThickness = new Thickness(0);
                if (dialog is NewProjectDialog)
                    contentGrid.Padding = new Thickness(contentGrid.Padding.Left, contentGrid.Padding.Top, contentGrid.Padding.Right, 8);
            }
            else if (contentScroller.Content is Panel contentPanel)
            {
                contentPanel.Background = transparent;
            }
        }
    }

    private static void ClearDialogElevation(UIElement card)
    {
        if (card.Shadow is not null) card.Shadow = null;
        card.Translation = System.Numerics.Vector3.Zero;
    }

    /// <summary>Finds a named element in an instantiated control template.</summary>
    private static T? FindTemplateElement<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T element && element.Name == name) return element;
            if (FindTemplateElement<T>(child, name) is { } found) return found;
        }
        return null;
    }

    /// <summary>Finds the ContentDialog card border that wraps the dialog content.</summary>
    private static Border? FindCard(FrameworkElement? content, FrameworkElement root)
    {
        // The template names the card BackgroundElement. Prefer it over the outer Container border,
        // which fills the ContentDialog control and can be larger than the card when a dialog sets
        // its own Width. Fall back to the largest border that does not fill the whole host.
        var rootArea = root.ActualWidth * root.ActualHeight;
        Border? fallback = null;
        var fallbackArea = 0.0;
        DependencyObject? node = content;
        while (node is not null)
        {
            if (node is Border border)
            {
                if (border.Name == "BackgroundElement") return border;
                var area = border.ActualWidth * border.ActualHeight;
                if (area > 0 && area < rootArea - 1 && area > fallbackArea) { fallbackArea = area; fallback = border; }
            }
            node = VisualTreeHelper.GetParent(node);
        }
        return fallback;
    }
}
