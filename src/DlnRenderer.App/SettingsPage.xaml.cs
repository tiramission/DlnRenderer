using System.Diagnostics;
using DlnRenderer.Renderer.Player;
using DlnRenderer.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DlnRenderer;

/// <summary>Settings page: edits the persisted renderer settings and offers an explicit exit.</summary>
public sealed partial class SettingsPage : Page
{
    public SettingsViewModel ViewModel { get; } = new();

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private readonly LibMpvInstaller _libMpv = new();

    private CancellationTokenSource? _libMpvDownload;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        RefreshLibMpvState();

        // Fresh answer every visit: the network may have changed since the app started.
        await ViewModel.RefreshFirewallAsync();
    }

    /// <summary>
    /// Paints the current install state: size and date when present, a hint when absent.
    /// </summary>
    private void RefreshLibMpvState()
    {
        var state = _libMpv.Inspect();

        LibMpvInstallButton.Visibility = state.Installed ? Visibility.Collapsed : Visibility.Visible;
        LibMpvRemoveButton.Visibility = state.Installed ? Visibility.Visible : Visibility.Collapsed;

        if (!state.Installed)
        {
            LibMpvStatus.Text = "尚未下载。下载后不会改变当前播放行为。";
            LibMpvPath.Visibility = Visibility.Collapsed;
            return;
        }

        // The version is the release tag, not a DLL property: mpv's Windows builds ship without a
        // version resource, so FileVersionInfo comes back empty.
        var version = state.Version ?? "版本未知";
        LibMpvStatus.Text =
            $"{version} · {state.SizeBytes / 1048576.0:F1} MB · {state.InstalledAt:yyyy-MM-dd HH:mm}";

        LibMpvPath.Text = LibMpvInstaller.DllPath;
        LibMpvPath.Visibility = Visibility.Visible;
    }

    private async void OnLibMpvInstallClick(object sender, RoutedEventArgs e)
    {
        if (_libMpvDownload is not null)
        {
            return;
        }

        _libMpvDownload = new CancellationTokenSource();
        LibMpvInstallButton.IsEnabled = false;
        LibMpvRemoveButton.IsEnabled = false;
        LibMpvProgress.Value = 0;
        LibMpvProgress.Visibility = Visibility.Visible;
        LibMpvPath.Visibility = Visibility.Collapsed;

        try
        {
            var progress = new Progress<LibMpvProgress>(p =>
            {
                LibMpvProgress.Value = p.Fraction;
                LibMpvStatus.Text = p.Message;
            });

            var error = await _libMpv.InstallAsync(progress, _libMpvDownload.Token);

            if (error is null)
            {
                RefreshLibMpvState();
                ViewModel.ReportInfo($"libmpv-2.dll 已下载并校验通过。当前版本不加载它。");
            }
            else
            {
                LibMpvStatus.Text = error;
                ViewModel.ReportError(error);
            }
        }
        finally
        {
            _libMpvDownload.Dispose();
            _libMpvDownload = null;
            LibMpvProgress.Visibility = Visibility.Collapsed;
            LibMpvInstallButton.IsEnabled = true;
            LibMpvRemoveButton.IsEnabled = true;
        }
    }

    private void OnLibMpvRemoveClick(object sender, RoutedEventArgs e)
    {
        var error = _libMpv.Remove();

        if (error is null)
        {
            ViewModel.ReportInfo("libmpv-2.dll 已删除。");
        }
        else
        {
            ViewModel.ReportError(error);
        }

        RefreshLibMpvState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => ViewModel.Dispose();

    private async void OnRefreshFirewallClick(object sender, RoutedEventArgs e)
        => await ViewModel.RefreshFirewallAsync();

    private async void OnAllowDiscoveryClick(object sender, RoutedEventArgs e)
        => await ViewModel.AllowDiscoveryAsync();

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        // Push the text box content explicitly: the TwoWay binding commits on focus loss, so a name
        // typed and confirmed with the save button (or a keyboard shortcut) could be dropped.
        ViewModel.DeviceName = DeviceNameBox.Text;
        await ViewModel.SaveAsync();
    }

    private void OnDeviceNameChanged(object sender, TextChangedEventArgs e)
    {
        // Keeps the command bar honest while typing: without this the footer would say "所有更改已保存"
        // until focus left the box, and the save button would stay disabled.
        ViewModel.DeviceName = DeviceNameBox.Text;
    }


    private async void OnExitClick(object sender, RoutedEventArgs e) => await ViewModel.ExitAsync();

    private void OnOpenDataFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            // The folder may not exist yet on a fresh install; creating it is the cheapest way to
            // make "open the folder" work instead of failing with a shell error.
            Directory.CreateDirectory(ViewModel.DataFolder);
            Process.Start(new ProcessStartInfo(ViewModel.DataFolder) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            ViewModel.ReportError($"无法打开数据目录：{ex.Message}");
        }
    }

    /// <summary>
    /// Opens the Windows "optional codec packages" page.
    /// </summary>
    /// <remarks>
    /// The renderer decodes with the codecs Windows ships, so HEVC and MPEG-2 need a Store extension
    /// the user has to install themselves. Sending them to the list is the only actionable step this
    /// app can offer - it cannot install them (they are paid) and it must not claim the format works.
    /// </remarks>
    private void OnOpenCodecHelpClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-windows-store://search?query=codec") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ViewModel.ReportError($"无法打开 Microsoft Store：{ex.Message}");
        }
    }
}
