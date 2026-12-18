using System.IO.Compression;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using UwView.Core;
using UwView.Services;
using UwView.ViewModels;
using UwView.Views;

namespace UwView.UiTests;

/// <summary>
/// 本体の窓を閉じたあとに、進捗ダイアログを残さない（残るとプログラムが終わらない）。
/// 終了（Cmd+Q など）は、本体 → ダイアログの順に閉じようとするので、<see cref="Quit"/> で同じ順に閉じる。
/// </summary>
public class CloseMainWindowTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "uvf-close-" + Guid.NewGuid().ToString("N"));

    public CloseMainWindowTests() { Directory.CreateDirectory(_dir); UiHarness.ForgetProgressWindow(); }

    public void Dispose()
    {
        CompressedOpenDialog.AskOverride = null;
        CompressedOpenDialog.NoticeOverride = null;
        UiHarness.ForgetProgressWindow();
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static string Text(int n) => string.Concat(Enumerable.Range(0, n).Select(i => $"{i:D6} {(i % 10 == 0 ? "ERROR" : "INFO")} line\n"));

    private string Write(string name, int lines = 20_000)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, Text(lines));
        return path;
    }

    private string WriteGz(string name, int lines = 20_000)
    {
        string path = Path.Combine(_dir, name);
        using var z = new GZipStream(File.Create(path), CompressionLevel.Fastest);
        z.Write(Encoding.UTF8.GetBytes(Text(lines)));
        return path;
    }

    private async Task<(MainWindow Window, MainView View, MainViewModel Vm)> OpenAsync(bool indexed = true)
    {
        var (window, view, vm) = UiHarness.OpenMainWindow();
        UiHarness.OpenFile(Write("a.log"));
        if (indexed) await UiHarness.WaitIndexed(vm.ActiveTab!.Session);
        return (window, view, vm);
    }

    /// <summary>検索を始める。終わりの知らせは画面のスレッドに積まれるので、次に待つまでは必ず「実行中」のまま。</summary>
    private static EditProgressWindow Search(MainView view, MainViewModel vm, string word = "ERROR")
    {
        vm.SearchText = word;
        UiHarness.Find<Button>(view, "SearchButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.True(vm.ActiveTab!.Session.IsSearching);
        return EditProgressWindow.Current!;
    }

    private static void Close(MainWindow window, bool quit)
    {
        var dialog = EditProgressWindow.Current;
        window.Close();
        if (quit) dialog?.Close();   // 実行中は断られ、「中止」になる
    }

    private static Task Gone(string what) => UiHarness.WaitUntil(() => EditProgressWindow.Current is null, what, 10_000);

    [AvaloniaTheory, InlineData(false), InlineData(true)]
    public async Task 検索が終わった窓は本体と一緒に閉じる(bool quit)
    {
        var (window, view, vm) = await OpenAsync();
        Search(view, vm);
        await UiHarness.WaitSearchDone(vm.ActiveTab!.Session);
        await UiHarness.Pump();
        Assert.Contains("2,000", EditProgressWindow.Current!.CountText);

        Close(window, quit);
        await Gone("終わった窓が閉じる");
        Assert.False(view.FilterResultsOpen);
    }

    [AvaloniaTheory, InlineData(false), InlineData(true)]
    public async Task 検索の途中で本体を閉じても窓が残らない(bool quit)
    {
        var (window, view, vm) = await OpenAsync();
        Search(view, vm);
        Close(window, quit);
        await Gone("検索の窓が閉じる");
        Assert.False(view.FilterResultsOpen);
    }

    [AvaloniaFact]
    public async Task 本体を閉じたら見せる先の無い検索は止める()
    {
        var (window, view, vm) = UiHarness.OpenMainWindow();
        UiHarness.OpenFile(Write("big.log", 2_000_000));
        var session = vm.ActiveTab!.Session;
        await UiHarness.WaitIndexed(session);
        vm.SearchIsRegex = vm.SearchIgnoreCase = true;       // 止める前に終わらないよう、時間のかかる式にする
        Search(view, vm, "(x|e)r+o*r+[a-z]* +(line|none)");
        window.Close();
        await Gone("検索の窓が閉じる");
        Assert.True(session.SearchProgress < 1 && session.SearchHits.Count < 200_000, "検索を最後まで続けている");
    }

    [AvaloniaTheory, InlineData(false), InlineData(true)]
    public async Task 検索を中止したあとに本体を閉じても窓が残らない(bool quit)
    {
        var (window, view, vm) = await OpenAsync();
        Search(view, vm).Close();                       // 実行中の × は中止
        await UiHarness.WaitUntil(() => !vm.ActiveTab!.Session.IsSearching, "検索が止まる");
        await UiHarness.Pump();
        Assert.NotNull(EditProgressWindow.Current);     // 中止でも結果と時間は残して読める（今までどおり）
        Close(window, quit);
        await Gone("中止した窓が閉じる");
    }

    [AvaloniaTheory, InlineData(false), InlineData(true)]
    public async Task 開いた直後に閉じても何も残らない(bool quit)
    {
        var (window, _, _) = await OpenAsync(indexed: false);
        Close(window, quit);
        await UiHarness.Pump();
        Assert.False(window.IsVisible);
        Assert.Null(EditProgressWindow.Current);
    }

    [AvaloniaFact]
    public async Task 検索の途中でタブを替えても窓が終わり件数が読める()
    {
        var (_, view, vm) = await OpenAsync();
        var first = vm.ActiveTab!;
        var dialog = Search(view, vm);
        UiHarness.OpenFile(Write("b.log", 10));
        Assert.NotSame(first, vm.ActiveTab);
        await UiHarness.WaitSearchDone(first.Session);
        await UiHarness.Pump();

        Assert.Equal("2,000 件見つかりました", dialog.CountText);
        dialog.Close();                                  // 「閉じる」「×」で閉じられる
        await UiHarness.Pump();
        Assert.Null(EditProgressWindow.Current);
        Assert.False(view.FilterResultsOpen, "ほかのタブを見ているのに結果一覧が出た");
    }

    [AvaloniaFact]
    public async Task 検索の途中で元のタブへ戻れば今までどおり結果一覧が出る()
    {
        var (_, view, vm) = await OpenAsync();
        var first = vm.ActiveTab!;
        UiHarness.OpenFile(Write("b.log", 10));
        var second = vm.ActiveTab!;
        vm.ActiveTab = first;
        var dialog = Search(view, vm);
        vm.ActiveTab = second;
        vm.ActiveTab = first;
        await UiHarness.WaitSearchDone(first.Session);
        await UiHarness.Pump();
        dialog.Close();
        await UiHarness.Pump();
        Assert.True(view.FilterResultsOpen);
    }

    [AvaloniaFact]
    public async Task 検索の途中でタブを閉じると窓も閉じる()
    {
        var (_, view, vm) = await OpenAsync();
        Search(view, vm);
        vm.RequestClose(vm.ActiveTab!);
        await Gone("タブを閉じると窓が閉じる");
    }

    [AvaloniaFact]
    public async Task 検索の途中で検索を消すと窓も閉じる()
    {
        var (_, view, vm) = await OpenAsync();
        Search(view, vm);
        vm.SearchText = "";
        UiHarness.Click(UiHarness.Find<Button>(view, "SearchButton"));   // 空の欄で検索＝消す
        await Gone("検索を消すと窓が閉じる");
    }

    [AvaloniaFact]
    public async Task 前の検索の窓を後から閉じても次の検索の窓は終わる()
    {
        var (_, view, vm) = await OpenAsync();
        var old = Search(view, vm);
        await UiHarness.WaitSearchDone(vm.ActiveTab!.Session);
        await UiHarness.Pump();

        var next = Search(view, vm, "INFO");
        old.Close();
        await UiHarness.WaitSearchDone(vm.ActiveTab!.Session);
        await UiHarness.Pump();
        Assert.Equal("18,000 件見つかりました", next.CountText);
    }

    // ── 圧縮の展開 ──

    private async Task<(MainWindow Window, MainViewModel Vm, string Gz, Task Opening)> ExpandingAsync()
    {
        CompressedOpenDialog.AskOverride = (_, _) => Task.FromResult(CompressedOpenMethod.Expand);
        var (window, view, vm) = UiHarness.OpenMainWindow();
        string gz = WriteGz("c.log.gz", 200_000);
        var opening = view.OpenPathsAsync([gz]);
        var wait = System.Diagnostics.Stopwatch.StartNew();
        while (EditProgressWindow.Current is null && wait.Elapsed.TotalSeconds < 10) { await Task.Delay(1); }
        Assert.NotNull(EditProgressWindow.Current);
        Assert.False(opening.IsCompleted);
        return (window, vm, gz, opening);
    }

    [AvaloniaFact]
    public async Task 展開の途中で本体だけ閉じると最後まで書いてから窓が閉じる()
    {
        var (window, vm, gz, opening) = await ExpandingAsync();
        window.Close();
        await Gone("展開の窓が閉じる");
        await opening;
        Assert.Equal(Text(200_000), File.ReadAllText(CompressedInput.DerivePlainPath(gz)));
        Assert.Empty(vm.Tabs);                           // 閉じた本体に新しいタブを作らない
    }

    [AvaloniaFact]
    public async Task 展開の途中で終了すると書きかけを残さない()
    {
        var (window, _, gz, opening) = await ExpandingAsync();
        Close(window, quit: true);
        await Gone("展開の窓が閉じる");
        await opening;
        Assert.Equal([gz], Directory.GetFiles(_dir));
    }

    [AvaloniaFact]
    public async Task 書けないフォルダーの展開は理由を出して窓が終わる()
    {
        if (OperatingSystem.IsWindows()) return;
        CompressedOpenDialog.AskOverride = (_, _) => Task.FromResult(CompressedOpenMethod.Expand);
        var notices = new List<string>();
        CompressedOpenDialog.NoticeOverride = notices.Add;
        var (window, view, _) = UiHarness.OpenMainWindow();
        string gz = WriteGz("c.log.gz");
        File.SetUnixFileMode(_dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        await view.OpenPathsAsync([gz]);
        await UiHarness.Pump();
        Assert.Contains("展開できませんでした", Assert.Single(notices));
        window.Close();
        await Gone("失敗した窓が閉じる");
    }

    // ── ファイルへの保存 ──

    /// <summary>1 回書くごとに待つ出力先（大きな保存の代わり）。</summary>
    private sealed class SlowFile(string path) : FileStream(path, FileMode.Create)
    {
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(50, ct);
            await base.WriteAsync(buffer, ct);
        }
    }

    [AvaloniaTheory, InlineData(false), InlineData(true)]
    public async Task 検索結果の保存の途中で閉じても最後まで書いてから閉じる(bool selected)
    {
        var (window, view, vm) = await OpenAsync();
        Search(view, vm);
        await UiHarness.WaitSearchDone(vm.ActiveTab!.Session);
        await UiHarness.Pump();
        EditProgressWindow.Current!.Close();
        await UiHarness.WaitUntil(() => window.OwnedWindows.OfType<FilterResultsWindow>().Any(), "結果一覧");
        var results = window.OwnedWindows.OfType<FilterResultsWindow>().Single();
        await UiHarness.WaitUntil(() => results.ViewModel.Rows.Count == 2_000, "結果の行");

        string path = Path.Combine(_dir, "out.txt");
        Func<Task<Stream>> open = () => Task.FromResult<Stream>(new SlowFile(path));
        var saving = selected ? results.InnerView.SaveRowsAsync([.. results.ViewModel.Rows], open) : results.InnerView.SaveAllAsync(open);
        Assert.True(PendingWrites.Any);

        window.Close();
        Assert.True(window.IsVisible, "保存の途中で本体が閉じた");
        Assert.Contains("保存しています", vm.Notice);
        window.Close();                                  // もう一度押しても待つ
        Assert.True(window.IsVisible);

        await UiHarness.WaitUntil(() => !window.IsVisible, "保存が終わると閉じる");
        await saving;
        Assert.False(PendingWrites.Any);
        Assert.Equal(2_000, File.ReadAllLines(path).Length);
    }
}
