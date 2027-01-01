using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;

namespace UwView.Core;

/// <param name="MaxHits">
/// 1回の検索で保持する最大ヒット数。null なら既定（<see cref="SearchService.DefaultMaxHits"/>・初期値は無制限）、
/// 0 以下なら無制限（指示書 2026-09-15「検索上限のパラメータ化」／2026-09-16「既定を無制限に」）。
/// </param>
public sealed record SearchOptions(string Pattern, bool UseRegex = false, bool IgnoreCase = false, int? MaxHits = null)
{
    /// <summary>実際に使う上限（無制限なら long.MaxValue）。</summary>
    public long HitLimit => MaxHits switch
    {
        null => SearchService.DefaultMaxHits <= 0 ? long.MaxValue : SearchService.DefaultMaxHits,
        <= 0 => long.MaxValue,
        { } n => n,
    };
}

public sealed record SearchOutcome(long TotalHits, bool Truncated, bool Completed);

/// <summary>
/// 文字列検索（§11-①）。索引と独立に IByteSource を直接スキャンする背景処理。
/// ヒットは「マッチを含む行の行頭バイトオフセット」（昇順・1行1件）。
/// バイトオフセット基準なのでエンコード切替・索引未完了（ページモード）でも一貫して有効。
/// 探し方（<see cref="SearchMethod"/>）は <see cref="PreparedSearch"/>／<see cref="SearchPlan"/> が決める（CLI と同じ）:
/// - 素の文字列: バイト列の SIMD IndexOf（-i で畳める語は ASCII の大小を畳んで）
/// - 正規表現など: 行単位デコード + Regex.IsMatch(Span)。手がかり（必須リテラル・短い手がかり・大小無視の手がかり）があれば、
///   先にそのバイト列で候補行を探し、候補行だけをデコードして当てる
/// </summary>
public static class SearchService
{
    /// <summary>
    /// v1.6.0 までの既定だった上限（100万件＝long で 8MB）。
    /// いまは既定＝無制限なので、<b>保存済みの設定がこの値なら「旧い既定」とみなして無制限に読み替える</b>ためだけに使う
    /// （9.16修正。上限に当たった打ち切りで結果が変わる事故を既定では起こさない）。
    /// </summary>
    public const int LegacyDefaultMaxHits = 1_000_000;

    /// <summary>
    /// <see cref="SearchOptions.MaxHits"/> を指定しなかったときの上限（0 以下＝無制限）。**初期値は無制限**。
    /// 画面が設定「1回の検索で保持する最大ヒット数」をここへ入れる（検索条件を作る場所が多いため）。
    /// 件数を絞りたいときは検索条件の <c>MaxHits</c>（CLI は -limit）で明示する。
    /// </summary>
    public static int DefaultMaxHits { get; set; }

    /// <summary>
    /// 正規表現の必須リテラルで候補行を先に絞るか（既定 true）。
    /// 効果の測定（切ったときと比べる）と、万一の不具合時に元の動きへ戻すための切り替え。
    /// </summary>
    public static bool UseLiteralPrefilter { get; set; } = true;

    /// <summary>
    /// 必須リテラルが取れない式を、短い手がかり（<see cref="RegexClues"/>）で絞るか（既定 true）。
    /// 調べる用に UV_NOSHORTCLUE=1 で切れる（直す前と比べるため）。
    /// </summary>
    public static bool UseShortClues { get; set; } = Environment.GetEnvironmentVariable("UV_NOSHORTCLUE") != "1";
    /// <summary>
    /// 読み込み単位。<see cref="Cli.RawGrep"/> と<b>同じ値にしておく</b>——
    /// 改行の無い長大行の扱いがこの大きさで決まるので、違うと同じ検索でも結果が変わる
    /// （索引の有無で経路が分かれるため。ソースレビュー 2026-09-19 の指摘7）。
    /// </summary>
    private const int BufSize = 4 << 20;            // 4MB ブロック

    public static Regex BuildRegex(SearchOptions options)
    {
        var opts = RegexOptions.CultureInvariant;
        if (options.IgnoreCase) opts |= RegexOptions.IgnoreCase;
        // (?P<名前> は (?<名前> と同じ意味に読み替える（ripgrep から持ってきた式。RegexDialect）
        string pattern = options.UseRegex ? RegexDialect.Normalize(options.Pattern) : Regex.Escape(options.Pattern);
        return new Regex(pattern, opts, TimeSpan.FromSeconds(5));
    }

    /// <param name="hitBatches">ヒットのバッチ通知。背景スレッドから同期的に呼ばれる
    /// （完了 await 前にすべての呼び出しが終わることを保証）。UI へのマーシャリングは呼び出し側で行う。</param>
    /// <param name="separator">行の区切り（文字コード・改行種別で決まる）。省略時は 1バイトの LF。
    /// 索引・表示と同じものを渡すこと（再レビュー 2026-09-19 の指摘A。UTF-16 や CR 単独で結果がずれていた）。</param>
    /// <param name="prepared">同じ検索をいくつものファイルに当てるときの準備（省略時はここで作る）。</param>
    public static Task<SearchOutcome> SearchAsync(
        IByteSource src, int bomLength, Encoding encoding, SearchOptions options,
        Action<IReadOnlyList<long>>? hitBatches = null,
        IProgress<double>? progress = null,
        CancellationToken ct = default,
        LineSeparator? separator = null,
        PreparedSearch? prepared = null)
        => Task.Run(() => SearchCore(src, bomLength, encoding, options, hitBatches, progress, ct, separator, prepared), ct);

    /// <summary>途中の行頭から終わりまでを探す（末尾追従で伸びた分だけを探す）。判定は <see cref="SearchAsync"/> と同じ。</summary>
    internal static Task<SearchOutcome> SearchFromAsync(
        IByteSource src, long lineStart, Encoding encoding, SearchOptions options,
        Action<IReadOnlyList<long>> hitBatches, LineSeparator separator, CancellationToken ct)
        => Task.Run(() => SearchCore(src, lineStart, encoding, options, hitBatches, null, ct, separator, null), ct);

    private static async Task<SearchOutcome> SearchCore(
        IByteSource src, long bomLength, Encoding encoding, SearchOptions options,
        Action<IReadOnlyList<long>>? hitBatches, IProgress<double>? progress, CancellationToken ct,
        LineSeparator? separator, PreparedSearch? prepared)
    {
        var sep = separator ?? new LineSeparator((byte)'\n', 1, 0);
        long fileLength = src.Length;
        long contentBytes = Math.Max(1, fileLength - bomLength);

        // 探し方は CLI と同じところで決める。-i の素の文字列もバイトのまま畳める語ならバイトで探す
        //（再レビュー 2026-09-19 の指摘E）
        var plan = (prepared ?? PreparedSearch.Create(options)).For(encoding);
        bool literal = plan.IsLiteral;
        int literalLength = plan.Literal.Length;
        using var matcher = literal ? null : new LineRegex(plan.Prepared, encoding);   // 同時に走るほかの検索と Regex を共有しない
        var prefilter = plan.NewClueFinder();
        var watch = new ClueWatch(plan);   // 短い手がかりで絞れていなければ、途中から全行に当てる
        long limit = options.HitLimit;

        long totalHits = 0;
        bool truncated = false;
        var batch = new List<long>(256);

        // バッファは常に行頭から始まる（未完の末尾行を先頭へ繰り越す）
        // carry は最大 BufSize 弱 + 追加読み BufSize → 2 倍を確保
        byte[] buf = ArrayPool<byte>.Shared.Rent(BufSize * 2);
        try
        {
            long bufBase = bomLength;  // buf[0] のファイル上オフセット
            int carry = 0;             // 前ブロックから繰り越した未完行のバイト数
            long pos = bomLength;      // 次に読むファイル位置
            long lastReport = 0;

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int want = (int)Math.Min(BufSize, fileLength - pos);
                int got = want <= 0 ? 0 : await src.ReadAsync(pos, buf.AsMemory(carry, want), ct);
                pos += got;
                int filled = carry + got;
                if (filled == 0) break;
                // 読めなかった（外で切り詰められた）ら、そこを終わりとする。続けると未完の行を抱えたまま回り続ける（v1.8.2 extFS E-0）
                bool isEof = pos >= fileLength || (want > 0 && got == 0);

                // 処理範囲＝完結行まで（最後の '\n'）。EOF なら残り全部
                var span = buf.AsSpan(0, filled);
                int region = sep.LineStartBefore(span, filled);   // 最後の区切りの直後まで＝完結行の集まり
                if (region > 0) { }
                else if (isEof) region = filled;
                else if (filled >= BufSize)
                {
                    // 1ブロック内に改行が無い長大行: 行の終わりまで読んで判定する（同 指摘7・LineRegex）
                    long skipped;
                    if (literal && sep.UnitSize == 1)
                    {
                        // 素の文字列は行の最後まで探す（先頭の1回ぶんで諦めると、後ろの一致を見落とす。
                        // 再々レビュー 2026-09-19 の指摘6）。読みの境目をまたぐ一致も拾う
                        bool found = FindLiteral(buf.AsSpan(0, filled)) >= 0;
                        int overlap = Math.Min(filled, literalLength - 1);
                        var (contentEnd, foundRest) = await LongLine.ScanRestAsync(
                            src, bufBase + filled, fileLength, sep.Value,
                            found ? ReadOnlyMemory<byte>.Empty : buf.AsMemory(filled - overlap, overlap),
                            found ? null : FindLiteral, null, ct);
                        if (found || foundRest) AddHit(bufBase);
                        skipped = contentEnd < fileLength ? contentEnd + 1 : fileLength;
                    }
                    else
                    {
                        (var line, skipped, _) = await LongLine.ReadAsync(
                            src, buf.AsMemory(0, filled), bufBase + filled, fileLength, sep, null, ct);
                        if (plan.MayMatch(line.Span) && (literal || matcher!.IsMatch(TrimCr(line.Span)))) AddHit(bufBase);
                    }
                    bufBase = skipped; pos = skipped; carry = 0;
                    if (truncated || pos >= fileLength) break;
                    continue;
                }
                else { carry = filled; continue; } // もう少し読めば行が完結する

                ProcessRegion(buf.AsSpan(0, region), bufBase);
                if (truncated) break;

                // 未完の末尾行を先頭へ
                carry = filled - region;
                if (carry > 0) buf.AsSpan(region, carry).CopyTo(buf);
                bufBase += region;

                if (batch.Count >= 256) Flush();
                if (progress is not null && pos - lastReport >= (16 << 20))
                {
                    lastReport = pos;
                    progress.Report((double)(pos - bomLength) / contentBytes);
                }
                if (isEof && carry == 0) break;
                if (isEof && carry > 0)
                {
                    ProcessRegion(buf.AsSpan(0, carry), bufBase); // 末尾改行なしの最終行
                    break;
                }
            }

            Flush();
            progress?.Report(1.0);
            return new SearchOutcome(totalHits, truncated, Completed: true);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
        }

        void Flush()
        {
            if (batch.Count == 0) return;
            hitBatches?.Invoke(batch.ToArray());
            batch.Clear();
        }

        // region は行頭から始まる完結行の集まり
        void ProcessRegion(ReadOnlySpan<byte> region, long regionBase)
        {
            if (literal) ProcessBytes(region, regionBase);
            else ProcessLines(region, regionBase);
            if (watch.Watching && watch.GiveUp(sep.CountSeparators(region))) prefilter = null;
        }

        // literal 高速パス: バイト列 IndexOf。ヒットしたら行頭を逆走査→行末へスキップ（1行1件）
        void ProcessBytes(ReadOnlySpan<byte> region, long regionBase)
        {
            int searchFrom = 0;
            while (searchFrom < region.Length)
            {
                int rel = plan.FindLiteral(region[searchFrom..]);
                if (rel < 0) break;
                int hitAt = searchFrom + rel;

                int lineStart = sep.LineStartBefore(region, hitAt); // 見つからなければ 0
                if (AddHit(regionBase + lineStart)) return;

                int sepAt = sep.IndexOfSeparator(region, hitAt);
                if (sepAt < 0) break;
                searchFrom = sepAt + sep.UnitSize;
            }
        }

        // regex パス: 行単位にデコードして Span マッチ
        void ProcessLines(ReadOnlySpan<byte> region, long regionBase)
        {
            if (prefilter is not null) { ProcessCandidateLines(region, regionBase); return; }
            int lineStart = 0;
            while (lineStart < region.Length)
            {
                int sepAt = sep.IndexOfSeparator(region, lineStart);
                int lineEnd = sepAt < 0 ? region.Length : sepAt;

                var line = TrimCr(region[lineStart..lineEnd]);
                if (matcher!.IsMatch(line))
                {
                    if (AddHit(regionBase + lineStart)) return;
                }

                if (sepAt < 0) break;
                lineStart = lineEnd + sep.UnitSize;
            }
        }

        // regex パス（手がかりあり）: 手がかりの現れる行だけをデコードして当てる。判定は上と同じ
        void ProcessCandidateLines(ReadOnlySpan<byte> region, long regionBase)
        {
            prefilter!.Reset();
            int from = 0;
            while (from < region.Length)
            {
                int at = prefilter.IndexOf(region, from);
                if (at < 0) break;
                watch.Candidate();
                int lineStart = sep.LineStartBefore(region, at);
                int sepAt = sep.IndexOfSeparator(region, at);
                int lineEnd = sepAt < 0 ? region.Length : sepAt;

                var line = TrimCr(region[lineStart..lineEnd]);
                if (matcher!.IsMatch(line))
                {
                    if (AddHit(regionBase + lineStart)) return;
                }

                if (sepAt < 0) break;
                from = lineEnd + sep.UnitSize;
            }
        }

        /// <summary>CRLF 対策: 末尾の '\r' を1文字ぶん落とす（UTF-16 なら 0D 00 の2バイト）。</summary>
        ReadOnlySpan<byte> TrimCr(ReadOnlySpan<byte> line)
            => sep.EndsWithCarriageReturn(line) ? line[..^sep.UnitSize] : line;

        // 素の文字列を探す（大小を区別する／ASCII の大小を畳む）。長大行の残りを読むときにも使う
        int FindLiteral(ReadOnlySpan<byte> hay) => plan.FindLiteral(hay);

        bool AddHit(long lineOffset)
        {
            batch.Add(lineOffset);
            totalHits++;
            if (totalHits >= limit) { truncated = true; Flush(); return true; }
            return false;
        }
    }
}
