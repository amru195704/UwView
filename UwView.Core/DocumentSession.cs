using System.Text;
using System.Text.RegularExpressions;

namespace UwView.Core;

public enum ViewMode { Page, Line }

/// <summary>
/// 1 つの開いたファイル = 1 つのセッション（§4.7）。
/// I/O ソース・文字コード・索引・ドキュメント・表示状態を 1 つにまとめ、
/// タブUI はこのセッションを差し替えて表示する（状態保持で即時切替・索引再構築なし）。
/// </summary>
public sealed class DocumentSession : IAsyncDisposable
{
    public string FilePath { get; }
    public string DisplayName { get; }
    public IByteSource Source { get; }
    public DetectedEncoding DetectedEncoding { get; }
    public NewlineStyle Newline => Document.Newline;
    /// <summary>
    /// 本文。行の分け方が変わる文字コードに替えると、別の物に入れ替わる（<see cref="ChangeEncodingAsync"/>）。
    /// 前の物を持っている処理（保存など）は、前の分け方のまま最後まで続けられる。
    /// </summary>
    public LineDocument Document { get; private set; }

    // 表示状態（タブ切替で保持）
    public ViewMode Mode { get; set; } = ViewMode.Page;
    public long TopByteOffset { get; set; }
    public long TopLine { get; set; }

    // 索引状態
    public SparseLineIndex? Index => Document.Index;
    public bool IsIndexed => Document.IsIndexed;
    public double IndexProgress { get; private set; }
    public bool IsIndexing { get; private set; }

    /// <summary>索引進捗が動いたとき（UI スレッドで発火）。</summary>
    public event EventHandler? IndexProgressChanged;
    /// <summary>索引完了＝行モード昇格したとき。</summary>
    public event EventHandler? IndexCompleted;

    private CancellationTokenSource? _cts;
    private bool _disposed;
    private IByteSource? _scanSource;

    /// <summary>
    /// <b>通しで読む用</b>の読み取り元（索引作成・全文検索）。表示は <see cref="Source"/>（mmap）のまま。
    ///
    /// mmap は好きな位置をすぐ覗けるが、頭から順に読むと帯域の6割しか引けない
    /// （実測 575MB/s 対 pread 966MB/s。258GB なら 459秒 対 273秒）。
    /// そこで通し読みだけ pread に替える（9.18修正）。
    /// 実ファイルでなければ（ブラウザ等）これまでどおり <see cref="Source"/> を使う。
    /// </summary>
    internal IByteSource ScanSource
    {
        get
        {
            // 走査を始めるたびに長さを取り直す（Tail の追記ぶんを取りこぼさない）
            if (_scanSource is SequentialFileByteSource seq) { seq.Refresh(); return seq; }
            if (_scanSource is not null) return _scanSource;
            // 外で変わったあと（ローテーション等）は名前で開き直さない。表示と別のファイルを探すことになる
            if (Source is not LiveFileByteSource || ExternalChange is not FileChange.None || !File.Exists(FilePath)) return Source;
            try { return _scanSource = new SequentialFileByteSource(FilePath); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Source; }
        }
    }

    private DocumentSession(string path, IByteSource source, DetectedEncoding enc,
        NewlineStyle newline, LineDocument doc)
    {
        FilePath = path;
        DisplayName = Path.GetFileName(path);
        Source = source;
        DetectedEncoding = enc;
        _openedNewline = newline;
        Document = doc;
        TopByteOffset = enc.BomLength;
    }

    /// <summary>ファイルを開いて文字コード判定まで行う（索引は待たない）。Desktop 用（pread。切り詰められても落ちない）。</summary>
    public static DocumentSession Open(string path)
    {
        var src = new LiveFileByteSource(path);
        var detected = EncodingDetector.Detect(src);
        var newline = EncodingDetector.DetectNewline(src);
        var doc = new LineDocument(src, detected, newline);
        return new DocumentSession(path, src, detected, newline, doc);
    }

    /// <summary>任意の IByteSource からセッションを作る（Browser=Blob 等、async I/O 実装用）。</summary>
    public static async Task<DocumentSession> CreateAsync(string displayName, IByteSource src, CancellationToken ct = default)
    {
        var detected = await EncodingDetector.DetectAsync(src, ct: ct);
        var newline = await EncodingDetector.DetectNewlineAsync(src, ct: ct);
        var doc = new LineDocument(src, detected, newline);
        return new DocumentSession(displayName, src, detected, newline, doc);
    }

    /// <summary>背景で索引を構築し、完了で行モードへ昇格（§3.1-2/3）。</summary>
    public async Task BuildIndexAsync()
    {
        if (IsIndexed || IsIndexing) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsIndexing = true;
        IndexProgress = 0;
        RaiseProgress();

        var progress = new Progress<double>(p => { IndexProgress = p; RaiseProgress(); });
        try
        {
            await Document.BuildIndexAsync(progress, ct, ScanSource);
            if (!ct.IsCancellationRequested)
            {
                TopLine = Document.OffsetToLineIndex(TopByteOffset); // 位置継続
                Mode = ViewMode.Line;
                IndexCompleted?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (OperationCanceledException) { /* ページモードのまま継続 */ }
        finally { IsIndexing = false; RaiseProgress(); }
    }

    public void CancelIndex() => _cts?.Cancel();

    /// <summary>
    /// CLI が検索のついでに作った索引をそのまま使う（<c>uvf ファイル 語 -open</c>）。
    /// 画面はファイルを読み直さずに行モードへ上がれる（9.18修正）。
    /// すでに索引があるときは何もしない。
    /// </summary>
    public bool AdoptIndex(SparseLineIndex index)
    {
        if (IsIndexed) return false;
        CancelIndex();
        Document.AdoptIndex(index);
        TopLine = Document.OffsetToLineIndex(TopByteOffset);
        Mode = ViewMode.Line;
        IsIndexing = false;
        IndexProgress = 1;
        RaiseProgress();
        IndexCompleted?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>行の分け方が変わらない文字コードに替える（索引再構築なし §4.6。変わるかもしれないときは <see cref="ChangeEncodingAsync"/>）。</summary>
    public void SetEncoding(Encoding encoding) => Document.Encoding = encoding;

    // ── 行の分け方が変わる文字コードの切り替え ─────────────────

    /// <summary>文字コードの切り替えの終わり方。</summary>
    public enum EncodingChange
    {
        /// <summary>替えた（行の分け方は同じ。索引・検索の結果はそのまま）。</summary>
        Applied,
        /// <summary>替えて、行を分け直した（索引は作り直し、検索の結果は消えた）。</summary>
        Rebuilt,
        /// <summary>中止した（何も変わっていない）。</summary>
        Cancelled,
        /// <summary>読めずに終わった（何も変わっていない）。</summary>
        Failed,
        /// <summary>途中で別の文字コードに替えたか、閉じた（後の切り替えに任せる）。</summary>
        Superseded,
    }

    private readonly NewlineStyle _openedNewline;   // 開いたときに判定した改行（判定した文字コードに戻すときに使う）
    private CancellationTokenSource? _encodingCts;

    /// <summary>行を分け直している割合（0..1）。</summary>
    public double EncodingChangeProgress { get; private set; }

    /// <summary>行の分け直しを中止する（前の文字コードと索引のまま残る）。</summary>
    public void CancelEncodingChange() => _encodingCts?.Cancel();

    /// <summary>その文字コードに替えると、行の分け方が変わりうるか（1 文字のバイト数か、その並びが変わる）。</summary>
    public bool ChangesLines(Encoding encoding)
    {
        var now = LineSeparator.For(Document.Encoding, Newline);
        return LineSeparator.For(encoding, Newline) != now;
    }

    /// <summary>
    /// 文字コードを替える。行の分け方が変わらなければ、その場で替わる。
    /// 変わるとき（UTF-16 へ・UTF-16 から・LE と BE）は、改行を判定し直し、新しい分け方の索引を<b>別に</b>作ってから、
    /// 本文・索引・見ている位置・ブックマークを一度に入れ替える。それまでは何も変えないので、中止すれば前のまま残る。
    /// </summary>
    /// <param name="rebuilding">行の分け直しを始めるときに呼ぶ（進み具合を出す）。</param>
    /// <returns>終わり方と、行を分け直したために消した検索（同じ条件で探し直すため。無ければ null）。</returns>
    public async Task<(EncodingChange Outcome, SearchOptions? Search)> ChangeEncodingAsync(Encoding encoding, Action? rebuilding = null)
    {
        var previous = _encodingCts;
        _encodingCts = null;         // 先に外す（止めた方がその場で続きを走らせても、「中止」ではなく「後に任せる」と分かる）
        previous?.Cancel();
        if (!ChangesLines(encoding))
        {
            SetEncoding(encoding);
            return (EncodingChange.Applied, null);
        }

        var mine = _encodingCts = new CancellationTokenSource();
        var ct = mine.Token;
        EncodingChangeProgress = 0;
        rebuilding?.Invoke();
        try
        {
            // 改行の種類は、1 バイトの文字コードどうしでは同じ答えになる。開いたときの判定に戻るなら、判定し直さない
            bool asOpened = encoding.CodePage == DetectedEncoding.Encoding.CodePage
                || LineSeparator.For(encoding, _openedNewline).UnitSize == 1 && LineSeparator.For(DetectedEncoding.Encoding, _openedNewline).UnitSize == 1;
            var newline = asOpened ? _openedNewline : await EncodingDetector.DetectNewlineAsync(Source, encoding: encoding, ct: ct);
            var next = new LineDocument(Source, DetectedEncoding with { Encoding = encoding }, newline, Document.BlockLines);
            await next.BuildIndexAsync(
                new Progress<double>(p => { if (ReferenceEquals(_encodingCts, mine)) EncodingChangeProgress = p; }), ct);

            // 新しい分け方での位置を調べる。調べる間に動いた（追記・スクロール・ブックマーク）なら調べ直す
            (long Offset, long Line) top = default;
            List<long> marks = [];
            for (int i = 0; i < 20; i++)
            {
                long length = Source.Length, from = TopOffset();
                long[] before = [.. _bookmarks];
                async Task Map()
                {
                    if (next.Index!.FileLength < length) await next.Index.ExtendAsync(Source, ct);
                    top = await next.LineContainingAsync(from, ct) ?? throw new IOException();
                    marks = [];
                    foreach (long mark in before)
                    {
                        ct.ThrowIfCancellationRequested();
                        marks.Add((await next.LineContainingAsync(mark, ct) ?? throw new IOException()).Offset);
                    }
                }
                if (OperatingSystem.IsBrowser()) await Map(); else await Task.Run(Map, ct);
                ct.ThrowIfCancellationRequested();
                if (Source.Length == length && TopOffset() == from && _bookmarks.SequenceEqual(before)) break;
            }

            // ここから先は待たない（途中の状態を見せない）
            _encodingCts = null;
            bool waiting = IsIndexing || !IsIndexed;   // 初めの索引の完成を、まだ知らせていない
            CancelIndex();
            var search = ActiveSearch;
            Document = next;
            TopByteOffset = top.Offset;
            TopLine = top.Line;
            Mode = ViewMode.Line;
            FilterTopHitIndex = 0;
            SearchHitLines = null;
            ClearSearch();
            if (_bookmarks.Count > 0) SetBookmarks(marks);
            RaiseProgress();
            if (waiting) IndexCompleted?.Invoke(this, EventArgs.Empty);
            return (EncodingChange.Rebuilt, search);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            if (_disposed || !ReferenceEquals(_encodingCts, mine)) return (EncodingChange.Superseded, null);
            _encodingCts = null;
            return (ct.IsCancellationRequested ? EncodingChange.Cancelled : EncodingChange.Failed, null);
        }
    }

    /// <summary>画面の先頭の行のバイト位置。</summary>
    private long TopOffset()
        => Mode == ViewMode.Line && Index is { TotalLines: > 0 } index
            ? Document.LineStartOffset(Math.Clamp(TopLine, 0, index.TotalLines - 1)) : TopByteOffset;

    private void RaiseProgress() => IndexProgressChanged?.Invoke(this, EventArgs.Empty);

    // ── 検索（§11-①。結果はバイトオフセットでセッションが保持 §4.7）──────

    private readonly List<long> _searchHits = [];
    private readonly Lock _hitsLock = new();
    private CancellationTokenSource? _searchCts;

    /// <summary>ヒット行の行頭バイトオフセット（昇順）。</summary>
    public IReadOnlyList<long> SearchHits => _searchHits;

    /// <summary>CLI から渡された行番号（無ければ null＝索引から解決する）。</summary>
    public long[]? SearchHitLines { get; private set; }
    public SearchOptions? ActiveSearch { get; private set; }
    /// <summary>可視行ハイライト用（TextView が使う）。検索中でなければ null。</summary>
    public Regex? SearchHighlightRegex { get; private set; }
    public bool IsSearching { get; private set; }
    public double SearchProgress { get; private set; }
    public bool SearchTruncated { get; private set; }

    /// <summary>直前の検索が「正規表現の書き間違い」で始められなかったか（画面が理由を出すために見る）。</summary>
    public bool SearchInvalid { get; private set; }

    /// <summary>ヒット追加・進捗更新のたびに UI スレッドで発火。</summary>
    public event EventHandler? SearchUpdated;
    public event EventHandler? SearchCompleted;

    /// <summary>
    /// <b>すでに分かっている検索結果をそのまま受け取る</b>（<c>uvf ファイル 語 -open</c> の受け渡し）。
    /// CLI がファイルを通しで読んで見つけた行頭位置を渡してくるので、画面は同じ検索をやり直さない
    /// （50GB なら丸ごと1回読み直す時間が浮く。9.18修正）。
    /// 条件の表示・強調表示は普通の検索と同じに整える。
    /// </summary>
    /// <param name="hitLines">ヒット行の行番号（0 始まり・件数が合うときだけ使う）。
    /// これがあると結果一覧は索引の完成を待たずに行番号を出せる。</param>
    public void AdoptSearchResults(SearchOptions options, IReadOnlyList<long> hits, bool truncated,
                                   IReadOnlyList<long>? hitLines = null)
    {
        CancelSearch();
        ForgetGrowth();
        _searchHits.Clear();
        _searchHits.AddRange(hits);
        RememberSearched(Source.Length);   // 受け渡しは、開いたときの長さと同じときだけ使われる
        SearchHitLines = hitLines is not null && hitLines.Count == hits.Count ? [.. hitLines] : null;
        ActiveSearch = options;
        SearchTruncated = truncated;
        SearchProgress = 1;
        IsSearching = false;
        try { SearchHighlightRegex = SearchService.BuildRegex(options); }
        catch (ArgumentException) { SearchHighlightRegex = null; }
        SearchUpdated?.Invoke(this, EventArgs.Empty);
        SearchCompleted?.Invoke(this, EventArgs.Empty);
    }

    public async Task StartSearchAsync(SearchOptions options)
    {
        CancelSearch();
        ForgetGrowth();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;

        _searchHits.Clear();
        SearchHitLines = null;
        ActiveSearch = options;
        SearchTruncated = false;
        SearchProgress = 0;
        // 不正な正規表現。ここで黙って戻ると、画面は進捗を出したまま「実行中」で固まる。
        // 検索は始めないが、始まって終わったことは必ず知らせる（ソースレビュー 2026-09-19 の指摘8）
        try { SearchHighlightRegex = SearchService.BuildRegex(options); }
        catch (ArgumentException)
        {
            SearchHighlightRegex = null;
            ActiveSearch = null;
            SearchInvalid = true;
            IsSearching = false;
            SearchProgress = 1;
            SearchUpdated?.Invoke(this, EventArgs.Empty);
            SearchCompleted?.Invoke(this, EventArgs.Empty);
            return;
        }
        SearchInvalid = false;
        IsSearching = true;
        SearchUpdated?.Invoke(this, EventArgs.Empty);

        // バッチは背景スレッドから同期的に届く。UI コンテキストがあれば Post、なければ即時反映。
        // Post は後から実行されるので、**いまの検索のものか**を必ず確かめてから反映する
        //（確かめないと、クリアしたあとに古い結果が復活する。ソースレビュー 2026-09-19 の指摘3）
        var syncCtx = SynchronizationContext.Current;
        var mine = _searchCts;
        // 画面（Avalonia）の Post は1本ずつ順に実行されるが、そうでない文脈もある。
        // 取りこぼしだけでなく**順序**も仕組みで守る: バッチに発行順の番号を付け、その順に並べる
        //（順不同のまま足すと、ヒットの並びがファイル順でなくなる。2026-09-21 の不安定テストの原因）
        var waiting = new Dictionary<int, IReadOnlyList<long>>();
        int nextToApply = 0;
        void ApplyBatch(int seq, IReadOnlyList<long> b)
        {
            if (!ReferenceEquals(_searchCts, mine) || ct.IsCancellationRequested) return;  // 前の検索の積み残し
            lock (_hitsLock)
            {
                waiting[seq] = b;
                while (waiting.Remove(nextToApply, out var inOrder))
                {
                    _searchHits.AddRange(inOrder);
                    nextToApply++;
                }
            }
            SearchUpdated?.Invoke(this, EventArgs.Empty);
        }
        // 反映し終わるのを待てるよう、積んだ数を数えておく。
        // Post の実行順は文脈によって保証されないので、順番ではなく「残り0」で判断する
        int pending = 0, finished = 0;
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void SignalIfDone()
        {
            if (Volatile.Read(ref finished) != 0 && Volatile.Read(ref pending) == 0) drained.TrySetResult();
        }

        int posted = 0;   // 発行順（背景スレッドで採番する）
        Action<IReadOnlyList<long>> batches = syncCtx is null
            ? b => ApplyBatch(posted++, b)
            : b =>
            {
                int seq = posted++;
                Interlocked.Increment(ref pending);
                syncCtx.Post(_ =>
                {
                    try { ApplyBatch(seq, b); }
                    finally { Interlocked.Decrement(ref pending); SignalIfDone(); }
                }, null);
            };

        var progress = new Progress<double>(p =>
        {
            // 進捗も「いまの検索か」を確かめてから書く。Progress<T> の通知は後から届くので、
            // クリアした後や次の検索が始まった後に、古い進捗が現在の表示を上書きしていた
            //（再レビュー 2026-09-19 の指摘G）
            if (!ReferenceEquals(_searchCts, mine) || ct.IsCancellationRequested) return;
            SearchProgress = p;
            SearchUpdated?.Invoke(this, EventArgs.Empty);
        });

        try
        {
            // 索引がまだなら、検索のついでに索引も作る（1回読みで両方。9.18修正 B-1）。
            // 別々に読むと 258GB で 459秒 × 2 になる。走行中の索引作成は止めて、こちらへ相乗りさせる
            var separator = LineSeparator.For(Document.Encoding, Document.Newline);
            // 探した終わり。走査はこの後に測った長さまで読むので、これより短いことは無い
            //（長く読んだ分は、続きを探すときに探し直して置き換える）
            long searched = ScanSource.Length;
            if (!IsIndexed && Cli.RawGrep.CanCombineWithIndex(options, separator))
            {
                CancelIndex();
                SearchTruncated = await SearchAndIndexAsync(options, batches, progress, ct);
            }
            else
            {
                // 1回読みの相乗り（RawGrep）が使えない文字コード・改行では、索引は別に作る。
                // 作らないと行番号が出ないまま結果だけ並ぶ（再レビュー 2026-09-19 の指摘A）
                if (!IsIndexed && !IsIndexing) await BuildIndexAsync();

                var outcome = await SearchService.SearchAsync(
                    ScanSource, Document.BomLength, Document.Encoding, options, batches, progress, ct, separator);
                SearchTruncated = outcome.Truncated;
            }
            if (ReferenceEquals(_searchCts, mine) && !ct.IsCancellationRequested) RememberSearched(searched);
        }
        catch (OperationCanceledException) { /* 中断: それまでのヒットは有効 */ }
        finally
        {
            // 積んだ Post がすべて片付くのを待ってから「完了」にする。
            // 待たないと、完了した時点の件数が本当の件数より少なくなる（同 指摘3）
            Volatile.Write(ref finished, 1);
            SignalIfDone();
            if (syncCtx is not null) await drained.Task;

            if (ReferenceEquals(_searchCts, mine))   // すでに次の検索が始まっていたら触らない
            {
                IsSearching = false;
                SearchUpdated?.Invoke(this, EventArgs.Empty);
                SearchCompleted?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>
    /// 検索しながら索引も作る（1回読み）。終わったら索引を採用して行モードへ上げる。
    /// 判定の規則は <see cref="SearchService"/> と同じ（<see cref="Cli.RawGrep"/> が合わせてある）。
    /// </summary>
    private async Task<bool> SearchAndIndexAsync(SearchOptions options, Action<IReadOnlyList<long>> batches,
                                                 IProgress<double> progress, CancellationToken ct)
    {
        var marks = new Cli.RawGrep.IndexMarks(Document.BlockLines);
        // 長さは走査の前に 1 度だけ測る。後で測り直すと、走査の間に追記された分まで「数え終わった」ことになり、行番号がずれる
        var scan = ScanSource;
        long scanned = scan.Length;
        var batch = new List<long>(256);
        long fileLength = Math.Max(1, scanned - Document.BomLength);
        long reported = 0;

        // 走査は必ず背景スレッドへ逃がす（SearchService と同じ）。
        // pread は同期で返るので、UI スレッドのまま回すと画面が固まる（9.19修正）
        var outcome = await Task.Run(() => Cli.RawGrep.RunAsync(
            scan, Document.BomLength, Document.Encoding, options, invert: false,
            (_, lineStart, _) =>
            {
                batch.Add(lineStart);
                if (batch.Count < 256) return;
                batches([.. batch]);
                batch.Clear();
                if (lineStart - reported < (16 << 20)) return;
                reported = lineStart;
                progress.Report((double)(lineStart - Document.BomLength) / fileLength);
            }, ct, marks), ct);

        if (batch.Count > 0) batches([.. batch]);
        progress.Report(1.0);

        // 索引はファイルを最後まで読み切ったときだけ採る（上限で打ち切ったら不完全）
        if (!outcome.Truncated && !ct.IsCancellationRequested)
            AdoptIndex(SparseLineIndex.FromCheckpoints(Document.BomLength, Newline, Document.BlockLines,
                                                       marks.Marks, marks.NewlineCount, marks.LastByte,
                                                       scanned));
        return outcome.Truncated;
    }

    public void CancelSearch() => _searchCts?.Cancel();

    public void ClearSearch()
    {
        CancelSearch();
        ForgetGrowth();
        _searchHits.Clear();
        ActiveSearch = null;
        SearchHighlightRegex = null;
        SearchTruncated = false;
        SearchProgress = 0;
        SearchUpdated?.Invoke(this, EventArgs.Empty);
    }

    // ── 末尾追従中に、追記された分の当たりを足す（v3.1.0）──────────────

    /// <summary>
    /// 末尾追従で伸びた分も、今の検索の続きとして探すか（画面が決める。既定は探さない）。
    /// 途中でやめた検索と、上限で打ち切った検索には足さない。
    /// </summary>
    public bool GrowSearch { get; set; }

    /// <summary>
    /// 追記された分を探し終えて <see cref="SearchHits"/> を直した（StartWatch 呼び出し元スレッドへマーシャル）。
    /// 値は、前のまま変わっていない当たりの数（それより後ろが新しい）。<see cref="SearchUpdated"/> は起こさない。
    /// </summary>
    public event EventHandler<int>? SearchGrew;

    private long _searchedTo = -1;             // 今の検索で探し終えた長さ（-1＝続きは探さない）
    private int _searchSerial;                 // 検索が替わるたびに増える（前の検索の続きを足さないため）
    private Encoding _searchedEncoding = Encoding.UTF8;
    private CancellationTokenSource? _growCts;

    private void ForgetGrowth()
    {
        Interlocked.Increment(ref _searchSerial);
        Volatile.Write(ref _searchedTo, -1);
        _growCts?.Cancel();
    }

    private void RememberSearched(long length)
    {
        _searchedEncoding = Document.Encoding;
        Volatile.Write(ref _searchedTo, length);
    }

    /// <summary>
    /// 探し終えた所から今の終わりまでを探す。書きかけだった最後の行は、その行頭から探し直して置き換える
    ///（足すと 2 度数える。書き足されて当たらなくなることもある）。足したか直したら true。
    /// </summary>
    /// <param name="apply">当たりの列を直す処理を、画面のスレッドで行わせる。</param>
    internal async Task<bool> GrowSearchAsync(Action<Action> apply, CancellationToken ct = default)
    {
        int serial = Volatile.Read(ref _searchSerial);
        long from = Volatile.Read(ref _searchedTo), to = Source.Length;
        if (!GrowSearch || from < 0 || from >= to || IsSearching || SearchTruncated
            || ExternalChange is not FileChange.None || ActiveSearch is not { } options) return false;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _growCts = cts;
        try
        {
            if (serial != Volatile.Read(ref _searchSerial)) return false;
            var separator = LineSeparator.For(_searchedEncoding, Document.Newline);
            long start = LineStartAt(from, separator);
            var found = new List<long>();
            await SearchService.SearchFromAsync(Source, start, _searchedEncoding, options, found.AddRange, separator, cts.Token);

            bool changed = false;
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            apply(() =>
            {
                try
                {
                    if (serial != _searchSerial || _disposed) return;
                    int kept = LowerBound(start);
                    _searchedTo = to;
                    if (found.Count == 0 && kept == _searchHits.Count) return;
                    long room = options.HitLimit - kept;
                    if (found.Count >= room)
                    {
                        found.RemoveRange((int)room, found.Count - (int)room);
                        SearchTruncated = true;
                    }
                    lock (_hitsLock)
                    {
                        _searchHits.RemoveRange(kept, _searchHits.Count - kept);
                        _searchHits.AddRange(found);
                    }
                    SearchHitLines = null;   // 受け取った行番号は数が合わなくなる（索引から出す）
                    changed = true;
                    SearchGrew?.Invoke(this, kept);
                }
                finally { done.TrySetResult(); }
            });
            await done.Task;
            return changed;
        }
        finally { _growCts = null; }
    }

    /// <summary><paramref name="end"/> のある行の頭（ちょうど行の終わりなら <paramref name="end"/> そのもの）。</summary>
    private long LineStartAt(long end, LineSeparator separator)
    {
        int bom = Document.BomLength;
        end = Math.Max(bom, end - (end - bom) % separator.UnitSize);   // 文字の途中まで書かれていたら、その文字から
        byte[] buf = new byte[64 * 1024];
        while (end > bom)
        {
            int size = (int)Math.Min(buf.Length, end - bom);
            int got = 0;
            while (got < size && Source.Read(end - size + got, buf.AsSpan(got, size - got)) is > 0 and var n) got += n;
            if (got < size) return bom;                                // 読めない（切り詰められた）
            int at = separator.LineStartBefore(buf.AsSpan(0, size), size);
            if (at > 0) return end - size + at;
            end -= size;
        }
        return bom;
    }

    /// <summary>fromOffset より後の最初のヒット（なければ null）。二分探索。</summary>
    public long? NextHit(long fromOffset)
    {
        int i = LowerBound(fromOffset + 1);
        return i < _searchHits.Count ? _searchHits[i] : null;
    }

    /// <summary>fromOffset より前の最後のヒット（なければ null）。</summary>
    public long? PrevHit(long fromOffset)
    {
        int i = LowerBound(fromOffset) - 1;
        return i >= 0 ? _searchHits[i] : null;
    }

    /// <summary>オフセット以上の最初のヒット index（フィルタ表示のジャンプ用）。</summary>
    public int HitIndexOfOffset(long offset)
        => Math.Min(LowerBound(offset), Math.Max(0, _searchHits.Count - 1));

    private int LowerBound(long value) => LowerBound(_searchHits, value);

    private static int LowerBound(List<long> list, long value)
    {
        int lo = 0, hi = list.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (list[mid] < value) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    // ── フィルタ表示状態（§11-⑤。タブ切替でも保持）────────────

    /// <summary>検索ヒット行だけを表示するモード。</summary>
    public bool FilterActive { get; set; }
    /// <summary>フィルタ表示の先頭ヒット index（SearchHits 内の位置）。</summary>
    public int FilterTopHitIndex { get; set; }

    // ── ブックマーク（§11-④。バイトオフセット基準）────────────

    private readonly List<long> _bookmarks = [];
    /// <summary>ブックマーク行の行頭バイトオフセット（昇順）。</summary>
    public IReadOnlyList<long> Bookmarks => _bookmarks;
    public event EventHandler? BookmarksChanged;

    /// <summary>指定行頭オフセットのブックマークをトグル。追加したら true。</summary>
    public bool ToggleBookmark(long lineStartOffset)
    {
        int i = LowerBound(_bookmarks, lineStartOffset);
        bool added;
        if (i < _bookmarks.Count && _bookmarks[i] == lineStartOffset)
        {
            _bookmarks.RemoveAt(i);
            added = false;
        }
        else
        {
            _bookmarks.Insert(i, lineStartOffset);
            added = true;
        }
        BookmarksChanged?.Invoke(this, EventArgs.Empty);
        return added;
    }

    /// <summary>ブックマークをまとめて入れ直す（前回の分を戻すとき。重複は1つに、並びは昇順にする）。</summary>
    public void SetBookmarks(IEnumerable<long> lineStartOffsets)
    {
        _bookmarks.Clear();
        _bookmarks.AddRange(lineStartOffsets.Distinct().Order());
        BookmarksChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 行頭位置の組をまとめて付ける。全部に付いていれば全部外す（本文で範囲を選んで Ctrl＋B。v1.8.2 extFS E-2）。
    /// 知らせは 1 回。付けたら true。
    /// </summary>
    public bool ToggleBookmarks(IReadOnlyCollection<long> lineStartOffsets)
    {
        if (lineStartOffsets.Count == 0) return false;
        bool allMarked = lineStartOffsets.All(HasBookmark);
        SetBookmarks(allMarked ? _bookmarks.Except(lineStartOffsets).ToList() : _bookmarks.Concat(lineStartOffsets).ToList());
        return !allMarked;
    }

    public bool HasBookmark(long lineStartOffset)
    {
        int i = LowerBound(_bookmarks, lineStartOffset);
        return i < _bookmarks.Count && _bookmarks[i] == lineStartOffset;
    }

    public long? NextBookmark(long fromOffset)
    {
        int i = LowerBound(_bookmarks, fromOffset + 1);
        return i < _bookmarks.Count ? _bookmarks[i] : null;
    }

    public long? PrevBookmark(long fromOffset)
    {
        int i = LowerBound(_bookmarks, fromOffset) - 1;
        return i >= 0 ? _bookmarks[i] : null;
    }

    // ── リアルタイム Tail（§11-③。Desktop のみ）と、外での変化の見張り（v1.8.2 extFS E-0）──

    /// <summary>Tail 可能か（Blob は不可＝スナップショットのため）。</summary>
    public bool SupportsTail => Source is LiveFileByteSource;
    public bool IsTailing { get; private set; }
    /// <summary>追記を検知して索引拡張が済んだときに発火（StartWatch 呼び出し元スレッドへマーシャル）。</summary>
    public event EventHandler? TailGrew;

    /// <summary>
    /// 外で起きた変化（切り詰め・書き換え・置き換わり・消された）。一度起きたら、このセッションでは戻らない
    ///（読み直すと新しいセッションになる）。消されたあとに同じ名前のファイルができると <see cref="FileChange.Replaced"/> に変わる。
    /// </summary>
    public FileChange ExternalChange { get; private set; }
    /// <summary><see cref="ExternalChange"/> が変わったとき（StartWatch 呼び出し元スレッドへマーシャル）。</summary>
    public event EventHandler? ExternalChangeDetected;

    private CancellationTokenSource? _tailCts;

    /// <summary>
    /// 1 回ぶんの見張り: 外での変化を確かめ、伸びただけなら（追従中は）読める長さを伸ばして索引も伸ばす。
    /// 伸ばしたら true。変化を見つけたら <see cref="ExternalChange"/> に書いて false
    ///（索引の作り直しは読み直しでする。古い索引のまま伸ばすと行の位置が食い違う）。
    /// </summary>
    public async Task<bool> PollTailAsync(CancellationToken ct = default)
    {
        var change = CheckExternalChange();
        if (ExternalChange is not FileChange.None) return false;
        // 検索しながら索引を作っている間に先に伸びていた分（追記が止まっても、数え残しのままにしない）
        if (change is FileChange.None && Index is { } late && Source is LiveFileByteSource && late.FileLength < Source.Length)
        {
            long before = late.FileLength;
            await late.ExtendAsync(Source, ct);
            if (late.FileLength > before) { Document.OnSourceExtended(); return true; }
        }
        if (change is not FileChange.Grew) return false;
        if (Source is not LiveFileByteSource live || !live.TryExpand()) return false;
        if (Index is not null)
            await Index.ExtendAsync(Source, ct);
        Document.OnSourceExtended();
        return true;
    }

    /// <summary>外での変化を確かめて <see cref="ExternalChange"/> に書く（伸びただけなら書かずに Grew を返す）。</summary>
    public FileChange CheckExternalChange()
    {
        if (Source is not LiveFileByteSource live) return FileChange.None;
        var change = live.Check();
        // 開いている方そのものが変わった（切り詰め・書き換え）なら、それより後の知らせには替えない
        if (change is not (FileChange.None or FileChange.Grew)
            && ExternalChange is not (FileChange.Truncated or FileChange.Rewritten))
            ExternalChange = change;
        // 消されたあと、同じ名前でできたファイルが前と同じ中身でも、別のファイルとして開き直す
        else if (ExternalChange is FileChange.Deleted && File.Exists(FilePath))
            ExternalChange = change = FileChange.Replaced;
        return change;
    }

    /// <summary>
    /// 1 秒ごとの見張りを始める（開いたタブごとに 1 回。追従していなくても、外での変化は見る）。
    /// 知らせは、これを呼んだスレッド（画面）へ送る。
    /// </summary>
    public void StartWatch(int intervalMs = 1000)
    {
        if (_tailCts is not null || !SupportsTail || _disposed) return;
        _tailCts = new CancellationTokenSource();
        var ct = _tailCts.Token;
        var syncCtx = SynchronizationContext.Current;
        void Raise(EventHandler? handler)
        {
            if (syncCtx is null) handler?.Invoke(this, EventArgs.Empty);
            else syncCtx.Post(_ => handler?.Invoke(this, EventArgs.Empty), null);
        }

        void OnOwner(Action action)
        {
            if (syncCtx is null) action();
            else syncCtx.Post(_ => action(), null);
        }

        _ = Task.Run(async () =>
        {
            var growing = Task.CompletedTask;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(intervalMs, ct);
                    var before = ExternalChange;
                    // 初期索引の構築中は伸ばさない（変化だけ見る）
                    if (IsTailing && !IsIndexing)
                    {
                        if (await PollTailAsync(ct)) Raise(TailGrew);
                        // 追記が大量でも画面の追従を待たせないよう、探すのは別に走らせる（前のが終わるまで次は始めない）
                        if (GrowSearch && growing.IsCompleted)
                            growing = Task.Run(async () =>
                            {
                                try { await GrowSearchAsync(OnOwner, ct); }
                                catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or IOException
                                                               or System.Text.RegularExpressions.RegexMatchTimeoutException) { }
                            }, ct);
                    }
                    else CheckExternalChange();
                    if (ExternalChange != before) Raise(ExternalChangeDetected);
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
        }, ct);
    }

    public void StartTail(int intervalMs = 1000)
    {
        if (IsTailing || !SupportsTail) return;
        IsTailing = true;
        StartWatch(intervalMs);
    }

    public void StopTail() => IsTailing = false;

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _cts?.Cancel();
        _encodingCts?.Cancel();
        _searchCts?.Cancel();
        ForgetGrowth();
        _tailCts?.Cancel();
        if (_scanSource is { } scan) { _scanSource = null; await scan.DisposeAsync(); }   // 通し読み用の pread
        await Document.DisposeAsync(); // Source も解放（mmap アンマップ＝ファイルロック解除）
    }
}
