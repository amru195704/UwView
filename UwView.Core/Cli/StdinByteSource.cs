using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace UwView.Core.Cli;

/// <summary>
/// 標準入力（<c>uvf - 語</c>）を先頭から順に読ませる <see cref="IByteSource"/>（v3.1.0）。
///
/// 検索（<see cref="RawGrep"/>）は前へ前へと読むので、読んだものを直近 <see cref="WindowBytes"/> だけ手元に残す。
/// <b>届いた分だけですぐ返す。</b>ファイルのように領域が埋まるまで待つと、<c>docker logs -f app | uvf - ERROR</c> のような
/// 終わらない入力で、当たった行が何 MB もたまるまで出てこない。待ちに入る直前には <see cref="BeforeWait"/> を呼ぶので、
/// 呼び手はそこで書きためた出力を流す。
///
/// 例外は最初の 1 回（文字コードの判定）で、判定に使う量がそろうか、入力が終わるか、<see cref="FirstReadWait"/> が過ぎるまで待つ。
/// 長さは読み終わるまで分からないので、それまで <see cref="Length"/> は <see cref="long.MaxValue"/>。
/// </summary>
internal sealed class StdinByteSource : IByteSource
{
    /// <summary>手元に残す量（これより長い 1 行は出せない。<see cref="CompressedStreamByteSource"/> と同じ）。</summary>
    internal static int WindowBytes = 64 << 20;
    private const int Chunk = 256 << 10;

    /// <summary>文字コードの判定のために、最初の読みで待つ長さ。</summary>
    internal static TimeSpan FirstReadWait = TimeSpan.FromSeconds(1);

    private readonly BlockingCollection<(byte[]? Buffer, int Length, Exception? Error)> _ready = new(boundedCapacity: 32);
    private readonly CancellationTokenSource _stop;
    private readonly List<(long Start, byte[] Buffer, int Length)> _held = [];
    private long _heldBytes, _windowStart, _total;
    private bool _eof, _started;

    public StdinByteSource(Stream input, CancellationToken ct)
    {
        _stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // 標準入力の読みは取り消せない（次が届くまで戻らない）ので、終わるときに待たないスレッドで読む
        new Thread(() => Produce(input)) { IsBackground = true, Name = "stdin" }.Start();
    }

    /// <summary>次が届くのを待つ直前に呼ぶ（書きためた出力を流すため）。</summary>
    public Action? BeforeWait { get; set; }

    /// <summary>出力の受け手がもういないか。次が届くのを待つ間、ときどき見る（いなければ <see cref="OutputClosedException"/>）。</summary>
    public Func<bool>? OutputGone { get; set; }

    /// <summary><see cref="OutputGone"/> を見る間隔。</summary>
    private const int OutputCheckMs = 500;

    private void Produce(Stream input)
    {
        byte[] chunk = new byte[Chunk];
        try
        {
            while (true)
            {
                int got = input.Read(chunk, 0, chunk.Length);
                if (got <= 0) break;
                // 少しずつ届く入力で大きな領域をいくつも抱えないよう、届いた大きさに合わせて写す
                byte[] buffer = ArrayPool<byte>.Shared.Rent(got);
                chunk.AsSpan(0, got).CopyTo(buffer);
                _ready.Add((buffer, got, null), _stop.Token);
            }
            _ready.Add((null, 0, null), _stop.Token);
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }
        catch (Exception e)
        {
            try { _ready.Add((null, 0, e), _stop.Token); }
            catch (Exception x) when (x is OperationCanceledException or ObjectDisposedException) { }
        }
    }

    public long Length => _eof ? _total : long.MaxValue;

    public int Read(long offset, Span<byte> buffer)
    {
        if (buffer.Length == 0) return 0;
        if (offset < _windowStart)
            throw new InvalidDataException(
                $"standard input: cannot re-read data more than {WindowBytes >> 20} MB back (a line may be too long)");
        if (!_started)
        {
            _started = true;
            Pull(Timeout.InfiniteTimeSpan);   // 何も届いていない間は待つ（空の入力と取り違えない）
            long arrived = Stopwatch.GetTimestamp();
            while (!_eof && _total < offset + buffer.Length)
            {
                var left = FirstReadWait - Stopwatch.GetElapsedTime(arrived);
                if (left <= TimeSpan.Zero || !Pull(left)) break;
            }
        }

        while (!_eof && _total <= offset) Pull(Timeout.InfiniteTimeSpan);
        // もう届いている分はまとめて渡す（待たない）
        while (!_eof && _total < offset + buffer.Length && Pull(TimeSpan.Zero)) { }

        int written = 0;
        while (written < buffer.Length && offset + written < _total)
        {
            long at = offset + written;
            int i = _held.Count - 1;
            while (_held[i].Start > at) i--;
            var (start, held, length) = _held[i];
            int from = (int)(at - start);
            int n = Math.Min(buffer.Length - written, length - from);
            held.AsSpan(from, n).CopyTo(buffer[written..]);
            written += n;
        }
        return written;
    }

    /// <summary>1 つ受け取って手元に足す。<paramref name="wait"/> のうちに届かなければ false。</summary>
    private bool Pull(TimeSpan wait)
    {
        if (!_ready.TryTake(out var item))
        {
            if (wait == TimeSpan.Zero) return false;
            BeforeWait?.Invoke();
            if (wait == Timeout.InfiniteTimeSpan && OutputGone is not null)
            {
                while (!_ready.TryTake(out item, OutputCheckMs, _stop.Token))
                    if (OutputGone()) throw new OutputClosedException(new IOException("the reader has closed the output"));
            }
            else if (!_ready.TryTake(out item, (int)Math.Ceiling(wait.TotalMilliseconds), _stop.Token)) return false;
        }
        if (item.Buffer is null)
        {
            _eof = true;
            if (item.Error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(item.Error);
            return true;
        }
        _held.Add((_total, item.Buffer, item.Length));
        _heldBytes += item.Length;
        _total += item.Length;
        int old = 0;
        while (old < _held.Count - 1 && _heldBytes - _held[old].Length >= WindowBytes)
        {
            _heldBytes -= _held[old].Length;
            ArrayPool<byte>.Shared.Return(_held[old].Buffer);
            old++;
        }
        // 細かく届くと数が多い。先頭から 1 つずつ詰めると遅いので、まとめて詰める
        if (old > 0) _held.RemoveRange(0, old);
        _windowStart = _held[0].Start;
        return true;
    }

    public ValueTask DisposeAsync()
    {
        _stop.Cancel();
        foreach (var (_, buffer, _) in _held) ArrayPool<byte>.Shared.Return(buffer);
        _held.Clear();
        return ValueTask.CompletedTask;
    }
}
