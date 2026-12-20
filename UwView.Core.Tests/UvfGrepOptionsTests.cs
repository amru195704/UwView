using System.IO.Compression;
using System.Text;
using UwView.Core.Cli;

namespace UwView.Core.Tests;

/// <summary><c>uvf</c> の -c・-w・-m・-l と標準入力（v3.1.0）。</summary>
public class UvfGrepOptionsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "uvf-opt-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _a, _b, _none;

    public UvfGrepOptionsTests()
    {
        Directory.CreateDirectory(_dir);
        _a = Write("a.log", "ERROR 1\nERRORS 2\nok\nERROR 3\nx ERROR_4\nERROR 5\n");
        _b = Write("b.log", "ok\nERROR b\n");
        _none = Write("c.log", "ok\n");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string Write(string name, string text, Encoding? encoding = null)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, text, encoding ?? new UTF8Encoding(false));
        return path;
    }

    private string Many => $"{_a},{_b},{_none}";

    private static async Task<(int Code, string Out, string Err)> Run(string[] args, Stream? stdin = null, bool ja = true)
    {
        using var stdout = new MemoryStream();
        var stderr = new StringWriter();
        int code = await UvfCli.RunAsync(args, new UvfEnvironment
        {
            StdOut = stdout, StdErr = stderr, Japanese = ja, StdIn = stdin is null ? null : () => stdin,
        });
        return (code, Encoding.UTF8.GetString(stdout.ToArray()), stderr.ToString());
    }

    private static Task<(int Code, string Out, string Err)> Pipe(string text, params string[] args)
        => Run(args, new MemoryStream(Encoding.UTF8.GetBytes(text)));

    // ── -c ──

    [Fact]
    public async Task cは件数だけを出す()
    {
        Assert.Equal((0, "5\n"), await Short([_a, "ERROR", "-c"]));
        Assert.Equal((0, "1\n"), await Short([_a, "ERROR", "-c", "-v"]));
        Assert.Equal((1, "0\n"), await Short([_none, "ERROR", "-c"]));
    }

    [Fact]
    public async Task cは複数ファイルなら名前と件数で0件も出す()
    {
        Assert.Equal((0, $"{_a}:5\n{_b}:1\n{_none}:0\n"), await Short([Many, "ERROR", "-c"]));
        Assert.Equal((0, "5\n1\n0\n"), await Short([Many, "ERROR", "-c", "-h"]));
        Assert.Equal((0, $"{_a}:5\n"), await Short([_a, "ERROR", "-c", "-H"]));
    }

    [Fact]
    public async Task 探せなかったファイルに0件とは書かない()
    {
        string gz = Path.Combine(_dir, "z.log.gz");
        await using (var z = new GZipStream(File.Create(gz), CompressionMode.Compress)) z.Write("ERROR\n"u8);
        var (code, output, err) = await Run([$"{_a},{gz}", "ERROR", "-c"]);
        Assert.Equal(UvfExit.Error, code);
        Assert.Equal($"{_a}:5\n", output);
        Assert.Contains("z.log.gz", err);
    }

    // ── -l ──

    [Fact]
    public async Task lは当たったファイルの名前だけを出す()
    {
        Assert.Equal((0, $"{_a}\n{_b}\n"), await Short([Many, "ERROR", "-l"]));
        Assert.Equal((0, $"{_a}\n{_b}\n"), await Short([Many, "ERROR", "-l", "-h"]));   // -h でも名前は出す
        Assert.Equal((0, $"{_a}\n"), await Short([_a, "ERROR", "-l"]));
        Assert.Equal((1, ""), await Short([_none, "ERROR", "-l"]));
        var (_, _, err) = await Run([Many, "ERROR", "-l"]);
        Assert.Contains("2 ファイルに見つかりました（3 ファイル中", err);
        Assert.DoesNotContain("不完全", err);
    }

    // ── -w ──

    [Fact]
    public async Task wは単語だけに当たる()
    {
        Assert.Equal((0, "1\tERROR 1\n4\tERROR 3\n6\tERROR 5\n"), await Short([_a, "ERROR", "-w"]));
        Assert.Equal((0, "3\n"), await Short([_a, "error", "-w", "-i", "-c"]));
        Assert.Equal((0, "3\n"), await Short([_a, "ERR|ERROR", "-w", "-E", "-c"]));   // 選択の全体を挟む
        string dots = Write("d.log", "a.b\naxb\n");
        Assert.Equal((0, "1\ta.b\n"), await Short([dots, "a.b", "-w"]));              // -E が無ければ文字どおり
    }

    [Fact]
    public async Task wの空の語と書き間違いは今までの案内()
    {
        Assert.Contains("検索パターンが空です", (await Run([_a, "", "-w"])).Err);
        Assert.Equal((await Run([_a, "a(", "-E"])).Err, (await Run([_a, "a(", "-E", "-w"])).Err.Split('\n')[0] + "\n");
    }

    // ── -m ──

    [Fact]
    public async Task mはファイルごとに止めて成功で終わる()
    {
        Assert.Equal((0, "1\tERROR 1\n2\tERRORS 2\n"), await Short([_a, "ERROR", "-m", "2"]));
        Assert.Equal((0, $"{_a}:1\tERROR 1\n{_b}:2\tERROR b\n"), await Short([Many, "ERROR", "-m", "1"]));
        Assert.Equal((0, $"{_a}:2\n{_b}:1\n{_none}:0\n"), await Short(["-m", "2", Many, "-c", "ERROR"]));   // 位置は自由
        Assert.DoesNotContain("不完全", (await Run([_a, "ERROR", "-m", "2"])).Err);
    }

    [Theory]
    [InlineData("0")] [InlineData("-1")] [InlineData("x")] [InlineData("99999999999")]
    public async Task mの数が読めなければ断る(string n)
        => Assert.Contains("-m の後には", (await Run([_a, "ERROR", "-m", n])).Err);

    [Fact]
    public async Task 一緒に使えない組み合わせは断る()
    {
        string[][] bad =
        [
            [_a, "ERROR", "-c", "-l"], [_a, "ERROR", "-c", "--json"], [_a, "ERROR", "-l", "--json"],
            [_a, "ERROR", "-c", "-open"], [_a, "ERROR", "-l", "-open"], [_a, "ERROR", "-m", "3", "-open"],
            ["-", "ERROR", "-open"], ["-open", "-"], ["-", "--files"], [_a, "ERROR", "-m"],
        ];
        foreach (string[] args in bad)
        {
            var (code, output, err) = await Run(args, new MemoryStream("ERROR\n"u8.ToArray()));
            Assert.Equal(UvfExit.Error, code);
            Assert.Equal("", output);
            Assert.True(err.Contains("使えません") || err.Contains("-m の後には"), string.Join(' ', args) + " → " + err);
        }
    }

    [Fact]
    public async Task jsonとmは一緒に使える()
        => Assert.Equal((0, "{\"n\":1,\"line\":\"ERROR 1\"}\n"), await Short([_a, "ERROR", "--json", "-m", "1"]));

    // ── 標準入力 ──

    [Fact]
    public async Task 標準入力を探す()
    {
        string text = File.ReadAllText(_a);
        foreach (string[] opt in new[] { Array.Empty<string>(), ["-i"], ["-E"], ["-v"], ["-w"], ["-c"], ["-m", "2"], ["--json"] })
        {
            var (code, output, _) = await Pipe(text, ["-", "ERROR", .. opt]);
            Assert.Equal(await Short([_a, "ERROR", .. opt]), (code, output));
        }
        Assert.Equal("(standard input):1\tERROR 1\n", (await Pipe(text, "-", "ERROR", "-H", "-m", "1")).Out);
        Assert.Equal("(standard input):5\n", (await Pipe(text, "-", "ERROR", "-H", "-c")).Out);
        Assert.Equal("(standard input)\n", (await Pipe(text, "-", "ERROR", "-l")).Out);
        Assert.Equal((1, ""), ((await Pipe("", "-", "ERROR")).Code, (await Pipe("", "-", "ERROR")).Out));
    }

    [Fact]
    public async Task 標準入力の無い所では断る()
        => Assert.Contains("標準入力（-）を使えません", (await Run(["-", "ERROR"])).Err);

    [Fact]
    public async Task 標準入力の圧縮やPDFは断る()
    {
        var gz = new MemoryStream();
        using (var z = new GZipStream(gz, CompressionMode.Compress, leaveOpen: true)) z.Write("ERROR\n"u8);
        gz.Position = 0;
        var (code, output, err) = await Run(["-", "ERROR"], gz);
        Assert.Equal((UvfExit.Error, ""), (code, output));
        Assert.Contains("gzip -dc", err);
        Assert.Contains("PDF", (await Pipe("%PDF-1.7\nERROR\n", "-", "ERROR")).Err);
    }

    [Fact]
    public async Task 標準入力の文字コードもファイルと同じに判定する()
    {
        UwView.Core.EncodingDetector.EnsureCodePagesRegistered();
        foreach (var encoding in new[] { Encoding.GetEncoding(932), Encoding.GetEncoding(51932), new UTF8Encoding(true) })
        {
            string text = string.Concat(Enumerable.Range(0, 3000).Select(i => $"{i} 東京の記録 {(i % 100 == 0 ? "異常" : "正常")}\n"));
            string path = Write("enc.log", text, encoding);
            var expected = await Short([path, "異常"]);
            var actual = await Run(["-", "異常"], new Dribble(File.ReadAllBytes(path), 37));
            Assert.Equal(expected, (actual.Code, actual.Out));
        }
        var utf32 = new UTF32Encoding(false, true);
        var (code, _, err) = await Run(["-", "x"], new MemoryStream([.. utf32.GetPreamble(), .. utf32.GetBytes("x\n")]));
        Assert.Equal(UvfExit.Error, code);
        Assert.Contains("UTF-32", err);
    }

    /// <summary>窓（手元に残す量）と読みのブロックを越える大きさでも、ファイルと同じ結果になる。</summary>
    [Fact]
    public async Task 大きな標準入力でもファイルと同じ()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < 200_000; i++) sb.Append(i).Append(' ', i % 90).Append(i % 777 == 0 ? "HIT" : "---").Append('\n');
        sb.Append('y', 9 << 20).Append("HIT\nlast HIT");   // ブロックより長い行・末尾に改行なし
        string path = Write("big.log", sb.ToString());
        foreach (string[] opt in new[] { Array.Empty<string>(), ["-E"], ["-v", "-c"] })
        {
            var actual = await Run(["-", "HIT", .. opt], new Dribble(File.ReadAllBytes(path), 65_536));
            Assert.Equal(await Short([path, "HIT", .. opt]), (actual.Code, actual.Out));
        }
    }

    /// <summary><c>docker logs -f</c> のように終わらない入力でも、当たった行は次を待たずに出る。</summary>
    [Fact]
    public async Task 届いた分から出す()
    {
        var input = new LiveStream();
        var output = new SignalStream();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var run = Task.Run(() => UvfCli.RunAsync(["-", "ERROR"], new UvfEnvironment
        {
            StdOut = output, StdErr = new StringWriter(), Japanese = true, StdIn = () => input,
        }, cts.Token));
        input.Send("ok\nERROR 1\n");
        await output.WaitFor("2\tERROR 1\n", cts.Token);
        input.Send("ok\nERR");
        input.Send("OR 2\n");
        await output.WaitFor("4\tERROR 2\n", cts.Token);
        Assert.False(run.IsCompleted);
        input.End();
        Assert.Equal(UvfExit.Found, await run);
    }

    [Fact]
    public async Task 待っている間でも中止できる()
    {
        var input = new LiveStream();
        using var cts = new CancellationTokenSource();
        var stderr = new StringWriter();
        var run = Task.Run(() => UvfCli.RunAsync(["-", "ERROR"], new UvfEnvironment
        {
            StdOut = new MemoryStream(), StdErr = stderr, Japanese = true, StdIn = () => input,
        }, cts.Token));
        await Task.Delay(100);
        cts.Cancel();
        Assert.Equal(UvfExit.Error, await run.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains("中止", stderr.ToString());
        input.End();
    }

    /// <summary><c>docker logs -f app | uvf - ERROR | head</c>: 受け手が先に終わったら、終わらない入力でも終わる。</summary>
    [Fact]
    public async Task 受け手が先に終わったら検索も終わる()
    {
        var input = new LiveStream();
        var stderr = new StringWriter();
        var run = Task.Run(() => UvfCli.RunAsync(["-", "ERROR"], new UvfEnvironment
        {
            StdOut = new MemoryStream(), StdErr = stderr, Japanese = true, StdIn = () => input, StdinOutput = () => new ClosedStream(),
        }));
        input.Send("ok\nERROR 1\n");   // 入力は開いたまま
        Assert.Equal(UvfExit.Found, await run.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("", stderr.ToString());
        input.End();
    }

    [Fact]
    public async Task 次の行を待っている間に受け手がいなくなっても終わる()
    {
        var input = new LiveStream();
        await using IByteSource source = new StdinByteSource(input, CancellationToken.None) { OutputGone = () => true };
        input.Send("ERROR 1\n");   // 次は来ない
        byte[] head = new byte[8];
        Assert.Equal(8, await source.ReadAsync(0, head));
        await Assert.ThrowsAsync<OutputClosedException>(() => source.ReadAsync(8, new byte[8]).AsTask()).WaitAsync(TimeSpan.FromSeconds(10));
        input.End();
    }

    [Fact]
    public async Task 長すぎる行は画面の言語で断る()
    {
        byte[] text = Encoding.UTF8.GetBytes("ERROR" + new string('x', 70 << 20) + "\nERROR 2\n");
        var ja = await Run(["-", "ERROR"], new MemoryStream(text));
        Assert.Equal(UvfExit.Error, ja.Code);
        Assert.Contains("64 MB を超える行", ja.Err);
        Assert.Contains("longer than 64 MB", (await Run(["-", "ERROR"], new MemoryStream(text), ja: false)).Err);
    }

    private sealed class ClosedStream : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count) => throw new OutputClosedException(new IOException("Broken pipe"));
        public override void Write(ReadOnlySpan<byte> buffer) => throw new OutputClosedException(new IOException("Broken pipe"));
    }

    [Fact]
    public async Task 名前がハイフンのファイルはドットを付けて探せる()
    {
        string path = Write("-", "ERROR in file\n");
        Assert.Equal((0, "1\tERROR in file\n"), await Short([path, "ERROR"]));
    }

    [Fact]
    public void ヘルプに新しい指定がある()
    {
        foreach (bool ja in new[] { true, false })
            foreach (string word in new[] { "-c  ", "-w  ", "-l  ", "-m N", "| uvf - ERROR" })
                Assert.Contains(word, UvfCli.Usage(ja));
    }

    private static async Task<(int, string)> Short(string[] args)
    {
        var (code, output, _) = await Run(args);
        return (code, output);
    }

    /// <summary>少しずつしか返さない入力（パイプと同じ）。</summary>
    private sealed class Dribble(byte[] data, int step) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, step));
    }

    private sealed class LiveStream : Stream
    {
        private readonly System.Collections.Concurrent.BlockingCollection<byte[]> _queue = [];
        public void Send(string text) => _queue.Add(Encoding.UTF8.GetBytes(text));
        public void End() => _queue.CompleteAdding();
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (!_queue.TryTake(out byte[]? next, Timeout.Infinite)) return 0;
            next.CopyTo(buffer, offset);
            return next.Length;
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

    private sealed class SignalStream : MemoryStream
    {
        private readonly object _gate = new();
        public override void Write(byte[] buffer, int offset, int count) { lock (_gate) base.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { lock (_gate) base.Write(buffer); }
        public async Task WaitFor(string text, CancellationToken ct)
        {
            while (true)
            {
                lock (_gate) if (Encoding.UTF8.GetString(ToArray()).Contains(text)) return;
                await Task.Delay(20, ct);
            }
        }
    }
}
