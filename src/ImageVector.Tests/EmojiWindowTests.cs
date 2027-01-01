using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ImageVector.Tests;

// Runs by itself: drawing emoji fills the text cache, which only one thread may use at a time.
[CollectionDefinition(nameof(EmojiWindowTests), DisableParallelization = true)]
[Collection(nameof(EmojiWindowTests))]
public class EmojiWindowTests
{
    private static void OnUiThread(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); } catch (Exception e) { error = e; }
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw new Exception("Failed on the UI thread", error);
    }

    private static EmojiWindow Open()
    {
        var window = new EmojiWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = -5000, ShowActivated = false };
        window.Show();
        return window;
    }

    private static TabControl Tabs(EmojiWindow window) => ((DockPanel)window.Content).Children.OfType<TabControl>().Single();

    private static List<Image> Pictures(TabControl tabs, int tab) =>
        ((WrapPanel)((ScrollViewer)((TabItem)tabs.Items[tab]!).Content).Content).Children.Cast<Button>().Select(b => (Image)b.Content).ToList();

    /// <summary>Lets the window work until it has nothing left to do.</summary>
    private static void Settle() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    [Fact]
    public void Emoji_window_opens_before_its_pictures_are_drawn_and_then_fills_every_tab() => OnUiThread(() =>
    {
        var window = Open();
        try
        {
            var tabs = Tabs(window);
            Assert.True(window.IsVisible);
            Assert.NotEmpty(Pictures(tabs, 0));
            Assert.Contains(Pictures(tabs, 0), p => p.Source == null); // opening didn't wait for the drawing

            for (int i = 0; i < tabs.Items.Count; i++)
            {
                tabs.SelectedIndex = i;
                Settle();
                Assert.NotEmpty(Pictures(tabs, i));
                Assert.All(Pictures(tabs, i), p => Assert.True(p.Source != null && p.ActualWidth > 10));
            }
        }
        finally { window.Close(); }

        // Closing while the pictures are still being drawn is harmless, and the next window has them all
        Open().Close();
        Settle();
        var again = Open();
        Settle();
        Assert.All(Pictures(Tabs(again), 0), p => Assert.NotNull(p.Source));
        again.Close();
    });
}
