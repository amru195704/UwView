using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace UwView.Core.Cli;

/// <summary>
/// UTF-16（BOM 付き。Windows の PowerShell 5.1 の <c>&gt;</c> が書き出す形）の 1 回読みの検索。
/// <see cref="RawGrep"/> は改行を 1 バイトで数えるので、文字を 2 バイトずつ見るこちらに分ける（UTF-8 などの速い道には手を入れない）。
/// 渡す物は同じで、行番号・行頭のバイト位置・元の文字コードのままの本文（改行は取り除いてある）。
/// </summary>
internal static class Utf16Grep
{
    private const int BlockBytes = 4 << 20;

    public static bool Applies(Encoding encoding) => encoding.CodePage is 1200 or 1201;

    public static async Task<RawGrepOutcome> RunAsync(
        IByteSource src, int bomLength, Encoding encoding, PreparedSearch prepared, bool invert, RawGrep.LineSink sink, CancellationToken ct)
    {
        var options = prepared.Options;
        string? literal = options is { UseRegex: false, IgnoreCase: false, Pattern.Length: > 0 } ? options.Pattern : null;
        using var matcher = literal is null ? new LineRegex(prepared, encoding) : null;
        bool swap = encoding.CodePage == 1201 == BitConverter.IsLittleEndian;
        long limit = options.HitLimit, hits = 0;
        bool truncated = false;
        char newline = '\n';
        byte[] buf = ArrayPool<byte>.Shared.Rent(BlockBytes * 2);
        char[] swapped = swap ? ArrayPool<char>.Shared.Rent(BlockBytes) : [];
        try
        {
            long fileLength = src.Length, pos = bomLength, bufBase = bomLength, lineNo = 0;
            int carry = 0, seen = 0;   // seen＝改行が無いと分かっている文字数（長い行を何度も見直さない）
            var probe = new NewlineProbe(bomLength);
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (buf.Length - carry < BlockBytes)
                {
                    // 1 行が長い。行が終わるまで領域を広げる
                    if (carry > 1 << 29) throw new InvalidDataException("a line is longer than 512 MB");
                    byte[] wider = ArrayPool<byte>.Shared.Rent(buf.Length * 2);
                    buf.AsSpan(0, carry).CopyTo(wider);
                    ArrayPool<byte>.Shared.Return(buf);
                    buf = wider;
                }
                int want = (int)Math.Min(BlockBytes, fileLength - pos);
                int got = want <= 0 ? 0 : await src.ReadAsync(pos, buf.AsMemory(carry, want), ct);
                pos += got;
                int filled = carry + got;
                if (filled == 0) break;
                bool eof = pos >= fileLength || (want > 0 && got == 0);

                if (!probe.Decided)
                {
                    var head = Chars(Math.Min(filled, NewlineProbe.EnoughBytes));
                    if (!probe.Look(head, eof)) { carry = filled; continue; }   // まだ改行が 1 つも来ていない
                    if (probe.IsCr) newline = '\r';
                }
                int last = Chars(filled, seen).LastIndexOf(newline);
                int region = last < 0 ? 0 : (seen + last + 1) * 2;   // 完結した行の集まり
                if (region > 0)
                {
                    lineNo = Scan(region, bufBase, lineNo);
                    if (truncated) break;
                    carry = filled - region;
                    buf.AsSpan(region, carry).CopyTo(buf);
                    bufBase += region;
                }
                else carry = filled;
                seen = carry / 2;
                if (!eof) continue;
                if (carry > 0) Scan(carry, bufBase, lineNo);   // 末尾に改行の無い最終行
                break;
            }
            return new RawGrepOutcome(hits, truncated);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
            if (swap) ArrayPool<char>.Shared.Return(swapped);
        }

        // buf の先頭から bytes バイトを文字として見る（端数の 1 バイトは含めない）。バイトの並びが逆なら入れ替えた写し
        ReadOnlySpan<char> Chars(int bytes, int from = 0)
        {
            var units = MemoryMarshal.Cast<byte, ushort>(buf.AsSpan(0, bytes & ~1))[from..];
            if (!swap) return MemoryMarshal.Cast<ushort, char>(units);
            if (swapped.Length < units.Length)
            {
                ArrayPool<char>.Shared.Return(swapped);
                swapped = ArrayPool<char>.Shared.Rent(units.Length);
            }
            BinaryPrimitives.ReverseEndianness(units, MemoryMarshal.Cast<char, ushort>(swapped.AsSpan(0, units.Length)));
            return swapped.AsSpan(0, units.Length);
        }

        long Scan(int bytes, long regionBase, long line)
        {
            var text = Chars(bytes);
            int start = 0;
            while (start * 2 < bytes)
            {
                if (literal is not null && !invert)
                {
                    // 次に当たる所まで、改行を数えながら飛ぶ
                    int at = text[start..].IndexOf(literal);
                    if (at < 0) return line + text[start..].Count(newline) + (text[^1] == newline ? 0 : 1);
                    var before = text.Slice(start, at);
                    line += before.Count(newline);
                    start += before.LastIndexOf(newline) + 1;
                }
                int nl = text[start..].IndexOf(newline);
                int end = nl < 0 ? text.Length : start + nl;
                var body = text[start..end];
                int endByte = nl < 0 ? bytes : end * 2;
                if (body.EndsWith("\r")) { body = body[..^1]; endByte = end * 2 - 2; }
                bool match = literal is not null ? body.IndexOf(literal) >= 0
                    : matcher!.IsMatch(body);
                if (match != invert)
                {
                    sink(line, regionBase + start * 2L, buf.AsSpan(start * 2, endByte - start * 2));
                    if (++hits >= limit) { truncated = true; return line; }
                }
                line++;
                if (nl < 0) break;
                start = end + 1;
            }
            return line;
        }
    }
}
