using System.Text;

namespace UwView.Core.Tests;

/// <summary>行の位置を外で求める索引（<see cref="SparseLineIndex.FromLocator"/>）と、読む間に短くなる読み取り元。</summary>
public class LocatedIndexTests
{
    private sealed class ShrinkingSource(byte[] data) : IByteSource
    {
        /// <summary>この回数だけ長さを聞かれたら、<see cref="To"/> まで短くなる。</summary>
        public int After = int.MaxValue;
        public long To;
        public long Length => After-- > 0 ? data.Length : To;
        public int Read(long offset, Span<byte> buffer)
        {
            int n = (int)Math.Clamp(data.Length - offset, 0, buffer.Length);
            data.AsSpan((int)offset, n).CopyTo(buffer);
            return n;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static byte[] Body(int lines, bool end)
        => Encoding.UTF8.GetBytes(string.Join("\n", Enumerable.Range(0, lines).Select(i => $"行{i}" + new string('x', i % 50))) + (end ? "\n" : ""));

    [Theory]
    [InlineData(1, true)] [InlineData(1, false)] [InlineData(256, true)] [InlineData(256, false)] [InlineData(257, true)] [InlineData(1000, false)]
    public async Task 外で求めた索引でも全部の行が同じ(int lines, bool end)
    {
        byte[] data = Body(lines, end);
        var source = new MemoryByteSource(data);
        var enc = new DetectedEncoding(new UTF8Encoding(false), "UTF-8", false, 0);
        var built = new LineDocument(source, enc, NewlineStyle.Lf);
        await built.BuildIndexAsync();
        var from = built.Index!;
        var doc = new LineDocument(source, enc, NewlineStyle.Lf);
        doc.AdoptIndex(SparseLineIndex.FromLocator(0, NewlineStyle.Lf, from.BlockLines, from.Separator, from.CheckpointCount,
            from.GetCheckpoint, data.Count(b => b == '\n'), data[^1], data.Length));
        Assert.Equal((long)lines, doc.TotalLines);
        for (long i = 0; i < lines; i++)
        {
            Assert.Equal((i, built.LineStartOffset(i), built.GetLine(i)), (i, doc.LineStartOffset(i), doc.GetLine(i)));
            Assert.Equal(i, doc.OffsetToLineIndex(doc.LineStartOffset(i)));
        }
    }

    [Fact]
    public void 次の行を探す間に短くなっても例外にならない()
    {
        byte[] data = Encoding.UTF8.GetBytes(new string('a', 30_000));
        for (int after = 0; after < 12; after++)
        {
            var doc = new LineDocument(new ShrinkingSource(data) { After = after, To = 10 }, new DetectedEncoding(new UTF8Encoding(false), "UTF-8", false, 0), NewlineStyle.Lf);
            Assert.InRange(doc.NextLineStart(5_000), 0, data.Length);
        }
    }
}
