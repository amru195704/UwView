using System.Text;
using System.Text.RegularExpressions;

namespace UwView.Core;

/// <summary>
/// 1 行をデコードして正規表現を当てる係（検索の作業役ごとに 1 つ作り、同時に使わない）。
///
/// 前はどの経路も行の先頭 64KB だけを見ていたので、後ろにしか一致の無い行を見落とし、
/// <c>$</c> や除外（<c>-v</c>）は切れ目で誤っていた。行の長さに関係なく、終わりまで見る。
///
/// 長い行では、後戻りの多い式が時間切れになりやすい。そのときは、後戻りしない方式（長さに比例する時間で終わる）で
/// 当て直す。その方式で書けない式（前後の参照など）は、今までどおり時間切れとして知らせる（黙って見落とさない）。
/// </summary>
public sealed class LineRegex : IDisposable
{
    /// <summary>ここまでの長さの行は、使い回しの領域でデコードする。</summary>
    private const int ShortLineBytes = 64 * 1024;

    /// <summary>1 行として見る長さの上限（メモリに載せるため。超える行は、ここまでで判定する）。</summary>
    public const int MaxLineBytes = 256 << 20;

    private readonly PreparedSearch _prepared;
    private readonly Regex _regex;
    private readonly Encoding _encoding;
    private readonly Decoder _decoder;
    private readonly char[] _chars = new char[ShortLineBytes + 16];
    private char[] _long = [];
    private Regex? _linear;

    public LineRegex(PreparedSearch prepared, Encoding encoding)
    {
        _prepared = prepared;
        _regex = prepared.RentRegex();
        _encoding = encoding;
        _decoder = encoding.GetDecoder();
    }

    /// <param name="line">行の全部（改行・その前の CR は除いておく）。</param>
    public bool IsMatch(ReadOnlySpan<byte> line)
    {
        _decoder.Reset();
        if (line.Length <= ShortLineBytes)
            return _regex.IsMatch(_chars.AsSpan(0, _decoder.GetChars(line, _chars, flush: true)));

        if (line.Length > MaxLineBytes) line = line[..MaxLineBytes];
        int count = _encoding.GetCharCount(line);
        if (_long.Length < count) _long = new char[Math.Max(count, 1 << 20)];
        return IsMatch(_long.AsSpan(0, _decoder.GetChars(line, _long, flush: true)));
    }

    public bool IsMatch(ReadOnlySpan<char> line)
    {
        if (line.Length <= ShortLineBytes) return _regex.IsMatch(line);
        if (_linear is null)
        {
            try { return _regex.IsMatch(line); }
            catch (RegexMatchTimeoutException)
            {
                try
                {
                    _linear = new Regex(_regex.ToString(), (_regex.Options & ~RegexOptions.Compiled) | RegexOptions.NonBacktracking,
                                        TimeSpan.FromMinutes(1));
                }
                catch (NotSupportedException) { }
                if (_linear is null) throw;
            }
        }
        return _linear.IsMatch(line);
    }

    public void Dispose() => _prepared.ReturnRegex(_regex);
}
