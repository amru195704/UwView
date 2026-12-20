using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace UwView.Core.Cli;

/// <summary>出力の受け手（<c>| head</c> など）が、先に終わった。</summary>
public sealed class OutputClosedException(Exception inner) : IOException(inner.Message, inner);

/// <summary>
/// 受け手が先に終わったことが分かる標準出力（<c>uvf - 語 | head</c>）。
/// <see cref="Console.OpenStandardOutput()"/> は、受け手のいないパイプに書いても失敗を知らせないので、
/// 終わらない入力（<c>docker logs -f</c>・<c>yes</c>）を探していると、いつまでも終われない。
/// </summary>
public sealed class PipeOutput : Stream
{
    private readonly FileStream _pipe;

    private PipeOutput(FileStream pipe) => _pipe = pipe;

    /// <summary>標準出力がパイプのときだけ開く。ファイル・端末なら null（今までの口をそのまま使う）。</summary>
    public static Stream? OpenStandardOutput()
    {
        try
        {
            // 書きためず、閉じるときも標準出力そのものは閉じない
            var handle = new SafeFileHandle(OperatingSystem.IsWindows() ? CliHost.StandardOutputHandle() : 1, ownsHandle: false);
            var file = new FileStream(handle, FileAccess.Write, bufferSize: 0);
            return file.CanSeek ? null : new PipeOutput(file);
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    /// <summary>
    /// 受け手がもういないか。次の入力を待っている間は書かないので、書く以外の方法で見る。
    /// 見る方法の無い Windows では false（次に当たった行を書くときに分かる）。
    /// </summary>
    public bool ReaderGone
    {
        get
        {
            if (OperatingSystem.IsWindows() || OperatingSystem.IsBrowser()) return false;
            var fd = new PollFd { Fd = 1, Events = PollOut };   // macOS は、何か待つことを頼まないと切れたことも返さない
            return poll(ref fd, 1, 0) > 0 && (fd.Returned & (PollError | PollHangUp)) != 0;
        }
    }

    private const short PollOut = 4, PollError = 8, PollHangUp = 16;

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd { public int Fd; public short Events, Returned; }

    [DllImport("libc")] private static extern int poll(ref PollFd fds, nuint count, int timeoutMs);

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        try { _pipe.Write(buffer); }
        catch (IOException e) { throw new OutputClosedException(e); }
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Flush() { }
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
