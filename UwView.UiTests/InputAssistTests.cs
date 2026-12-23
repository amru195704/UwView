using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using UwView.Controls;
using UwView.Views;

namespace UwView.UiTests;

/// <summary>入力欄の「×」と以前の入力の一覧。本物の設定には触れない（試験用のフォルダ）。</summary>
public class InputAssistTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "uv-input-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly Func<string?> _saved = InputAssist.Folder;

    public InputAssistTests()
    {
        Directory.CreateDirectory(_dir);
        InputAssist.Folder = () => _dir;
        InputAssist.Reset();
    }

    public void Dispose()
    {
        InputAssist.Folder = _saved;
        InputAssist.Reset();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static Button ClearOf(Control box) =>
        box.GetVisualDescendants().OfType<Button>().Single(b => b.Name?.EndsWith("Clear") == true);

    private static void Click(Button b)
    {
        b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void ファイルの切り替えの絞り込みは消すと全部に戻りカーソルは残る()
    {
        var w = new FileSwitcherWindow([], _ => { });
        w.Show();
        Dispatcher.UIThread.RunJobs();
        var filter = w.GetVisualDescendants().OfType<TextBox>().First();
        var clear = ClearOf(filter);
        Assert.False(clear.IsVisible);
        filter.Focus();
        w.TypeFilter("app");
        Dispatcher.UIThread.RunJobs();
        Assert.True(clear.IsVisible);
        Click(clear);
        Assert.Equal("", filter.Text);
        Assert.True(filter.IsFocused);
        Assert.Empty(filter.GetVisualDescendants().OfType<Popup>());   // 一覧は付けない（下のタブの一覧が候補）
        w.Close();
    }

    [AvaloniaFact]
    public void 履歴つきの欄に消すボタンを足しても今の一覧はそのまま()
    {
        var ac = new AutoCompleteBox { Name = "A", Width = 220, FilterMode = AutoCompleteFilterMode.Contains, MinimumPrefixLength = 0, ItemsSource = new[] { "ERROR", "WARN" } };
        InputAssist.AddClear(ac);
        var w = new Window { Width = 400, Height = 200, Content = ac };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        ac.Text = "ERR";
        Dispatcher.UIThread.RunJobs();
        var clear = ClearOf(ac);
        Assert.True(clear.IsVisible);
        Click(clear);
        Assert.Equal("", ac.Text);
        Assert.Equal(new[] { "ERROR", "WARN" }, ac.ItemsSource!.Cast<string>());
        Assert.False(File.Exists(Path.Combine(_dir, "input-history.json")));   // 自分の一覧を持つ欄は、ここでは覚えない
        w.Close();
    }

    [AvaloniaFact]
    public void 覚える_上限_重複_再起動_壊れたファイル()
    {
        var box = new TextBox { Name = "T", Width = 240 };
        InputAssist.AddHistory(box, "k", InputAssist.RememberOn.Enter);
        var w = new Window { Width = 400, Height = 300, Content = new StackPanel { Children = { box } } };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        box.Focus();
        box.Text = "ab";
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(InputAssist.Items("k"));
        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = box });
        Assert.Equal(["ab"], InputAssist.Items("k"));
        for (int i = 0; i < 30; i++) InputAssist.Push("k", $"v{i % 25}");
        Assert.Equal(20, InputAssist.Items("k").Count);
        Assert.Equal(InputAssist.Items("k").Count, InputAssist.Items("k").Distinct().Count());
        InputAssist.Reset();
        Assert.Equal("v4", InputAssist.Items("k")[0]);
        File.WriteAllText(Path.Combine(_dir, "input-history.json"), "[1,2");
        InputAssist.Reset();
        Assert.Empty(InputAssist.Items("k"));
        InputAssist.Push("k", "after");
        Assert.Contains(Directory.GetFiles(_dir), f => Path.GetFileName(f).StartsWith("input-history.json.corrupt-"));
        w.Close();
    }
}
