using System.Text;

namespace UwView.Core.Tests;

/// <summary>
/// 画面は、見えている行の頭を「前の行の次」で順にたどって求める（索引の目印のある行だけは目印から取る）。
/// その位置が、1 行ずつ <see cref="LineDocument.LineStartOffset"/> で求めた位置と同じことを確かめる。
/// </summary>
public class LineStartChainTests
{
    /// <summary>[From, To) のデータがまだ届いていない読み取り元（ブラウザ版のまね）。</summary>
    private sealed class GapSource(byte[] data) : IByteSource
    {
        public long From = long.MaxValue, To;
        public long Length => data.Length;
        public int Read(long offset, Span<byte> buffer)
        {
            if (offset >= data.Length || (offset >= From && offset < To)) return 0;
            int n = (int)Math.Min(buffer.Length, data.Length - offset);
            if (offset < From) n = (int)Math.Min(n, From - offset);
            data.AsSpan((int)offset, n).CopyTo(buffer);
            return n;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static void AssertSame(LineDocument doc)
    {
        long total = doc.TotalLines!.Value;
        foreach (long top in new long[] { 0, 1, 3, 15, 16, 17, 30, 32, total - 5, total - 1 })
        {
            long at = 0;
            for (long i = top; i < Math.Min(total, top + 40); i++)
            {
                at = i == top || i % doc.BlockLines == 0 ? doc.LineStartOffset(i) : doc.NextLineStart(at);
                Assert.Equal((i, doc.LineStartOffset(i)), (i, at));
            }
        }
    }

    [Theory]
    [InlineData("utf-8", "\n")] [InlineData("utf-8", "\r\n")] [InlineData("utf-8", "\r")]
    [InlineData("utf-16", "\n")] [InlineData("utf-16", "\r\n")] [InlineData("utf-16BE", "\r")]
    public async Task 順にたどった行の頭は1行ずつ求めた物と同じ(string name, string nl)
    {
        var enc = Encoding.GetEncoding(name);
        foreach (string end in new[] { "", nl })
        {
            string text = string.Join(nl, Enumerable.Range(0, 90).Select(i => (i % 7) switch
            {
                0 => "",
                3 => new string('長', 5000) + i,        // 読む単位（8 KB）をまたぐ行
                _ => $"{i} あ\u0A0D\u0D0Aい",           // 片方のバイトが改行と同じ値の字
            })) + end;
            var src = new GapSource([.. enc.GetPreamble(), .. enc.GetBytes(text)]);
            await using var session = await DocumentSession.CreateAsync("t", src);
            var doc = new LineDocument(src, session.DetectedEncoding, nl switch { "\n" => NewlineStyle.Lf, "\r" => NewlineStyle.Cr, _ => NewlineStyle.CrLf }, blockLines: 16);
            await doc.BuildIndexAsync();
            AssertSame(doc);

            foreach (var (from, to) in new[] { (4, 9), (10, 16), (12, 20), (31, 33) })
            {
                src.From = long.MaxValue;
                long a = doc.LineStartOffset(from) + 2, b = doc.LineStartOffset(to);
                (src.From, src.To) = (a, b);
                AssertSame(doc);
            }
        }
    }
}
