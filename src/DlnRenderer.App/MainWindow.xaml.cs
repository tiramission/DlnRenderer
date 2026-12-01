using System.Runtime.InteropServices;
using DlnRenderer.Core.Models;
using DlnRenderer.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;

namespace DlnRenderer;

/// <summary>
/// The application window: a title bar, a compact navigation pane and a frame for the pages.
/// </summary>
/// <remarks>
/// Closing the window hides it when the user chose "close to tray"; playback and discovery live in
/// the service and are unaffected either way. Only <see cref="App.ExitApplicationAsync"/> closes the
/// window for real, because it also stops the service.
/// </remarks>
public sealed partial class MainWindow : Window
{

    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        AppWindow.SetIcon("Assets/AppIcon.ico");
        AppWindow.Closing += OnClosing;

        RootFrame.Navigate(typeof(MainPage));
        Navigation.SelectedItem = Navigation.MenuItems[0];
    }

    /// <summary>Navigates to the settings page. Used by the player page's firewall warning: selecting the
    /// item goes through the same navigation handler as a click in the pane.</summary>
    public void ShowSettings()
    {
        foreach (var entry in Navigation.MenuItems)
        {
            if (entry is NavigationViewItem { Tag: "settings" } item)
            {
                Navigation.SelectedItem = item;
                return;
            }
        }
    }

    /// <summary>
    /// Tells the player page that a new renderer session exists.
    /// </summary>
    /// <remarks>
    /// Restarting the renderer replaces the session object, so every view bound to the old one is
    /// stale. The page is asked to re-attach rather than rebuilt: rebuilding would drop the user's
    /// scroll position and re-run every x:Bind for no visible reason.
    /// </remarks>
    public void RebindToRenderer()
    {
        if (RootFrame.Content is MainPage page)
        {
            page.RebindToRenderer();
        }
    }

    /// <summary>
    /// Surfaces a renderer startup failure instead of leaving a window that silently does nothing.
    /// </summary>
    public void ReportStartupFailure(string message)
    {
        if (RootFrame.Content is MainPage page)
        {
            page.ReportStartupFailure(message);
        }
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (App.IsExiting)
        {
            return;
        }

        if (App.Settings.CloseToTray)
        {
            // Hide instead of closing: the tray icon is the way back.
            args.Cancel = true;
            sender.Hide();
        }
    }

    /// <summary>
    /// Handles items that are actions rather than destinations.
    /// </summary>
    /// <remarks>
    /// The footer quit item is not a page, so it must not go through
    /// <see cref="OnNavigationSelectionChanged"/> - that would navigate to MainPage on its way out.
    /// It is wired here instead, and quitting is the same call the tray menu and the settings page
    /// use: stop the renderer, then exit, rather than just closing the window.
    /// </remarks>
    private void OnNavigationItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer?.Tag is not "exit")
        {
            return;
        }

        _ = App.ExitApplicationAsync();
    }

    private void OnNavigationSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is not string tag)
        {
            return;
        }

        var target = tag switch
        {
            "settings" => typeof(SettingsPage),
            _ => typeof(MainPage),
        };

        if (RootFrame.CurrentSourcePageType == target)
        {
            return;
        }

        // Suspending the picture here rather than in the page's Unloaded handler makes it part of
        // the navigation itself: no matter how the framework orders unload and load, the service is
        // told before the new page appears. The page reports its rectangle again on load.
        if (target != typeof(MainPage))
        {
            SuspendVideoPresentation();
        }

        RootFrame.Navigate(target);
    }

    /// <summary>
    /// Tells the service the player page is no longer on screen, without changing the display mode.
    /// </summary>
    /// <remarks>
    /// Sends a suspended target, not a host-less one: a target without a host means "there is no UI"
    /// and is answered with the fullscreen overlay, which is not what opening the settings page is.
    /// </remarks>
    private static void SuspendVideoPresentation()
    {
        // The picture is a XAML element now, so leaving the page removes it from the visual tree by
        // itself. Nothing has to be told where it went - there is no window to hide.
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint window, ref NativePoint point);
}
