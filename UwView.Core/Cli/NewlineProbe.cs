namespace UwView.Core.Cli;

/// <summary>
/// 1 回読みの検索の、行の区切りの決め方（'\n' か、CR だけか）。画面（<see cref="EncodingDetector.DetectNewline"/>）と同じ答えになる。
/// ファイルの先頭 64KB に '\n' があれば '\n'、無くて CR があれば CR、どちらも無ければ '\n'。
///
/// 検索が読んだ物をそのまま見るので、読み直しは無い。'\n' は見つけたところで決まる（ふつうのファイルは最初の 1 行だけ見る）。
/// 少しずつ届く入力（標準入力）では、'\n' が来るか、64KB たまるか、終わるまで決めない。その間に出せる行は無いので、出力は遅れない。
/// </summary>
internal struct NewlineProbe(int bomLength, bool known = false)
{
    private const int SampleBytes = 64 * 1024;   // DetectNewline の既定と同じ（ファイルの先頭から。BOM を含む）

    /// <summary>決めるのに足りる長さ（見る範囲と、その次の 1 字）。</summary>
    public const int EnoughBytes = SampleBytes + 4;

    private int _seen;                           // '\n' が無いと分かっている長さ

    public bool Decided { get; private set; } = known;
    public bool IsCr { get; private set; }

    /// <summary>1 バイトの文字コード。<paramref name="head"/> は BOM の後ろから読めた分全部。</summary>
    /// <param name="end">入力はここで終わり（続きは来ない）。</param>
    /// <returns>決まったか。false なら、続きを足してもう一度呼ぶ。</returns>
    public bool Look(ReadOnlySpan<byte> head, bool end) => Look(head, SampleBytes - bomLength, (byte)'\n', (byte)'\r', end);

    /// <summary>UTF-16（2 バイトの字で見る）。</summary>
    public bool Look(ReadOnlySpan<char> head, bool end) => Look(head, (SampleBytes - bomLength + 1) / 2, '\n', '\r', end);

    private bool Look<T>(ReadOnlySpan<T> head, int sample, T lf, T cr, bool end) where T : unmanaged, IEquatable<T>
    {
        int have = Math.Min(head.Length, sample);
        if (head[_seen..have].Contains(lf)) return Decided = true;
        _seen = have;
        if (have < sample && !end) return false;
        // 見る範囲がちょうど CR で終わるときは、次の 1 字まで見る（CRLF の途中かもしれない）
        if (have > 0 && head[have - 1].Equals(cr))
        {
            if (head.Length > have) IsCr = !head[have].Equals(lf);
            else if (end) IsCr = true;
            else return false;
        }
        else IsCr = head[..have].Contains(cr);
        return Decided = true;
    }
}
