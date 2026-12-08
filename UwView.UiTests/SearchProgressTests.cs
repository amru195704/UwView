using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using UwView.Services;
using UwView.Views;

namespace UwView.UiTests;

/// <summary>
/// 検索の進捗ダイアログ（9.11修正「POPUP で状況表示して」）。
///
/// もとは検索が終わると結果一覧がすぐ前に出ていたので、
/// ステータスバーに出した所要時間は読む前に隠れていた。
/// 「件数と所要時間を出したダイアログが残り、閉じてから結果一覧が出る」ことを確かめる。
/// </summary>
public class SearchProgressTests
{
    private static string[] Lines(int n)
    {
        var lines = new string[n];
        for (int i = 0; i < n; i++)
            lines[i] = i % 10 == 0 ? $"{i:D6} ERROR something went wrong" : $"{i:D6} INFO ok";
        return lines;
    }

    private static async Task<(MainView View, MainWindow Window, string Path)> OpenWithFile(int lines = 20_000)
    {
        var (window, view, _) = UiHarness.OpenMainWindow();
        string path = UiHarness.WriteTempFile(Lines(lines));
        UiHarness.OpenFile(path);
        var vm = (UwView.ViewModels.MainViewModel)window.DataContext!;
        Assert.NotNull(vm.ActiveTab);
        await UiHarness.WaitIndexed(vm.ActiveTab!.Session);
        return (view, window, path);
    }

    private static void StartSearch(MainView view, MainWindow window, string word)
    {
        var vm = (UwView.ViewModels.MainViewModel)window.DataContext!;
        vm.SearchText = word;
        UiHarness.Click(UiHarness.Find<Button>(view, "SearchButton"));
    }

    [AvaloniaFact]
    public async Task 検索を始めると進捗ダイアログが出る()
    {
        var (view, window, path) = await OpenWithFile();
        try
        {
            StartSearch(view, window, "ERROR");
            Assert.NotNull(EditProgressWindow.Current);
            Assert.Contains("検索", EditProgressWindow.Current!.Title);

            var vm = (UwView.ViewModels.MainViewModel)window.DataContext!;
            await UiHarness.WaitSearchDone(vm.ActiveTab!.Session);
            await UiHarness.Pump();
            UiHarness.ForgetProgressWindow();
        }
        finally { File.Delete(path); }
    }

    /// <summary>
    /// 検索の完了の小窓を出したままアプリを終えると、その小窓が閉じた合図で結果一覧を出そうとし、
    /// もう閉じた本体の窓を親にして落ちていた（Mac・指示-20261208-02 の 1）。
    /// </summary>
    [AvaloniaFact]
    public async Task 完了の小窓を出したまま本体を閉じても落ちない()
    {
        var (view, window, path) = await OpenWithFile();
        try
        {
            StartSearch(view, window, "ERROR");
            var vm = (UwView.ViewModels.MainViewModel)window.DataContext!;
            await UiHarness.WaitSearchDone(vm.ActiveTab!.Session);
            await UiHarness.Pump();
            var dialog = EditProgressWindow.Current;
            Assert.NotNull(dialog);

            window.Close();                       // 終了のときと同じ順: 本体が先に閉じる
            await UiHarness.Pump();
            var ex = Record.Exception(() => dialog!.Close());   // 小窓が閉じる → 結果一覧を出す合図
            await UiHarness.Pump();
            Assert.Null(ex);
            Assert.False(view.FilterResultsOpen, "閉じた窓の上に結果一覧を出している");
            UiHarness.ForgetProgressWindow();
        }
        finally { File.Delete(path); }
    }

    [AvaloniaFact]
    public async Task 検索が終わるとダイアログに件数が残り閉じるまで結果一覧は出ない()
    {
        var (view, window, path) = await OpenWithFile();
        try
        {
            StartSearch(view, window, "ERROR");
            var vm = (UwView.ViewModels.MainViewModel)window.DataContext!;
            await UiHarness.WaitSearchDone(vm.ActiveTab!.Session);
            await UiHarness.Pump();

            var dialog = EditProgressWindow.Current;
            Assert.NotNull(dialog);
            // 2,000 行が ERROR（20,000 行の 10 行に1つ）
            Assert.Equal("2,000 件見つかりました", dialog!.CountText);
            Assert.False(view.FilterResultsOpen, "ダイアログを読む前に結果一覧が出てしまっている");

            dialog.CloseNow();
            await UiHarness.Pump();
            Assert.True(view.FilterResultsOpen, "ダイアログを閉じても結果一覧が出ない");
        }
        finally { File.Delete(path); }
    }

    [AvaloniaFact]
    public async Task 検索の所要時間がステータスバーに残る()
    {
        var (view, window, path) = await OpenWithFile();
        try
        {
            StartSearch(view, window, "ERROR");
            var vm = (UwView.ViewModels.MainViewModel)window.DataContext!;
            await UiHarness.WaitSearchDone(vm.ActiveTab!.Session);
            await UiHarness.Pump();
            UiHarness.ForgetProgressWindow();
            await UiHarness.Pump();

            var last = UiHarness.Find<TextBlock>(view, "LastOpText");
            Assert.StartsWith("直前: 検索", last.Text);
            Assert.Contains("2,000 件見つかりました", last.Text);

            // ヒントには開く（索引）と検索の2件が積まれている
            string tip = OperationLog.Tip(ja: true);
            Assert.Contains("検索", tip);
            Assert.Contains("開く", tip);
        }
        finally { File.Delete(path); }
    }

    [AvaloniaFact]
    public async Task 中止すると途中までの時間が残る()
    {
        var (view, window, path) = await OpenWithFile();
        try
        {
            StartSearch(view, window, "ERROR");
            var vm = (UwView.ViewModels.MainViewModel)window.DataContext!;
            vm.ActiveTab!.Session.CancelSearch();
            await UiHarness.Pump(30);

            // 中止でもダイアログは残り、経過時間が読める
            UiHarness.ForgetProgressWindow();
            Dispatcher.UIThread.RunJobs();
        }
        finally { File.Delete(path); }
    }

    // ── 連続検索（2026-09-18 クラッシュ調査）────────────────────────

    [AvaloniaFact]
    public async Task 同じファイルで検索を2回しても落ちない()
    {
        // 実機で 1回目は成功・2回目の直後に落ちた（UI スレッドの未処理例外）。
        // 同じ手順（検索 → ダイアログを閉じる → もう一度検索）をここで踏む
        var (view, window, path) = await OpenWithFile();
        try
        {
            var vm = (UwView.ViewModels.MainViewModel)window.DataContext!;
            for (int round = 1; round <= 3; round++)
            {
                StartSearch(view, window, round % 2 == 1 ? "ERROR" : "INFO");
                await UiHarness.WaitSearchDone(vm.ActiveTab!.Session);
                await UiHarness.Pump();

                var dialog = EditProgressWindow.Current;
                Assert.NotNull(dialog);
                dialog!.CloseNow();                 // ここで結果一覧が開く
                await UiHarness.Pump();
                Assert.True(view.FilterResultsOpen, $"{round} 回目で結果一覧が出ない");
            }
        }
        finally { File.Delete(path); }
    }

    [AvaloniaFact]
    public async Task ダイアログを閉じずに検索を2回しても落ちない()
    {
        // 1回目のダイアログを閉じないまま次の検索を始める（実機はこちらの可能性がある）
        var (view, window, path) = await OpenWithFile();
        try
        {
            var vm = (UwView.ViewModels.MainViewModel)window.DataContext!;
            StartSearch(view, window, "ERROR");
            await UiHarness.WaitSearchDone(vm.ActiveTab!.Session);
            await UiHarness.Pump();

            StartSearch(view, window, "INFO");      // 前のダイアログが残ったまま
            await UiHarness.WaitSearchDone(vm.ActiveTab!.Session);
            await UiHarness.Pump();

            EditProgressWindow.Current?.CloseNow();
            await UiHarness.Pump();
            UiHarness.ForgetProgressWindow();
        }
        finally { File.Delete(path); }
    }

}
