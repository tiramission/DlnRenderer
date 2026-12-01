using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace DlnRenderer;

/// <summary>
/// A separate fullscreen window that shows one cast picture.
/// </summary>
/// <remarks>
/// Its own window rather than the main window in a fullscreen state, because the two have different
/// jobs: the main window owns navigation and settings and must keep working, while this one exists
/// only to show a picture and gets destroyed the moment the cast ends. Keeping them apart means the
/// main window needs no fullscreen handling at all - no chrome to hide, no presenter to restore, no
/// state to get out of sync.
/// <para>
/// A picture is also the one case where this is easy: it is a XAML <see cref="Image"/>, so there is
/// no swap chain to recreate when the window is created or resized. A video would hit the problem
/// recorded in docs/architecture.md §7.4, where the picture element stopped repainting after the
/// window changed state.
/// </para>
/// </remarks>
public sealed partial class StillImageWindow : Window
{
    private readonly DispatcherTimer _hideExitButton;

    /// <summary>
    /// Brings the window to the foreground and gives it the keyboard.
    /// </summary>
    /// <remarks>
    /// <see cref="Window.Activate"/> alone is not enough: Windows only lets the process that owns the
    /// foreground window change it, and a cast arrives while the user is working elsewhere. Escaping
    /// needs the keyboard, so the window is forced forward and focused explicitly. The cost is that a
    /// cast does interrupt whatever the user was doing - that is the intended behaviour for a renderer,
    /// whose whole job is to take over the screen when a control point asks it to.
    /// </remarks>
    public void BringToFront()
    {
        Activate();

        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);

        // Windows refuses SetForegroundWindow to a process that does not own the foreground, and a
        // cast arrives while the user is working in some other application. Attaching to the
        // foreground thread's input queue makes this process count as the foreground for the length
        // of the call, which is the documented way through that lock without asking the user.
        var foreground = GetForegroundWindow();
        var foregroundThread = foreground == 0 ? 0 : GetWindowThreadProcessId(foreground, out _);
        var thisThread = GetCurrentThreadId();
        var attached = foregroundThread != 0
            && foregroundThread != thisThread
            && AttachThreadInput(thisThread, foregroundThread, true);

        try
        {
            // The topmost flip raises the window without leaving it above other applications, which
            // would hide the taskbar and any dialog the user opens later.
            SetWindowPos(handle, HwndTopmost, 0, 0, 0, 0, NoActivate | NoMove | NoSize);
            SetWindowPos(handle, HwndNotTopmost, 0, 0, 0, 0, NoActivate | NoMove | NoSize);
            SetForegroundWindow(handle);
            SetFocus(handle);

            // Focus goes to the root grid so Esc reaches it; the window handle alone is not enough.
            RootGrid.Focus(FocusState.Programmatic);
        }
        finally
        {
            if (attached)
            {
                AttachThreadInput(thisThread, foregroundThread, false);
            }
        }
    }

    private const int HwndTopmost = -1;
    private const int HwndNotTopmost = -2;
    private const uint NoSize = 0x0001;
    private const uint NoMove = 0x0002;
    private const uint NoActivate = 0x0010;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, int hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern nint SetFocus(nint hWnd);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(uint attachTo, uint attachFrom, [MarshalAs(UnmanagedType.Bool)] bool attach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    public StillImageWindow()
    {
        InitializeComponent();

        Title = "DlnRenderer";

        // Borderless and always on top of the app, but not of other applications: a cast picture is
        // not a notification, and stealing the foreground from whatever the user switched to would be
        // hostile. Escaping is always available through Esc or the button.
        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);

        // KeyDown rather than a KeyboardAccelerator: an accelerator only fires when focus is inside
        // the element it is attached to, and a Grid is not focusable. KeyDown on the root element
        // still requires the window to have focus, which is why BringToFront takes it.
        RootGrid.KeyDown += OnRootKeyDown;

        // The exit button fades out again so it does not sit on top of the picture forever. It is
        // revealed by pointer movement, which is the same gesture that brings a video player's
        // controls back.
        _hideExitButton = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _hideExitButton.Tick += (_, _) =>
        {
            _hideExitButton.Stop();
            ExitButton.Opacity = 0;
        };

        RootGrid.PointerMoved += OnPointerMoved;
        Closed += (_, _) => _hideExitButton.Stop();
    }

    /// <summary>The picture to show. Setting it twice replaces the picture in place.</summary>
    public void Show(Uri pictureUri)
    {
        Picture.Source = new BitmapImage(pictureUri);
        ExitButton.Opacity = 0;
        _hideExitButton.Stop();
        _hideExitButton.Start();
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Escape)
        {
            return;
        }

        Close();
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        ExitButton.Opacity = 1;
        _hideExitButton.Stop();
        _hideExitButton.Start();
    }

    private void OnExitClick(object sender, RoutedEventArgs e) => Close();
}
