using System.IO.Compression;
using System.Text;
using UwView.Core.Cli;

namespace UwView.Core.Tests;

/// <summary>
/// 無料版の CLI（uvf）。9.14修正 の<b>2つの形だけ</b>:
/// <code>
/// uvf -open [ファイル] [検索パターン]
/// uvf ファイル 検索パターン [-open]
/// </code>
/// 結果の正しさは素朴な参照実装（と、あれば grep -nF）と突き合わせる。
/// </summary>
public class UvfCliTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "uvf-cli-" + Guid.NewGuid().ToString("N"));

    public UvfCliTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string P(string name) => Path.Combine(_dir, name);

    private string WriteLog(string name = "app.log", int lines = 5_000)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < lines; i++)
            sb.Append($"{i:D6} {(i % 10 == 0 ? "ERROR" : i % 7 == 0 ? "error" : "INFO")} dev{i % 4} 東京 seq={i}\n");
        File.WriteAllText(P(name), sb.ToString());
        return P(name);
    }

    private sealed record Result(int Exit, string Out, string Err, List<(string? File, string? Pattern)> Launched);

    private static Task<Result> Uvf(bool guiFound, params string[] args) => Uvf(guiFound, japanese: false, args);

    private static async Task<Result> Uvf(bool guiFound, bool japanese, params string[] args)
    {
        using var stdout = new MemoryStream();
        var stderr = new StringWriter();
        var launched = new List<(string?, string?)>();
        var env = new UvfEnvironment
        {
            StdOut = stdout, StdErr = stderr, Japanese = japanese,
            LaunchGui = (f, p) => { launched.Add((f, p)); return guiFound; },
        };
        int code = await UvfCli.RunAsync(args, env);
        return new Result(code, Encoding.UTF8.GetString(stdout.ToArray()), stderr.ToString(), launched);
    }

    private static Task<Result> Uvf(params string[] args) => Uvf(true, args);

    private static string Reference(string path, string pattern)
        => string.Concat(File.ReadAllLines(path)
            .Select((t, i) => (Line: i + 1, Text: t))
            .Where(r => r.Text.Contains(pattern, StringComparison.Ordinal))
            .Select(r => $"{r.Line}\t{r.Text}\n"));

    // ── 形 ────────────────────────────────────────────────

    [Theory]
    [InlineData(new[] { "-open" }, UvfMode.OpenGui, null, null)]
    [InlineData(new[] { "-open", "a.log" }, UvfMode.OpenGui, "a.log", null)]
    [InlineData(new[] { "-open", "a.log", "ERROR" }, UvfMode.OpenGui, "a.log", "ERROR")]
    [InlineData(new[] { "a.log", "ERROR" }, UvfMode.Search, "a.log", "ERROR")]
    [InlineData(new[] { "a.log", "ERROR", "-open" }, UvfMode.SearchInGui, "a.log", "ERROR")]
    public void 受け付けるのは2つの形だけ(string[] args, UvfMode mode, string? file, string? pattern)
    {
        var (inv, ja, _) = UvfCli.Parse(args);
        Assert.True(inv is not null, ja);
        Assert.Equal(new UvfInvocation(mode, file, pattern), inv);
    }

    [Theory]
    [InlineData()]                                         // 引数なし
    [InlineData("a.log")]                                  // パターンが無い
    [InlineData("a.log", "ERROR", "extra")]                // 多い
    [InlineData("a.log", "-open", "ERROR")]                // -open が途中
    [InlineData("-open", "a.log", "ERROR", "extra")]       // -open 形で多い
    [InlineData("-open", "a.log", "-open")]                // -open が2回
    public void それ以外の形はエラーにして使い方を出す(params string[] args)
    {
        var (inv, ja, en) = UvfCli.Parse(args);
        Assert.Null(inv);
        Assert.NotEmpty(ja!);
        Assert.NotEmpty(en!);
    }

    [Fact]
    public async Task 形が違えば終了コード2で使い方を出す()
    {
        var r = await Uvf("only-one-arg");
        Assert.Equal(UvfExit.Error, r.Exit);
        Assert.Contains("Usage", r.Err);
        Assert.Equal("", r.Out);
    }

    // ── 2) uvf ファイル 検索パターン（stdout）───────────────────

    [Fact]
    public async Task 検索結果は行番号と本文で出て参照実装と一致する()
    {
        string log = WriteLog();
        var r = await Uvf(log, "ERROR");
        Assert.Equal(UvfExit.Found, r.Exit);
        Assert.Equal(Reference(log, "ERROR"), r.Out);
        Assert.Empty(r.Launched);
    }

    [Fact]
    public async Task 大文字小文字を区別する普通の検索()
    {
        string log = WriteLog();
        // "error" は小文字の行だけ。"ERROR" の行には当てない（GUI の既定と同じ）
        var r = await Uvf(log, "error");
        Assert.Equal(Reference(log, "error"), r.Out);
        Assert.DoesNotContain("ERROR", r.Out);

        // 正規表現としては扱わない（. は文字そのもの）
        var dot = await Uvf(log, "seq=1.");
        Assert.Equal(Reference(log, "seq=1."), dot.Out);
        Assert.Equal(UvfExit.NotFound, dot.Exit);
    }

    [Fact]
    public async Task 日本語の検索も一致する()
    {
        string log = WriteLog(lines: 300);
        var r = await Uvf(log, "東京");
        Assert.Equal(Reference(log, "東京"), r.Out);
    }

    [Fact]
    public async Task grepの出力と一致する()
    {
        string log = WriteLog();
        var r = await Uvf(log, "dev3");
        string? grep = Grep(log, "dev3");
        if (grep is null) return;   // grep が無い環境では参照実装との一致で担保
        Assert.Equal(grep.Replace(':', '\t').Split('\n').Length, r.Out.Split('\n').Length);
        Assert.Equal(grep, ToGrepForm(r.Out));
    }

    [Fact]
    public async Task 長い行を切り詰めずに出す()
    {
        string longLine = "HEAD " + new string('x', 40_000) + " TAIL";
        File.WriteAllText(P("long.log"), "short\n" + longLine + "\nafter\n");
        var r = await Uvf(P("long.log"), "TAIL");
        Assert.Equal($"2\t{longLine}\n", r.Out);
    }

    [Fact]
    public async Task 終了コードは見つかった0_無し1_エラー2()
    {
        string log = WriteLog();
        Assert.Equal(UvfExit.Found, (await Uvf(log, "ERROR")).Exit);
        Assert.Equal(UvfExit.NotFound, (await Uvf(log, "NO_SUCH_WORD")).Exit);
        Assert.Equal(UvfExit.Error, (await Uvf(P("missing.log"), "ERROR")).Exit);
    }

    [Fact]
    public async Task データはstdoutだけで診断はstderr()
    {
        string log = WriteLog();
        var r = await Uvf(log, "ERROR");
        Assert.DoesNotContain("uvf:", r.Out);
        Assert.Contains("uvf:", r.Err);
    }

    [Fact]
    public async Task 断ると決めたファイルは開かない()
    {
        // 呼び手が RejectFile で登録したもの（拡張子はこのテストだけのもの。ほかのテストには当たらない）
        UvfCli.RejectFile = path => path.EndsWith(".cli-reject", StringComparison.OrdinalIgnoreCase)
            ? ("このファイルは扱いません", "this file is not handled") : null;
        try
        {
            File.WriteAllText(P("x.log.cli-reject"), "not really");
            var r = await Uvf(P("x.log.cli-reject"), "ERROR");
            Assert.Equal(UvfExit.Error, r.Exit);
            Assert.True(r.Err.Contains("このファイルは扱いません") || r.Err.Contains("this file is not handled"), r.Err);

            File.WriteAllText(P("x.log"), "ERROR here\n");
            Assert.Equal(UvfExit.Found, (await Uvf(P("x.log"), "ERROR")).Exit);   // ほかのファイルは今までどおり
        }
        finally { UvfCli.RejectFile = null; }
    }

    // ── 複数ファイル（Wide Field v1.7.0 段階3）──────────────────────

    /// <summary>a.log / b.log / logs/c.log を作る（中身は行番号が分かる形）。</summary>
    private void MakeSet()
    {
        foreach (string name in new[] { "a.log", "b.log" })
            File.WriteAllText(P(name), $"1 {name} INFO\n2 {name} ERROR\n3 {name} INFO\n");
        Directory.CreateDirectory(P("logs"));
        File.WriteAllText(P("logs/c.log"), "1 c INFO\n2 c ERROR\n");
    }

    private async Task<Result> InDir(params string[] args)
    {
        string saved = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(_dir);
        try { return await Uvf(args); }
        finally { Directory.SetCurrentDirectory(saved); }
    }

    [Theory]
    [InlineData("a.log b.log")]
    [InlineData("a.log,b.log")]
    [InlineData("*.log")]
    public async Task 複数ファイルはファイル名を前置して指定順に出す(string specification)
    {
        MakeSet();
        var run = await InDir(specification, "ERROR");
        Assert.Equal(UvfExit.Found, run.Exit);
        Assert.Equal("a.log:2\t2 a.log ERROR\nb.log:2\t2 b.log ERROR\n", run.Out);
    }

    [Fact]
    public async Task 書いた順を守る()
    {
        MakeSet();
        var run = await InDir("b.log a.log", "ERROR");
        Assert.StartsWith("b.log:2", run.Out);
        Assert.Contains("\na.log:2", run.Out);
    }

    [Fact]
    public async Task 階層付きのワイルドカードも探せる()
    {
        MakeSet();
        // 1件しか当たらなければ、grep と同じくファイル名は前置しない（付けたいときは -H）
        var run = await InDir("*/*.log", "ERROR");
        Assert.Equal("2\t2 c ERROR\n", run.Out);
        var forced = await InDir("*/*.log", "ERROR", "-H");
        Assert.Equal("logs/c.log:2\t2 c ERROR\n", forced.Out.Replace('\\', '/'));
    }

    [Fact]
    public async Task 単一ファイルの出力は今までどおり()
    {
        MakeSet();
        var run = await InDir("a.log", "ERROR");
        Assert.Equal("2\t2 a.log ERROR\n", run.Out);      // ファイル名を付けない
    }

    [Fact]
    public async Task ファイル名を付けるか付けないかを指定できる()
    {
        MakeSet();
        var always = await InDir("a.log", "ERROR", "-H");
        Assert.Equal("a.log:2\t2 a.log ERROR\n", always.Out);

        var never = await InDir("a.log b.log", "ERROR", "-h");
        Assert.Equal("2\t2 a.log ERROR\n2\t2 b.log ERROR\n", never.Out);
    }

    /// <summary>
    /// -h は単独のときだけ使い方（grep 互換で -h を先頭に書く人がいる。指示書 §8 B1）。
    /// </summary>
    [Fact]
    public async Task hは単独のときだけ使い方でそれ以外はファイル名なし()
    {
        MakeSet();
        var first = await InDir("-h", "a.log b.log", "ERROR");
        Assert.Equal("2\t2 a.log ERROR\n2\t2 b.log ERROR\n", first.Out);

        var alone = await InDir("-h");
        Assert.Contains("uvf", alone.Out);
        Assert.Contains("--no-ignore", alone.Out);
        Assert.DoesNotContain("中身で見分け", alone.Out + (await InDir("--help")).Out);
    }

    [Fact]
    public async Task 何に広がるかだけを出せる()
    {
        MakeSet();
        var run = await InDir("*.log", "--files");
        Assert.Equal(UvfExit.Found, run.Exit);
        Assert.Equal("1\ta.log\n2\tb.log\n", run.Out);
    }

    [Fact]
    public async Task シェルが展開した形は引用符を促して断る()
    {
        MakeSet();
        var run = await InDir("a.log", "b.log", "ERROR");
        Assert.Equal(UvfExit.Error, run.Exit);
        Assert.Contains("Quote them", run.Err);   // テストは英語表示
        Assert.Equal("", run.Out);
    }

    [Fact]
    public async Task 当たらない断片は知らせて残りを探す()
    {
        MakeSet();
        var run = await InDir("a.log nope.log", "ERROR");
        Assert.Equal(UvfExit.Found, run.Exit);
        Assert.Contains("nope.log", run.Err);
        Assert.Equal("2\t2 a.log ERROR\n", run.Out);   // 残ったのが1件なので前置しない
    }

    [Fact]
    public async Task どの断片も当たらなければエラーにする()
    {
        MakeSet();
        var run = await InDir("*.none", "ERROR");
        Assert.Equal(UvfExit.Error, run.Exit);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task 後ろのファイルが先に来ても止まらない(int threads)
    {
        // 到着順を逆にして、順番待ちの噛み合いを起こす（実機で起きた形。下のテストの説明を参照）
        MultiFileSearch.ArrivalDelayForTests = i => Task.Delay(20 * (6 - i));
        try { await ファイル数よりスレッドが少なくても止まらない本体(threads); }
        finally { MultiFileSearch.ArrivalDelayForTests = null; }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public Task ファイル数よりスレッドが少なくても止まらない(int threads)
        => ファイル数よりスレッドが少なくても止まらない本体(threads);

    private async Task ファイル数よりスレッドが少なくても止まらない本体(int threads)
    {
        // 比較テストで発覚（9.22修正・UVF_MAX_THREADS=1 で6ファイル → 固まった）。
        // 出す順番を守るために「自分の番」を待つが、順番待ちの間も枠を握っていたため、
        // 先の番のファイルが枠を取れずに永久に待ち合う
        MakeSet();
        for (int i = 0; i < 4; i++) File.WriteAllText(P($"extra-{i}.log"), $"1 x INFO\n2 extra{i} ERROR\n");

        var run = await WithThreads(threads, () => InDir("*.log", "ERROR"))
                        .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(UvfExit.Found, run.Exit);
        Assert.Equal(6, run.Out.TrimEnd('\n').Split('\n').Length);   // a b extra0..3（順番どおり）
        Assert.StartsWith("a.log:2\t", run.Out);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(8)]
    public async Task 出力が多くても指定順のまま止まらない(int threads)
    {
        // v1.7.3.6.9 で作業役が番号を取りに行く形にした。貯める上限を小さくして、
        // 「自分の番を待って直接書く」道と「預かりすぎて先へ進むのを待つ」道を通す。到着順も入れ替える
        var expected = new System.Text.StringBuilder();
        for (int f = 0; f < 12; f++)
        {
            var body = new System.Text.StringBuilder();
            int lines = f == 4 ? 400 : 30;                          // 4 番だけ出力が上限を超える
            for (int i = 0; i < lines; i++)
            {
                body.Append($"{i} f{f} ERROR line\n");
                expected.Append($"m{f:D2}.log:{i + 1}\t{i} f{f} ERROR line\n");
            }
            File.WriteAllText(P($"m{f:D2}.log"), body.ToString());
        }
        MultiFileSearch.BufferLimitForTests = 2000;
        MultiFileSearch.ArrivalDelayForTests = i => Task.Delay(5 * (12 - i));
        try
        {
            var run = await WithThreads(threads, () => InDir("m*.log", "ERROR")).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(UvfExit.Found, run.Exit);
            Assert.Equal(expected.ToString(), run.Out);
        }
        finally
        {
            MultiFileSearch.BufferLimitForTests = null;
            MultiFileSearch.ArrivalDelayForTests = null;
        }
    }

    /// <summary>スレッド数を指定して走らせる（環境変数は後で必ず戻す）。</summary>
    private static async Task<Result> WithThreads(int threads, Func<Task<Result>> run)
    {
        string? saved = Environment.GetEnvironmentVariable(ThreadBudget.FreeEnvironmentVariable);
        Environment.SetEnvironmentVariable(ThreadBudget.FreeEnvironmentVariable, threads.ToString());
        try { return await run(); }
        finally { Environment.SetEnvironmentVariable(ThreadBudget.FreeEnvironmentVariable, saved); }
    }

    private void WriteGz(string name, string text)
    {
        using var gz = new System.IO.Compression.GZipStream(File.Create(P(name)),
                                                            System.IO.Compression.CompressionLevel.Fastest);
        gz.Write(Encoding.UTF8.GetBytes(text));
    }

    [Fact]
    public async Task 平文とgzを混ぜて探せる()
    {
        // 段階5（9.23修正「uvf でも '*.log,*.gz' を」）
        MakeSet();
        WriteGz("c.log.gz", "1 gz INFO\n2 gz ERROR\n");

        var run = await InDir("*.log,*.gz", "ERROR");

        Assert.Equal(UvfExit.Found, run.Exit);
        Assert.Equal("a.log:2\t2 a.log ERROR\nb.log:2\t2 b.log ERROR\nc.log.gz:2\t2 gz ERROR\n", run.Out);
    }

    [Fact]
    public async Task zipは黙って素通りさせない()
    {
        // 平文として走査すると1件も当たらず、「このログにエラーは無い」と誤読させる（2026-09-22）
        MakeSet();
        using (var zip = System.IO.Compression.ZipFile.Open(P("c.zip"), System.IO.Compression.ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry("c.log").Open())) w.Write("1 zip ERROR\n");

        var run = await InDir("*", "ERROR");

        Assert.Equal(UvfExit.Error, run.Exit);                    // 探せなかったものがある
        Assert.Contains("c.zip", run.Err);
        Assert.Contains("a.log:2\t", run.Out);                    // 平文のぶんは出す
    }

    [Theory]
    [InlineData("1")]   // OS の zlib
    [InlineData("0")]   // .NET の展開（切れていても例外を出さないので、末尾と照らして気づく）
    public async Task 途中で切れたgzは知らせてexit2(string systemZlib)
    {
        MakeSet();
        var sb = new StringBuilder();
        for (int i = 0; i < 20_000; i++) sb.Append($"{i} gz ERROR payload=xxxxxxxxxxxxxxxx\n");
        WriteGz("c.log.gz", sb.ToString());
        byte[] bytes = File.ReadAllBytes(P("c.log.gz"));
        File.WriteAllBytes(P("c.log.gz"), bytes[..(bytes.Length * 2 / 3)]);

        string? saved = Environment.GetEnvironmentVariable("UWVIEW_SYSTEM_ZLIB");
        Environment.SetEnvironmentVariable("UWVIEW_SYSTEM_ZLIB", systemZlib);
        try
        {
            var run = await InDir("*.log,*.gz", "ERROR");
            Assert.Equal(UvfExit.Error, run.Exit);
            Assert.Contains("c.log.gz", run.Err);
            Assert.Contains("a.log:2\t", run.Out);               // 読めたぶんは出す
        }
        finally { Environment.SetEnvironmentVariable("UWVIEW_SYSTEM_ZLIB", saved); }
    }

    /// <summary>
    /// pbf はこの版では扱わない（指示書 段階7）。
    /// テキストとして走査すると圧縮バイトを探しにいき「1件も無い」と答えてしまうので、名指しで断る。
    /// </summary>
    [Fact]
    public async Task pbfは断ってUwVGrepを案内する()
    {
        // 先頭が [長さ4バイト][BlobHeader("OSMHeader")] なら pbf（中身で見分ける）
        var header = new byte[] { 0, 0, 0, 14, 0x0A, 9 };
        File.WriteAllBytes(P("map.osm.pbf"), [.. header, .. "OSMHeader"u8, .. new byte[32]]);

        var run = await InDir("map.osm.pbf", "ERROR");

        Assert.Equal(UvfExit.Error, run.Exit);
        Assert.Contains("pbf", run.Err);
        Assert.Contains("add-on feature of UwVGrep", run.Err);              // 製品名だけの案内（コマンドの例は出さない）
        Assert.Empty(run.Out);
    }

    /// <summary>Word（中身は zip）。<c>word/document.xml</c> があれば Word（v1.8.3 extFS E-5）。</summary>
    private void WriteDocx(string name, string text)
    {
        using var zip = new System.IO.Compression.ZipArchive(File.Create(P(name)), System.IO.Compression.ZipArchiveMode.Create);
        using var w = new StreamWriter(zip.CreateEntry("word/document.xml").Open());
        w.Write($"<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>{text}</w:t></w:r></w:p></w:body></w:document>");
    }

    /// <summary>
    /// Word・Excel・PDF は、文字を取り出しながら探す（v1.8.3.2 から。それまでは断っていた）。
    /// .docx は中身が zip でも「zip です」とは言わない。古い形式（.doc）は読めないので、その理由を出して終了コード 2。
    /// </summary>
    [Fact]
    public async Task WordとExcelとPDFを取り出しながら探す()
    {
        WriteDocx("report.docx", "ERROR timeout");
        File.Copy(OfficeSamples.Fixture("office-ja.pdf"), P("spec.pdf"));
        OfficeSamples.WriteXlsx(P("sales.xlsx"));
        File.WriteAllBytes(P("old.doc"), [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, .. new byte[504]]);

        var word = await InDir("report.docx", "timeout");
        Assert.Equal(UvfExit.Found, word.Exit);
        Assert.Equal("1\tERROR timeout\n", word.Out);

        var pdf = await InDir("spec.pdf", "文章");          // 康煕部首（⽂）のままだと当たらない
        Assert.Equal(UvfExit.Found, pdf.Exit);
        Assert.Contains("左の段の文章です", pdf.Out);

        var shown = await InDir("sales.xlsx", "2025/1/21");   // Excel は表示されている値
        Assert.Contains("売上!2\tりんご\t2025/1/21\t1,234,567円", shown.Out);
        Assert.Equal(UvfExit.NotFound, (await InDir("sales.xlsx", "45678")).Exit);
        Assert.Equal(UvfExit.Found, (await InDir("sales.xlsx", "45678", "--raw")).Exit);

        var old = await InDir("old.doc", "timeout");
        Assert.Equal(UvfExit.Error, old.Exit);
        Assert.Contains("old Word", old.Err);

        // 切れた .docx は「0 件」ではなく、壊れていると知らせて終了コード 2（2026-10-10 レビュー指摘）
        var bytes = File.ReadAllBytes(P("report.docx"));
        File.WriteAllBytes(P("cut.docx"), bytes[..(bytes.Length / 2)]);
        var cut = await InDir("cut.docx", "ERROR");
        Assert.Equal(UvfExit.Error, cut.Exit);
        Assert.Contains("damaged", cut.Err);
    }

    /// <summary>複数ファイルでも Word・Excel・PDF を取り出しながら探す。名前で分からないものは開いたときに中身で見分ける。</summary>
    [Fact]
    public async Task 複数ファイルでもWordとPDFを取り出しながら探し古い形式は飛ばす()
    {
        File.WriteAllText(P("a.log"), "a timeout\n");
        WriteDocx("b.docx", "b timeout");
        File.Copy(OfficeSamples.Fixture("office-ja.pdf"), P("c.pdf"));
        File.Copy(OfficeSamples.Fixture("office-ja.pdf"), P("d.dat"));    // 名前は普通・中身は PDF
        WriteDocx("e.bin", "e timeout");                                   // 名前は普通・中身は Word
        File.WriteAllBytes(P("old.doc"), [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, .. new byte[504]]);
        const string pdfLine = "本契約は、甲と乙の間で締結される。timeout は 30 秒とする。";

        var run = await InDir("*", "timeout");

        Assert.Equal(UvfExit.Error, run.Exit);                             // 飛ばしたもの（old.doc）があるので 2
        Assert.Equal($"a.log:1\ta timeout\nb.docx:1\tb timeout\nc.pdf:3\t{pdfLine}\nd.dat:3\t{pdfLine}\ne.bin:1\te timeout\n", run.Out);
        Assert.Contains("old.doc", run.Err);
        Assert.DoesNotContain("有料版", run.Err);
    }

    /// <summary>
    /// 名前は普通でも中身が圧縮・pbf のものは、検索で開いたときに先頭で見分ける（v1.7.3.6.5 で検索の前の判定を省いた）。
    /// 圧縮はその場で展開して探し、出力は並びどおり。pbf は断って exit 2。
    /// </summary>
    [Fact]
    public async Task 名前が普通でも中身で圧縮とpbfを見分ける()
    {
        File.WriteAllText(P("a.log"), "a seq=7 first\n");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "sample.log.zst"), P("b.log.1"));   // zstd の中身
        var header = new byte[] { 0, 0, 0, 14, 0x0A, 9 };
        File.WriteAllBytes(P("c.dat"), [.. header, .. "OSMHeader"u8, .. new byte[32]]);                  // pbf の中身
        File.WriteAllText(P("d.log"), "d seq=7 last\n");
        string expectedB = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "TestData", "sample.log"))
            .Select((line, i) => (line, i)).Where(x => x.line.Contains("seq=7 ")).Select(x => $"b.log.1:{x.i + 1}\t{x.line}\n")
            .Aggregate("", (a, b) => a + b);

        var run = await InDir("*", "seq=7 ");

        Assert.Equal(UvfExit.Error, run.Exit);
        Assert.Equal("a.log:1\ta seq=7 first\n" + expectedB + "d.log:1\td seq=7 last\n", run.Out);
        Assert.Contains("c.dat", run.Err);
        Assert.Contains("pbf", run.Err);
    }

    /// <summary>
    /// gz は「テキストを圧縮したもの」だけを扱う（9.24修正）。
    /// 画像やデータベースを gzip したものを索引にしても探せず、時間とディスクだけを使う。
    /// ただし UTF-16 は 0 バイトを含むがテキストなので、BOM があれば通す。
    /// </summary>
    [Fact]
    public async Task テキストでないgzは断る_UTF16は読める()
    {
        WriteGz("photo.jpg.gz", [0xFF, 0xD8, 0xFF, 0xE0, .. new byte[600]]);
        WriteGz("utf16.log.gz", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("ERROR tokyo\nINFO ok\n")]);

        var binary = await InDir("photo.jpg.gz", "ERROR");
        Assert.Equal(UvfExit.Error, binary.Exit);
        Assert.Contains("photo.jpg.gz", binary.Err);
        Assert.Empty(binary.Out);

        var wide = await InDir("utf16.log.gz", "ERROR");
        Assert.Equal(UvfExit.Found, wide.Exit);
        Assert.Contains("ERROR tokyo", wide.Out);
    }

    [Fact]
    public async Task 複数ファイルでもテキストでないgzだけを外して残りは探す()
    {
        WriteGz("photo.jpg.gz", [0xFF, 0xD8, 0xFF, 0xE0, .. new byte[600]]);
        WriteGz("app.log.gz", "a1 ERROR\na2 INFO\n"u8.ToArray());

        var run = await InDir("*.gz", "ERROR");

        Assert.Equal(UvfExit.Error, run.Exit);              // 探せなかったものがある
        Assert.Contains("app.log.gz:1\ta1 ERROR", run.Out); // 探せたぶんは出す
        Assert.Contains("photo.jpg.gz", run.Err);
    }

    private void WriteGz(string name, byte[] contents)
    {
        using var file = File.Create(P(name));
        using var gz = new GZipStream(file, CompressionLevel.Fastest);
        gz.Write(contents);
    }

    [Fact]
    public async Task 複数ファイルで見つからなければ1を返す()
    {
        MakeSet();
        var run = await InDir("a.log b.log", "NOSUCHWORD");
        Assert.Equal(UvfExit.NotFound, run.Exit);
        Assert.Equal("", run.Out);
    }

    [Fact]
    public async Task 複数ファイルのJSONにはファイル名が入る()
    {
        MakeSet();
        var run = await InDir("a.log b.log", "ERROR", "--json");
        var first = System.Text.Json.JsonDocument.Parse(run.Out.Split('\n')[0]).RootElement;
        Assert.Equal("a.log", first.GetProperty("file").GetString());
        Assert.Equal(2, first.GetProperty("n").GetInt64());
    }

    // ── --json（JSON Lines・Wide Field v1.7.0 段階2）────────────────

    [Theory]
    [InlineData("ERROR")]
    [InlineData("error", "-i")]
    [InlineData("dev[12]", "-E")]
    [InlineData("ERROR", "-v")]
    public async Task JSONはテキスト出力と同じ中身になる(string pattern, string? option = null)
    {
        string log = WriteLog();
        string[] args = option is null ? [log, pattern] : [log, pattern, option];

        var text = await Uvf(args);
        var json = await Uvf([.. args, "--json"]);

        var back = json.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => System.Text.Json.JsonDocument.Parse(line).RootElement)
            .Select(o => $"{o.GetProperty("n").GetInt64()}\t{o.GetProperty("line").GetString()}\n");
        Assert.Equal(text.Out, string.Concat(back));
    }

    [Fact]
    public async Task JSONは1行に1つのオブジェクトで日本語はそのまま出す()
    {
        string path = P("ja.log");
        File.WriteAllText(path, "1行目 東京\n2行目 大阪\n");

        var run = await Uvf(path, "東京", "--json");
        Assert.Equal(UvfExit.Found, run.Exit);
        Assert.Equal("""{"n":1,"line":"1行目 東京"}""" + "\n", run.Out);
    }

    [Fact]
    public async Task JSONと画面表示は一緒に使えない()
    {
        string log = WriteLog();
        var run = await Uvf(log, "ERROR", "--json", "-open");
        Assert.Equal(UvfExit.Error, run.Exit);
        Assert.Contains("--json", run.Err);
    }

    // ── --version / --help（9.21修正）────

    [Theory]
    [InlineData("--version")]
    [InlineData("-version")]
    public async Task 版数を聞かれたら出す(string flag)
    {
        var r = await Uvf(flag);
        Assert.Equal(UvfExit.Found, r.Exit);
        Assert.Equal("", r.Err);
        Assert.StartsWith("uvf ", r.Out);
        Assert.EndsWith("\n", r.Out);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    public async Task 使い方を聞かれたら標準出力に出す(string flag)
    {
        var r = await Uvf(flag);
        Assert.Equal(UvfExit.Found, r.Exit);
        Assert.Contains("-open", r.Out);        // stdout に出す（エラーではない）
        Assert.Equal("", r.Err);
    }

    [Fact]
    public void 使い方の最後に詳しい使い方の案内がある()   // 指示-20261219-14
    {
        Assert.EndsWith("詳しい使い方: https://uvp.y42u.net/uvf-manuaru/", UvfCli.Usage(true).TrimEnd());
        Assert.EndsWith("More: https://uvp.y42u.net/en/uvf-manuaru-en/", UvfCli.Usage(false).TrimEnd());
        Assert.EndsWith("詳しい使い方: https://tech.y42u.net/uwvgrep-screens/#cli", UvfCli.Usage(true, "uvg").TrimEnd());
        Assert.EndsWith("More: https://tech.y42u.net/uwvgrep-screens/#cli", UvfCli.Usage(false, "uvg").TrimEnd());
        Assert.DoesNotContain("@MANUAL@", UvfCli.Usage(true) + UvfCli.Usage(false));
    }

    [Fact]
    public async Task 版数の後ろにビルド番号を出す()
    {
        using var stdout = new MemoryStream();
        var env = new UvfEnvironment { StdOut = stdout, StdErr = new StringWriter(), AppVersion = "1.7.3.6.9", BuildNumber = "26.10.04.19" };
        Assert.Equal(UvfExit.Found, await UvfCli.RunAsync(["--version"], env));
        Assert.Equal("uvf (UwView) 1.7.3.6.9 (build 26.10.04.19)\n", Encoding.UTF8.GetString(stdout.ToArray()));
    }

    [Fact]
    public async Task 版数の指定と一緒に他の引数があれば従来どおり断る()
    {
        var r = await Uvf("--version", "extra");
        Assert.Equal(UvfExit.Error, r.Exit);
    }

    // ── gz は展開しながら検索する（9.19修正）────────────

    private string Gzip(string plainPath, string? name = null)
    {
        string gz = P(name ?? Path.GetFileName(plainPath) + ".gz");
        using var fs = File.Create(gz);
        using var z = new GZipStream(fs, CompressionLevel.Fastest);
        z.Write(File.ReadAllBytes(plainPath));
        return gz;
    }

    [Theory]
    [InlineData("ERROR")]
    [InlineData("東京")]
    public async Task gzは平文と同じ結果を出す(string pattern)
    {
        string log = WriteLog();
        string gz = Gzip(log);
        string dir = Path.GetDirectoryName(log)!;
        var before = Directory.GetFiles(dir).Order(StringComparer.Ordinal).ToArray();

        var plain = await Uvf(log, pattern);
        var fromGz = await Uvf(gz, pattern);
        Assert.Equal(UvfExit.Found, fromGz.Exit);
        Assert.Equal(Reference(log, pattern), fromGz.Out);
        Assert.Equal(plain.Out, fromGz.Out);
        Assert.Equal(before, Directory.GetFiles(dir).Order(StringComparer.Ordinal).ToArray());   // uvf はファイルを作らない
    }

    [Theory]
    [InlineData("-i")]
    [InlineData("-E")]
    [InlineData("-v")]
    public async Task gzでもオプション付きの結果が平文と同じ(string option)
    {
        string log = WriteLog();
        string gz = Gzip(log);
        string pattern = option == "-E" ? "dev[12] 東京" : "error";

        var plain = await Uvf(log, pattern, option);
        var fromGz = await Uvf(gz, pattern, option);
        Assert.Equal(plain.Exit, fromGz.Exit);
        Assert.Equal(plain.Out, fromGz.Out);
    }

    [Fact]
    public async Task gzで手元に残す範囲を越える大きさでも平文と同じ()
    {
        // 展開したものは直近 64MB だけ手元に残す。それを何度も越える大きさで確かめる
        string log = WriteLog("big.log", 2_000_000);   // 約 90MB
        string gz = Gzip(log);

        var plain = await Uvf(log, "seq=1999999");
        var fromGz = await Uvf(gz, "seq=1999999");
        Assert.Equal(UvfExit.Found, fromGz.Exit);
        Assert.Equal(plain.Out, fromGz.Out);

        var countPlain = await Uvf(log, "ERROR");
        var countGz = await Uvf(gz, "ERROR");
        Assert.Equal(countPlain.Out, countGz.Out);
    }

    [Fact]
    public async Task gzの長い行と改行の無い最終行も平文と同じ()
    {
        string log = P("long.log");
        File.WriteAllText(log, "head\n" + new string('x', 6_000_000) + "TARGET" + new string('y', 100) + "\nmid TARGET\ntail TARGET");
        string gz = Gzip(log);

        var plain = await Uvf(log, "TARGET");
        var fromGz = await Uvf(gz, "TARGET");
        Assert.Equal(UvfExit.Found, fromGz.Exit);
        Assert.Equal(plain.Out, fromGz.Out);
        Assert.Equal(3, fromGz.Out.Count(c => c == '\n'));
    }

    [Fact]
    public async Task 連結したgzも全部探す()
    {
        string a = WriteLog("a.log", 3_000);
        string b = P("b.log");
        File.WriteAllText(b, "second member ERROR\n");
        string gz = P("cat.log.gz");
        await File.WriteAllBytesAsync(gz, [.. File.ReadAllBytes(Gzip(a)), .. File.ReadAllBytes(Gzip(b))]);

        var r = await Uvf(gz, "ERROR");
        Assert.Equal(UvfExit.Found, r.Exit);
        Assert.EndsWith("3001\tsecond member ERROR\n", r.Out);
    }

    [Fact]
    public async Task 途中で切れたgzはexit2で知らせる()
    {
        string gz = Gzip(WriteLog());
        byte[] whole = await File.ReadAllBytesAsync(gz);
        await File.WriteAllBytesAsync(gz, whole[..(whole.Length * 2 / 3)]);

        var r = await Uvf(gz, "ERROR");
        Assert.Equal(UvfExit.Error, r.Exit);
        // 「壊れている」とは言わない（元のファイルを消されかねない。9.21修正）
        Assert.Contains("could not be read to the end", r.Err);
        Assert.Contains("Please keep the original file", r.Err);
        Assert.DoesNotContain("corrupt", r.Err, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task zipはGUIで開くよう案内する()
    {
        string zip = P("app.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var entry = new StreamWriter(archive.CreateEntry("app.log").Open()))
            entry.Write("ERROR here\n");

        var r = await Uvf(zip, "ERROR");
        Assert.Equal(UvfExit.Error, r.Exit);
        Assert.Contains("-open", r.Err);
        Assert.Equal("", r.Out);
    }

    // ── -open（GUI）─────────────────────────────────────────

    [Fact]
    public async Task 先頭のopenはGUIを起動してファイルとパターンを渡す()
    {
        string log = WriteLog();
        var none = await Uvf("-open");
        Assert.Equal(UvfExit.Found, none.Exit);
        Assert.Equal([(null, null)], none.Launched);

        var file = await Uvf("-open", log);
        Assert.Equal([(Path.GetFullPath(log), null)], file.Launched);

        var both = await Uvf("-open", log, "ERROR");
        Assert.Equal([(Path.GetFullPath(log), "ERROR")], both.Launched);
        Assert.Equal("", both.Out);
    }

    [Fact]
    public async Task 末尾のopenは結果をGUIで表示しstdoutには出さない()
    {
        string log = WriteLog();
        var r = await Uvf(log, "ERROR", "-open");
        Assert.Equal(UvfExit.Found, r.Exit);
        Assert.Equal([(Path.GetFullPath(log), "ERROR")], r.Launched);
        Assert.Equal("", r.Out);
    }

    [Fact]
    public async Task openで存在しないファイルはGUIを起動せずエラー()
    {
        var r = await Uvf("-open", P("missing.log"), "ERROR");
        Assert.Equal(UvfExit.Error, r.Exit);
        Assert.Empty(r.Launched);
    }

    [Fact]
    public async Task GUIが見つからなければエラーで案内する()
    {
        string log = WriteLog();
        var r = await Uvf(false, "-open", log);
        Assert.Equal(UvfExit.Error, r.Exit);
        Assert.Contains("not found", r.Err);
    }

    // ── 補助 ───────────────────────────────────────────────

    private static string ToGrepForm(string uvf)
        => string.Concat(uvf.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                            .Select(l => { int t = l.IndexOf('\t'); return l[..t] + ":" + l[(t + 1)..] + "\n"; }));

    private static string? Grep(string path, string pattern)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("/usr/bin/env")
            { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "grep", "-nF", pattern, path }) psi.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(psi);
            if (p is null) return null;
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode is 0 or 1 ? output : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    // ── 指示書 §9・§10: --help files / --help regex と正規表現の方言 ──

    [Theory]
    [InlineData("files", "'**/*.log'")]
    [InlineData("regex", "IsCJKUnifiedIdeographs")]
    public async Task help_の詳しい説明が出る(string topic, string expected)
    {
        var run = await Uvf("--help", topic);
        Assert.Equal(UvfExit.Found, run.Exit);
        Assert.Contains(expected, run.Out);
        Assert.Contains("--help files", (await Uvf("--help")).Out);   // 本体からも案内する
    }

    [Fact]
    public async Task POSIX文字クラスは探す前に止めて書き換えを案内する()
    {
        string log = WriteLog();
        var run = await Uvf(log, "[[:alpha:]]+", "-E");
        Assert.Equal(UvfExit.Error, run.Exit);
        Assert.Contains(@"\p{L}", run.Err);
    }

    [Fact]
    public async Task ripgrepの名前付きグループがそのまま動く()
    {
        string log = WriteLog();
        var run = await Uvf(log, "(?P<lv>ERROR) dev(?P<d>2)", "-E");
        Assert.Equal(UvfExit.Found, run.Exit);
        Assert.Equal((await Uvf(log, "(?<lv>ERROR) dev(?<d>2)", "-E")).Out, run.Out);
    }

    /// <summary>UTF-32 は扱わない（オーナー指示 2026-10-24）。1 本なら理由を出して終了コード 2、複数なら飛ばして残りを探す。</summary>
    [Fact]
    public async Task UTF32は断って終了コード2_複数では飛ばす()
    {
        File.WriteAllBytes(P("le.txt"), [0xFF, 0xFE, 0, 0, .. new UTF32Encoding(false, false).GetBytes("ERROR a\nINFO b\n")]);
        File.WriteAllBytes(P("be.txt"), [0, 0, 0xFE, 0xFF, .. new UTF32Encoding(true, false).GetBytes("ERROR a\nINFO b\n")]);
        foreach (var f in new[] { "le.txt", "be.txt" })
        {
            var one = await Uvf(P(f), "ERROR");
            Assert.Equal(UvfExit.Error, one.Exit);
            Assert.Contains("UTF-32 files are not supported", one.Err);
            Assert.Equal("", one.Out);
        }
        File.WriteAllText(P("ok.txt"), "ERROR ok\n");
        var many = await InDir("*.txt", "ERROR");
        Assert.Equal(UvfExit.Error, many.Exit);
        Assert.Contains("ok.txt:1\tERROR ok", many.Out);
        Assert.DoesNotContain("le.txt:", many.Out);
        Assert.Contains("UTF-32", many.Err);

        // UTF-16LE で 1 字目が U+0000 のもの（先頭 4 バイトが UTF-32LE の BOM と同じ）は断らない（検査課 2026-10-24 §4-2）。
        // 件数は見ない（BOM 付きの UTF-16LE で 2 行目からが見つからないのは別の弱点。testsuite/weak-points.md の 1）
        File.WriteAllBytes(P("nul16.txt"), [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("\0head\nERROR 東京\n")]);
        var nul = await Uvf(P("nul16.txt"), "ERROR");
        Assert.NotEqual(UvfExit.Error, nul.Exit);
        Assert.DoesNotContain("UTF-32", nul.Err);
        File.Delete(P("nul16.txt"));

        // 複数で飛ばした理由も日本語の環境なら日本語で、名前は 1 回だけ（検査課 2026-10-24 §4-1）
        string saved = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(_dir);
        try
        {
            var ja = await Uvf(true, japanese: true, "*.txt", "ERROR");
            Assert.Equal(UvfExit.Error, ja.Exit);
            Assert.Contains("uvf: UTF-32 のファイルは扱いません（UTF-8・UTF-16・Shift_JIS・EUC-JP にしてから開いてください）: le.txt", ja.Err);
            Assert.DoesNotContain("not supported", ja.Err);
            Assert.DoesNotContain("読めませんでした", ja.Err);
            var line = ja.Err.Split('\n').Single(l => l.Contains("be.txt"));
            Assert.Equal(1, line.Split("be.txt").Length - 1);
        }
        finally { Directory.SetCurrentDirectory(saved); }
    }
}
