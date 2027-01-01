using System.IO.Compression;
using System.Text;
using UwView.Core.Cli;

namespace UwView.Core.Tests;

/// <summary>
/// CR だけで改行するファイルを、uvf が画面と同じ行番号で数える（前はファイル全体を 1 行と数えた）。
/// 改行の決め方は画面と同じ（先頭 64KB に LF があれば LF、無くて CR があれば CR）。答えは、画面の土台
///（<see cref="DocumentSession"/>）が分けた行を 1 行ずつ見て作る。
/// </summary>
public class CrOnlyGrepTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "uvf-cr-" + Guid.NewGuid().ToString("N"));
    private readonly IDisposable _gzip = TestGzipReader.Use();

    public CrOnlyGrepTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        _gzip.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    /// <summary>1 回に決まった長さまでしか返さない読み取り元（<paramref name="open"/> なら、終わるまで長さが分からない）。</summary>
    private sealed class ChunkSource(byte[] data, int chunk, bool open) : IByteSource
    {
        private bool _ended;
        public long Length => open && !_ended ? long.MaxValue : data.Length;
        public int Read(long offset, Span<byte> buffer)
        {
            if (offset >= data.Length) { _ended = true; return 0; }
            int n = (int)Math.Min(Math.Min(buffer.Length, chunk), data.Length - offset);
            data.AsSpan((int)offset, n).CopyTo(buffer);
            return n;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static readonly Dictionary<string, Encoding> Encodings = new()
    {
        ["utf8"] = new UTF8Encoding(false), ["utf8bom"] = new UTF8Encoding(true), ["sjis"] = EncodingDetector.ShiftJis,
        ["utf16le"] = new UnicodeEncoding(false, true), ["utf16be"] = new UnicodeEncoding(true, true),
    };

    private static byte[] Bytes(string encoding, string text) => [.. Encodings[encoding].GetPreamble(), .. Encodings[encoding].GetBytes(text)];

    private static readonly (string Name, SearchOptions Options, Func<string, bool> Match)[] Searches =
    [
        ("語", new("ERROR", MaxHits: 0), l => l.Contains("ERROR")),
        ("大小無視", new("error", IgnoreCase: true, MaxHits: 0), l => l.Contains("error", StringComparison.OrdinalIgnoreCase)),
        ("日本語", new("東京", MaxHits: 0), l => l.Contains("東京")),
        ("正規表現", new("ERR[A-Z]+ [0-9]+$", UseRegex: true, MaxHits: 0), l => System.Text.RegularExpressions.Regex.IsMatch(l, "ERR[A-Z]+ [0-9]+$")),
        ("手がかりの無い正規表現", new("^[0-9]*[02468] ", UseRegex: true, MaxHits: 0), l => System.Text.RegularExpressions.Regex.IsMatch(l, "^[0-9]*[02468] ")),
        ("空の行", new("^$", UseRegex: true, MaxHits: 0), l => l.Length == 0),
    ];

    /// <summary>画面と同じ行・同じ行頭・同じ本文になるか。</summary>
    private static async Task AssertSameAsScreen(byte[] data, int chunk = int.MaxValue, bool open = false)
    {
        await using var screen = await DocumentSession.CreateAsync("a", new MemoryByteSource(data));
        await screen.BuildIndexAsync();
        var lines = new List<(long Line, long Start, string Text)>();
        for (long i = 0; i < screen.Index!.TotalLines; i++)
        {
            long start = screen.Document.LineStartOffset(i);
            lines.Add((i, start, (await screen.Document.ReadWholeLineAsync(start, int.MaxValue / 2))!.Value.Text));
        }
        foreach (var (name, options, match) in Searches)
            foreach (bool invert in new[] { false, true })
            {
                var got = new List<(long, long, string)>();
                await using var src = new ChunkSource(data, chunk, open);
                var outcome = await RawGrep.RunAsync(src, screen.DetectedEncoding.BomLength, screen.DetectedEncoding.Encoding, options, invert,
                    (line, start, text) => got.Add((line, start, screen.DetectedEncoding.Encoding.GetString(text))));
                var expected = lines.Where(l => match(l.Text) != invert).ToList();
                Assert.True(expected.SequenceEqual(got), $"{name} invert={invert}: 画面 {expected.Count} 件・uvf {got.Count} 件 "
                    + $"{expected.Except(got).FirstOrDefault()} / {got.Except(expected).FirstOrDefault()}".Replace("\r", "␍").Replace("\n", "␊"));
                Assert.Equal(expected.Count, outcome.Hits);
            }
    }

    private static string Body(string nl, int lines, bool last = true)
        => string.Join(nl, Enumerable.Range(0, lines).Select(i => i % 11 == 5 ? "" : $"{i} {(i % 5 == 0 ? "ERROR" : i % 7 == 0 ? "error" : "info")} {i * 3}{(i % 3 == 0 ? " 東京上不" : "")}")) + (last ? nl : "");

    public static TheoryData<string, string> Kinds()
    {
        var data = new TheoryData<string, string>();
        foreach (string e in Encodings.Keys)
            foreach (string nl in new[] { "\r", "\n", "\r\n" }) data.Add(e, nl);
        return data;
    }

    [Theory, MemberData(nameof(Kinds))]
    public async Task どの探し方でも画面と同じ行番号になる(string encoding, string nl)
    {
        byte[] data = Bytes(encoding, Body(nl, 6000));
        await AssertSameAsScreen(data);
        await AssertSameAsScreen(Bytes(encoding, Body(nl, 6000, last: false)));
        foreach (int chunk in new[] { 1, 7, 4096, 65536 })
            await AssertSameAsScreen(chunk < 10 ? Bytes(encoding, Body(nl, 60)) : data, chunk, open: true);
    }

    [Theory]
    [InlineData("utf8")]
    [InlineData("utf8bom")]
    [InlineData("utf16le")]
    [InlineData("utf16be")]
    public async Task 改行を決める範囲の境目でも画面と同じ(string encoding)
    {
        int unit = encoding.StartsWith("utf16") ? 2 : 1, bom = Encodings[encoding].GetPreamble().Length;
        int sample = 64 * 1024 / unit - bom / unit;                       // 見る範囲の字の数（およそ）
        foreach (int at in Enumerable.Range(sample - 4, 9))
            foreach (string tail in new[] { "\r", "\n", "\r\n", "\r\r\n", "\rab\n", "x\n\r" })
                foreach (bool earlier in new[] { false, true })
                {
                    string head = earlier ? "ERROR 1\r" + new string('a', at - 8) : new string('a', at);
                    byte[] data = Bytes(encoding, head + tail + "ERROR 2\r12 ERROR 3\nb\r");
                    await AssertSameAsScreen(data);
                    await AssertSameAsScreen(data, 40_000, open: true);
                }
    }

    [Theory]
    [InlineData("utf8")]
    [InlineData("utf16be")]
    public async Task 読む単位をまたぐ長い行でも画面と同じ(string encoding)
    {
        string big = new('x', 5 << 20);
        await AssertSameAsScreen(Bytes(encoding, $"1 a\r{big} ERROR 7\r2 b\r3 ERROR 9\r{big}\r4 東京\r{big}{big} error"));
    }

    [Fact]
    public async Task 空と短いファイル()
    {
        foreach (string e in Encodings.Keys)
            foreach (string s in new[] { "", "\r", "\r\r", "ERROR", "ERROR\r", "\rERROR", "\r\n", "\n\r", "a\rERROR 1" })
                foreach (bool open in new[] { false, true })
                    await AssertSameAsScreen(Bytes(e, s), open: open, chunk: open ? 1 : int.MaxValue);
    }

    // ── コマンドの出力 ───────────────────────────────────────

    private static async Task<(int Exit, string Out, UvfEnvironment Env, string? Hits)> Uvf(Stream? stdin, params string[] args)
    {
        using var stdout = new MemoryStream();
        string? hits = null;
        UvfEnvironment env = null!;
        env = new UvfEnvironment
        {
            StdOut = stdout, StdErr = new StringWriter(), Japanese = true, StdIn = stdin is null ? null : () => stdin,
            LaunchGui = (_, _) => { hits = env.HandoffPath; return true; },
        };
        int code = await UvfCli.RunAsync(args, env);
        return (code, Encoding.UTF8.GetString(stdout.ToArray()), env, hits);
    }

    [Theory]
    [InlineData("utf8")]
    [InlineData("sjis")]
    [InlineData("utf16le")]
    [InlineData("utf16be")]
    public async Task 全部の出し方で_LFのファイルと同じ出力になる(string encoding)
    {
        string cr = Path.Combine(_dir, "cr.log"), lf = Path.Combine(_dir, "lf.log");
        File.WriteAllBytes(cr, Bytes(encoding, Body("\r", 500)));
        File.WriteAllBytes(lf, Bytes(encoding, Body("\n", 500)));
        foreach (string[] options in new[]
                 {
                     new[] { "ERROR" }, ["-i", "error"], ["-E", "ERR.*[0-9]$"], ["-v", "ERROR"], ["-c", "ERROR"], ["-c", "-v", "ERROR"],
                     ["-m", "3", "ERROR"], ["-w", "info"], ["--json", "東京"], ["-H", "東京"], ["-l", "ERROR"],
                 })
        {
            string[] Args(string file) => [.. options[..^1], file, options[^1]];
            var a = await Uvf(null, Args(cr));
            var b = await Uvf(null, Args(lf));
            Assert.NotEqual("", b.Out);
            Assert.Equal((b.Exit, b.Out), (a.Exit, a.Out.Replace("cr.log", "lf.log")));
            Assert.DoesNotContain('\r', a.Out);                             // 行の終わりは、どのファイルでも '\n'（今の出力の決まり）

            if (options.Contains("-l") || options.Contains("-H")) continue;
            var piped = await Uvf(new MemoryStream(File.ReadAllBytes(cr)), Args("-"));
            Assert.Equal((b.Exit, b.Out.Replace(lf, "-")), (piped.Exit, piped.Out.Replace("(standard input):", "")));
        }

        string gz = Path.Combine(_dir, "cr.log.gz");
        using (var z = new GZipStream(File.Create(gz), CompressionLevel.Fastest)) z.Write(File.ReadAllBytes(cr));
        Assert.Equal((await Uvf(null, lf, "ERROR")).Out, (await Uvf(null, gz, "ERROR")).Out);

        // 複数のファイル
        var many = await Uvf(null, Path.Combine(_dir, "*.log"), "ERROR");
        var rows = many.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(rows.Where(r => r.Contains("lf.log")).Select(r => r.Replace("lf.log", "cr.log")), rows.Where(r => r.Contains("cr.log")));
        Assert.Equal(182, rows.Length);
    }

    [Fact]
    public async Task 画面へ渡す結果も同じ行番号になる()
    {
        string cr = Path.Combine(_dir, "cr.log");
        File.WriteAllText(cr, Body("\r", 500));
        var (_, _, _, path) = await Uvf(null, cr, "ERROR", "-open");
        var handoff = CliHandoff.TakeFrom(path!)!;
        await using var screen = DocumentSession.Open(cr);
        await screen.BuildIndexAsync();
        Assert.Equal(91, handoff.Hits.Length);
        Assert.Equal(handoff.Lines.Select(l => screen.Document.LineStartOffset(l)), handoff.Hits);
        Assert.All(handoff.Lines, l => Assert.Contains("ERROR", screen.Document.GetLine(l)));
    }

    /// <summary>1 つずつ届く標準入力。</summary>
    private sealed class Slow(params string[] parts) : Stream
    {
        private int _next;
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_next >= parts.Length) return 0;
            if (_next > 0) Thread.Sleep(30);
            byte[] b = Encoding.UTF8.GetBytes(parts[_next++]);
            b.CopyTo(buffer, offset);
            return b.Length;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task 標準入力で_進み具合のCRの後にLFの行が来ても前と同じ()
    {
        var (_, text, _, _) = await Uvf(new Slow("10%\r", "20%\r", "30% ERROR\r", "done\n", "2 ERROR\n", "3\n4 ERROR"), "-", "ERROR");
        Assert.Equal("1\t10%\r20%\r30% ERROR\rdone\n2\t2 ERROR\n4\t4 ERROR\n", text);

        (_, text, _, _) = await Uvf(new Slow("1 ERROR\r", "2\r", "3 ERROR\r", "4 ERROR"), "-", "ERROR");   // 最後まで CR だけ
        Assert.Equal("1\t1 ERROR\n3\t3 ERROR\n4\t4 ERROR\n", text);

        (_, text, _, _) = await Uvf(new Slow("1 ERROR\r", "\n2 ERROR\r", "\n"), "-", "ERROR");             // CRLF の途中で切れて届く
        Assert.Equal("1\t1 ERROR\n2\t2 ERROR\n", text);
    }
}
