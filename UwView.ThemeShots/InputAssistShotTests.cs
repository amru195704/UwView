using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using UwView.Controls;
using UwView.Services;
using UwView.UiTests;
using UwView.Views;

namespace UwView.ThemeShots;

/// <summary>入力欄の「×」と以前の入力の一覧を、ライト／ダークで撮る（UV_THEME_SHOTS）。</summary>
public class InputAssistShotTests
{
    private static string Dir
    {
        get
        {
            string dir = Environment.GetEnvironmentVariable("UV_THEME_SHOTS") is { Length: > 0 } d ? d : Path.Combine(Path.GetTempPath(), "uv-theme-shots");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static void Save(Visual v, string name)
    {
        if (v is Window w) w.UpdateLayout();
        else if (v is Avalonia.Layout.Layoutable l) { l.Measure(Size.Infinity); l.Arrange(new Rect(l.DesiredSize)); }
        Dispatcher.UIThread.RunJobs();
        using var bmp = new RenderTargetBitmap(new PixelSize(Math.Max(1, (int)v.Bounds.Width), Math.Max(1, (int)v.Bounds.Height)), new Vector(96, 96));
        bmp.Render(v);
        bmp.Save(Path.Combine(Dir, name + ".png"));
    }

    [AvaloniaTheory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public async Task 消すボタンと一覧を撮る(string theme)
    {
        var (main, _, vm) = UiHarness.OpenMainWindow();
        AppTheme.Apply(theme);
        string dir = Path.Combine(Path.GetTempPath(), "uv-input-shot-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var saved = InputAssist.Folder;
        InputAssist.Folder = () => dir;
        InputAssist.Reset();
        try
        {
            UiHarness.OpenFile(UiHarness.WriteTempFile(["app.log line 1", "line 2"]));
            await UiHarness.WaitUntil(() => vm.Tabs.Count == 1, "タブが開く");
            var sw = new FileSwitcherWindow(vm.Tabs.ToList(), _ => { });
            sw.Show(main);
            sw.TypeFilter("app");
            Dispatcher.UIThread.RunJobs();
            Save(sw, $"input-assist-fileswitcher-{theme}");
            sw.Close();

            foreach (var s in new[] { "timeout", "ERROR", "status=503" }) InputAssist.Push("demo", s);
            var box = new TextBox { Width = 260, PlaceholderText = "ERROR -i" };
            InputAssist.AddHistory(box, "demo");
            var win = new Window { Width = 420, Height = 200, Content = new StackPanel { Margin = new Thickness(12), Children = { box } } };
            win.Show(main);
            box.Focus();
            Dispatcher.UIThread.RunJobs();
            box.Text = "e";
            Dispatcher.UIThread.RunJobs();
            Save(win, $"input-assist-box-{theme}");
            Save(box.GetVisualDescendants().OfType<Popup>().Single().Child!, $"input-assist-history-{theme}");
            win.Close();
        }
        finally
        {
            InputAssist.Folder = saved;
            InputAssist.Reset();
            main.Close();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
