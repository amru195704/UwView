using System.Text;
using System.Text.RegularExpressions;
using UwView.Core.Cli;

namespace UwView.Core.Tests;

/// <summary>長い行も、終わりまで正規表現を当てる（前は先頭 64KB だけを見ていた。<see cref="LineRegex"/>）。</summary>
public class LineRegexTests
{
    /// <summary>文字コード・行の長さ（64KB の前後・1 回の読みの前後・それより長い）・式の組。</summary>
    public static TheoryData<string, int, string, bool, bool> Cases()
    {
        var data = new TheoryData<string, int, string, bool, bool>();
        foreach (string enc in new[] { "utf-8", "shift_jis", "utf-16", "utf-16BE" })
            foreach (int length in new[] { 65_520, 70_000, 1_500_000, 9_000_000 })
                foreach (var (pattern, regex, icase) in new[]
                         { (@"TAR\w+T", true, false), (@"[0-9]{4}$", true, false), (@"^x+$", true, false), ("tokenk", false, true), ("練馬", false, false), ("練馬K", false, true) })
                    data.Add(enc, length, pattern, regex, icase);
        return data;
    }

    private static (byte[] Bytes, int Bom, Encoding Encoding, List<(long At, string Text)> Lines) Make(string name, int length)
    {
        EncodingDetector.EnsureCodePagesRegistered();
        var enc = name == "utf-8" ? new UTF8Encoding(false) : Encoding.GetEncoding(name);
        string x = new('x', length);
        string[] texts = ["head TARGET 2026", x + " TARGET TokenK 練馬k 2026", x, x + "0", "tail 練馬 TOKENK", "2026" + x + "1", x + "2026"];
        byte[] bom = name.StartsWith("utf-16") ? enc.GetPreamble() : [];
        var bytes = new List<byte>(bom);
        var lines = new List<(long, string)>();
        for (int i = 0; i < texts.Length; i++)
        {
            lines.Add((bytes.Count, texts[i]));
            bytes.AddRange(enc.GetBytes(texts[i] + (i == texts.Length - 1 ? "" : i % 2 == 0 ? "\n" : "\r\n")));
        }
        return (bytes.ToArray(), bom.Length, enc, lines);
    }

    private static long[] Expected(List<(long At, string Text)> lines, SearchOptions o, bool invert)
    {
        var regex = SearchService.BuildRegex(o);
        return lines.Where(l => regex.IsMatch(l.Text) != invert).Select(l => l.At).ToArray();
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task 長い行の後ろの一致も_どの経路でも同じに見つける(string encoding, int length, string pattern, bool regex, bool icase)
    {
        var (bytes, bom, enc, lines) = Make(encoding, length);
        string path = Path.Combine(Path.GetTempPath(), $"uwview_longline_{Guid.NewGuid():N}.txt");
        await File.WriteAllBytesAsync(path, bytes);
        try
        {
            await using var src = new MmapByteSource(path);
            var o = new SearchOptions(pattern, regex, icase);
            var hits = new List<long>();
            await SearchService.SearchAsync(src, bom, enc, o, hits.AddRange, separator: LineSeparator.For(enc, NewlineStyle.Lf));
            Assert.Equal(Expected(lines, o, false), hits);

            foreach (bool invert in new[] { false, true })
            {
                var grep = new List<(long Line, long At, int Length)>();
                await RawGrep.RunAsync(src, bom, enc, o, invert, (n, at, text) => grep.Add((n, at, text.Length)));
                Assert.Equal(Expected(lines, o, invert), grep.Select(g => g.At));
                Assert.All(grep, g => Assert.Equal((lines[(int)g.Line].At, enc.GetByteCount(lines[(int)g.Line].Text)), (g.At, g.Length)));
            }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void 後戻りの多い式でも_長い行で時間切れにしない()
    {
        var o = new SearchOptions("x.*y.*z", UseRegex: true);
        using var m = new LineRegex(PreparedSearch.Create(o), Encoding.UTF8);
        byte[] line = Encoding.UTF8.GetBytes(new string('x', 1_000_000));
        Assert.Throws<RegexMatchTimeoutException>(() => SearchService.BuildRegex(o).IsMatch(Encoding.UTF8.GetString(line)));
        Assert.False(m.IsMatch(line));
        Assert.True(m.IsMatch([.. line, .. "yz"u8]));
    }

    [Fact]
    public void 後戻りしない方式で書けない式は_時間切れを知らせる()
    {
        using var m = new LineRegex(PreparedSearch.Create(new SearchOptions(@"(x+)+\1y", UseRegex: true)), Encoding.UTF8);
        Assert.Throws<RegexMatchTimeoutException>(() => m.IsMatch(Encoding.UTF8.GetBytes(new string('x', 100_000))));
    }
}
