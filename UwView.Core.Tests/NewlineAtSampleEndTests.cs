using System.Text;
using UwView.Core;

namespace UwView.Core.Tests;

/// <summary>改行の判定で読む範囲（先頭の 64 KB）が、ちょうど CR の後ろで終わるときの判定。</summary>
public class NewlineAtSampleEndTests
{
    private const int Sample = 64 * 1024;

    /// <summary>先頭から数えて <paramref name="at"/> の位置（0 から）に、最初の改行が来るログ。</summary>
    private static byte[] Log(int at, string newline, string rest = "second")
        => Encoding.ASCII.GetBytes(new string('a', at) + newline + rest + (rest.Length > 0 ? newline : ""));

    /// <summary>1 回に読める量に上限のある入力（要求より短く返すことがある）。読んだ範囲を覚える。</summary>
    private sealed class ShortSource(byte[] data, int most = int.MaxValue, bool onlyAsync = false) : IByteSource
    {
        public List<(long At, int Count)> Reads { get; } = [];
        public int AsyncReads { get; private set; }
        public long Length => data.Length;

        private int Copy(long offset, Span<byte> buffer)
        {
            Reads.Add((offset, buffer.Length));
            if (offset >= data.Length) return 0;
            int n = (int)Math.Min(Math.Min(buffer.Length, most), data.Length - offset);
            data.AsSpan((int)offset, n).CopyTo(buffer);
            return n;
        }

        public int Read(long offset, Span<byte> buffer)
            => onlyAsync ? throw new InvalidOperationException("同期で読んだ") : Copy(offset, buffer);

        public async ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Yield();
            AsyncReads++;
            return Copy(offset, buffer.Span);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static async Task Check(byte[] data, NewlineStyle expected, int most = int.MaxValue)
    {
        Assert.Equal(expected, EncodingDetector.DetectNewline(new ShortSource(data, most)));
        Assert.Equal(expected, await EncodingDetector.DetectNewlineAsync(new ShortSource(data, most, onlyAsync: true)));
    }

    /// <summary>最初の改行の CR が、64 KB の最後のバイトとその前後に来る。</summary>
    [Theory]
    [InlineData("\r\n", NewlineStyle.CrLf)]
    [InlineData("\r", NewlineStyle.Cr)]
    [InlineData("\n", NewlineStyle.Lf)]
    public async Task 切れ目の前後の改行を正しく見分ける(string newline, NewlineStyle expected)
    {
        // Sample の位置から後ろに初めて改行があるログは、今までどおり「改行なし」として LF
        foreach (int at in new[] { Sample - 3, Sample - 2, Sample - 1 }) await Check(Log(at, newline), expected);
        foreach (int at in new[] { Sample, Sample + 1 }) await Check(Log(at, newline), NewlineStyle.Lf);
    }

    /// <summary>ファイルが、ちょうど 64 KB 目の CR で終わる。後ろが無いので CR 単独。</summary>
    [Fact]
    public async Task ちょうどCRで終わるファイルはCR単独()
    {
        byte[] data = Log(Sample - 1, "\r", rest: "");
        Assert.Equal(Sample, data.Length);
        await Check(data, NewlineStyle.Cr);
        await Check(Log(Sample - 2, "\r", rest: ""), NewlineStyle.Cr);
        await Check(Log(Sample - 1, "\r\n", rest: ""), NewlineStyle.CrLf);      // LF が最後の 1 バイト
    }

    /// <summary>短くしか読めなかったときは、読めた所の次を見る（64 KB の次ではない）。</summary>
    [Theory, InlineData(1), InlineData(100), InlineData(4096)]
    public async Task 短く読めたときは読めた所の次を見る(int most)
    {
        await Check(Log(most - 1, "\r\n"), NewlineStyle.CrLf, most);
        await Check(Log(most - 1, "\r"), NewlineStyle.Cr, most);
        // 64 KB の次のバイトが LF でも、読めた所の CR とは関係がない
        byte[] far = Log(most - 1, "\r", new string('b', Sample * 2));
        far[Sample] = (byte)'\n';
        await Check(far, NewlineStyle.Cr, most);
    }

    /// <summary>余分に読むのは、CR で切れたときの 1 バイトだけ。非同期版は、その 1 バイトも非同期で読む。</summary>
    [Fact]
    public async Task 余分に読むのはCRで切れたときの1バイトだけ()
    {
        var cut = new ShortSource(Log(Sample - 1, "\r\n"));
        EncodingDetector.DetectNewline(cut);
        Assert.Equal([(0, Sample), (Sample, 1)], cut.Reads);

        var cutAsync = new ShortSource(Log(Sample - 1, "\r\n"), onlyAsync: true);
        await EncodingDetector.DetectNewlineAsync(cutAsync);
        Assert.Equal([(0, Sample), (Sample, 1)], cutAsync.Reads);
        Assert.Equal(2, cutAsync.AsyncReads);

        var plain = new ShortSource(Log(10, "\r\n", new string('b', Sample * 2)));
        EncodingDetector.DetectNewline(plain);
        Assert.Equal([(0, Sample)], plain.Reads);
    }
}
