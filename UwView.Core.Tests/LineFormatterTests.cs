using System.Text;
using System.Text.Json;
using UwView.Core;

namespace UwView.Core.Tests;

/// <summary>1 行を整形して見せる（v3.1.0）。値の書き方は変えず、壊れた物は元の文のまま。</summary>
public class LineFormatterTests
{
    public LineFormatterTests() => EncodingDetector.EnsureCodePagesRegistered();

    [Fact]
    public void JSONは値の書き方を変えずに字下げする()
    {
        string line = """  {"a":1.0,"b":[1e3,-0,{"c":"x\u3042\"y","d":{}},[]],"あ":null , "a":true}""" + "\r";
        Assert.Equal((LineFormatKind.Json, """
            {
              "a": 1.0,
              "b": [
                1e3,
                -0,
                {
                  "c": "x\u3042\"y",
                  "d": {}
                },
                []
              ],
              "あ": null,
              "a": true
            }
            """.ReplaceLineEndings("\n")), LineFormatter.Format(line));
    }

    [Fact]
    public void 前に文のあるログのJSONも字下げする()
    {
        Assert.Equal((LineFormatKind.Json, "[2026-12-20 10:00] INFO {x} req\n{\n  \"id\": 1\n}"),
                     LineFormatter.Format("[2026-12-20 10:00] INFO {x} req {\"id\":1}"));
        Assert.Equal((LineFormatKind.Json, "rows:\n[\n  {\n    \"id\": 1\n  }\n]"), LineFormatter.Format("rows: [{\"id\":1}]"));
    }

    [Theory]
    [InlineData("{\"a\":1")] [InlineData("{\"a\":1,}")] [InlineData("{'a':1}")] [InlineData("{\"a\":1} 後ろの文")] [InlineData("{\"a\":1}{\"b\":2}")] [InlineData("{\"a\":{\"b\":1}")] [InlineData("[{\"a\":1}{\"b\":2}]")]
    [InlineData("")] [InlineData("  ")] [InlineData("ふつうの文 (3) [4]")] [InlineData("done in [3]")] [InlineData("{}x{}")]
    [InlineData("<a><b></a>")] [InlineData("<a>")] [InlineData("<165>1 2026-12-20 host app")] [InlineData("<!DOCTYPE a [<!ENTITY x \"y\">]><a>&x;</a>")]
    public void 壊れた物とふつうの文は元のまま(string line) => Assert.Equal((LineFormatKind.Text, line), LineFormatter.Format(line));

    [Fact]
    public void XMLは属性と文を変えずに字下げする()
    {
        string line = "<?xml version=\"1.0\"?><r a='1>2'  b=\"x\"><i>  文 &amp; </i><e/><m>前<b>太</b> 後</m><!-- <x> --><c><![CDATA[<y>]]></c><z></z></r>";
        Assert.Equal((LineFormatKind.Xml, """
            <?xml version="1.0"?>
            <r a='1>2'  b="x">
              <i>  文 &amp; </i>
              <e/>
              <m>
                前
                <b>太</b>
                後
              </m>
              <!-- <x> -->
              <c><![CDATA[<y>]]></c>
              <z></z>
            </r>
            """.ReplaceLineEndings("\n")), LineFormatter.Format(line));
    }

    [Fact]
    public void 深すぎる入れ子や字下げでふくらみすぎる物は元のまま_大きな物も短い時間で終わる()
    {
        string deep = new string('[', 2000) + new string(']', 2000);
        Assert.Equal((LineFormatKind.Text, deep), LineFormatter.Format(deep));
        string wide = string.Concat(Enumerable.Repeat("{\"a\":", 900)) + "[" + string.Join(",", Enumerable.Repeat("1", 1_000_000)) + "]" + new string('}', 900);
        Assert.Equal(LineFormatKind.Text, LineFormatter.Format(wide).Kind);

        string big = "{\"items\":[" + string.Join(",", Enumerable.Range(0, 250_000).Select(i => $"{{\"id\":{i},\"name\":\"名前 {i}\"}}")) + "]}";
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (kind, text) = LineFormatter.Format(big);
        byte[] rows = LineFormatter.Wrap(text, 80);
        Assert.Equal(LineFormatKind.Json, kind);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{watch.Elapsed}");
        Assert.True(rows.Length > big.Length);
        Assert.True(JsonElement.DeepEquals(JsonDocument.Parse(big).RootElement, JsonDocument.Parse(text).RootElement));
    }

    [Theory]
    [InlineData("abcdefghij", 8, "abcdefgh|ij")]
    [InlineData("あいうえお", 8, "あいうえ|お")]
    [InlineData("aあいうえ", 8, "aあいう|え")]
    [InlineData("1234567😀x", 8, "1234567|😀x")]
    [InlineData("a\tb\tc", 8, "a\t|b\t|c")]
    [InlineData("ab\n\ncd", 8, "ab||cd")]
    [InlineData("", 8, "")]
    [InlineData("12345678", 8, "12345678")]
    public void 幅で折り返す(string text, int cells, string expected)
    {
        byte[] rows = LineFormatter.Wrap(text, cells);
        Assert.Equal(expected.Replace('|', '\n') + "\n", Encoding.UTF8.GetString(rows.AsSpan(3)));
    }

    [Theory]
    [InlineData("utf-8")] [InlineData("utf-16")] [InlineData("utf-16BE")] [InlineData("shift_jis")]
    public async Task 長い行も切らずに読む(string name)
    {
        var enc = Encoding.GetEncoding(name);
        string longLine = string.Concat(Enumerable.Range(0, 60_000).Select(i => $"{i} 長い行 "));
        string[] lines = ["最初", longLine, "", "最後の行 " + longLine];
        byte[] bytes = [.. enc.GetPreamble(), .. enc.GetBytes(string.Join("\r\n", lines))];
        await using var s = await DocumentSession.CreateAsync("x", new MemoryByteSource(bytes));
        if (name == "shift_jis") s.SetEncoding(enc);
        await s.BuildIndexAsync();
        for (int i = 0; i < lines.Length; i++)
            Assert.Equal((lines[i], false), await s.Document.ReadWholeLineAsync(s.Document.LineStartOffset(i), LineFormatter.MaxBytes));
        Assert.True(s.Document.GetLine(1).Length < longLine.Length);      // 一覧の表示は今までどおり切る

        var (text, tooLong) = (await s.Document.ReadWholeLineAsync(s.Document.LineStartOffset(1), 100_000))!.Value;
        Assert.True(tooLong);
        Assert.StartsWith(text[..^1], longLine);
        int exact = (int)(s.Document.LineStartOffset(2) - s.Document.LineStartOffset(1));
        Assert.Equal((longLine, false), await s.Document.ReadWholeLineAsync(s.Document.LineStartOffset(1), exact));
    }
}
