using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using UwView.Controls;
using UwView.Core;
using UwView.ViewModels;
using UwView.Views;

namespace UwView.UiTests;

/// <summary>
/// 画面で文字コードを後から替えたとき（BOM の無い UTF-16 など）。行を分け直し、選択・検索の結果・結果の窓・欄の表示が
/// 前の分け方の行を指したまま残らないこと、中止で前のまま残ることを見る。
/// </summary>
public class EncodingSwitchUiTests : IDisposable
{
    private readonly List<string> _files = [];

    public void Dispose()
    {
        EncodingSwitch.ShowAfter = TimeSpan.FromMilliseconds(300);
        foreach (string f in _files) try { File.Delete(f); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    private static string[] Lines(int count) => [.. Enumerable.Range(0, count).Select(i => i % 10 == 3 ? $"{i} 《上》 ERROR" : $"{i} 普通の行")];

    private string Write(byte[] data)
    {
        string path = Path.Combine(Path.GetTempPath(), $"enc-ui-{Guid.NewGuid():N}.log");
        File.WriteAllBytes(path, data);
        _files.Add(path);
        return path;
    }

    private string Utf16(string[] lines, string nl = "\r", bool big = false) => Write(new UnicodeEncoding(big, false).GetBytes(string.Concat(lines.Select(l => l + nl))));

    /// <summary>行を分け直すのに時間がかかるファイル（「上」は片方のバイトが 0x0A なので、1 字ずつ確かめることになる）。</summary>
    private string Slow()
    {
        byte[] data = new byte[96 << 20];
        for (int i = 0; i < data.Length; i += 2) (data[i], data[i + 1]) = (0x0A, 0x4E);
        return Write(data);
    }

    private static async Task Run(string[] paths, Func<Window, MainView, MainViewModel, Task> test)
    {
        UiHarness.ForgetProgressWindow();
        var (w, v, vm) = UiHarness.OpenMainWindow();
        try
        {
            foreach (string p in paths) UiHarness.OpenFile(p);
            await UiHarness.WaitUntil(() => vm.Tabs.Count == paths.Length, "タブが開く");
            foreach (var t in vm.Tabs) await UiHarness.WaitIndexed(t.Session);
            vm.ActiveTab = vm.Tabs[0];
            await UiHarness.Pump();
            await test(w, v, vm);
        }
        finally
        {
            EditProgressWindow.Current?.CloseNow();
            w.Close();
            await UiHarness.Pump();
        }
    }

    private static void Choose(MainView v, MainViewModel vm, EncodingChoice choice)
        => UiHarness.Find<ComboBox>(v, "EncodingCombo").SelectedItem = vm.EncodingOptions.First(o => o.Choice == choice);

    private static EncodingChoice Shown(MainView v) => ((EncodingOption)UiHarness.Find<ComboBox>(v, "EncodingCombo").SelectedItem!).Choice;

    private static Task Settled(DocumentTabViewModel tab) => UiHarness.WaitUntil(() => tab.EncodingChanging is null, "切り替えが終わる");

    private static void AssertLines(string[] expected, DocumentSession s)
    {
        Assert.Equal(expected.Length, s.Index!.TotalLines);
        for (int i = 0; i < expected.Length; i += 7) Assert.Equal(expected[i], s.Document.GetLine(i));
        Assert.Equal(expected[^1], s.Document.GetLine(expected.Length - 1));
    }

    [AvaloniaTheory]
    [InlineData("\r", false)]
    [InlineData("\r\n", false)]
    [InlineData("\n", true)]        // BE と CR の組は、試験用の仮の描画（本物の描画ではない）が止まるので、土台の試験で見る
    public Task UTF16を手で選ぶと行が分かれ_選択は消え_同じ語で探し直す(string nl, bool big) => Run([Utf16(Lines(500), nl, big)], async (_, v, vm) =>
    {
        var tab = vm.Tabs[0];
        var s = tab.Session;
        var text = UiHarness.Find<TextView>(v, "TextView");
        await s.StartSearchAsync(new SearchOptions("ERROR"));
        typeof(TextView).GetField("_selAnchor", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(text, 0L);
        typeof(TextView).GetField("_selExtent", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(text, 0L);
        Assert.NotNull(text.SelectedLines);

        Choose(v, vm, big ? EncodingChoice.Utf16Be : EncodingChoice.Utf16Le);
        await Settled(tab);
        await UiHarness.WaitUntil(() => s.ActiveSearch is not null && !s.IsSearching, "探し直す");
        AssertLines(Lines(500), s);
        Assert.Null(text.SelectedLines);
        Assert.Equal(new SearchOptions("ERROR"), s.ActiveSearch);
        Assert.Equal(Enumerable.Range(0, 50).Select(i => s.Document.LineStartOffset(i * 10 + 3)), s.SearchHits);
        Assert.Equal(big ? EncodingChoice.Utf16Be : EncodingChoice.Utf16Le, Shown(v));
        Assert.Contains("utf-16", vm.EncodingInfo, StringComparison.OrdinalIgnoreCase);

        Choose(v, vm, EncodingChoice.Auto);                     // 元に戻す
        await Settled(tab);
        Assert.Equal(EncodingChoice.Auto, tab.SelectedEncoding);
        Assert.Equal(1, LineSeparator.For(s.Document.Encoding, s.Newline).UnitSize);
    });

    [AvaloniaFact]
    public Task 中止すると欄も中身も前のまま残る() => Run([Utf16(Lines(500))], async (_, v, vm) =>
    {
        var tab = vm.Tabs[0];
        var doc = tab.Session.Document;
        Choose(v, vm, EncodingChoice.Utf16Le);
        Assert.NotNull(tab.EncodingChanging);
        Assert.Equal(EncodingChoice.Auto, tab.SelectedEncoding);          // 終わるまで、効いているのは前の物
        tab.Session.CancelEncodingChange();
        await Settled(tab);
        await UiHarness.Pump();
        Assert.Same(doc, tab.Session.Document);
        Assert.Equal(EncodingChoice.Auto, tab.SelectedEncoding);
        Assert.Equal(EncodingChoice.Auto, Shown(v));

        Choose(v, vm, EncodingChoice.Utf16Le);                            // もう一度選べば替わる
        await Settled(tab);
        await UiHarness.Pump();
        AssertLines(Lines(500), tab.Session);
    });

    [AvaloniaFact]
    public Task 時間がかかるときは窓が出て_中止で前のまま() => Run([Slow()], async (_, v, vm) =>
    {
        EncodingSwitch.ShowAfter = TimeSpan.Zero;
        UiHarness.ForgetProgressWindow();
        var tab = vm.Tabs[0];
        var doc = tab.Session.Document;
        Choose(v, vm, EncodingChoice.Utf16Le);
        await UiHarness.WaitUntil(() => EditProgressWindow.Current is not null, "進み具合の窓");
        var window = EditProgressWindow.Current!;
        Assert.NotNull(tab.EncodingChanging);
        UiHarness.Click(window.GetLogicalDescendants().OfType<Button>().Single(b => b.IsVisible));
        await Settled(tab);
        await UiHarness.Pump();
        Assert.False(window.IsVisible);
        Assert.Same(doc, tab.Session.Document);
        Assert.Equal(EncodingChoice.Auto, Shown(v));
    });

    [AvaloniaFact]
    public Task 分け直しの途中で始めた検索は_終わってから新しい行で探す() => Run([Utf16(Lines(500))], async (_, v, vm) =>
    {
        var tab = vm.Tabs[0];
        Choose(v, vm, EncodingChoice.Utf16Le);
        vm.SearchText = "ERROR";
        UiHarness.Click(UiHarness.Find<Button>(v, "SearchButton"));
        await Settled(tab);
        await UiHarness.WaitSearchDone(tab.Session);
        Assert.Equal(50, tab.Session.SearchHits.Count);
        Assert.Equal(tab.Session.Document.LineStartOffset(3), tab.Session.SearchHits[0]);
    });

    [AvaloniaFact]
    public Task 検索の途中で替えると初めから探し直す() => Run([Utf16(Lines(60_000))], async (_, v, vm) =>
    {
        var tab = vm.Tabs[0];
        vm.SearchText = "ERROR";
        UiHarness.Click(UiHarness.Find<Button>(v, "SearchButton"));
        Choose(v, vm, EncodingChoice.Utf16Le);
        await Settled(tab);
        await UiHarness.WaitUntil(() => tab.Session.ActiveSearch is not null && !tab.Session.IsSearching, "探し直す");
        await UiHarness.Pump();
        Assert.Equal(6000, tab.Session.SearchHits.Count);
        Assert.Equal(tab.Session.Document.LineStartOffset(3), tab.Session.SearchHits[0]);
    });

    [AvaloniaFact]
    public Task 途中で別のタブへ移って戻っても_続けて替えても_最後の選択が効く() => Run([Utf16(Lines(500)), Write(Encoding.UTF8.GetBytes("a\nb\n"))], async (_, v, vm) =>
    {
        var tab = vm.Tabs[0];
        Choose(v, vm, EncodingChoice.Utf16Be);
        Choose(v, vm, EncodingChoice.ShiftJis);
        Choose(v, vm, EncodingChoice.Utf16Le);
        vm.ActiveTab = vm.Tabs[1];
        Assert.Equal(EncodingChoice.Auto, Shown(v));
        vm.ActiveTab = tab;
        Assert.Equal(EncodingChoice.Utf16Le, Shown(v));                   // 替えている途中の物を出す
        vm.ActiveTab = vm.Tabs[1];
        await Settled(tab);
        await UiHarness.Pump();
        Assert.Equal(EncodingChoice.Auto, Shown(v));
        Assert.Equal(EncodingChoice.Auto, vm.Tabs[1].SelectedEncoding);
        vm.ActiveTab = tab;
        await UiHarness.Pump();
        Assert.Equal(EncodingChoice.Utf16Le, Shown(v));
        AssertLines(Lines(500), tab.Session);
    });

    [AvaloniaFact]
    public Task 途中でタブを閉じても窓が残らない() => Run([Slow()], async (_, v, vm) =>
    {
        EncodingSwitch.ShowAfter = TimeSpan.Zero;
        UiHarness.ForgetProgressWindow();
        var tab = vm.Tabs[0];
        Choose(v, vm, EncodingChoice.Utf16Le);
        await UiHarness.WaitUntil(() => EditProgressWindow.Current is not null, "進み具合の窓");
        var window = EditProgressWindow.Current!;
        vm.RequestClose(tab);
        await UiHarness.WaitUntil(() => tab.EncodingChanging is null && !window.IsVisible, "片付く");
        Assert.Empty(vm.Tabs);
    });

    [AvaloniaFact]
    public Task 行の分け方が変わらない切り替えは_検索も選択も残す() => Run([Write(Encoding.UTF8.GetBytes("ERROR 1\r\nb\r\nERROR 2\r\n"))], async (_, v, vm) =>
    {
        var tab = vm.Tabs[0];
        await tab.Session.StartSearchAsync(new SearchOptions("ERROR"));
        var doc = tab.Session.Document;
        foreach (var c in new[] { EncodingChoice.ShiftJis, EncodingChoice.EucJp, EncodingChoice.Utf8, EncodingChoice.Auto })
        {
            Choose(v, vm, c);
            Assert.Null(tab.EncodingChanging);
            Assert.Equal(c, tab.SelectedEncoding);
            Assert.Same(doc, tab.Session.Document);
            Assert.Equal(2, tab.Session.SearchHits.Count);
        }
    });

    [AvaloniaFact]
    public Task しおりは_分け直した行に付いたまま残る() => Run([Utf16(Lines(500), "\n")], async (_, v, vm) =>
    {
        var tab = vm.Tabs[0];
        Choose(v, vm, EncodingChoice.Utf16Le);
        await Settled(tab);
        await UiHarness.Pump();
        tab.Session.ToggleBookmark(tab.Session.Document.LineStartOffset(42));
        Choose(v, vm, EncodingChoice.Auto);
        await Settled(tab);
        await UiHarness.Pump();
        var s = tab.Session;
        Assert.Single(s.Bookmarks);
        Assert.Equal(s.Bookmarks[0], s.Document.LineStartOffset(s.Document.OffsetToLineIndex(s.Bookmarks[0])));
        Choose(v, vm, EncodingChoice.Utf16Le);
        await Settled(tab);
        await UiHarness.Pump();
        Assert.Equal(s.Document.LineStartOffset(42), s.Bookmarks[0]);
    });

    [Fact]
    public async Task 別の文字コードで付けたしおりは_開き直しても行頭に付く()
    {
        string path = Utf16(Lines(500), "\n");
        var settings = new UwView.Services.AppSettings();
        UwView.Services.AppSettings.AppDataFolder = UiHarness.TestAppDataFolder;
        await using (var s = DocumentSession.Open(path))
        {
            await s.BuildIndexAsync();
            UwView.Services.BookmarkMemory.Attach(settings, s);
            await s.ChangeEncodingAsync(new UnicodeEncoding(false, false));
            s.SetBookmarks([s.Document.LineStartOffset(0), s.Document.LineStartOffset(42), s.Document.LineStartOffset(43)]);
        }
        await using var again = DocumentSession.Open(path);
        UwView.Services.BookmarkMemory.Attach(settings, again);
        await again.BuildIndexAsync();
        Assert.Equal(3, again.Bookmarks.Count);
        Assert.All(again.Bookmarks, b => Assert.Equal(b, again.Document.LineStartOffset(again.Document.OffsetToLineIndex(b))));
        await again.ChangeEncodingAsync(new UnicodeEncoding(false, false));
        Assert.Equal([0L, again.Document.LineStartOffset(42), again.Document.LineStartOffset(43)], again.Bookmarks);
    }

    [AvaloniaFact]
    public Task 下の欄と結果の一覧は_新しい行を出す() => Run([Utf16(Lines(500))], async (_, v, vm) =>
    {
        var tab = vm.Tabs[0];
        var pane = v.GetLogicalDescendants().OfType<LinePane>().Single();
        UiHarness.Find<Avalonia.Controls.Primitives.ToggleButton>(v, "LinePaneToggle").IsChecked = true;
        await UiHarness.WaitUntil(() => pane._copy.IsEnabled, "出る");
        using var results = new FilterResultsViewModel(_ => { }, maxContext: 1) { ContextN = 1 };
        results.SetSession(tab.Session);
        await tab.Session.StartSearchAsync(new SearchOptions("ERROR"));
        await UiHarness.Pump();

        Choose(v, vm, EncodingChoice.Utf16Le);
        await Settled(tab);
        await UiHarness.WaitUntil(() => tab.Session.ActiveSearch is not null && !tab.Session.IsSearching, "探し直す");
        await UiHarness.WaitUntil(() => pane.Shown == "0 普通の行", "下の欄が替わる");
        await UiHarness.WaitUntil(() => results.Rows.Count > 3 && results.Rows[1].LineNumberText.Trim() == "4", "一覧の行番号");
        Assert.Equal("3 《上》 ERROR", results.Rows[1].Text);
        Assert.Equal("2 普通の行", results.Rows[0].Text);
    });
}
