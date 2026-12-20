using System.IO.Compression;
using System.Text;
using UwView.Core;
using UwView.Core.Cli;
using UwView.Core.Documents;
using Xunit;

namespace UwView.Core.Tests;

/// <summary>平文でない形式を読む部品の差し込み口（<see cref="FormatReaders"/>）。部品が無いときは、開く前に断る。</summary>
public sealed class FormatReadersTests : IDisposable
{
    private readonly ICompressedReader? _compressed = FormatReaders.Compressed;
    private readonly IDocumentReader? _documents = FormatReaders.Documents;
    private readonly Func<string, string, bool, string> _text = FormatReaders.UnavailableText;
    private readonly string _dir = Directory.CreateTempSubdirectory("uwview-readers-").FullName;

    public void Dispose()
    {
        (FormatReaders.Compressed, FormatReaders.Documents, FormatReaders.UnavailableText) = (_compressed, _documents, _text);
        Directory.Delete(_dir, recursive: true);
    }

    private string Path_(string name) => Path.Combine(_dir, name);

    private string Gz(string name, string text = "alpha\nneedle\n")
    {
        using var file = File.Create(Path_(name));
        using var gz = new GZipStream(file, CompressionLevel.Fastest);
        gz.Write(Encoding.UTF8.GetBytes(text));
        return Path_(name);
    }

    private static Task<(int Code, string Out, string Err)> Run(params string[] args) => Run(true, args);

    private static async Task<(int Code, string Out, string Err)> Run(bool japanese, params string[] args)
    {
        var output = new MemoryStream();
        var error = new StringWriter();
        int code = await UvfCli.RunAsync(args, new UvfEnvironment
        {
            StdOut = output, StdErr = error, Japanese = japanese,
        });
        return (code, Encoding.UTF8.GetString(output.ToArray()), error.ToString());
    }

    [Fact]
    public void 既定では読む部品は入っていない()
    {
        Assert.Null(FormatReaders.Compressed);
        Assert.Null(FormatReaders.Documents);
        Assert.False(FormatReaders.CanReadCompressed || FormatReaders.CanReadDocuments);
    }

    /// <summary>名前で圧縮と分からない物は、中身が書庫かもしれないので、先に展開することも言う。</summary>
    [Fact]
    public async Task 名前で分からない圧縮は書庫のときの案内も出す()
    {
        string plainName = Gz("bundle.1"), gz = Gz("a.gz");
        Assert.Contains("中身が tar の書庫なら、先に展開してください", (await Run(plainName, "needle")).Err);
        Assert.Contains("if it contains a tar archive, extract it first", (await Run(false, plainName, "needle")).Err);
        Assert.Contains("先に展開してください", (await Run($"{plainName},{gz}", "needle")).Err);
        Assert.DoesNotContain("tar", (await Run(gz, "needle")).Err);
    }

    /// <summary>7 形式とも、開く前に断り、開けるアプリの名前を言う。</summary>
    [Theory]
    [InlineData("gz", "gzip")]
    [InlineData("bz2", "bzip2")]
    [InlineData("xz", "xz")]
    [InlineData("lzma", "lzma")]
    [InlineData("zst", "zstd")]
    [InlineData("lz4", "lz4")]
    [InlineData("br", "brotli")]
    public async Task 圧縮の7形式は断って開けるアプリを言う(string extension, string format)
    {
        string path = Path_("sample.log." + extension);
        if (extension == "gz") Gz("sample.log.gz");
        else File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "sample.log." + extension), path);
        var run = await Run(path, "seq");
        Assert.Equal((UvfExit.Error, ""), (run.Code, run.Out));
        Assert.Contains($"sample.log.{extension}（{format}）", run.Err);
        Assert.Contains("UwVGrep", run.Err);
    }

    /// <summary>読む部品があっても開けない物（tar・古い形式・壊れた物）には、「UwVGrep で開ける」と言わない。</summary>
    [Theory]
    [InlineData("a.tar.gz")]
    [InlineData("a.tgz")]
    public async Task 圧縮したtarは展開するよう伝える(string name)
    {
        var run = await Run(Gz(name), "needle");
        Assert.Equal(UvfExit.Error, run.Code);
        Assert.Contains("tar", run.Err);
        Assert.DoesNotContain("UwVGrep", run.Err);
    }

    [Fact]
    public async Task 古い形式と壊れた文書はその理由を出す()
    {
        File.WriteAllBytes(Path_("old.doc"), [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, .. new byte[504]]);
        File.WriteAllText(Path_("cut.docx"), "");
        Assert.Equal(OfficeReject.LegacyWord, OfficeDocumentFile.Probe(Path_("old.doc")).Reject);
        Assert.Equal(OfficeReject.Corrupt, OfficeDocumentFile.Probe(Path_("cut.docx")).Reject);
        Assert.DoesNotContain("UwVGrep", (await Run(Path_("old.doc"), "x")).Err);
    }

    [Theory]
    [InlineData("a.log.gz")]
    [InlineData("app.log.1")]    // 回転ログ（名前では分からない）も、文字化けしたまま探さない
    public async Task 部品が無ければ圧縮は開く前に断る(string name)
    {
        string path = Gz(name);
        FormatReaders.UnavailableText = (n, format, ja) => $"断り {n} {format} {ja}";

        var probe = CompressedInput.Probe(path);
        Assert.Equal((CompressedKind.None, CompressedReject.Unavailable), (probe.Kind, probe.Reject));

        var one = await Run(path, "needle");
        Assert.Equal((UvfExit.Error, ""), (one.Code, one.Out));
        Assert.Contains($"断り {name} gzip True", one.Err);
    }

    /// <summary>zip は画面でも開けないので、画面を案内せず展開を案内する。</summary>
    [Fact]
    public async Task zipは展開するよう伝える()
    {
        OfficeSamples.WritePlainZip(Path_("a.zip"));
        foreach (bool japanese in new[] { true, false })
        {
            var run = await Run(japanese, Path_("a.zip"), "needle");
            Assert.Equal((UvfExit.Error, ""), (run.Code, run.Out));
            Assert.Contains(japanese ? "展開してから" : "extract the zip file first", run.Err);
            Assert.Contains("a.zip", run.Err);
            Assert.Contains("UwVGrep", run.Err);
            Assert.DoesNotContain("-open", run.Err);
        }
    }

    /// <summary>名前が .docx でない Word も、断りの文では中身の形式を言う（1 本でも、まとめてでも）。</summary>
    [Fact]
    public async Task 断りの文の形式は中身で決める()
    {
        OfficeSamples.WriteDocx(Path_("memo.bin"));
        OfficeSamples.WriteXlsx(Path_("table.dat"));
        File.WriteAllText(Path_("plain.log"), "needle\n");
        Assert.Contains("memo.bin（Word）", (await Run(Path_("memo.bin"), "needle")).Err);
        string many = (await Run(Path_("*"), "needle")).Err;
        Assert.Contains("（Word・Excel）", many);
        Assert.DoesNotContain("zip", many);
    }

    [Fact]
    public async Task 部品が無くても平文とzipの扱いは変わらない()
    {
        File.WriteAllText(Path_("plain.log"), "alpha\nneedle\n");
        OfficeSamples.WritePlainZip(Path_("a.zip"));
        FormatReaders.Compressed = new TestGzipReader();
        var before = await Run(Path_("plain.log"), "needle");
        var zipBefore = await Run(Path_("a.zip"), "needle");
        (FormatReaders.Compressed, FormatReaders.Documents) = (null, null);
        var after = await Run(Path_("plain.log"), "needle");
        Assert.Equal((before.Code, before.Out), (after.Code, after.Out));
        Assert.Equal(UvfExit.Found, after.Code);
        Assert.Equal(zipBefore, await Run(Path_("a.zip"), "needle"));
    }

    [Fact]
    public async Task 複数ファイルでは読めない形式だけを名指しして外す()
    {
        File.WriteAllText(Path_("plain.log"), "needle here\n");
        Gz("old.log.gz");
        OfficeSamples.WriteDocx(Path_("memo.docx"));
        var run = await Run(Path_("*"), "needle");
        Assert.Equal(UvfExit.Error, run.Code);
        Assert.Contains("needle here", run.Out);
        Assert.Contains("memo.docx ほか 1 本（Word・gzip）", run.Err);     // 1 本ずつ繰り返さない
        Assert.Single(run.Err.Split("UwVGrep")[1..]);
    }

    [Fact]
    public async Task 部品が無ければWordとExcelとPDFは開く前に断る()
    {
        OfficeSamples.WriteDocx(Path_("a.docx"));
        OfficeSamples.WriteXlsx(Path_("a.xlsx"));
        File.WriteAllText(Path_("a.pdf"), "%PDF-1.7\n");
        foreach (var (name, format) in new[] { ("a.docx", "Word"), ("a.xlsx", "Excel"), ("a.pdf", "PDF") })
        {
            Assert.Equal(OfficeReject.Unavailable, OfficeDocumentFile.Probe(Path_(name)).Reject);
            var e = Assert.Throws<OfficeRejectedException>(() => OfficeText.Check(Path_(name)));
            Assert.Contains(format, e.Japanese);
            Assert.Contains(format, e.English);
            var run = await Run(Path_(name), "x");
            Assert.Equal((UvfExit.Error, ""), (run.Code, run.Out));
            Assert.Contains($"{name}（{format}）", run.Err);
        }
    }

    /// <summary>使えるかどうかは開く前だけ見る。途中で使えなくなっても、開いた物は最後まで読める。</summary>
    [Fact]
    public void 使えなくなっても開いている物は最後まで読める()
    {
        var reader = new TestGzipReader();
        FormatReaders.Compressed = reader;
        string path = Gz("a.log.gz", "one\ntwo\n");
        Assert.True(CompressedInput.Probe(path).IsCompressed);
        using var stream = CompressedFormats.Open(path, CompressedKind.Gzip);
        reader.IsAvailable = false;
        Assert.Equal("one\ntwo\n", new StreamReader(stream).ReadToEnd());
        Assert.Equal(CompressedReject.Unavailable, CompressedInput.Probe(path).Reject);
        Assert.Equal(1, reader.Opened);
    }
}
