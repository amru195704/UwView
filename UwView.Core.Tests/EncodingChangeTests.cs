using System.Text;
using static UwView.Core.DocumentSession;

namespace UwView.Core.Tests;

/// <summary>
/// 文字コードを後から替えたとき、行の分け方が変わるなら（UTF-16 へ・UTF-16 から・LE と BE）、改行を判定し直して行の索引を作り直す。
/// 中止したら前のまま残し、行で持っている物（位置・ブックマーク・検索）は古い行を指さない。
/// </summary>
public class EncodingChangeTests
{
    private static readonly UnicodeEncoding Le = new(false, true), Be = new(true, true);
    private static readonly UTF8Encoding Utf8 = new(false);
    private static readonly Encoding EucJp = CodePagesEncodingProvider.Instance.GetEncoding(51932)!;

    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>止めておける読み取り元（<see cref="Gate"/> を閉じると、非同期の読みがそこで待つ）。</summary>
    private sealed class GatedSource(byte[] data) : IByteSource
    {
        public byte[] Data = data;
        public TaskCompletionSource? Gate;
        public bool Fail;
        public int AsyncReads;
        public long Length => Data.Length;
        public int Read(long offset, Span<byte> buffer)
        {
            if (Fail) throw new IOException("読めない");
            if (offset >= Data.Length) return 0;
            int n = (int)Math.Min(buffer.Length, Data.Length - offset);
            Data.AsSpan((int)offset, n).CopyTo(buffer);
            return n;
        }
        public async ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken ct = default)
        {
            Interlocked.Increment(ref AsyncReads);
            if (Gate is { } gate) await gate.Task.WaitAsync(ct);
            return Read(offset, buffer.Span);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static string[] Texts(int count) => [.. Enumerable.Range(0, count).Select(i => i % 7 == 0 ? $"{i} 《上》 ERROR 不」" : $"{i} 普通の行 Ċč")];

    private static async Task<List<string>> ReadAll(DocumentSession s)
    {
        var list = new List<string>();
        for (long i = 0; i < s.Index!.TotalLines; i++) list.Add((await s.Document.GetLineAsync(i))!);
        return list;
    }

    private static async Task AssertLines(string[] expected, DocumentSession s)
    {
        Assert.Equal(expected, await ReadAll(s));
        var page = s.Document.GetPageWithOffsets(s.Document.BomLength, expected.Length + 5);      // 索引を使わない読み方も同じ
        Assert.Equal(expected, page.Select(p => p.Text));
        for (int i = 0; i < expected.Length; i += 97) Assert.Equal(page[i].Offset, s.Document.LineStartOffset(i));
    }

    public static TheoryData<bool, string> Kinds()
    {
        var data = new TheoryData<bool, string>();
        foreach (bool big in new[] { false, true })
            foreach (string nl in new[] { "\n", "\r\n", "\r" }) data.Add(big, nl);
        return data;
    }

    [Theory, MemberData(nameof(Kinds))]
    public async Task BOMの無いUTF16を手で選ぶと行が正しく分かれ_戻すと元に戻る(bool big, string nl)
    {
        var texts = Texts(1000);
        await using var s = await CreateAsync("a.log", new GatedSource((big ? Be : Le).GetBytes(string.Concat(texts.Select(t => t + nl)))));
        await s.BuildIndexAsync();
        Assert.True(s.DetectedEncoding.Encoding.CodePage is 65001 or 932);   // BOM が無いので 1 バイトの文字コードと判定される（前と同じ）
        var before = await ReadAll(s);

        Assert.Equal(EncodingChange.Rebuilt, (await s.ChangeEncodingAsync(big ? Be : Le)).Outcome);
        await AssertLines(texts, s);
        Assert.Equal(ViewMode.Line, s.Mode);

        Assert.Equal(EncodingChange.Rebuilt, (await s.ChangeEncodingAsync(s.DetectedEncoding.Encoding)).Outcome);
        Assert.Equal(before, await ReadAll(s));
    }

    [Theory, MemberData(nameof(Kinds))]
    public async Task LEとBEを替えても行が正しく分かれる(bool big, string nl)
    {
        var texts = Texts(300);
        Encoding right = big ? Be : Le, wrong = big ? Le : Be;
        await using var s = await CreateAsync("a.log", new GatedSource(right.GetBytes(string.Join(nl, texts))));
        await s.BuildIndexAsync();
        Assert.Equal(EncodingChange.Rebuilt, (await s.ChangeEncodingAsync(wrong)).Outcome);
        Assert.Equal(EncodingChange.Rebuilt, (await s.ChangeEncodingAsync(right)).Outcome);
        await AssertLines(texts, s);
    }

    [Fact]
    public async Task BOMのあるUTF16をUTF8に替えて戻しても元の行に戻る()
    {
        var texts = Texts(300);
        await using var s = await CreateAsync("a.log", new GatedSource([.. Le.GetPreamble(), .. Le.GetBytes(string.Join("\r", texts))]));
        await s.BuildIndexAsync();
        await AssertLines(texts, s);
        Assert.Equal(EncodingChange.Rebuilt, (await s.ChangeEncodingAsync(Utf8)).Outcome);
        Assert.Equal(EncodingChange.Rebuilt, (await s.ChangeEncodingAsync(s.DetectedEncoding.Encoding)).Outcome);
        await AssertLines(texts, s);
    }

    [Fact]
    public async Task 行の分け方が変わらない切り替えはその場で終わり_読み直さない()
    {
        var src = new GatedSource(EncodingDetector.ShiftJis.GetBytes(string.Join("\r\n", Texts(500).Select(t => t.Replace("Ċč", "")))));
        await using var s = await CreateAsync("a.log", src);
        await s.BuildIndexAsync();
        var (doc, index) = (s.Document, s.Index);
        await s.StartSearchAsync(new SearchOptions("ERROR"));
        int hits = s.SearchHits.Count;
        Assert.NotEqual(0, hits);
        int reads = src.AsyncReads;
        foreach (var enc in new Encoding[] { Utf8, EucJp, EncodingDetector.ShiftJis, Utf8 })
        {
            var task = s.ChangeEncodingAsync(enc, () => Assert.Fail("作り直しを始めた"));
            Assert.True(task.IsCompleted);
            Assert.Equal(EncodingChange.Applied, (await task).Outcome);
            Assert.Same(enc, s.Document.Encoding);
        }
        Assert.Equal(reads, src.AsyncReads);
        Assert.Same(doc, s.Document);
        Assert.Same(index, s.Index);
        Assert.Equal(hits, s.SearchHits.Count);
    }

    [Fact]
    public async Task 作り直しの途中は前のまま見え_中止すると全部前のまま残る()
    {
        var src = new GatedSource(Le.GetBytes(string.Join("\r", Texts(3000))));
        await using var s = await CreateAsync("a.log", src);
        await s.BuildIndexAsync();
        await s.StartSearchAsync(new SearchOptions("3"));
        s.TopLine = Math.Min(2, s.Index!.TotalLines - 1);
        s.ToggleBookmark(s.Document.LineStartOffset(s.TopLine));
        var state = (s.Document, s.Index, s.Document.Encoding, s.Newline, s.TopLine, s.TopByteOffset, s.Mode, Hits: s.SearchHits.ToArray(), Marks: s.Bookmarks.ToArray(), s.ActiveSearch);

        void AssertSame()
        {
            Assert.Same(state.Document, s.Document);
            Assert.Same(state.Index, s.Index);
            Assert.Same(state.Encoding, s.Document.Encoding);
            Assert.Equal((state.Newline, state.TopLine, state.TopByteOffset, state.Mode), (s.Newline, s.TopLine, s.TopByteOffset, s.Mode));
            Assert.Equal(state.Hits, s.SearchHits);
            Assert.Equal(state.Marks, s.Bookmarks);
            Assert.Same(state.ActiveSearch, s.ActiveSearch);
        }

        src.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool started = false;
        var change = s.ChangeEncodingAsync(Le, () => started = true);
        await Task.Delay(50);
        Assert.True(started);
        Assert.False(change.IsCompleted);
        AssertSame();
        s.CancelEncodingChange();
        Assert.Equal(EncodingChange.Cancelled, (await change).Outcome);
        AssertSame();

        src.Gate = null;                                                     // 中止の後も、もう一度替えられる
        Assert.Equal(EncodingChange.Rebuilt, (await s.ChangeEncodingAsync(Le)).Outcome);
        await AssertLines(Texts(3000), s);
    }

    [Fact]
    public async Task 読めなければ前のまま残る()
    {
        var src = new GatedSource(Le.GetBytes(string.Join("\n", Texts(50))));
        await using var s = await CreateAsync("a.log", src);
        await s.BuildIndexAsync();
        var doc = s.Document;
        src.Fail = true;
        Assert.Equal(EncodingChange.Failed, (await s.ChangeEncodingAsync(Le)).Outcome);
        Assert.Same(doc, s.Document);
    }

    [Fact]
    public async Task 続けて何度も切り替えると最後の物だけが効く()
    {
        var texts = Texts(2000);
        var src = new GatedSource(Be.GetBytes(string.Join("\n", texts)));
        await using var s = await CreateAsync("a.log", src);
        await s.BuildIndexAsync();
        src.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = s.ChangeEncodingAsync(Le);
        var second = s.ChangeEncodingAsync(Be);
        var third = s.ChangeEncodingAsync(Le);
        var last = s.ChangeEncodingAsync(Be);
        src.Gate.SetResult();
        foreach (var t in new[] { first, second, third }) Assert.Equal(EncodingChange.Superseded, (await t).Outcome);
        Assert.Equal(EncodingChange.Rebuilt, (await last).Outcome);
        await AssertLines(texts, s);

        // 途中で前の文字コードへ戻したら、作り直しをやめて前のまま
        var doc = s.Document;
        src.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var away = s.ChangeEncodingAsync(Le);
        Assert.Equal(EncodingChange.Applied, (await s.ChangeEncodingAsync(Be)).Outcome);
        src.Gate.SetResult();
        Assert.Equal(EncodingChange.Superseded, (await away).Outcome);
        Assert.Same(doc, s.Document);
        await AssertLines(texts, s);
    }

    [Fact]
    public async Task 初めの索引を作っている途中でも替えられる()
    {
        var texts = Texts(2000);
        var src = new GatedSource(Le.GetBytes(string.Join("\r\n", texts)));
        await using var s = await CreateAsync("a.log", src);
        int completed = 0;
        s.IndexCompleted += (_, _) => completed++;
        src.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var indexing = s.BuildIndexAsync();
        var change = s.ChangeEncodingAsync(Le);
        src.Gate.SetResult();
        src.Gate = null;
        await indexing;
        Assert.Equal(EncodingChange.Rebuilt, (await change).Outcome);
        Assert.InRange(completed, 1, 2);
        await AssertLines(texts, s);
        Assert.False(s.IsIndexing);
    }

    [Fact]
    public async Task 検索の途中で替えると_前の結果は残らず_後から足されもしない()
    {
        var texts = Texts(4000);
        var src = new GatedSource(Le.GetBytes(string.Join("\n", texts)));
        await using var s = await CreateAsync("a.log", src);
        await s.BuildIndexAsync();
        src.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new SearchOptions("E");
        var search = s.StartSearchAsync(options);
        var change = s.ChangeEncodingAsync(Le);
        src.Gate.SetResult();
        src.Gate = null;
        var (outcome, was) = await change;
        await search;
        Assert.Equal(EncodingChange.Rebuilt, outcome);
        Assert.Equal(options, was);
        Assert.Empty(s.SearchHits);
        Assert.Null(s.ActiveSearch);
        Assert.False(s.IsSearching);

        await s.StartSearchAsync(new SearchOptions("ERROR"));              // 探し直すと、新しい行の行頭で返る
        Assert.Equal(texts.Select((t, i) => (t, i)).Where(x => x.t.Contains("ERROR")).Select(x => s.Document.LineStartOffset(x.i)), s.SearchHits);
    }

    [Theory, MemberData(nameof(Kinds))]
    public async Task 見ている位置とブックマークは_同じ中身のある行に移る(bool big, string nl)
    {
        var texts = Texts(2000);
        var enc = big ? Be : Le;
        await using var s = await CreateAsync("a.log", new GatedSource(enc.GetBytes(string.Join(nl, texts))));
        await s.BuildIndexAsync();
        long total = s.Index!.TotalLines;
        long[] lines = [0, total / 3, total / 2, total - 1];
        s.SetBookmarks(lines.Select(s.Document.LineStartOffset));
        long[] old = [.. s.Bookmarks];
        s.TopLine = total / 2;
        long top = s.Document.LineStartOffset(s.TopLine);
        await s.ChangeEncodingAsync(enc);

        long[] starts = [.. Enumerable.Range(0, texts.Length).Select(i => s.Document.LineStartOffset(i))];
        long LineOf(long offset) => starts.Last(x => x <= offset + (offset - s.Document.BomLength) % 2);
        Assert.Equal(old.Select(LineOf).Distinct(), s.Bookmarks);
        Assert.All(s.Bookmarks, b => Assert.Contains(b, starts));
        Assert.Equal(LineOf(top), s.Document.LineStartOffset(s.TopLine));
        Assert.Equal(LineOf(top), s.TopByteOffset);
        foreach (long at in new[] { 0, 1, 2, 3, 41, 999, 1000, 1001, old[2], s.Source.Length - 1, s.Source.Length })
        {
            long expected = LineOf(Math.Min(at, s.Source.Length - 2));
            Assert.Equal(expected, s.Document.LineStartContaining(at));
            Assert.Equal(expected, (await s.Document.LineContainingAsync(at))!.Value.Offset);
        }
    }

    [Fact]
    public async Task 空のファイルと1文字だけのファイルでも替えられる()
    {
        foreach (byte[] data in new byte[][] { [], [0x41], [0x41, 0], [0x0A], [0x0A, 0], [0x0D, 0, 0x0A] })
        {
            await using var s = await CreateAsync("a.log", new GatedSource(data));
            await s.BuildIndexAsync();
            if (s.Index!.TotalLines > 0) s.ToggleBookmark(0);
            Assert.Equal(EncodingChange.Rebuilt, (await s.ChangeEncodingAsync(Le)).Outcome);
            await ReadAll(s);
            Assert.Equal(EncodingChange.Rebuilt, (await s.ChangeEncodingAsync(Be)).Outcome);
            await ReadAll(s);
            Assert.Equal(EncodingChange.Rebuilt, (await s.ChangeEncodingAsync(Utf8)).Outcome);
            await ReadAll(s);
        }
    }

    [Fact]
    public async Task 追従の途中で替えても_追記された行まで正しく並ぶ()
    {
        string path = Path.Combine(Path.GetTempPath(), $"enc-{Guid.NewGuid():N}.log");
        var texts = Texts(3000).ToList();
        await File.WriteAllBytesAsync(path, Le.GetBytes(string.Concat(texts.Select(t => t + "\r\n"))));
        try
        {
            await using var s = Open(path);
            await s.BuildIndexAsync();
            s.StartTail(5);
            using var stop = new CancellationTokenSource();
            var writer = Task.Run(async () =>
            {
                await using var f = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                for (int i = 0; i < 200; i++)
                {
                    string t = $"追記 {i} 《";
                    texts.Add(t);
                    byte[] b = Le.GetBytes(t + "\r\n");
                    await f.WriteAsync(b.AsMemory(0, 5));              // 字の途中でも書き出される
                    await f.FlushAsync();
                    await f.WriteAsync(b.AsMemory(5));
                    await f.FlushAsync();
                    if (i % 20 == 0) await Task.Delay(5);
                }
            });
            for (int i = 0; i < 9; i++)
            {
                await s.ChangeEncodingAsync(i % 3 == 0 ? Le : i % 3 == 1 ? Be : Utf8);
                await Task.Delay(5);
            }
            await writer;
            Assert.Equal(EncodingChange.Rebuilt, (await s.ChangeEncodingAsync(Le)).Outcome);
            for (int i = 0; i < 400 && s.Index!.TotalLines < texts.Count; i++) await Task.Delay(10);
            await Task.Delay(50);
            await AssertLines([.. texts], s);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task 閉じると作り直しもやめる()
    {
        var src = new GatedSource(Le.GetBytes(string.Join("\n", Texts(500))));
        var s = await CreateAsync("a.log", src);
        await s.BuildIndexAsync();
        src.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var change = s.ChangeEncodingAsync(Le);
        await s.DisposeAsync();
        Assert.Equal(EncodingChange.Superseded, (await change.WaitAsync(TimeSpan.FromSeconds(5), None)).Outcome);
    }
}
