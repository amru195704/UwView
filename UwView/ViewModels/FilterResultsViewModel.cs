using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using UwView.Core;
using UwView.Localization;

namespace UwView.ViewModels;

/// <summary>フィルタ結果ポップアップの1行（仮想化リストの要素。テキストは遅延解決）。</summary>
public sealed class FilterRow
{
    private readonly LineDocument? _doc;
    private string? _text;
    private string? _lineNumberText;

    /// <summary>一覧内での行 index（0始まり）。ListBox の IndexOf を走査なしで答えるために持つ。</summary>
    public int RowIndex { get; init; } = -1;
    /// <summary>ブロック区切り行か（`⋯` を表示）。</summary>
    public bool IsSeparator { get; init; }
    /// <summary>ヒット行か（false＝文脈行。淡色表示）。</summary>
    public bool IsHit { get; init; }
    /// <summary>ブックマークの行か（行番号の左に青い印。当たりと両方のこともある。v1.8.2 extFS E-2）。</summary>
    public bool IsBookmark { get; init; }
    /// <summary>行番号（0始まり。行モード時のみ有効、それ以外 -1）。</summary>
    public long LineIndex { get; init; } = -1;
    /// <summary>LineIndex 未指定でも Offset から行番号を解決するか（行モードのヒット行）。</summary>
    public bool ResolveLineFromOffset { get; init; }
    /// <summary>検索結果の通し番号（1〜N。ヒット行のみ、それ以外 -1）。</summary>
    public long HitOrdinal { get; init; } = -1;
    /// <summary>行頭バイトオフセット（ジャンプ用）。</summary>
    public long Offset { get; init; } = -1;
    /// <summary>ヒット行のハイライト用（文脈行・separator は null）。</summary>
    public Regex? HighlightRegex { get; init; }

    /// <summary>行番号欄の文字を差し替える（「ファイル番号:行番号」など。0 始まりで渡す）。</summary>
    public Func<long, string>? LineLabel { get; init; }

    /// <summary>
    /// 複数ファイルの結果の1件（uvf -open '*.log' 語）。本文と番号は受け渡しから出す
    /// （ファイルはまだ開いていない。開くのはダブルクリックしたとき）。
    /// </summary>
    public UwView.Core.Cli.MultiHandoffHit? HandoffHit { get; init; }

    public FilterRow(LineDocument? doc) => _doc = doc;

    private long _resolvedLine = -2; // -2 = 未解決

    /// <summary>
    /// 実効行番号。LineIndex 未指定のヒット行は Offset から解決する。
    /// WASM でデータ未到着のときは確定させず -1 を返す（到着後に再解決される）。
    /// </summary>
    public long EffectiveLineIndex
    {
        get
        {
            if (LineIndex >= 0) return LineIndex;
            if (_resolvedLine != -2) return _resolvedLine;
            if (!ResolveLineFromOffset || _doc is null || Offset < 0) return -1;
            try
            {
                long v = _doc.OffsetToLineIndex(Offset);
                if (_doc.LastReadIncomplete) return -1;
                return _resolvedLine = v;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
            {
                return -1;
            }
        }
    }

    /// <summary>表示用行番号（1始まり）。ページモード（行番号不明）は空。</summary>
    public string LineNumberText
    {
        get
        {
            if (_lineNumberText is not null) return _lineNumberText;
            if (HandoffHit is { } hit)
                return _lineNumberText = $"{hit.File + 1}:{(hit.Line + 1).ToString("N0", Localizer.Instance.Culture)}";
            if (IsSeparator || _doc is null) return _lineNumberText = "";
            long line = EffectiveLineIndex;
            if (line < 0) return ""; // 未解決は焼き付けない
            return _lineNumberText = LineLabel is { } label
                ? label(line)
                : (line + 1).ToString("N0", Localizer.Instance.Culture);
        }
    }

    /// <summary>検索結果の通し番号表示（1〜N。文脈行・区切り行は空）。</summary>
    public string HitNumberText =>
        HitOrdinal > 0 ? HitOrdinal.ToString("N0", Localizer.Instance.Culture) : "";

    public string Text
    {
        get
        {
            if (_text is not null) return _text;
            if (HandoffHit is { } hit) return _text = hit.Text;
            if (IsSeparator || _doc is null) return _text = "⋯";
            try
            {
                // 行頭オフセットが判っているなら索引を介さず直接読む。
                // 行番号経由は checkpoint からの改行走査が必要で、WASM でデータ未到着だと
                // 行番号自体がズレて誤った行を読んでしまう。
                string t = Offset >= 0 ? _doc.GetLineAtOffset(Offset)
                         : LineIndex >= 0 ? _doc.GetLine(LineIndex)
                         : "";
                // WASM: データ未到着なら焼き付けず、到着後の再表示で正しい本文にする
                if (_doc.LastReadIncomplete) return t;
                _text = t;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                _text = "";
            }
            return _text;
        }
    }

    /// <summary>
    /// 保存・コピー用の本文（読めなければ null）。表示用の <see cref="Text"/> と違い、
    /// ブラウザー版で未取得のチャンクがあれば<b>取得を待つ</b>。
    /// 保存は書いた内容がそのまま残るので、未取得を空行として書いてはいけない
    ///（ソースレビュー 2026-09-19 の指摘4）。
    /// </summary>
    public async ValueTask<string?> GetTextForSaveAsync(CancellationToken ct = default)
    {
        if (_text is not null) return _text;
        if (HandoffHit is not null || IsSeparator || _doc is null) return Text;
        try
        {
            string? t = Offset >= 0 ? await _doc.GetLineAtOffsetAsync(Offset, ct)
                      : LineIndex >= 0 ? await _doc.GetLineAsync(LineIndex, ct)
                      : "";
            if (t is not null) _text = t;
            return t;
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>ジャンプ先オフセット（行番号しか持たない文脈行は行頭へ解決）。</summary>
    public long ResolveJumpOffset()
    {
        if (Offset >= 0) return Offset;
        if (_doc is not null && LineIndex >= 0)
        {
            try { return _doc.LineStartOffset(LineIndex); }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        }
        return -1;
    }
}

/// <summary>結果の一覧に出すもの（v1.8.2 extFS E-2）。検索していないときは「ブックマークだけ」と同じ。</summary>
public enum ResultListMode { HitsAndBookmarks, BookmarksOnly, HitsOnly }

/// <summary>
/// フィルタ結果ポップアップの VM（機能修正指示書_検索フィルタPopup.md）。
/// - データ源は Session の既存ヒット（再検索しない）
/// - 行リストは仮想化前提の遅延リスト（100万件でも展開しない）
/// - 前後±N（AllowContext=true のとき有効。上限は MaxContext）は FilterBlocks で
///   表示・保存共通のブロックに展開する
/// </summary>
public sealed partial class FilterResultsViewModel : ObservableObject, IDisposable
{
    /// <summary>
    /// 出す本文を書き換える（差し込み用）。表示・保存・コピーの本文に当てる。本体の本文・判定は変えない。
    /// </summary>
    public Func<string, string>? TextTransform
    {
        get => _textTransform;
        set { _textTransform = value; OnPropertyChanged(); }
    }
    private Func<string, string>? _textTransform;

    /// <summary>出す形の本文（<see cref="TextTransform"/> を当てたもの）。</summary>
    public string Shown(string text) => _textTransform is { } f ? f(text) : text;

    private readonly Action<long> _onJump;
    private DocumentSession? _session;

    [ObservableProperty] private IReadOnlyList<FilterRow> _rows = Array.Empty<FilterRow>();
    [ObservableProperty] private string _hitInfo = "";
    [ObservableProperty] private int _contextN;
    [ObservableProperty] private bool _includeLineNumbersOnSave = true;
    [ObservableProperty] private bool _isSaving;
    [ObservableProperty] private double _saveProgress;
    [ObservableProperty] private string _documentName = "";

    /// <summary>現在表示中の検索位置（1始まりの通し番号。0=未確定）。件数表示 "C/Total" の C。</summary>
    private long _currentOrdinal;

    /// <summary>
    /// 閉じた時点の先頭表示行。閉じて開き直したときに同じ位置へ戻すためにここに置く
    /// （VM はポップアップを閉じても破棄せず使い回す）。
    /// </summary>
    public int SavedTopRow { get; set; }

    // ── 抽出保存のオプション（指示書 F4）──

    /// <summary>
    /// 1行目（ファイルの先頭行）をヘッダーとして出力の先頭に置く。CSV/TSV を
    /// そのまま表計算へ渡すため。既定は OFF（従来どおり）。
    /// </summary>
    [ObservableProperty] private bool _includeHeaderOnSave;

    /// <summary>
    /// 前後±N の文脈行も書き出す。
    ///
    /// <b>既定は ON。</b>従来から保存は画面の表示内容をそのまま書いており、
    /// ±N を出していれば文脈も保存されていた。OFF はその挙動を変えるための
    /// 新しい選択肢（ヒット行だけ抜きたいとき）なので、既定は従来のまま。
    /// </summary>
    [ObservableProperty] private bool _includeContextOnSave = true;

    /// <summary>
    /// 抽出保存のオプションを出すか（既定 false）。
    /// ±N の <see cref="AllowContext"/> は UVF でも 1 まで許しているので、
    /// これを流用すると出してはいけないところにも出てしまう。
    /// </summary>
    public bool AllowExtractOptions { get; init; }

    /// <summary>
    /// 最大ヒット数を変える設定画面を開く（呼び手が起動時に入れる。null なら導線を出さない）。
    /// </summary>
    public static Action? OpenSearchLimitSettings { get; set; }

    /// <summary>上限で打ち切ったときに「上限を変更…」を出すか。</summary>
    [ObservableProperty] private bool _showChangeLimit;

    /// <summary>文脈のチェックが意味を持つか（±N を出しているときだけ）。</summary>
    public bool ContextSaveApplies => AllowExtractOptions && AllowContext && ContextN > 0;

    /// <summary>前後±N を UI で使えるか（MaxContext > 0）。</summary>
    public bool AllowContext => MaxContext > 0;

    /// <summary>前後±N の上限（uvf は 1）。0 でヒット行のみ。</summary>
    public int MaxContext { get; }

    public DocumentSession? Session => _session;

    public FilterResultsViewModel(Action<long> onJump, int maxContext)
    {
        _onJump = onJump;
        MaxContext = maxContext;
        _listMode = (ResultListMode)Math.Clamp(Services.AppSettingsRef.Current.ResultListMode, 0, 2);
    }

    // ── ブックマークを一覧に出す（v1.8.2 extFS E-2）──────────────

    /// <summary>一覧に出すもの（当たり＋ブックマーク／ブックマークだけ／当たりだけ）。設定に残す。</summary>
    [ObservableProperty] private ResultListMode _listMode;

    partial void OnListModeChanged(ResultListMode value)
    {
        Services.AppSettingsRef.Current.ResultListMode = (int)value;
        Services.AppSettingsRef.Current.Save();
        OnPropertyChanged(nameof(ShowHitsAndBookmarks));
        OnPropertyChanged(nameof(ShowBookmarksOnly));
        OnPropertyChanged(nameof(ShowHitsOnly));
        Rebuild();
    }

    // 切り替えのボタン（ラジオボタン）用
    public bool ShowHitsAndBookmarks
    {
        get => ListMode == ResultListMode.HitsAndBookmarks;
        set { if (value) ListMode = ResultListMode.HitsAndBookmarks; }
    }
    public bool ShowBookmarksOnly
    {
        get => ListMode == ResultListMode.BookmarksOnly;
        set { if (value) ListMode = ResultListMode.BookmarksOnly; }
    }
    public bool ShowHitsOnly
    {
        get => ListMode == ResultListMode.HitsOnly;
        set { if (value) ListMode = ResultListMode.HitsOnly; }
    }

    /// <summary>次の切り替えへ（当たり＋ブックマーク → ブックマークだけ → 当たりだけ → …）。</summary>
    public void CycleListMode() => ListMode = (ResultListMode)(((int)ListMode + 1) % 3);

    /// <summary>選んだ行のうち、ブックマークの行のブックマークを外す（一覧の Delete。本文の印も外れる）。外した数。</summary>
    public int RemoveBookmarks(IEnumerable<FilterRow> rows)
    {
        if (_session is not { } s) return 0;
        var offsets = new List<long>();
        foreach (var row in rows)
            if (row.IsBookmark && row.ResolveJumpOffset() is >= 0 and var off && s.HasBookmark(off)) offsets.Add(off);
        if (offsets.Count == 0) return 0;
        s.SetBookmarks(s.Bookmarks.Except(offsets).ToList());
        return offsets.Count;
    }

    /// <summary>ブックマークの行番号（前後±N の表示用。ブックマークが変わったら作り直す）。</summary>
    private long[]? _markLines;

    private void OnBookmarksChanged(object? sender, EventArgs e)
    {
        _markLines = null;
        Rebuild();
    }

    private long[] MarkLines(LineDocument doc, IReadOnlyList<long> marks)
    {
        if (_markLines is { } cached && cached.Length == marks.Count) return cached;
        var lines = new long[marks.Count];
        for (int i = 0; i < marks.Count; i++) lines[i] = doc.OffsetToLineIndex(marks[i]);
        return _markLines = lines;
    }

    /// <summary>当たりに無いブックマーク（どちらも昇順）。</summary>
    private static long[] MarksNotIn(IReadOnlyList<long> hits, IReadOnlyList<long> marks)
    {
        var extra = new List<long>();
        foreach (long m in marks)
            if (IndexOfSorted(hits, m) < 0) extra.Add(m);
        return [.. extra];
    }

    /// <summary>昇順に並んだ 2 つを合わせる（重なりは 1 つ）。</summary>
    private static long[] Union(long[] a, long[] b)
    {
        var all = new long[a.Length + b.Length];
        int i = 0, j = 0, k = 0;
        while (i < a.Length || j < b.Length)
        {
            long v = j >= b.Length || (i < a.Length && a[i] <= b[j]) ? a[i++] : b[j++];
            if (k == 0 || all[k - 1] != v) all[k++] = v;
        }
        return all[..k];
    }

    private static int IndexOfSorted(IReadOnlyList<long> sorted, long value)
    {
        int lo = 0, hi = sorted.Count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            if (sorted[mid] == value) return mid;
            if (sorted[mid] < value) lo = mid + 1;
            else hi = mid - 1;
        }
        return -1;
    }

    /// <summary>対象セッションを差し替える（タブ切替・公開版は1ウィンドウ連動）。</summary>
    public void SetSession(DocumentSession? session)
    {
        if (ReferenceEquals(_session, session)) { Rebuild(); return; }
        InvalidateLineMapping();
        _markLines = null;
        if (_session is not null)
        {
            _session.SearchUpdated -= OnSearchUpdated;
            _session.SearchGrew -= OnSearchGrew;
            _session.BookmarksChanged -= OnBookmarksChanged;
        }
        _session = session;
        if (_session is not null)
        {
            _session.SearchUpdated += OnSearchUpdated;
            _session.SearchGrew += OnSearchGrew;
            _session.BookmarksChanged += OnBookmarksChanged;
        }
        if (_resultSet is null) DocumentName = _session?.DisplayName ?? "";
        Rebuild();
    }

    // ── 複数ファイルの結果（uvf -open '*.log' 語。実装指示書_uvf複数ファイルGUI表示とタブ §4.3）──
    //
    // 窓は特定のタブに結びつけず、結果セットに結びつける。メインのファイルを差し替えても一覧はそのまま。
    // 画面で新しく検索したら（メインの1ファイルだけを探す）、そちらの結果に切り替わる。

    private UwView.Core.Cli.MultiHandoff? _resultSet;
    private System.Text.RegularExpressions.Regex? _resultRegex;

    /// <summary>複数ファイルの結果を出しているか（ファイル一覧のボタン・ファイル名の行を出す）。</summary>
    [ObservableProperty] private bool _isResultSet;

    /// <summary>選んでいる行のファイル（ステータス行に出す。番号: 実ファイル名）。</summary>
    [ObservableProperty] private string _cursorFileText = "";

    /// <summary>結果の1件を開く（ダブルクリック・Enter。そのファイルをメインに出してその行へ）。</summary>
    public Action<UwView.Core.Cli.MultiHandoffHit>? OpenHit { get; set; }

    /// <summary>ファイル一覧を開く（結果の窓のボタン）。</summary>
    public Action? OpenFileList { get; set; }

    /// <summary>複数ファイルの結果に切り替える（null で1ファイルの検索結果へ戻す）。</summary>
    public void SetResultSet(UwView.Core.Cli.MultiHandoff? set)
    {
        InvalidateLineMapping();
        _resultSet = set;
        IsResultSet = set is not null;
        _currentOrdinal = 0;
        CursorFileText = "";
        _resultRegex = null;
        if (set?.ToOptions() is { } options)
        {
            try { _resultRegex = SearchService.BuildRegex(options); }
            catch (ArgumentException) { _resultRegex = null; }
        }
        DocumentName = set is null ? _session?.DisplayName ?? "" : ResultTitle(set);
        Rebuild();
    }

    /// <summary>窓の題名（(A) と語、ファイル数と件数）。</summary>
    private static string ResultTitle(UwView.Core.Cli.MultiHandoff set)
    {
        var culture = Localizer.Instance.Culture;
        string what = set.Pattern is null ? set.Spec : $"{set.Spec} {set.Pattern}";
        return Localizer.Instance.Format("MultiResultTitle", what,
            set.Files.Count.ToString("N0", culture), set.Hits.Count.ToString("N0", culture));
    }

    /// <summary>選んだ行が変わった（ファイル名をステータス行に出す。ファイルは開かない）。</summary>
    public void OnCursor(FilterRow? row)
    {
        if (_resultSet is not { } set || row?.HandoffHit is not { } hit || hit.File >= set.Files.Count)
        {
            CursorFileText = "";
            return;
        }
        CursorFileText = $"{hit.File + 1}: {set.Files[hit.File].Path}";
    }


    /// <summary>検索中の再構築を間引くための最終更新時刻（WASM でのフリーズ防止）。</summary>
    private DateTime _lastRebuild = DateTime.MinValue;

    private void OnSearchUpdated(object? sender, EventArgs e)
    {
        // ヒット列が変わったので行番号の写像は作り直し（検索完了時に Rebuild から再開される）
        InvalidateLineMapping();

        // 検索中はヒットのバッチごとに呼ばれる。数十万件になると再構築の連打で
        //（特に WASM で）固まるため、進行中は 120ms 間隔に間引く。完了時は必ず反映。
        if (_session is { IsSearching: true })
        {
            var now = DateTime.UtcNow;
            if ((now - _lastRebuild).TotalMilliseconds < 120) return;
            _lastRebuild = now;
        }
        Rebuild();
    }

    // ── 末尾追従で当たりが増えたとき（v3.1.0）──

    /// <summary>いまの作り直しが、追記で当たりが増えたためか（一覧が末尾を出していたら、末尾を追う）。</summary>
    public bool IsGrowing { get; private set; }

    private int _grownKept = int.MaxValue;                       // 写像の間に起きた増え方のうち、変わっていない当たりの最小の数
    private TimeSpan _blockBuildTime;             // 前後付きの一覧を作るのに前回かかった時間

    private void OnSearchGrew(object? sender, int kept)
    {
        if (_resultSet is not null || _session is not { } s) return;
        _grownKept = Math.Min(_grownKept, kept);
        if (ContextN > 0 && s.Document.IsIndexed)
        {
            // 前後付きで出しているなら、今の一覧を出したまま、増えた当たりの行番号だけを裏で調べて差し替える
            //（全部調べ直すと、当たりが多いときに毎秒ちらつき、調べ終わらない）
            if (_hitLines is { } known && s.SearchHits.Count >= known.Length)
            {
                UpdateHitInfo();
                if (_mapCts is not null) return;      // 調べている途中: 終わるときに続きも調べる
                var cts = _mapCts = new CancellationTokenSource();
                _ = MapGrownAsync(s, s.Document, known, cts);
                return;
            }
            // 最初の写像の途中: 止めずに、当たりだけの一覧を足しておく（写像は終わるときに続きも調べる）
            if (_hitLines is null && _mapCts is not null) { RebuildGrown(); return; }
        }
        InvalidateLineMapping();
        RebuildGrown();
    }

    private void RebuildGrown()
    {
        IsGrowing = true;
        try { Rebuild(); }
        finally { IsGrowing = false; }
    }

    private async Task MapGrownAsync(DocumentSession session, LineDocument doc, long[] known, CancellationTokenSource cts)
    {
        try
        {
            if (await CatchUpAsync(session, doc, known, cts) is not { } lines) return;
            _hitLines = lines;
            _mapCts = null;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            RebuildGrown();
            _blockBuildTime = watch.Elapsed;
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException
                                   or InvalidOperationException) { }
        finally
        {
            if (ReferenceEquals(_mapCts, cts)) _mapCts = null;
            cts.Dispose();
        }
    }

    /// <summary>途中まで分かっている行番号に、増えた当たりの分を足す（足している間に増えた分も）。対象が替わったら null。</summary>
    private async Task<long[]?> CatchUpAsync(DocumentSession session, LineDocument doc, long[] lines, CancellationTokenSource cts)
    {
        while (_grownKept != int.MaxValue || lines.Length != session.SearchHits.Count)
        {
            int kept = Math.Min(Math.Min(_grownKept, lines.Length), session.SearchHits.Count);
            _grownKept = int.MaxValue;
            var added = new long[session.SearchHits.Count - kept];
            for (int i = 0; i < added.Length; i++) added[i] = session.SearchHits[kept + i];
            await Task.Run(() =>
            {
                for (int i = 0; i < added.Length; i++)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    added[i] = doc.OffsetToLineIndex(added[i]);
                }
            }, cts.Token);
            // 一覧を作るのに時間がかかるほど当たりが多いときは、間を空ける（画面を止めない）
            if (_blockBuildTime > TimeSpan.FromMilliseconds(20)) await Task.Delay(_blockBuildTime * 10, cts.Token);
            if (cts.IsCancellationRequested || !ReferenceEquals(_mapCts, cts) || !ReferenceEquals(_session, session)) return null;
            lines = [.. lines.AsSpan(0, kept), .. added];
        }
        return lines;
    }

    partial void OnContextNChanged(int value)
    {
        if (value < 0 || value > MaxContext) { ContextN = Math.Clamp(value, 0, MaxContext); return; }
        OnPropertyChanged(nameof(ContextSaveApplies));
        Rebuild();
    }

    /// <summary>
    /// 表示言語が変わったときに、コードで組み立てた文言を作り直す。
    /// 件数表示（「1/60 件」）は焼き付くので、放っておくと英語UIに日本語が残る。
    /// </summary>
    public void RefreshTexts() => UpdateHitInfo();

    /// <summary>
    /// 行番号欄の文字を差し替える（「ファイル番号:行番号」など。0 始まりの行番号で呼ばれる）。
    ///
    /// 本体の行番号欄（<see cref="UwView.Controls.TextView.LineLabel"/>）と同じものを渡し、
    /// 検索結果の一覧でも同じ番号が出るようにする（9.23修正）。
    /// </summary>
    public Func<long, string>? LineLabel
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            Rebuild();                 // 行は焼き付いているので作り直す
        }
    }

    /// <summary>行リストを現在のヒット・±N から作り直す（遅延リストなので軽い）。</summary>
    public void Rebuild()
    {
        if (_resultSet is { } set)
        {
            Rows = new ResultSetRowList(set.Hits, _resultRegex);
            UpdateHitInfo();
            return;
        }
        var s = _session;
        // 検索していないときは、ブックマークの一覧として使う（v1.8.2 extFS E-2）
        var mode = s?.ActiveSearch is null ? ResultListMode.BookmarksOnly : ListMode;
        bool showHits = s is not null && mode != ResultListMode.BookmarksOnly && s.SearchHits.Count > 0;
        bool showMarks = s is not null && mode != ResultListMode.HitsOnly && s.Bookmarks.Count > 0;
        if (s is null || (!showHits && !showMarks))
        {
            CancelLineMapping();
            Rows = Array.Empty<FilterRow>();
            UpdateHitInfo();
            return;
        }

        var doc = s.Document;
        var regex = s.SearchHighlightRegex;
        int n = Math.Clamp(ContextN, 0, MaxContext);
        var marks = s.Bookmarks;   // 印はどの切り替えでも付ける（当たりだけでも、ブックマークの行と分かる）

        if (!showHits)
        {
            CancelLineMapping();
            Rows = new BookmarkOnlyRowList(doc, marks, LineLabel);
            UpdateHitInfo();
            return;
        }

        // CLI から渡された行番号があれば、索引の完成を待たずに行番号を出せる
        var known = s.SearchHitLines is { } sl && sl.Length == s.SearchHits.Count ? sl : null;
        long[] extra = showMarks ? MarksNotIn(s.SearchHits, marks) : [];

        if (n <= 0 || !doc.IsIndexed)
        {
            // ヒット行のみ: ヒット（行頭オフセット列）をそのまま1行=1ヒットで並べる（当たりに無いブックマークを行の順に挟む）
            CancelLineMapping();
            Rows = new HitOnlyRowList(doc, s.SearchHits, regex, known, LineLabel, marks, extra);
        }
        else if (_hitLines is { } cached && cached.Length == s.SearchHits.Count)
        {
            // 行番号への写像が済んでいる: ブロック結合 → 遅延展開。ブックマークの行も同じ前後付きで出す
            long[] markLines = marks.Count > 0 ? MarkLines(doc, marks) : [];
            var centers = showMarks ? Union(cached, markLines) : cached;
            Rows = new BlockRowList(doc, FilterBlocks.Build(centers, n, doc.TotalLines ?? 0), regex,
                s.SearchHits, cached, markLines, LineLabel);
        }
        else
        {
            // 写像がまだ: 先にヒット行のみを出しておき、裏で非同期に写像する。
            // 同期 Read で写像すると WASM の未取得チャンクで数え落とし、
            // DataArrived → Rebuild → また未取得… の無限ループになる（タブが固まる）。
            Rows = new HitOnlyRowList(doc, s.SearchHits, regex, known, LineLabel, marks, extra);
            StartLineMapping(s, doc);
        }

        UpdateHitInfo();
    }

    // ── ヒット → 行番号の非同期写像（前後±N 用）──────────────

    /// <summary>写像済みのヒット行番号。ヒット列が変わったら破棄する。</summary>
    private long[]? _hitLines;
    private CancellationTokenSource? _mapCts;

    private void CancelLineMapping()
    {
        _mapCts?.Cancel();
        _mapCts = null;
    }

    /// <summary>ヒット列が変わったら写像結果を捨てる（検索やり直し・タブ切替）。</summary>
    private void InvalidateLineMapping()
    {
        CancelLineMapping();
        _hitLines = null;
        _grownKept = int.MaxValue;
    }

    /// <summary>
    /// 写像済みの行番号列を外から渡す（拡張用）。
    /// 多段階検索はタブ切替のたびにヒット列を差し替えるため、そのたびに
    /// 10万件を写像し直すと巨大ファイルで固まる。段側にキャッシュした結果を
    /// ここから注入すれば即ブロック表示になる。件数が合わないものは無視。
    /// </summary>
    public void SupplyHitLines(long[] hitLines)
    {
        if (_session is not { } s || s.SearchHits.Count != hitLines.Length) return;
        CancelLineMapping();
        _hitLines = hitLines;
        Rebuild();
    }

    private void StartLineMapping(DocumentSession session, LineDocument doc)
    {
        if (_mapCts is not null) return;    // 実行中は二重起動しない
        if (session.IsSearching) return;    // ヒットが増え続けている間は待つ

        var hits = session.SearchHits;
        int count = hits.Count;
        if (count == 0) return;

        // CLI（uvf … -open）から行番号が渡っていれば写像は要らない。索引がまだでも出せる
        if (session.SearchHitLines is { } supplied && supplied.Length == count)
        {
            _hitLines = supplied;
            Rebuild();
            return;
        }

        var cts = new CancellationTokenSource();
        _mapCts = cts;
        _ = MapAsync(session, doc, count, cts);
    }

    private async Task MapAsync(DocumentSession session, LineDocument doc, int count, CancellationTokenSource cts)
    {
        try
        {
            var lines = new long[count];
            long[] hits = [.. session.SearchHits];   // 末尾追従で当たりが足されても読めるよう、写しを使う
            _grownKept = int.MaxValue;
            if (OperatingSystem.IsBrowser())
            {
                // WASM: 同期 Read は未取得チャンクを数え落とすので必ず async 経路
                for (int i = 0; i < count; i++)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    lines[i] = await doc.OffsetToLineIndexAsync(hits[i], cts.Token);
                }
            }
            else
            {
                // デスクトップ: OffsetToLineIndexAsync は同期完了するため、この
                // ループを UI スレッドで回すと巨大ファイル×10万ヒットで固まる。
                // 背景スレッドへ逃がす（読み取りは検索と同じくスレッド安全）。
                await Task.Run(() =>
                {
                    for (int i = 0; i < count; i++)
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        lines[i] = doc.OffsetToLineIndex(hits[i]);
                    }
                }, cts.Token);
            }
            if (cts.IsCancellationRequested || !ReferenceEquals(_mapCts, cts)) return;
            if (!ReferenceEquals(_session, session)) return;
            if (!session.IsSearching && await CatchUpAsync(session, doc, lines, cts) is { } caughtUp) lines = caughtUp;
            else return;

            _hitLines = lines;
            _mapCts = null;
            Rebuild();      // 写像が揃ったので ±N のブロック表示へ差し替える
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException
                                   or InvalidOperationException)
        {
            // キャンセル・ファイル閉じ・索引破棄は無視（表示はヒット行のみのまま）
        }
        finally
        {
            if (ReferenceEquals(_mapCts, cts)) _mapCts = null;
            cts.Dispose();
        }
    }

    /// <summary>件数表示を更新する（現在位置が判っていれば "C/Total"、未確定なら "Total"）。</summary>
    private void UpdateHitInfo()
    {
        if (_resultSet is { } set)
        {
            var c = Localizer.Instance.Culture;
            string all = set.Hits.Count.ToString("N0", c);
            HitInfo = (_currentOrdinal > 0
                    ? Localizer.Instance.Format("SearchHitsCurrent", _currentOrdinal.ToString("N0", c), all)
                    : Localizer.Instance.Format("SearchHits", all))
                + (set.Truncated ? Localizer.Instance["SearchTruncated"] : "");
            ShowChangeLimit = false;
            return;
        }
        var s = _session;
        var culture = Localizer.Instance.Culture;
        int markCount = s?.Bookmarks.Count ?? 0;
        if (s?.ActiveSearch is null)
        {
            // 検索していない＝ブックマークの一覧
            HitInfo = markCount > 0 ? Localizer.Instance.Format("ResultBookmarksOnly", markCount.ToString("N0", culture)) : "";
            ShowChangeLimit = false;
            return;
        }
        string marksNote = ListMode != ResultListMode.HitsOnly && markCount > 0
            ? Localizer.Instance.Format("ResultBookmarksNote", markCount.ToString("N0", culture)) : "";
        if (s.SearchHits.Count == 0)
        {
            HitInfo = Localizer.Instance.Format("SearchHits", 0) + marksNote;
            return;
        }

        string total = s.SearchHits.Count.ToString("N0", culture);
        HitInfo = (_currentOrdinal > 0
                ? Localizer.Instance.Format("SearchHitsCurrent", _currentOrdinal.ToString("N0", culture), total)
                : Localizer.Instance.Format("SearchHits", total))
            + (s.SearchTruncated
                ? Localizer.Instance[OpenSearchLimitSettings is null ? "SearchTruncated" : "SearchTruncatedChangeable"]
                : "")
            + marksNote;
        ShowChangeLimit = s.SearchTruncated && OpenSearchLimitSettings is not null;
    }

    /// <summary>
    /// 現在表示中の検索位置を設定して件数表示を "C/Total" に更新する。
    /// 一覧クリックだけでなく、メイン画面の「次へ/前へ」からも呼ばれる。
    /// </summary>
    public void SetCurrentOffset(long offset)
    {
        var s = _session;
        if (s is null || s.SearchHits.Count == 0) return;
        long ordinal = s.HitIndexOfOffset(offset) + 1;   // 0始まり index → 1始まり通し番号
        if (ordinal == _currentOrdinal) return;
        _currentOrdinal = ordinal;
        UpdateHitInfo();
    }

    public void Jump(FilterRow? row)
    {
        if (row is null || row.IsSeparator) return;
        if (row.HandoffHit is { } hit)
        {
            _currentOrdinal = row.HitOrdinal;
            UpdateHitInfo();
            OpenHit?.Invoke(hit);
            return;
        }
        long off = row.ResolveJumpOffset();
        if (off >= 0)
        {
            // 一覧の通し番号があればそれを、無ければオフセットから逆引きして C を更新
            if (row.HitOrdinal > 0) { _currentOrdinal = row.HitOrdinal; UpdateHitInfo(); }
            else SetCurrentOffset(off);
            _onJump(off);
        }
    }

    // ── 保存（指示書 §3-②。逐次書き出し・進捗・キャンセル）─────────

    private CancellationTokenSource? _saveCts;

    public void CancelSave() => _saveCts?.Cancel();

    /// <summary>
    /// 現在の表示内容（Rows）をそのままテキストで書き出す。
    /// LineDocument はスレッド安全でないため UI スレッド上でチャンクごとに
    /// await Task.Yield() しながら進める（メモリに全展開しない）。
    /// </summary>
    public async Task SaveAsync(Stream output, Encoding encoding)
    {
        var rows = Rows;
        using var writing = UwView.Services.PendingWrites.Begin();   // 書き終わるまで本体の窓は閉じるのを待つ
        _saveCts = new CancellationTokenSource();
        var ct = _saveCts.Token;
        bool withContext = IncludeContextOnSave;
        IsSaving = true;
        SaveProgress = 0;
        try
        {
            await using var writer = new StreamWriter(output, encoding, bufferSize: 1 << 16, leaveOpen: false);

            // ヘッダー（F4）。ヒットの先頭がその1行目そのものなら二重に書かない
            if (IncludeHeaderOnSave && HeaderLine() is { } header && !FirstOutputIsLineZero(rows, withContext))
            {
                string prefix = IncludeLineNumbersOnSave
                    ? 1.ToString("N0", Localizer.Instance.Culture) + "\t" : "";
                await writer.WriteLineAsync(prefix + Shown(header));
            }

            for (int i = 0; i < rows.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var row = rows[i];

                // 文脈を外す＝ヒット行（とブックマークの行）だけ。区切りの ⋯ も要らなくなる
                if (!withContext && (row.IsSeparator || !(row.IsHit || row.IsBookmark)))
                {
                    if ((i & 1023) == 0) { SaveProgress = (double)i / rows.Count; await Task.Yield(); }
                    continue;
                }

                if (row.IsSeparator)
                {
                    await writer.WriteLineAsync("⋯");
                }
                else
                {
                    // 本文は取得を待って読む。未取得のまま空行を書くと、その空行が保存結果として残る
                    //（ソースレビュー 2026-09-19 の指摘4）
                    string text = await row.GetTextForSaveAsync(ct)
                        ?? throw new IOException(Localizer.Instance.Culture.TwoLetterISOLanguageName == "ja"
                            ? $"{row.LineNumberText} 行目の本文を取得できませんでした。保存を中止します。"
                            : $"Could not read line {row.LineNumberText}. Save aborted.");

                    string prefix = IncludeLineNumbersOnSave && row.LineNumberText.Length > 0
                        ? row.LineNumberText + "\t" : "";
                    await writer.WriteLineAsync(prefix + Shown(text));
                }

                if ((i & 1023) == 0)
                {
                    SaveProgress = (double)i / rows.Count;
                    await Task.Yield(); // UI を固めない
                }
            }
            SaveProgress = 1.0;
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>ファイルの1行目（読めなければ null）。</summary>
    private string? HeaderLine()
    {
        if (_resultSet is not null) return null;   // 複数ファイルの結果には「1行目」が無い
        var doc = _session?.Document;
        if (doc is null) return null;
        try
        {
            string t = doc.GetLine(0);
            return doc.LastReadIncomplete ? null : t;
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>最初に書き出す行が1行目そのものか（ヘッダーの二重出力を防ぐ）。</summary>
    private static bool FirstOutputIsLineZero(IReadOnlyList<FilterRow> rows, bool withContext)
    {
        foreach (var row in rows)
        {
            if (row.IsSeparator) continue;
            if (!withContext && !(row.IsHit || row.IsBookmark)) continue;
            return row.EffectiveLineIndex == 0;
        }
        return false;
    }

    public void Dispose()
    {
        _saveCts?.Cancel();
        CancelLineMapping();
        if (_session is not null)
        {
            _session.SearchUpdated -= OnSearchUpdated;
            _session.SearchGrew -= OnSearchGrew;
            _session.BookmarksChanged -= OnBookmarksChanged;
        }
        _session = null;
    }

    // ── 仮想化用の遅延リスト ─────────────────────────────────

    /// <summary>
    /// 遅延生成する行リストの土台。
    /// - <see cref="IList"/> を実装するのが重要: Avalonia の ItemsSourceView は IList を
    ///   そのままラップするが、IReadOnlyList だけだと全件を List&lt;object&gt; へコピーしてしまう
    ///   （ヒット数が多いとポップアップを開くだけで固まる）。
    /// - 同じ index には同じ FilterRow を返す: スクロールで再訪するたびに本文読み直しと
    ///   ハイライト Inlines の再構築が走るのを防ぐ（選択状態の追跡も壊れなくなる）。
    /// </summary>
    private abstract class LazyRowList : IReadOnlyList<FilterRow>, IList
    {
        private const int MaxCached = 4096;
        private readonly Dictionary<int, FilterRow> _materialized = [];

        public abstract int Count { get; }

        /// <summary>index 番目の行を実際に組み立てる（キャッシュ未ヒット時のみ呼ばれる。
        /// 実装側で <see cref="FilterRow.RowIndex"/> に index を入れること）。</summary>
        protected abstract FilterRow Create(int index);

        public FilterRow this[int index]
        {
            get
            {
                if (_materialized.TryGetValue(index, out var row)) return row;
                if (_materialized.Count >= MaxCached) _materialized.Clear();
                return _materialized[index] = Create(index);
            }
        }

        public IEnumerator<FilterRow> GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return this[i];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        // IList（読み取り専用。ItemsSourceView が IList として扱えるようにするためだけの実装）
        object? IList.this[int index] { get => this[index]; set => throw new NotSupportedException(); }
        bool IList.IsFixedSize => true;
        bool IList.IsReadOnly => true;
        bool ICollection.IsSynchronized => false;
        object ICollection.SyncRoot => this;
        int IList.Add(object? value) => throw new NotSupportedException();
        void IList.Clear() => throw new NotSupportedException();
        bool IList.Contains(object? value) => ((IList)this).IndexOf(value) >= 0;
        void IList.Insert(int index, object? value) => throw new NotSupportedException();
        void IList.Remove(object? value) => throw new NotSupportedException();
        void IList.RemoveAt(int index) => throw new NotSupportedException();

        // 行が自分の index を持っているので走査不要（キャッシュを破棄しても壊れない）
        int IList.IndexOf(object? value)
            => value is FilterRow row && row.RowIndex >= 0 && row.RowIndex < Count ? row.RowIndex : -1;

        void ICollection.CopyTo(Array array, int index)
        {
            for (int i = 0; i < Count; i++) array.SetValue(this[i], index + i);
        }
    }

    /// <summary>ヒット行のみ（N=0 / 未索引）: hits[i] をそのまま行にする。</summary>
    /// <param name="lines">
    /// 分かっている行番号（0 始まり・件数が合うときだけ使う）。CLI（<c>uvf … -open</c>）から
    /// 渡ってくる場合はこれがあるので、<b>索引ができる前でも行番号を出せる</b>
    /// （9.18修正「最初は行番号なし、後で行番号が出る」）。
    /// </param>
    /// <param name="marks">ブックマーク（印を付ける。昇順）。</param>
    /// <param name="extra">
    /// 当たりに無いブックマーク（昇順）。当たりの間に、ファイルの行の順で挟む（v1.8.2 extFS E-2）。
    /// 当たりは 100 万件にもなるので並べ直さず、挟む位置だけ持つ（i 番目が当たりかブックマークかは二分探索で決まる）。
    /// </param>
    private sealed class HitOnlyRowList : LazyRowList
    {
        private readonly LineDocument _doc;
        private readonly IReadOnlyList<long> _hits;
        private readonly Regex? _regex;
        private readonly IReadOnlyList<long>? _lines;
        private readonly Func<long, string>? _lineLabel;
        private readonly IReadOnlyList<long> _marks;
        private readonly long[] _extra;
        private readonly long[] _extraRow;   // 挟むブックマークの、一覧での行（昇順）

        public HitOnlyRowList(LineDocument doc, IReadOnlyList<long> hits, Regex? regex,
                              IReadOnlyList<long>? lines = null, Func<long, string>? lineLabel = null,
                              IReadOnlyList<long>? marks = null, long[]? extra = null)
        {
            _doc = doc; _hits = hits; _regex = regex; _lines = lines; _lineLabel = lineLabel;
            _marks = marks ?? [];
            _extra = extra ?? [];
            _extraRow = new long[_extra.Length];
            for (int k = 0; k < _extra.Length; k++) _extraRow[k] = LowerBound(hits, _extra[k]) + k;
        }

        public override int Count => _hits.Count + _extra.Length;

        // 行番号は FilterRow 側で遅延解決する（未索引なら空欄、WASM の未到着時は到着後に再解決）
        protected override FilterRow Create(int index)
        {
            int k = LowerBound(_extraRow, index);
            if (k < _extra.Length && _extraRow[k] == index)
                return new FilterRow(_doc)
                {
                    RowIndex = index,
                    IsBookmark = true,
                    Offset = _extra[k],
                    ResolveLineFromOffset = _doc.IsIndexed,
                    LineLabel = _lineLabel,
                };
            int hit = index - k;
            return new FilterRow(_doc)
            {
                RowIndex = index,
                IsHit = true,
                IsBookmark = _marks.Count > 0 && IndexOfSorted(_marks, _hits[hit]) >= 0,
                Offset = _hits[hit],
                LineIndex = _lines is not null ? _lines[hit] : -1,
                ResolveLineFromOffset = _doc.IsIndexed,
                HitOrdinal = hit + 1,
                HighlightRegex = _regex,
                LineLabel = _lineLabel,
            };
        }

        private static int LowerBound(IReadOnlyList<long> sorted, long value)
        {
            int lo = 0, hi = sorted.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (sorted[mid] < value) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }
    }

    /// <summary>ブックマークだけ（検索していないとき・「ブックマークだけ」の切り替え）。</summary>
    private sealed class BookmarkOnlyRowList(LineDocument doc, IReadOnlyList<long> marks, Func<long, string>? lineLabel)
        : LazyRowList
    {
        public override int Count => marks.Count;

        protected override FilterRow Create(int index) => new(doc)
        {
            RowIndex = index,
            IsBookmark = true,
            Offset = marks[index],
            ResolveLineFromOffset = doc.IsIndexed,
            LineLabel = lineLabel,
        };
    }

    /// <summary>複数ファイルの結果（本文と番号は受け渡しから。ファイルは開かない）。</summary>
    private sealed class ResultSetRowList(IReadOnlyList<UwView.Core.Cli.MultiHandoffHit> hits, Regex? regex)
        : LazyRowList
    {
        public override int Count => hits.Count;

        protected override FilterRow Create(int index) => new(null)
        {
            RowIndex = index,
            IsHit = true,
            HitOrdinal = index + 1,
            HighlightRegex = regex,
            HandoffHit = hits[index],
        };
    }

    /// <summary>±N ブロック展開（ブロック間に区切り行を挟む）。prefix sum で i→(block,行) を解決。</summary>
    private sealed class BlockRowList : LazyRowList
    {
        private readonly LineDocument _doc;
        private readonly List<FilterBlock> _blocks;
        private readonly Regex? _regex;
        private readonly long[] _rowStart; // 各ブロックの先頭表示行 index（separator 込み）
        private readonly int _count;

        private readonly IReadOnlyList<long> _hitOffsets; // ヒット通し番号(0始まり) → 行頭オフセット
        private readonly long[] _hitLines;                // ヒット通し番号(0始まり) → 行番号（昇順）
        private readonly long[] _markLines;               // ブックマークの行番号（昇順）
        private readonly Func<long, string>? _lineLabel;

        /// <param name="blocks">当たり（と、出すならブックマーク）の行を中心に組んだブロック。</param>
        public BlockRowList(LineDocument doc, List<FilterBlock> blocks, Regex? regex,
            IReadOnlyList<long> hitOffsets, long[] hitLines, long[] markLines, Func<long, string>? lineLabel = null)
        {
            _lineLabel = lineLabel;
            _doc = doc;
            _blocks = blocks;
            _regex = regex;
            _hitOffsets = hitOffsets;
            _hitLines = hitLines;
            _markLines = markLines;
            _rowStart = new long[blocks.Count];
            long pos = 0;
            for (int b = 0; b < blocks.Count; b++)
            {
                _rowStart[b] = pos;
                pos += blocks[b].LineCount + 1; // +1 = ブロック後の区切り行
            }
            _count = (int)Math.Min(int.MaxValue, Math.Max(0, pos - 1)); // 末尾の区切りは無し
        }

        public override int Count => _count;

        protected override FilterRow Create(int index)
        {
            // index が属するブロックを二分探索
            int lo = 0, hi = _blocks.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) >> 1;
                if (_rowStart[mid] <= index) lo = mid;
                else hi = mid - 1;
            }
            var block = _blocks[lo];
            long rel = index - _rowStart[lo];
            if (rel >= block.LineCount)
                return new FilterRow(_doc) { RowIndex = index, IsSeparator = true };

            long line = block.StartLine + rel;
            long hitNo = IndexOfSorted(_hitLines, line);
            // ヒット行は行頭オフセットが判っているので、索引を介さず直読みできる
            // （WASM でデータ未到着のとき行番号経由だと誤った行を読んでしまう）
            long offset = hitNo >= 0 && hitNo < _hitOffsets.Count ? _hitOffsets[(int)hitNo] : -1;
            return new FilterRow(_doc)
            {
                RowIndex = index,
                IsHit = hitNo >= 0,
                IsBookmark = _markLines.Length > 0 && IndexOfSorted(_markLines, line) >= 0,
                LineIndex = line,
                Offset = offset,
                HitOrdinal = hitNo >= 0 ? hitNo + 1 : -1,
                HighlightRegex = hitNo >= 0 ? _regex : null,
                LineLabel = _lineLabel,
            };
        }
    }
}
