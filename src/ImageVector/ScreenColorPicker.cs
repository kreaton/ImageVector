using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ImageVector.Core;
using SkiaSharp;

namespace ImageVector;

/// <summary>
/// An eyedropper for the whole screen. Covers every monitor with a still picture of what was there, so that a click
/// can't reach another program, and shows the pixels around the pointer enlarged.
/// </summary>
public sealed class ScreenColorPicker : Window
{
    private const int LoupePixels = 11, LoupeZoom = 11, LoupeSize = LoupePixels * LoupeZoom, LoupeGap = 18;

    private readonly BitmapSource _screen;
    private readonly Int32Rect _area; // of all monitors together, in real pixels; X and Y can be negative
    private readonly Image _image = new() { Stretch = Stretch.Fill };
    private readonly Border _loupe;
    private readonly ImageBrush _zoomed;
    private readonly Border _chip = new() { Width = 16, Height = 16, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) };
    private readonly TextBlock _hex = new() { Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private bool _closing;
    private string? _picked;

    /// <summary>Lets the user pick a colour from anywhere on the screen. Null when they cancel.</summary>
    public static async Task<string?> PickAsync(Window? owner)
    {
        // Let a drop-down that was just closed disappear from the screen first.
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        _ = DwmFlush();
        var area = new Int32Rect(GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));
        var picker = new ScreenColorPicker(Capture(area), area) { Owner = owner };
        picker.ShowDialog();
        return picker._picked;
    }

    private ScreenColorPicker(BitmapSource screen, Int32Rect area)
    {
        _screen = screen;
        _area = area;
        Title = "Pick a colour from the screen";
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual; Background = Brushes.Black; Cursor = Cursors.Cross;

        _image.Source = screen;
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.NearestNeighbor);

        _zoomed = new ImageBrush(screen) { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
        var pixels = new Border { Width = LoupeSize, Height = LoupeSize, Background = _zoomed };
        RenderOptions.SetBitmapScalingMode(pixels, BitmapScalingMode.NearestNeighbor);
        // Black in white, so that the mark shows on any colour
        var mark = new Border
        {
            Width = LoupeZoom + 4, Height = LoupeZoom + 4, BorderBrush = Brushes.White, BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new Border { BorderBrush = Brushes.Black, BorderThickness = new Thickness(1) }
        };
        var view = new Grid { Background = Brushes.Black };
        view.Children.Add(pixels);
        view.Children.Add(mark);
        var text = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4) };
        text.Children.Add(_chip);
        text.Children.Add(_hex);
        var content = new StackPanel();
        content.Children.Add(view);
        content.Children.Add(text);
        _loupe = new Border
        {
            Background = Brushes.White, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Child = content,
            IsHitTestVisible = false
        };
        AutomationProperties.SetLiveSetting(_hex, AutomationLiveSetting.Polite);

        var canvas = new Canvas();
        canvas.Children.Add(_image);
        canvas.Children.Add(_loupe);
        Content = canvas;

        SourceInitialized += (_, _) => CoverScreen();
        Loaded += (_, _) => { Activate(); Follow(); };
        MouseMove += (_, _) => Follow();
        MouseLeftButtonDown += (_, e) => { e.Handled = true; Finish(true); };
        MouseRightButtonUp += (_, e) => { e.Handled = true; Finish(false); };
        Deactivated += (_, _) => Finish(false);
    }

    private void CoverScreen()
    {
        var source = (HwndSource)PresentationSource.FromVisual(this)!;
        // The window spans monitors that may have different scaling. Keep the one it started with,
        // or WPF would resize the window when it reaches another monitor.
        source.AddHook((IntPtr _, int message, IntPtr _, IntPtr _, ref bool handled) =>
        {
            if (message == 0x02E0) handled = true; // WM_DPICHANGED
            return IntPtr.Zero;
        });
        var scale = source.CompositionTarget!.TransformFromDevice;
        _image.Width = _area.Width * scale.M11;
        _image.Height = _area.Height * scale.M22;
        SetWindowPos(source.Handle, new IntPtr(-1), _area.X, _area.Y, _area.Width, _area.Height, 0x0010); // SWP_NOACTIVATE
    }

    private (int X, int Y) Pointer()
    {
        GetCursorPos(out var p);
        return (Math.Clamp(p.X - _area.X, 0, _area.Width - 1), Math.Clamp(p.Y - _area.Y, 0, _area.Height - 1));
    }

    private void Follow()
    {
        if (_closing || PresentationSource.FromVisual(this)?.CompositionTarget is not { } target) return;
        var (x, y) = Pointer();
        var color = ColorAt(_screen, x, y);
        _zoomed.Viewbox = new Rect(x - LoupePixels / 2, y - LoupePixels / 2, LoupePixels, LoupePixels);
        _chip.Background = new SolidColorBrush(Color.FromRgb(color.Red, color.Green, color.Blue));
        _hex.Text = Colors.Format(color);

        // Beside the pointer, on the side where the monitor has room
        _loupe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = target.TransformToDevice.Transform(new Point(_loupe.DesiredSize.Width, _loupe.DesiredSize.Height));
        var monitor = MonitorAt(x + _area.X, y + _area.Y);
        double left = x + LoupeGap, top = y + LoupeGap;
        if (left + _area.X + size.X > monitor.Right) left = x - LoupeGap - size.X;
        if (top + _area.Y + size.Y > monitor.Bottom) top = y - LoupeGap - size.Y;
        var at = target.TransformFromDevice.Transform(new Point(left, top));
        Canvas.SetLeft(_loupe, at.X);
        Canvas.SetTop(_loupe, at.Y);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        switch (e.Key)
        {
            case Key.Escape: Finish(false); break;
            case Key.Enter or Key.Space: Finish(true); break;
            case Key.Left: Nudge(-step, 0); break;
            case Key.Right: Nudge(step, 0); break;
            case Key.Up: Nudge(0, -step); break;
            case Key.Down: Nudge(0, step); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Nudge(int dx, int dy)
    {
        GetCursorPos(out var p);
        SetCursorPos(p.X + dx, p.Y + dy);
        Follow();
    }

    private void Finish(bool pick)
    {
        if (_closing) return;
        _closing = true;
        if (pick)
        {
            var (x, y) = Pointer();
            _picked = Colors.Format(ColorAt(_screen, x, y));
        }
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _closing = true; // closing deactivates the window, which must not close it again
        base.OnClosing(e);
    }

    /// <summary>The colour of one pixel of a 32-bit picture.</summary>
    internal static SKColor ColorAt(BitmapSource picture, int x, int y)
    {
        var bgr = new byte[4];
        picture.CopyPixels(new Int32Rect(x, y, 1, 1), bgr, 4, 0);
        return new SKColor(bgr[2], bgr[1], bgr[0]);
    }

    private static BitmapSource Capture(Int32Rect area)
    {
        IntPtr screen = GetDC(IntPtr.Zero), memory = CreateCompatibleDC(screen);
        IntPtr bitmap = CreateCompatibleBitmap(screen, area.Width, area.Height);
        try
        {
            IntPtr old = SelectObject(memory, bitmap);
            bool copied = BitBlt(memory, 0, 0, area.Width, area.Height, screen, area.X, area.Y, 0x00CC0020); // SRCCOPY
            int error = Marshal.GetLastWin32Error();
            SelectObject(memory, old);
            if (!copied) throw new Win32Exception(error);
            var picture = new FormatConvertedBitmap(
                Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()),
                PixelFormats.Bgr32, null, 0);
            var copy = new WriteableBitmap(picture); // no longer needs the handle
            copy.Freeze();
            return copy;
        }
        finally
        {
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private static NativeRect MonitorAt(int x, int y)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(MonitorFromPoint(new NativePoint { X = x, Y = y }, 2), ref info); // MONITOR_DEFAULTTONEAREST
        return info.Monitor;
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public uint Flags; }

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern bool BitBlt(IntPtr to, int x, int y, int width, int height, IntPtr from, int fromX, int fromY, uint operation);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
}
