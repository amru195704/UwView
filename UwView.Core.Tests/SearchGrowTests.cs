using System.Text;
using UwView.Core;

namespace UwView.Core.Tests;

/// <summary>末尾追従中に、追記された分の当たりを足す（v3.1.0）。答えは、いつも「最後に全部を検索し直した結果」と同じになること。</summary>
public class SearchGrowTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"uwview_grow_{Guid.NewGuid():N}.log");
    private Encoding _enc = new UTF8Encoding(false);

    public SearchGrowTests() => EncodingDetector.EnsureCodePagesRegistered();
    public void Dispose() { try { File.Delete(_path); } catch (IOException) { } GC.SuppressFinalize(this); }

    private void Append(string text) => Append(_enc.GetBytes(text));
    private void Append(byte[] bytes)
    {
        using var fs = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        fs.Write(bytes);
    }

    private async Task<DocumentSession> Open(string text, SearchOptions options, bool grow = true)
    {
        File.WriteAllBytes(_path, [.. _enc.GetPreamble(), .. _enc.GetBytes(text)]);
        var s = DocumentSession.Open(_path);
        s.GrowSearch = grow;
        await s.StartSearchAsync(options);
        return s;
    }

    private static async Task<bool> Tick(DocumentSession s)
    {
        await s.PollTailAsync();
        return await s.GrowSearchAsync(a => a());
    }

    /// <summary>新しく開いて検索した結果・行番号と同じか。</summary>
    private async Task SameAsFresh(DocumentSession s)
    {
        await using var fresh = DocumentSession.Open(_path);
        await fresh.StartSearchAsync(s.ActiveSearch!);
        Assert.Equal(fresh.SearchHits, s.SearchHits);
        Assert.Equal(fresh.SearchTruncated, s.SearchTruncated);
        Assert.Equal(fresh.Document.TotalLines, s.Document.TotalLines);
        Assert.Equal(fresh.SearchHits.Select(fresh.Document.OffsetToLineIndex), s.SearchHits.Select(s.Document.OffsetToLineIndex));
    }

    [Theory]
    [InlineData("ERROR", false)]
    [InlineData("ERROR$", true)]
    public async Task 書きかけの最後の行は二度数えず_書き足されて当たらなくなったら消える(string pattern, bool regex)
    {
        await using var s = await Open("a ERROR\nb ok\nc ERROR", new SearchOptions(pattern, regex));
        Assert.Equal(2, s.SearchHits.Count);
        var grew = new List<int>();
        s.SearchGrew += (_, kept) => grew.Add(kept);

        Append(" more\nd ERROR\ne ERR");
        Assert.True(await Tick(s));
        Assert.Equal(regex ? 2 : 3, s.SearchHits.Count);
        await SameAsFresh(s);

        Append("OR");
        Assert.True(await Tick(s));
        Assert.Equal(regex ? 3 : 4, s.SearchHits.Count);
        Append("\n");
        await Tick(s);
        Append("f ok\n");
        Assert.False(await Tick(s));
        await SameAsFresh(s);
        Assert.Equal(1, grew[0]);
        Assert.False(await Tick(s));      // 増えていなければ何もしない
    }

    [Theory]
    [InlineData("utf-8")] [InlineData("utf-16")] [InlineData("utf-16BE")] [InlineData("shift_jis")] [InlineData("euc-jp")]
    public async Task どんな切れ目で書かれても全部を検索し直した結果と同じ(string encoding)
    {
        _enc = encoding == "utf-8" ? new UTF8Encoding(false) : Encoding.GetEncoding(encoding);
        await using var s = await Open("最初の行 警告あり\r\n二行目\r\n", new SearchOptions("警告"));
        var random = new Random(20261220);
        byte[] rest = _enc.GetBytes(string.Concat(Enumerable.Range(0, 400).Select(i => i % 7 == 0 ? $"{i} 警告 上\r\n" : i % 11 == 0 ? "\r\n" : $"{i} ふつう ਊ\r\n".Replace("ਊ", _enc.IsSingleByte || encoding is "shift_jis" or "euc-jp" ? "" : "ਊ"))));
        for (int at = 0; at < rest.Length;)
        {
            int n = Math.Min(random.Next(1, 160), rest.Length - at);
            Append(rest[at..(at + n)]);
            at += n;
            await Tick(s);
        }
        Assert.Equal(59, s.SearchHits.Count);
        await SameAsFresh(s);
    }

    [Fact]
    public async Task 長い書きかけの行は行頭までさかのぼる()
    {
        await using var s = await Open("x\n" + new string('a', 200_000), new SearchOptions("needle"));
        Append(new string('b', 100_000) + " needle\nnext needle\n");
        Assert.True(await Tick(s));
        Assert.Equal([2L, 2 + 300_000 + 8], s.SearchHits);
    }

    [Fact]
    public async Task 上限と中断とクリアでは足さない()
    {
        await using var s = await Open("hit\n", new SearchOptions("hit", MaxHits: 3));
        Append("hit\nhit\nhit\n");
        Assert.True(await Tick(s));
        Assert.Equal((3, true), (s.SearchHits.Count, s.SearchTruncated));
        Append("hit\n");
        Assert.False(await Tick(s));

        s.ClearSearch();
        Append("hit\n");
        Assert.False(await Tick(s));
        Assert.Empty(s.SearchHits);

        // 続きを探している間に次の検索が始まったら、前の検索の続きは足さない
        await s.StartSearchAsync(new SearchOptions("hit"));
        Append("hit\nother\n");
        await s.PollTailAsync();
        Action? late = null;
        var growing = s.GrowSearchAsync(a => late = a);
        while (late is null) await Task.Delay(5);
        await s.StartSearchAsync(new SearchOptions("other"));
        late();
        Assert.False(await growing);
        Assert.Single(s.SearchHits);
    }

    [Fact]
    public async Task 既定では足さない()
    {
        await using var s = await Open("hit\n", new SearchOptions("hit"), grow: false);
        Append("hit\n");
        Assert.False(await Tick(s));
        Assert.Single(s.SearchHits);
        Assert.False(new[] { s }[0].GrowSearch);
    }

    [Fact]
    public async Task 受け取った結果にも続きを足す()
    {
        await using var s = await Open("hit\nno\nhit", new SearchOptions("zzz"));
        s.AdoptSearchResults(new SearchOptions("hit"), [0, 7], false, [0, 2]);
        Append("x\nhit\n");
        Assert.True(await Tick(s));
        Assert.Null(s.SearchHitLines);
        await SameAsFresh(s);
    }

    [Fact]
    public async Task 検索と追記と追従を同時に続けても最後は全部を検索した結果と同じ()
    {
        File.WriteAllText(_path, string.Concat(Enumerable.Range(0, 200_000).Select(i => $"{i} {(i % 9 == 0 ? "ERROR" : "info")} 本文\n")));
        await using var s = DocumentSession.Open(_path);
        s.GrowSearch = true;
        s.StartTail(20);
        bool stop = false;
        var writer = Task.Run(() =>
        {
            for (int i = 0; !Volatile.Read(ref stop); i++) { Append(i % 2 == 0 ? $"w{i} ERR" : $"OR 続き\nw{i} ふつう\n"); Thread.Sleep(1); }
            Append("\nおわり ERROR\n");
        });
        await s.StartSearchAsync(new SearchOptions("ERROR"));          // 検索しながら索引も作る（その間も伸びている）
        await Task.Delay(700);
        Volatile.Write(ref stop, true);
        await writer;
        long end = new FileInfo(_path).Length;
        for (int i = 0; i < 500 && !(s.Source.Length == end && s.SearchHits.Count > 0 && s.Document.GetLineAtOffset(s.SearchHits[^1]) == "おわり ERROR"); i++) await Task.Delay(20);
        await SameAsFresh(s);
    }
}
