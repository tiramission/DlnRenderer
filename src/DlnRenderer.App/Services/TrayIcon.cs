using DlnRenderer.Core.Models;
using Microsoft.UI.Xaml.Controls;
using WinUIEx;

// Both this class and the library call their type TrayIcon; the alias keeps the field and the
// constructor unambiguous without renaming the public-facing concept.
using NativeTrayIcon = WinUIEx.TrayIcon;

namespace DlnRenderer.Services;

/// <summary>
/// Tray icon and tray menu for the UI process.
/// </summary>
/// <remarks>
/// Windows App SDK has no tray API - the concept simply does not exist in WinUI 3 - so this uses
/// <see cref="TrayIcon"/> from WinUIEx (MIT). Two things make it the right choice over the
/// alternatives that were tried:
/// <list type="bullet">
/// <item>
/// Its <see cref="TrayIcon.ContextMenu"/> event hands over a <see cref="Flyout"/> that the library
/// presents itself. A hand-hosted <see cref="MenuFlyout"/> is rendered in a popup owned by the app
/// window, and an owned window can never appear above a topmost one - on Windows 11 the taskbar's
/// overflow panel is exactly that, so the menu opened underneath it and was clipped. Delegating the
/// presentation is what avoids every z-order workaround.
/// </item>
/// <item>
/// The menu stays ordinary XAML, so it keeps the theme brushes, rounded corners and Fluent styling
/// of the rest of the app instead of looking like a Win32 menu from another decade.
/// </item>
/// </list>
/// </remarks>
internal sealed class TrayIcon : IDisposable
{
    /// <summary>Identifies this icon to the shell. Any stable value works; only one icon exists.</summary>
    private const uint IconId = 1;

    private readonly NativeTrayIcon _icon;
    private readonly MenuFlyout _menu;
    private readonly MenuFlyoutItem _status;
    private bool _disposed;

    /// <summary>Raised for a left click or double click, and for the "open" menu item.</summary>
    public event Action? OpenRequested;

    /// <summary>Raised for the "exit" menu item.</summary>
    public event Action? ExitRequested;

    public TrayIcon()
    {
        _status = new MenuFlyoutItem
        {
            // The status line belongs in the menu but is not a command, so it is disabled rather
            // than removed - it explains what the rest of the menu refers to.
            IsEnabled = false,
        };

        var open = new MenuFlyoutItem
        {
            Text = "打开主窗口",
            Icon = new FontIcon { Glyph = "\uE8A7" },
        };
        open.Click += (_, _) => OpenRequested?.Invoke();

        var exit = new MenuFlyoutItem
        {
            Text = "退出应用",
            Icon = new FontIcon { Glyph = "\uE7E8" },
        };
        exit.Click += (_, _) => ExitRequested?.Invoke();

        _menu = new MenuFlyout();
        _menu.Items.Add(_status);
        _menu.Items.Add(new MenuFlyoutSeparator());
        _menu.Items.Add(open);
        _menu.Items.Add(exit);

        // The icon is loaded from disk rather than through ms-appx: the packaged install folder is
        // the base directory, and the file is copied there as content for exactly this reason.
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        _icon = new NativeTrayIcon(IconId, iconPath, "DlnRenderer");

        _icon.ContextMenu += OnContextMenu;
        _icon.Selected += (_, _) => OpenRequested?.Invoke();
        _icon.LeftDoubleClick += (_, _) => OpenRequested?.Invoke();

        _icon.IsVisible = true;
    }

    /// <summary>"Title — status", shown as the menu header. Updated by <see cref="SetState"/>.</summary>
    public string StateText
    {
        get => _status.Text;
        private set => _status.Text = value;
    }

    /// <summary>Updates the tooltip and the menu header. Call from the UI thread.</summary>
    public void SetState(string title, string status)
    {
        if (_disposed)
        {
            return;
        }

        var text = $"{title} — {status}";
        StateText = text;

        // The shell truncates tooltips at 128 characters; the menu header has no such limit, so the
        // truncation applies only to the tooltip.
        _icon.Tooltip = text.Length > 120 ? text[..120] : text;
    }

    /// <summary>Mirrors the playback state onto the icon, so the tray shows what is happening.</summary>
    public void SetPlaybackState(PlaybackStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        SetState("DlnRenderer", Describe(status));
    }

    /// <summary>
    /// Hands the menu to the library, which presents it from the tray's own position.
    /// </summary>
    /// <remarks>
    /// The event is used rather than pre-assigning the flyout because the library needs to know when
    /// to show it: right click, or the keyboard's context-menu key on a focused tray icon.
    /// </remarks>
    private void OnContextMenu(object? sender, TrayIconEventArgs e) => e.Flyout = _menu;

    private static string Describe(PlaybackStatus status) => status.State switch
    {
        PlaybackState.Playing when status.Media is not null => $"播放中 · {status.Media.Title ?? "未命名媒体"}",
        PlaybackState.Playing => "播放中",
        PlaybackState.Paused => "已暂停",
        PlaybackState.Buffering => "缓冲中",
        PlaybackState.Transitioning => "正在加载",
        PlaybackState.Error => "播放错误",
        _ => status.Media is null ? "待机" : "已停止",
    };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        _icon.ContextMenu -= OnContextMenu;
        _icon.Dispose();
    }
}
