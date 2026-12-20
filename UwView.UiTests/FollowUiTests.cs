using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using UwView.Core;
using UwView.Services;
using UwView.ViewModels;
using UwView.Views;

namespace UwView.UiTests;

/// <summary>
/// 開いているファイルが外で切り詰め・ローテーション・削除されたときの帯と、末尾追従の読み直し（v1.8.2 extFS E-0）。
/// 見張りは 1 秒ごとなので、それぞれ数秒待つ。
/// </summary>
public class FollowUiTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "uwview-follow-ui-" + Guid.NewGuid().ToString("N"));
    private readonly string _path;

    public FollowUiTests()
    {
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "app.log");
        File.WriteAllText(_path, string.Concat(Enumerable.Range(1, 200).Select(i => $"line {i} ERROR\n")));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    private void Truncate()
    {
        using var fs = new FileStream(_path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        fs.SetLength(0);
    }

    private void Append(string text)
    {
        using var fs = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        fs.Write(Encoding.UTF8.GetBytes(text));
    }

    private async Task<(Window W, MainView V, MainViewModel Vm)> Open()
    {
        var (w, v, vm) = UiHarness.OpenMainWindow();
        UiHarness.OpenFile(_path);
        await UiHarness.WaitUntil(() => vm.Tabs.Count == 1, "タブが開く");
        await UiHarness.WaitIndexed(vm.Tabs[0].Session);
        return (w, v, vm);
    }

    private static Border Banner(MainView v) => UiHarness.Find<Border>(v, "ChangeBanner");
    private static string BannerText(MainView v) => UiHarness.Find<TextBlock>(v, "ChangeBannerText").Text ?? "";

    [AvaloniaFact]
    public async Task 追従していないとき切り詰められたら帯が出て読み直すで読み直せる()
    {
        var (w, v, vm) = await Open();
        try
        {
            var old = vm.Tabs[0].Session;
            Truncate();
            await UiHarness.WaitUntil(() => Banner(v).IsVisible, "帯が出る", 10_000);
            Assert.Equal(FileFollow.Notice(FileChange.Truncated, _path, following: false), BannerText(v));
            Assert.Same(old, vm.Tabs[0].Session);                          // 勝手には読み直さない

            Append("after 1\n");
            UiHarness.Click(UiHarness.Find<Button>(v, "ChangeBannerReload"));
            await UiHarness.WaitIndexed(vm.Tabs[0].Session);

            Assert.NotSame(old, vm.Tabs[0].Session);
            Assert.Equal(1, vm.Tabs[0].Session.Document.TotalLines);
            Assert.False(Banner(v).IsVisible);
        }
        finally { w.Close(); }
    }

    [AvaloniaFact]
    public async Task 追従しているとき切り詰められたら自動で読み直して追従を続け同じ条件で検索し直す()
    {
        var (w, v, vm) = await Open();
        try
        {
            var old = vm.Tabs[0].Session;
            await old.StartSearchAsync(new SearchOptions("ERROR"));
            UiHarness.Find<ToggleButton>(v, "TailToggle").IsChecked = true;
            Assert.True(old.IsTailing);

            Truncate();
            Append("after 1\nafter 2\n");
            await UiHarness.WaitUntil(() => !ReferenceEquals(old, vm.Tabs[0].Session), "読み直す", 10_000);
            var fresh = vm.Tabs[0].Session;

            Assert.True(fresh.IsTailing);
            Assert.True(UiHarness.Find<ToggleButton>(v, "TailToggle").IsChecked);
            Assert.StartsWith(FileFollow.Reloaded(FileChange.Truncated, _path), BannerText(v));
            Assert.Contains(UwView.Localization.Localizer.Instance["SearchedAgainAfterReload"], BannerText(v));
            Assert.Equal(new SearchOptions("ERROR"), fresh.ActiveSearch);

            Append("after 3\n");                                            // 読み直したあとも追従する
            await UiHarness.WaitIndexed(fresh);
            await UiHarness.WaitUntil(() => fresh.Document.TotalLines == 3, "追記に追従", 10_000);
            Assert.Empty(fresh.SearchHits);
            Append("after 4 ERROR\n");                                      // 検索し直した結果にも足していく
            await UiHarness.WaitUntil(() => fresh.SearchHits.Count == 1, "当たりが足される", 10_000);
        }
        finally { w.Close(); }
    }

    // ── 追従中に検索結果も増える（v3.1.0）────────────────────

    [AvaloniaFact]
    public async Task 追従中は追記された当たりが一覧と件数に足され_末尾を見ていれば末尾を追う()
    {
        var (w, v, vm) = await Open();
        FilterResultsWindow? win = null;
        try
        {
            var s = vm.Tabs[0].Session;
            await s.StartSearchAsync(new SearchOptions("ERROR"));
            using var results = new FilterResultsViewModel(_ => { }, maxContext: 1);
            results.SetSession(s);
            win = new FilterResultsWindow(results);
            win.Show();
            await UiHarness.WaitUntil(() => results.Rows.Count == 200, "一覧が出る");
            var list = win.GetLogicalDescendants().OfType<FilterResultsView>().Single().ResultsList;

            Append("off ERROR\n");                                          // 追従していない間は足さない
            await Task.Delay(1500);
            Assert.Equal(200, results.Rows.Count);

            UiHarness.Find<ToggleButton>(v, "TailToggle").IsChecked = true;
            await UiHarness.WaitUntil(() => results.Rows.Count == 201, "足される", 10_000);
            Assert.Equal(0, list.TopRow);                                  // 上を見ているときは動かさない
            Assert.Contains("201", results.HitInfo);
            Assert.Contains("201", vm.SearchInfo);

            list.TopRow = int.MaxValue;
            Append("ふつうの行\nnew ERR");
            await UiHarness.WaitUntil(() => s.Document.TotalLines == 203, "追従", 10_000);
            Append("OR 1\nnew ERROR 2\n");
            await UiHarness.WaitUntil(() => results.Rows.Count == 203, "足される", 10_000);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(203 - list.VisibleRows, list.TopRow);             // 横スクロールバーが出て 1 行減っても、最後の行が見える
            Assert.Equal(("204", "new ERROR 2"), (results.Rows[202].LineNumberText, results.Rows[202].Text));

            // 前後 1 行を出しているとき: 増えた分も前後付きになる
            results.ContextN = 1;
            await UiHarness.WaitUntil(() => results.Rows.Count == 204, "前後付き", 10_000);
            Append("はなれた行\nはなれた行\nはなれた行\nlast ERROR\n");
            await UiHarness.WaitUntil(() => results.Rows[^1].Text == "last ERROR", "前後付きで足される", 10_000);
            Assert.Equal(["new ERROR 2", "はなれた行", "⋯", "はなれた行", "last ERROR"],
                         results.Rows.Skip(results.Rows.Count - 5).Select(x => x.Text));
            Assert.Equal("208", results.Rows[^1].LineNumberText);

            UiHarness.Find<ToggleButton>(v, "TailToggle").IsChecked = false;
            Append("stopped ERROR\n");
            await Task.Delay(1500);
            Assert.Equal(204, s.SearchHits.Count);
        }
        finally { win?.Close(); w.Close(); }
    }

    [AvaloniaFact]
    public async Task 大量に追記されても画面の流れを長く止めない()
    {
        var (w, v, vm) = await Open();
        try
        {
            var s = vm.Tabs[0].Session;
            await s.StartSearchAsync(new SearchOptions("ERROR"));
            using var results = new FilterResultsViewModel(_ => { }, maxContext: 1) { ContextN = 1 };
            results.SetSession(s);
            UiHarness.Find<ToggleButton>(v, "TailToggle").IsChecked = true;
            Append(string.Concat(Enumerable.Range(0, 400_000).Select(i => i % 4 == 0 ? $"{i} ERROR payload\n" : $"{i} info payload\n")));
            var longest = TimeSpan.Zero;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (s.SearchHits.Count < 100_200 || results.Rows.Count < 400_000)
            {
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"{s.SearchHits.Count} 件・{results.Rows.Count} 行");
                var beat = System.Diagnostics.Stopwatch.StartNew();
                await Task.Delay(5);
                if (beat.Elapsed > longest) longest = beat.Elapsed;
            }
            Assert.True(longest < TimeSpan.FromSeconds(1), $"画面が {longest.TotalMilliseconds:N0} ms 止まった");
        }
        finally { w.Close(); }
    }

    [AvaloniaFact]
    public async Task 追従しているとき消されたら待って同じ名前でできたら開き直す()
    {
        var (w, v, vm) = await Open();
        try
        {
            var old = vm.Tabs[0].Session;
            UiHarness.Find<ToggleButton>(v, "TailToggle").IsChecked = true;

            File.Delete(_path);
            await UiHarness.WaitUntil(() => Banner(v).IsVisible, "帯が出る", 10_000);
            Assert.Equal(FileFollow.Notice(FileChange.Deleted, _path, following: true), BannerText(v));
            Assert.False(UiHarness.Find<Button>(v, "ChangeBannerReload").IsVisible);
            Assert.Same(old, vm.Tabs[0].Session);

            File.WriteAllText(_path, "new 1\n");
            await UiHarness.WaitUntil(() => !ReferenceEquals(old, vm.Tabs[0].Session), "開き直す", 10_000);
            await UiHarness.WaitIndexed(vm.Tabs[0].Session);
            Assert.Equal("new 1", vm.Tabs[0].Session.Document.GetLine(0));
            Assert.True(vm.Tabs[0].Session.IsTailing);
        }
        finally { w.Close(); }
    }

    [AvaloniaFact]
    public async Task ローテーションされたら追従していなくても帯で知らせ開いている方はそのまま見られる()
    {
        var (w, v, vm) = await Open();
        try
        {
            var old = vm.Tabs[0].Session;
            File.Move(_path, _path + ".1");
            File.WriteAllText(_path, "");
            await UiHarness.WaitUntil(() => Banner(v).IsVisible, "帯が出る", 10_000);

            Assert.Equal(FileFollow.Notice(FileChange.Replaced, _path, following: false), BannerText(v));
            Assert.Equal("line 200 ERROR", old.Document.GetLine(199));
            UiHarness.Click(UiHarness.Find<Button>(v, "ChangeBannerClose"));
            Assert.False(Banner(v).IsVisible);
        }
        finally { w.Close(); }
    }
}
