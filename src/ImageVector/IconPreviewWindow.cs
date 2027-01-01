using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ImageVector.Core;

namespace ImageVector;

/// <summary>Shows the drawing as the icons it would export, pixel for pixel, on light and dark. Follows the drawing as it changes.</summary>
public sealed class IconPreviewWindow : Window
{
    private readonly Editor _editor;
    private readonly List<(int Size, Image Image)> _images = new();
    private bool _pending;

    public IconPreviewWindow(Editor editor)
    {
        _editor = editor;
        Title = "Icon preview"; SizeToContent = SizeToContent.WidthAndHeight; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false; UseLayoutRounding = true;

        var rows = new StackPanel();
        rows.Children.Add(Row(Brush("#FFFFFF"), Brush("#4B5563")));
        rows.Children.Add(Row(Brush("#202020"), Brush("#D1D5DB")));
        Content = rows;

        _editor.Changed += Queue;
        Closed += (_, _) => _editor.Changed -= Queue;
        SourceInitialized += (_, _) => Render();
        DpiChanged += (_, _) => Render();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    private static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));

    private StackPanel Row(Brush back, Brush text)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Background = back };
        foreach (int size in Raster.IconSizes)
        {
            var image = new Image { Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(image, $"{size} pixels");
            _images.Add((size, image));
            var cell = new StackPanel { Margin = new Thickness(9, 14, 9, 10), VerticalAlignment = VerticalAlignment.Bottom, MinWidth = 24 };
            cell.Children.Add(image);
            cell.Children.Add(new TextBlock { Text = size.ToString(), Foreground = text, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) });
            row.Children.Add(cell);
        }
        return row;
    }

    // Many changes can arrive at once, as from a colour slider; draw them together when there is time.
    private void Queue()
    {
        if (_pending) return;
        _pending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { _pending = false; if (IsLoaded) Render(); });
    }

    private void Render()
    {
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var icons = Raster.IconSizes.ToDictionary(size => size, size =>
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = new MemoryStream(Raster.Png(_editor.Doc, size, size));
            bitmap.EndInit();
            return bitmap;
        });
        foreach (var (size, image) in _images)
        {
            image.Source = icons[size];
            image.Width = image.Height = size / scale; // one icon pixel per screen pixel
        }
    }
}
