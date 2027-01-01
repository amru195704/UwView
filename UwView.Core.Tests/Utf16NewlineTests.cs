using System.Text;

namespace UwView.Core.Tests;

/// <summary>
/// UTF-16 の改行の種類は、2 バイトの字で見る。1 バイトずつ見ると、「《」（U+300A）のように片方のバイトが
/// 0x0A・0x0D の字を改行と取り違え、CR だけで改行するファイルの行がつながって見えた。
/// </summary>
public class Utf16NewlineTests
{
    /// <summary>1 回に <paramref name="chunk"/> バイトまでしか返さない読み取り元。</summary>
    private sealed class ChunkSource(byte[] data, int chunk = int.MaxValue) : IByteSource
    {
        public long Length => data.Length;
        public int Read(long offset, Span<byte> buffer)
        {
            if (offset >= data.Length) return 0;
            int n = (int)Math.Min(Math.Min(buffer.Length, chunk), data.Length - offset);
            data.AsSpan((int)offset, n).CopyTo(buffer);
            return n;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static readonly UnicodeEncoding Le = new(false, true), Be = new(true, true);

    private static byte[] Bytes(bool big, bool bom, string text)
        => [.. bom ? (big ? Be : Le).GetPreamble() : [], .. (big ? Be : Le).GetBytes(text)];

    private static async Task AssertNewline(NewlineStyle expected, byte[] data, Encoding? encoding = null, int sample = 64 * 1024, int chunk = int.MaxValue)
    {
        Assert.Equal(expected, EncodingDetector.DetectNewline(new ChunkSource(data, chunk), sample, encoding));
        Assert.Equal(expected, await EncodingDetector.DetectNewlineAsync(new ChunkSource(data, chunk), sample, encoding));
    }

    // 上位・下位のどちらかが 0x0D・0x0A の字: U+0D0A・U+0A0D・U+0D00 台・U+0A00 台・U+xx0D・U+xx0A
    public static TheoryData<bool, bool, string> Lookalikes()
    {
        var data = new TheoryData<bool, bool, string>();
        foreach (bool big in new[] { false, true })
            foreach (bool bom in new[] { true, false })
                foreach (string s in new[] { "《", "\u0D0A", "\u0A0D", "\u0D15", "\u0A15", "\u300D", "\u4E0A", "\u4E0D", "\u0A0A", "\u0D0D",
                                             "\u0D0D\u0A0A", "\u0A0A\u0D0D", "\u000D\u0A00", "\u0D00\u0A00", "\u010D\u010A", "\u0100\u0D00\u0A00" })
                    data.Add(big, bom, s);
        return data;
    }

    [Theory, MemberData(nameof(Lookalikes))]
    public async Task 片方のバイトが改行と同じ字を改行と見ない(bool big, bool bom, string s)
    {
        var enc = bom ? null : (Encoding)(big ? Be : Le);        // BOM が無ければ、文字コードは渡してもらう
        bool startsWithCr = s[0] == '\r';
        if (!startsWithCr) await AssertNewline(NewlineStyle.Lf, Bytes(big, bom, s), enc);       // 改行が無ければ既定の LF
        await AssertNewline(NewlineStyle.Cr, Bytes(big, bom, $"あ{s}\rい{s}\r{s}"), enc);
        if (startsWithCr) return;
        await AssertNewline(NewlineStyle.Lf, Bytes(big, bom, $"{s}\n{s}い\n{s}"), enc);
        await AssertNewline(NewlineStyle.CrLf, Bytes(big, bom, $"{s}\r\n{s}い\r\n{s}"), enc);
        await AssertNewline(NewlineStyle.CrLf, Bytes(big, bom, $"{s}\n{s}\r{s}\r\n"), enc);     // 混ざったときの順は、ほかの文字コードと同じ
        await AssertNewline(NewlineStyle.Lf, Bytes(big, bom, $"{s}\r{s}\n{s}"), enc);
    }

    /// <summary>読んだ範囲がどこで切れても（奇数バイト・字の途中・CR と LF の間）、1 度に全部読んだときと同じ答えになる。</summary>
    [Theory]
    [InlineData(false, true)] [InlineData(true, true)] [InlineData(false, false)] [InlineData(true, false)]
    public async Task 読んだ範囲がどこで切れても取り違えない(bool big, bool bom)
    {
        var enc = bom ? null : (Encoding)(big ? Be : Le);
        int head = bom ? 2 : 0;
        foreach (var (nl, style) in new[] { ("\r\n", NewlineStyle.CrLf), ("\r", NewlineStyle.Cr), ("\n", NewlineStyle.Lf) })
        {
            byte[] data = Bytes(big, bom, "《ab" + nl + "《上不");
            int at = head + 6;                                  // 改行の頭
            for (int sample = Math.Max(head + 1, 2); sample <= data.Length + 1; sample++)
            {
                // 改行の 1 文字目に 1 バイトでも掛かれば、その改行の種類が分かる。掛からなければ既定の LF
                var expected = sample > at ? style : NewlineStyle.Lf;
                await AssertNewline(expected, data, enc, sample);
                await AssertNewline(expected, data, enc, data.Length, chunk: sample);           // 短く返る読み取り元
            }
            await AssertNewline(style, data[..^1], enc);        // ファイルの終わりが半端なバイト
        }
        // CR で切れた続きが、片方のバイトだけ LF と同じ字
        foreach (string next in new[] { "\u0A00", "\u010A", "\u0A0D", "《" })
        {
            byte[] data = Bytes(big, bom, "ab\r" + next);
            await AssertNewline(NewlineStyle.Cr, data, enc, head + 6);
            await AssertNewline(NewlineStyle.Cr, data, enc, head + 5);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task CRだけのファイルの行が分かれて見える(bool big)
    {
        string[] lines = [.. Enumerable.Range(0, 600).Select(i => $"{i}《上不》\u0A0D\u0D0A{new string('漢', i % 40)}")];
        foreach (string nl in new[] { "\r", "\r\n", "\n" })
        {
            await using var session = await DocumentSession.CreateAsync("t", new ChunkSource(Bytes(big, true, string.Join(nl, lines))));
            await session.BuildIndexAsync();
            Assert.Equal(lines, Enumerable.Range(0, (int)session.Document.TotalLines!.Value).Select(i => session.Document.GetLine(i)));
            await session.StartSearchAsync(new SearchOptions("599《", IgnoreCase: false));
            Assert.Equal([session.Document.LineStartOffset(599)], session.SearchHits);
        }
    }

    // ── UTF-8・Shift_JIS・EUC-JP の答えは変えない ─────────────────────

    /// <summary>1 バイトずつ見る、これまでの判定（比べるための写し）。</summary>
    private static NewlineStyle ByBytes(ReadOnlySpan<byte> s, int next = -1)
    {
        bool cr = false, lf = false, crlf = false;
        for (int i = 0; i < s.Length; i++)
        {
            int after = i + 1 < s.Length ? s[i + 1] : next;
            if (s[i] == '\r') { if (after == '\n') { crlf = true; i++; } else cr = true; }
            else if (s[i] == '\n') lf = true;
        }
        return crlf ? NewlineStyle.CrLf : lf ? NewlineStyle.Lf : cr ? NewlineStyle.Cr : NewlineStyle.Lf;
    }

    [Theory]
    [InlineData(65001)] [InlineData(932)] [InlineData(51932)]
    public async Task UTF16でなければ今までと同じ答え(int codePage)
    {
        EncodingDetector.EnsureCodePagesRegistered();
        var enc = codePage == 65001 ? new UTF8Encoding(false) : Encoding.GetEncoding(codePage);
        var rnd = new Random(codePage);
        string[] parts = ["a", "《", "上", "不", "漢字", "\r", "\n", "\r\n", "長い行の途中", ""];
        for (int t = 0; t < 3000; t++)
        {
            string[] use = [.. parts.Where(_ => rnd.Next(3) > 0)];
            byte[] data = enc.GetBytes(string.Concat(Enumerable.Range(0, use.Length == 0 ? 0 : rnd.Next(12)).Select(_ => use[rnd.Next(use.Length)])));
            if (codePage == 65001 && t % 2 == 0) data = [0xEF, 0xBB, 0xBF, .. data];
            int sample = t % 3 == 0 ? rnd.Next(1, data.Length + 2) : 64 * 1024, seen = Math.Min(sample, data.Length);
            var expected = ByBytes(data.AsSpan(0, seen), seen < data.Length ? data[seen] : -1);
            await AssertNewline(expected, data, null, sample);
            await AssertNewline(expected, data, enc, sample);
        }
    }
}
