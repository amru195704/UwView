using System.IO.Compression;

namespace UwView.Core.Tests;

/// <summary>差し込み口の試験に使う、gzip だけを読む部品（.NET の GZipStream）。<see cref="Use"/> の戻り値を閉じると元に戻す。</summary>
internal sealed class TestGzipReader : ICompressedReader
{
    public int Opened;
    public bool IsAvailable { get; set; } = true;

    public Stream Open(Stream compressed, CompressedKind kind, string path, int threads, out bool verifiesEnd)
    {
        Opened++;
        verifiesEnd = false;
        return kind == CompressedKind.Gzip ? new GZipStream(compressed, CompressionMode.Decompress) : throw new NotSupportedException(path);
    }

    public static IDisposable Use() => new Scope();

    private sealed class Scope : IDisposable
    {
        private readonly ICompressedReader? _before = FormatReaders.Compressed;
        public Scope() => FormatReaders.Compressed = new TestGzipReader();
        public void Dispose() => FormatReaders.Compressed = _before;
    }
}
