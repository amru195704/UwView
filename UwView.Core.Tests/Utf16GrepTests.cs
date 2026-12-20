using System.Text;
using UwView.Core;
using UwView.Core.Cli;

namespace UwView.Core.Tests;

/// <summary>UTF-16（BOM 付き）の検索が、同じ中身の UTF-8 と 1 字も違わない出力になること。</summary>
public class Utf16GrepTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("uvf-u16-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    private static readonly Encoding Le = new UnicodeEncoding(false, true), Be = new UnicodeEncoding(true, true);

    // Ċ（0A 01）・上（0A 4E）・਀（00 0A）・č（0D 01）は、改行と同じバイトを含む別の文字
    private const string Tricky = "ERROR 1\r\nĊ上਀ error č\r\n日本語 ERROR 2 č\r\n\r\nK elvin k=\u212A Error\r\nERRORS\r\n漢字😀の行\r\nlast ERROR 3";

    private async Task<(int Exit, string Out)> Run(Encoding encoding, string text, string[] args, bool stdin = false, int files = 1)
    {
        string dir = Directory.CreateDirectory(Path.Combine(_dir, encoding.WebName + (stdin ? "-in" : ""))).FullName;
        byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(text)];
        var names = Enumerable.Range(1, files).Select(i => Path.Combine(dir, $"f{i}.txt")).ToArray();
        foreach (var n in names) await File.WriteAllBytesAsync(n, bytes);
        using var stdout = new MemoryStream();
        var env = new UvfEnvironment
        {
            StdOut = stdout, StdErr = new StringWriter(), Japanese = false, LaunchGui = (_, _) => true,
            StdIn = stdin ? () => new Dribble(bytes) : null,
        };
        int code = await UvfCli.RunAsync([.. stdin ? ["-"] : names, args[0], .. args[1..]], env);
        return (code, Encoding.UTF8.GetString(stdout.ToArray()).Replace(dir, "D"));
    }

    /// <summary>3 バイトずつしか返さない入力（文字の途中で切れる）。</summary>
    private sealed class Dribble(byte[] data) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 3));
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, 3)]);
    }

    public static TheoryData<string> Options =>
    [
        "ERROR", "ERROR|-i", "ERROR|-w", "ERROR|-w|-i", "ERROR|-v", "ERROR|-v|-i", "ERROR|-c", "ERROR|-l", "ERROR|-m|2", "ERROR|-m|1|-v",
        "k|-i", "č", "Ċ", "上", "日本語", "😀", "nothing", "nothing|-v", "^$|-E", "č$|-E", "ERROR \\d$|-E", "^ERROR|-E|-i", "ERROR|-E|-v", "ERROR|--json",
    ];

    [Theory, MemberData(nameof(Options))]
    public async Task UTF8と同じ出力になる(string line)
    {
        string[] args = line.Split('|');
        foreach (string text in new[] { Tricky, Tricky + "\r\n", Tricky.Replace("\r", "") })
            foreach (var (stdin, files) in new[] { (false, 1), (false, 2), (true, 1) })
            {
                if (stdin && args.Contains("-l")) continue;
                var expected = await Run(new UTF8Encoding(true), text, args, stdin, files);
                Assert.Equal(expected, await Run(Le, text, args, stdin, files));
                Assert.Equal(expected, await Run(Be, text, args, stdin, files));
            }
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task 読みの境目と長い行でもUTF8と同じ(bool bigEndian)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < 400_000; i++) sb.Append("行 ").Append(i).Append(i % 7_777 == 0 ? " ERROR" : " ok").Append("\r\n");
        sb.Append('x', 6_000_000).Append("ERROR").Append('y', 3_000_000).Append("\r\n").Append("ERROR after\r\nend");
        string text = sb.ToString();
        foreach (string[] args in new string[][] { ["ERROR"], ["error", "-i", "-c"], ["ERROR", "-v", "-c"], ["ERROR \\d*$|after", "-E"] })
            Assert.Equal(await Run(new UTF8Encoding(true), text, args), await Run(bigEndian ? Be : Le, text, args));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task 行頭の位置は元のファイルのバイト位置(bool bigEndian)
    {
        var encoding = bigEndian ? Be : Le;
        byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(Tricky)];
        string path = Path.Combine(_dir, "p.txt");
        await File.WriteAllBytesAsync(path, bytes);
        await using var src = new SequentialFileByteSource(path);
        var found = EncodingDetector.Detect(src);
        var got = new List<(long Line, string Text)>();
        await RawGrep.RunAsync(src, found.BomLength, found.Encoding, new SearchOptions("ERROR"), false, (line, at, text) =>
        {
            Assert.Equal(encoding.GetString(text), encoding.GetString(bytes.AsSpan((int)at, text.Length)));
            Assert.True(at == 2 || encoding.GetString(bytes.AsSpan((int)at - 2, 2)) == "\n");
            got.Add((line, encoding.GetString(text)));
        });
        Assert.Equal([(0, "ERROR 1"), (2, "日本語 ERROR 2 č"), (5, "ERRORS"), (7, "last ERROR 3")], got);
    }
}
