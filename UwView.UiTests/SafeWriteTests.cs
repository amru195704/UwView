using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using UwView.Services;
using UwView.Views;

namespace UwView.UiTests;

/// <summary>
/// 利用者が選んだファイルへの書き出し: 一時ファイルに書いてから入れ替える。
/// 途中で失敗・中止しても、切れたファイルを残さず、元から有ったファイルもそのまま。
/// 書けなかったときは、本体の窓は閉じずに理由を出す。
/// </summary>
public class SafeWriteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "uvf-safewrite-" + Guid.NewGuid().ToString("N"));

    public SafeWriteTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string Existing(string name = "out.txt")
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, "previous\n");
        return path;
    }

    private string[] Others(string keep) => [.. Directory.GetFiles(_dir).Select(Path.GetFileName).Where(n => n != keep)!];

    private static Func<Stream, Task> Lines(int n, int failAt = -1, bool cancel = false) => async stream =>
    {
        await using var w = new StreamWriter(stream, new UTF8Encoding(false));
        for (int i = 0; i < n; i++)
        {
            if (i == failAt) throw cancel ? new OperationCanceledException() : new IOException("書けません", 28);
            await w.WriteLineAsync($"line {i}");
        }
    };

    [AvaloniaFact]
    public async Task 書き終えると入れ替わり一時ファイルは残らない()
    {
        string path = Existing();
        var r = await SafeWrite.ToAsync(path, null, Lines(50_000));
        Assert.True(r.Saved);
        Assert.Equal(50_000, File.ReadAllLines(path).Length);
        Assert.Empty(Others("out.txt"));
        Assert.False(PendingWrites.Any);
    }

    [AvaloniaTheory, InlineData(false), InlineData(true)]
    public async Task 途中で失敗や中止をすると元のファイルのまま(bool cancel)
    {
        string path = Existing();
        int failures = PendingWrites.FailureCount;
        var r = await SafeWrite.ToAsync(path, null, Lines(50_000, failAt: 30_000, cancel));
        Assert.Equal(cancel ? SafeWrite.Outcome.Cancelled : SafeWrite.Outcome.Failed, r.Outcome);
        Assert.Equal("previous\n", File.ReadAllText(path));
        Assert.Empty(Others("out.txt"));
        Assert.Equal(cancel ? failures : failures + 1, PendingWrites.FailureCount);
        Assert.False(PendingWrites.Any);
    }

    [AvaloniaFact]
    public async Task 無かったファイルは失敗しても作らない()
    {
        string path = Path.Combine(_dir, "new.txt");
        var r = await SafeWrite.ToAsync(path, null, Lines(10_000, failAt: 5_000));
        Assert.False(r.Saved);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [AvaloniaFact]
    public void ディスクがいっぱいの理由は空きが足りないと書き一時ファイルの名前を出さない()
    {
        foreach (int code in new[] { 28, unchecked((int)0x80070070) })
        {
            string m = SafeWrite.Message(new IOException("No space left on device : '/x/.out.txt.1234.uwtmp'", code), "/x/out.txt");
            Assert.True(m.Contains("ディスクの空き") || m.Contains("disk space"), m);
            Assert.DoesNotContain("uwtmp", m);
            Assert.Contains("/x/out.txt", m);
        }
    }

    [AvaloniaFact]
    public async Task リンクならリンクの先を入れ替え許可も引き継ぐ()
    {
        if (OperatingSystem.IsWindows()) return;
        string real = Existing("real.txt");
        File.SetUnixFileMode(real, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        string link = Path.Combine(_dir, "link.txt");
        File.CreateSymbolicLink(link, real);
        var r = await SafeWrite.ToAsync(link, null, Lines(3));
        Assert.True(r.Saved);
        Assert.NotNull(new FileInfo(link).LinkTarget);
        Assert.Equal(3, File.ReadAllLines(real).Length);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(real));
    }

    [AvaloniaFact]
    public async Task 置き場所が分からないときは今までどおり直接書く()
    {
        var ms = new MemoryStream();
        var r = await SafeWrite.ToAsync(null, () => Task.FromResult<Stream>(new KeepOpen(ms)), Lines(3));
        Assert.True(r.Saved);
        Assert.Equal("line 0\nline 1\nline 2\n", Encoding.UTF8.GetString(ms.ToArray()).Replace("\r\n", "\n"));
    }

    [AvaloniaFact]
    public async Task 書けなかったら本体の窓は閉じずに理由を出す()
    {
        var (window, _, vm) = UiHarness.OpenMainWindow();
        var writing = PendingWrites.Begin();
        window.Close();
        Assert.True(window.IsVisible, "書いている途中に閉じた");
        PendingWrites.ReportFailure("ディスクの空きが足りません。");
        writing.Dispose();
        await UiHarness.Pump();
        await UiHarness.Pump();
        Assert.True(window.IsVisible, "書けなかったのに閉じた");
        Assert.Contains("閉じるのをやめました", vm.Notice);
        Assert.Contains("空きが足りません", vm.Notice);

        window.Close();                                     // 利用者がもう一度閉じれば閉じる
        Assert.False(window.IsVisible);
    }

    [AvaloniaFact]
    public async Task 書けたら待っていた本体の窓は閉じる()
    {
        var (window, _, _) = UiHarness.OpenMainWindow();
        var writing = PendingWrites.Begin();
        window.Close();
        Assert.True(window.IsVisible);
        writing.Dispose();
        await UiHarness.WaitUntil(() => !window.IsVisible, "書き終えたら閉じる");
    }

    [AvaloniaFact]
    public async Task 検索結果を書けない所へ保存すると理由の窓を出す()
    {
        var (window, view, vm) = UiHarness.OpenMainWindow();
        string log = Path.Combine(_dir, "a.log");
        File.WriteAllText(log, string.Concat(Enumerable.Range(0, 2_000).Select(i => $"{i:D6} {(i % 10 == 0 ? "ERROR" : "INFO")} line\n")));
        UiHarness.OpenFile(log);
        await UiHarness.WaitIndexed(vm.ActiveTab!.Session);
        vm.SearchText = "ERROR";
        UiHarness.Find<Button>(view, "SearchButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await UiHarness.WaitSearchDone(vm.ActiveTab!.Session);
        await UiHarness.Pump();
        EditProgressWindow.Current?.Close();
        await UiHarness.WaitUntil(() => window.OwnedWindows.OfType<FilterResultsWindow>().Any(), "結果一覧");
        var results = window.OwnedWindows.OfType<FilterResultsWindow>().Single();
        await UiHarness.WaitUntil(() => results.ViewModel.Rows.Count == 200, "結果の行");

        string path = Path.Combine(_dir, "no-such-folder", "out.txt");
        var saving = results.InnerView.SaveAllAsync(path, () => throw new InvalidOperationException("直接は書かない"));
        await UiHarness.WaitUntil(() => results.OwnedWindows.Any(w => w.Title is "保存できませんでした" or "Could not save"), "理由の窓");
        foreach (var w in results.OwnedWindows.ToList()) w.Close();
        await saving;
        Assert.False(File.Exists(path));
        Assert.False(PendingWrites.Any);
    }

    private sealed class KeepOpen(Stream inner) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    }
}
