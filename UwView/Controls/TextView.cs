using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using UwView.Core;

namespace UwView.Controls;

/// <summary>
/// 2 億行を扱う自前描画・仮想化テキスト面（§4.5）。Active な <see cref="DocumentSession"/> を描画する。
/// 先頭表示位置・モードはセッションが保持するため、タブ切替はセッション差し替え＋再描画のみで状態が続く。
/// </summary>
public class TextView : Control
{
    private DocumentSession? _session;
    public DocumentSession? Session
    {
        get => _session;
        set
        {
            _session = value;
            _emphasizedOffset = null; // 強調行は別ドキュメントへ持ち越さない
            _wordSel = null; _wordStage = 0; // 語選択も持ち越さない
            ClearLineSelection();     // 行選択も持ち越さない
            OnSessionChanged();       // 派生クラスの状態リセット用フック
            InvalidateVisual();
            NotifyChanged();
        }
    }

    /// <summary>ジャンプ先として強調表示する行の行頭オフセット（フィルタ結果からのジャンプ用）。</summary>
    private long? _emphasizedOffset;

    /// <summary>セッション差し替え時に派生クラスが状態をリセットするためのフック。</summary>
    protected virtual void OnSessionChanged() { }

    // ── 派生クラス向けの描画メトリクス公開 ──────────
    /// <summary>1行の高さ（ピクセル）。</summary>
    protected double RowHeight => LineHeight;
    /// <summary>半角1セルの幅（ピクセル）。</summary>
    protected double CellWidth { get { _ = LineHeight; return _digitWidth; } }
    /// <summary>直近の Render で使った行番号ガター幅（ピクセル）。</summary>
    protected double GutterWidth => _lastGutter;
    private double _lastGutter;
    /// <summary>可視行数。</summary>
    protected int VisibleRowCount => VisibleRows;
    /// <summary>スクロールバー・ステータスの更新通知（派生クラス用）。</summary>
    protected void RaiseStateChanged() => NotifyChanged();

    // ── 行選択（ドラッグで行範囲を選択 → 右クリック/Cmd+C で copy・save）────

    private const double DragThresholdPx = 4;
    private const long CopyMaxLines = 100_000; // 超えたらクリップボードでなく保存へ

    private long? _selAnchor, _selExtent;   // 選択の起点/現在点（行 index）
    private bool _selDragging;
    private bool _selPressPending;
    private Point _selPressPoint;
    private long _selPressLine;
    private DispatcherTimer? _selAutoScroll;
    private int _selAutoDelta;
    private bool _selCopying;
    private string? _selCopyStatus;

    /// <summary>派生クラスが行選択を無効化するためのフック。</summary>
    protected virtual bool AllowLineSelection => true;

    /// <summary>行選択があるか。</summary>
    protected bool HasLineSelection => _selAnchor is not null && _selExtent is not null;

    private long SelTop => Math.Min(_selAnchor ?? 0, _selExtent ?? 0);
    private long SelBottom => Math.Max(_selAnchor ?? 0, _selExtent ?? 0);

    /// <summary>選んでいる行の範囲（0 始まり・両端含む）。選んでいなければ null。</summary>
    public (long Top, long Bottom)? SelectedLines => HasLineSelection ? (SelTop, SelBottom) : null;

    /// <summary>行選択の状態表示（ステータスバー用）。選択なしなら null。</summary>
    public string? SelectionInfo =>
        _selCopyStatus is not null ? _selCopyStatus
        : HasLineSelection
            ? Localization.Localizer.Instance.Format("SelectionLines",
                (SelBottom - SelTop + 1).ToString("N0", Localization.Localizer.Instance.Culture))
            : null;

    protected void ClearLineSelection()
    {
        _selAnchor = _selExtent = null;
        _selDragging = false;
        _selPressPending = false;
        _selAutoScroll?.Stop();
    }

    /// <summary>行選択が使える状態か（行モード＋索引済み。フィルタ表示中は不可）。</summary>
    private bool LineSelectable =>
        AllowLineSelection && !FilterOn
        && _session is { Mode: ViewMode.Line } s && s.Index is not null;

    private long LineFromPoint(Point p)
    {
        long total = _session?.Index?.TotalLines ?? 1;
        return Math.Clamp(_session!.TopLine + (long)Math.Floor((p.Y - Padding) / LineHeight),
            0, Math.Max(0, total - 1));
    }

    public bool ShowLineNumbers { get; set; } = true;

    /// <summary>色分けハイライタ（アクティブセットのコンパイル済み規則。§5）。null で無効。</summary>
    public CompiledHighlighter? Highlighter { get; set; }

    // ── V1.1.1: 選択語のクイック着色（右クリック色パレット）────────────

    /// <summary>色クリック（着色/解除）。第2引数が色 "#RRGGBB"、null で解除。</summary>
    public event Action<string, string?>? ColorLabelRequested;
    /// <summary>「管理ダイアログ…」要求。</summary>
    public event Action? OpenHighlighterRequested;

    private (long Line, int Start, int End)? _wordSel; // 着色対象語（ダブルクリック/キャレット語）

    /// <summary>派生クラスが語ターゲティングを無効化するフック。</summary>
    protected virtual bool AllowTextTargeting => true;

    /// <summary>語の着色対象を取れる状態か（行モード＋索引済み・フィルタ表示中は不可）。</summary>
    private bool TextTargetable =>
        AllowTextTargeting && !FilterOn && _session is { Mode: ViewMode.Line, Index: not null };

    /// <summary>語選択（着色ハイライト）を消す。</summary>
    public void ClearWordSelection() { if (_wordSel is not null) { _wordSel = null; _wordStage = 0; InvalidateVisual(); } }

    private int _wordStage;  // 0=なし / 1=最短語 / 2=トークン

    /// <summary>点 → (行, 行内文字インデックス)。行モードでなければ null。</summary>
    private (long Line, string Text, int Col)? ColAtPoint(Point p)
    {
        if (Doc is not { } doc || _session is not { Mode: ViewMode.Line, Index: not null }) return null;
        long line = LineFromPoint(p);
        string text;
        try { text = doc.GetLine(line); } catch { return null; }
        // 横スクロール中はその量を足して本文左端からの距離に直す（§3-4）
        return (line, text, CharIndexAtX(text, p.X - (_lastGutter + Padding) + _hOffset));
    }

    /// <summary>
    /// 本文左端からの x → 行内文字インデックス。実際の描画幅で求める。
    /// 「1 文字 = 固定幅」で計算するとプロポーショナルフォント（WASM は等幅が無く
    /// 同梱の Noto Sans JP に落ちる）で選択位置と描画位置がずれる。
    /// 幅は単調増加なので二分探索（FormattedText の生成は O(log n) 回）。
    /// </summary>
    private int CharIndexAtX(string text, double x)
    {
        if (x <= 0 || text.Length == 0) return 0;
        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (MakeText(text[..mid]).WidthIncludingTrailingWhitespace <= x) lo = mid;
            else hi = mid - 1;
        }
        return lo;
    }

    /// <summary>点の位置の語（連続する非空白トークン。右クリックのキャレット語に使用）。</summary>
    private (long Line, int Start, int End)? WordAtPoint(Point p)
    {
        if (ColAtPoint(p) is not { } c || TextCells.WordAt(c.Text, c.Col) is not { } w) return null;
        return (c.Line, w.Start, w.End);
    }

    /// <summary>
    /// ダブルクリックの3段階選択: 1回目=最短語 → 2回目=トークン → 3回目=解除。
    /// 段階判定は「クリックが現在の選択範囲内か」で行う（範囲外なら新しい語で最短からやり直す）。
    /// </summary>
    private void CycleWordSelection(Point p)
    {
        if (ColAtPoint(p) is not { } c)
        {
            _wordSel = null; _wordStage = 0;
            InvalidateVisual(); NotifyChanged();
            return;
        }

        bool insideCurrent = _wordStage > 0 && _wordSel is { } cur
            && cur.Line == c.Line && c.Col >= cur.Start && c.Col < cur.End;

        if (insideCurrent)
        {
            if (_wordStage == 1)
            {
                // 選択範囲内をもう一度 → 区切りの良いトークンまで拡張
                _wordSel = TextCells.WordAt(c.Text, c.Col) is { } w ? (c.Line, w.Start, w.End) : _wordSel;
                _wordStage = 2;
            }
            else { _wordSel = null; _wordStage = 0; } // 3回目（範囲内）＝解除
        }
        else if (TextCells.WordAtNarrow(c.Text, c.Col) is { } nr)
        {
            _wordSel = (c.Line, nr.Start, nr.End); _wordStage = 1; // 新しい語＝最短から
        }
        else { _wordSel = null; _wordStage = 0; } // 空白上＝解除

        InvalidateVisual();
        NotifyChanged();
    }

    private string WordText((long Line, int Start, int End) w)
    {
        try { return Doc!.GetLine(w.Line).Substring(w.Start, w.End - w.Start); }
        catch { return ""; }
    }

    private void ShowColorPalette((long Line, int Start, int End) w)
    {
        string word = WordText(w);
        if (word.Length == 0) return;
        _wordSel = w;
        InvalidateVisual();

        var l = Localization.Localizer.Instance;
        var root = new StackPanel { Spacing = 8, MinWidth = 240 };

        var swatches = new WrapPanel { };
        int n = Math.Min(10, HighlightDefaults.Palette.Length);
        for (int i = 0; i < n; i++)
        {
            string hex = HighlightDefaults.Palette[i];
            var b = new Button
            {
                Width = 26, Height = 22, Margin = new Thickness(2),
                Background = new SolidColorBrush(ColorFromArgb(CompiledHighlighter.ParseColor(hex))),
                Content = "",
            };
            b.Click += (_, _) => { ColorLabelRequested?.Invoke(word, hex); CloseFlyout(); };
            swatches.Children.Add(b);
        }
        root.Children.Add(new TextBlock { Text = word, FontWeight = FontWeight.Bold, Foreground = UwView.Services.ThemeColors.Text });

        // コピー（先頭。着色メニューか copy か迷わないよう明示）
        var copy = new Button { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        ToolbarIcon.Apply(copy, "copy", l["MenuCopy"]);
        copy.Click += (_, _) => { _ = CopyWordAsync(word); CloseFlyout(); };
        root.Children.Add(copy);

        root.Children.Add(swatches);

        var clear = new Button { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        ToolbarIcon.Apply(clear, "color-clear", l["ColorClear"]);
        clear.Click += (_, _) => { ColorLabelRequested?.Invoke(word, null); CloseFlyout(); };
        var manage = new Button { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        ToolbarIcon.Apply(manage, "palette", l["ColorManage"]);
        manage.Click += (_, _) => { OpenHighlighterRequested?.Invoke(); CloseFlyout(); };
        root.Children.Add(clear);
        root.Children.Add(manage);

        _paletteFlyout = new Flyout { Content = root };
        _paletteFlyout.ShowAt(this, showAtPointer: true);
    }

    private Flyout? _paletteFlyout;
    private void CloseFlyout() { _paletteFlyout?.Hide(); _paletteFlyout = null; }

    private async Task CopyWordAsync(string word)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } cb) await cb.SetTextAsync(word);
    }

    /// <summary>フィルタ表示（§11-⑤）: 検索ヒット行だけを表示中か。</summary>
    private bool FilterOn => _session is { FilterActive: true } s && s.SearchHits.Count > 0;

    public ViewMode Mode => _session?.Mode ?? ViewMode.Page;
    public long TopLine => _session?.TopLine ?? 0;
    public long TopByteOffset => _session?.TopByteOffset ?? 0;
    /// <summary>
    /// 先頭表示位置の割合（0〜1）。ステータス表示とスクロールバーが使う。
    ///
    /// 行モードでは先頭位置は <c>TopLine</c> が持ち、<c>TopByteOffset</c> は据え置かれる。
    /// バイト位置だけを見ると行モードで常に 0 になるので、<see cref="CurrentOffset"/>
    /// （モードに応じて先頭位置を返す）を基準にする。
    /// </summary>
    public double Percent => _session is { Document.Length: > 0 } s ? (double)CurrentOffset / s.Document.Length : 0;
    public long? TotalLines => _session?.Document.TotalLines;

    /// <summary>先頭表示位置・モード・セッションが変わったら発火（ステータス/スクロールバー更新用）。</summary>
    public event EventHandler? StateChanged;

    // フォントと大きさは設定から（v1.8.2 extFS E-4。Ctrl＋ホイール・Ctrl＋＋／－で拡大・縮小）
    private static Typeface _typeface => UwView.Services.ViewFont.Typeface;
    private static double FontSize => UwView.Services.ViewFont.Size;
    private const double Padding = 4;
    private double _lineHeight;
    private double _baseline;      // 行の基準線（RowMetrics。_lineHeight と一緒に測る）
    private double _digitWidth;

    private ScrollBar? _scroll;
    private bool _updatingScroll;

    /// <summary>
    /// 行番号欄に出す文字を差し替える（複数ファイルを1つにまとめた本文のとき「ファイル番号:行番号」など）。
    /// null なら行番号だけ（従来どおり）。引数は1始まりの通し行番号。
    /// </summary>
    public Func<long, string>? LineLabel { get; set; }

    // ── 横スクロール（機能修正指示書_横スクロール §3）───────────────
    private ScrollBar? _hScroll;
    private double _hOffset;                 // 本文の横スクロール量（px・0以上）
    private double _maxLineWidth;            // 可視行から実測した最大行幅（全行走査はしない）

    /// <summary>本文の横スクロール量（px）。行番号ガターは固定で本文だけ動く。</summary>
    protected double HOffset => _hOffset;

    /// <summary>地の色（null ならテーマの本文の地）。</summary>
    public IBrush? Background { get; set; }

    public TextView()
    {
        Focusable = true;
        ClipToBounds = true;
        SizeChanged += (_, _) => { InvalidateVisual(); NotifyChanged(); };
    }

    // テーマ・フォントが変わったら描き直す（v1.8.2 extFS E-4）
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UwView.Services.ThemeColors.Changed += OnThemeChanged;
        UwView.Services.ViewFont.Changed += OnFontChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        UwView.Services.ThemeColors.Changed -= OnThemeChanged;
        UwView.Services.ViewFont.Changed -= OnFontChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeChanged() => InvalidateVisual();

    private void OnFontChanged()
    {
        _lineHeight = 0;       // 測り直す（行の高さ・数字の幅）
        _maxLineWidth = 0;
        InvalidateVisual();
        NotifyChanged();
        UpdateHScroll();
    }

    public void AttachScrollBar(ScrollBar scrollBar)
    {
        _scroll = scrollBar;
        _scroll.Scroll += OnScroll;
        NotifyChanged();
    }

    /// <summary>横スクロールバーを接続する（縦の AttachScrollBar と対称）。</summary>
    public void AttachHScrollBar(ScrollBar scrollBar)
    {
        _hScroll = scrollBar;
        _hScroll.Scroll += (_, _) =>
        {
            if (_updatingScroll || _hScroll is null) return;
            SetHOffset(_hScroll.Value);
        };
        UpdateHScroll();
    }

    /// <summary>横オフセットを設定（0〜最大幅でクランプ）。変わったら再描画。</summary>
    private void SetHOffset(double value)
    {
        double max = Math.Max(0, _maxLineWidth - BodyWidth);
        double v = Math.Clamp(value, 0, max);
        if (Math.Abs(v - _hOffset) < 0.5) return;
        _hOffset = v;
        InvalidateVisual();
        UpdateHScroll();
    }

    /// <summary>本文の表示幅（ガターを除く）。</summary>
    private double BodyWidth => Math.Max(0, Bounds.Width - _lastGutter - Padding);

    /// <summary>横スクロールバーの範囲を可視行の実測から更新する（全行走査はしない）。</summary>
    private void UpdateHScroll()
    {
        if (_hScroll is null) return;
        double body = BodyWidth;
        double max = Math.Max(0, _maxLineWidth - body);
        if (_hOffset > max) _hOffset = max;
        _updatingScroll = true;
        _hScroll.Minimum = 0;
        _hScroll.Maximum = max;
        _hScroll.ViewportSize = body;
        _hScroll.Value = _hOffset;
        _hScroll.IsEnabled = max > 0;
        _updatingScroll = false;
    }

    /// <summary>横スクロール状態をリセット（ファイル切替・検索など表示内容が大きく変わるとき）。</summary>
    public void ResetHScroll()
    {
        _hOffset = 0;
        _maxLineWidth = 0;
        UpdateHScroll();
        InvalidateVisual();
    }

    /// <summary>指定行の文字範囲が横方向で画面外なら、見える位置まで横スクロールする（§3-4）。</summary>
    public void EnsureColumnVisible(string text, int start, int length)
    {
        if (text.Length == 0 || start < 0 || start > text.Length) return;
        double body = BodyWidth;
        if (body <= 0) return;
        double left = start == 0 ? 0 : MakeText(text[..Math.Min(start, text.Length)]).WidthIncludingTrailingWhitespace;
        int end = Math.Min(text.Length, start + Math.Max(1, length));
        double right = MakeText(text[..end]).WidthIncludingTrailingWhitespace;
        _maxLineWidth = Math.Max(_maxLineWidth, right);
        if (left < _hOffset) SetHOffset(Math.Max(0, left - body * 0.25));
        else if (right > _hOffset + body) SetHOffset(right - body * 0.75);
    }

    /// <summary>索引完了などで外部からセッション状態が変わったときの再描画。</summary>
    public void Refresh()
    {
        InvalidateVisual();
        NotifyChanged();
    }

    private int VisibleRows => Math.Max(1, (int)Math.Floor((Bounds.Height - Padding * 2) / LineHeight));

    private double LineHeight
    {
        get
        {
            if (_lineHeight <= 0)
            {
                var ft = MakeText("Ag12");
                _digitWidth = ft.WidthIncludingTrailingWhitespace / 4.0;
                // 高さと基準線は日本語も入れた見本で測る（日本語を持たない字体でも、全部の行を同じ高さ・同じ基準線にする。RowMetrics）
                var row = MakeText(RowMetrics.Sample);
                _lineHeight = Math.Ceiling(Math.Max(ft.Height, row.Height));
                _baseline = row.Baseline;
            }
            return _lineHeight;
        }
    }

    private LineDocument? Doc => _session?.Document;

    // ── ジャンプ ──────────────────────────────────────────────

    public void JumpToLine(long line)
    {
        if (_session?.Index is null) return;
        long total = _session.Index.TotalLines;
        _session.TopLine = Math.Clamp(line, 0, Math.Max(0, total - 1));
        Refresh();
    }

    /// <summary>行番号ジャンプ（画面中央寄せ＋その行を強調）。行モードのみ。</summary>
    public void JumpToLineCentered(long line)
    {
        if (_session?.Index is null) { JumpToLine(line); return; }
        long total = _session.Index.TotalLines;
        line = Math.Clamp(line, 0, Math.Max(0, total - 1));
        JumpToOffsetCentered(_session.Document.LineStartOffset(line));
    }

    /// <summary>直近に強調ジャンプした行の行頭オフセット（次へ/前への基準に使う）。</summary>
    public long? EmphasizedOffset => _emphasizedOffset;

    /// <summary>
    /// 強調行が現在画面内にあればその行頭オフセット、無ければ null。
    /// 検索の「次へ/前へ」の基準に使う: 直近ジャンプ先（検索ヒット or 行番号ジャンプ）が
    /// 見えているならそこを起点にし、スクロールで画面外へ出ていたら現在表示位置を起点にする。
    /// </summary>
    public long? EmphasizedOffsetIfVisible
        => _emphasizedOffset is { } off && IsOffsetVisible(off) ? off : null;

    /// <summary>指定オフセットの行が現在画面内に描画されているか。</summary>
    public bool IsOffsetVisible(long byteOffset)
    {
        if (_session is null || FilterOn) return false;
        var doc = _session.Document;
        long aligned = doc.AlignToLineStart(byteOffset);
        int rows = VisibleRows;

        if (_session.Mode == ViewMode.Line && _session.Index is not null)
        {
            long line = doc.OffsetToLineIndex(aligned);
            return line >= _session.TopLine && line < _session.TopLine + rows;
        }

        // ページモード: 画面先頭から可視行ぶん行頭を辿って一致を探す
        long pos = _session.TopByteOffset;
        for (int i = 0; i < rows && pos < doc.Length; i++)
        {
            if (pos == aligned) return true;
            if (pos > aligned) return false;
            pos = doc.NextLineStart(pos);
        }
        return false;
    }

    /// <summary>強調表示を解除する（新しい検索の開始時など）。</summary>
    public void ClearEmphasis()
    {
        if (_emphasizedOffset is null) return;
        _emphasizedOffset = null;
        InvalidateVisual();
    }

    /// <summary>バイトオフセット基準のジャンプ。行モードなら最寄り行へ変換（検索ヒット・ミニマップ用）。</summary>
    public void JumpToOffset(long byteOffset)
    {
        if (_session is null) return;
        if (FilterOn)
        {
            _session.FilterTopHitIndex = _session.HitIndexOfOffset(byteOffset);
            Refresh();
            return;
        }
        long aligned = _session.Document.AlignToLineStart(byteOffset);
        if (_session.Mode == ViewMode.Line && _session.Index is not null)
            _session.TopLine = _session.Document.OffsetToLineIndex(aligned);
        else
            _session.TopByteOffset = aligned;
        Refresh();
    }

    /// <summary>
    /// バイトオフセット基準のジャンプ（画面中央寄せ＋行強調）。フィルタ結果ポップアップからの
    /// ジャンプ用: 該当行が画面の中程に来るようにスクロールし、その行を強調表示する
    /// （行全体=水色、マッチ部=検索ハイライトの黄。次のジャンプ or セッション切替まで維持）。
    /// </summary>
    public void JumpToOffsetCentered(long byteOffset)
    {
        if (_session is null) return;
        long aligned = _session.Document.AlignToLineStart(byteOffset);
        int back = VisibleRows / 2;

        if (_session.Mode == ViewMode.Line && _session.Index is not null)
        {
            long line = _session.Document.OffsetToLineIndex(aligned);
            _session.TopLine = Math.Max(0, line - back);
        }
        else
        {
            // ページモード: 対象行から半画面ぶん行頭を遡る
            long top = aligned;
            for (int i = 0; i < back && top > 0; i++)
                top = _session.Document.PreviousLineStart(top);
            _session.TopByteOffset = top;
        }

        _emphasizedOffset = aligned;
        Refresh();
    }

    /// <summary>末尾へ（Tail 追従用）。</summary>
    public void GoToEnd() => ScrollToEnd();

    // ── キーの割り当てから呼ぶ操作（v1.8.2 extFS E-3。j・k・h・l・^・$・g）──

    /// <summary>行単位で上下へ動かす（j・k。数字を前に打てば N 行）。</summary>
    public void ScrollLines(int delta) => ScrollByLines(delta);

    /// <summary>横へ文字単位で動かす（h・l）。</summary>
    public void ScrollColumns(int delta) => SetHOffset(_hOffset + delta * CellWidth);

    /// <summary>行の左端へ（^）。</summary>
    public void ScrollToLineStart() => SetHOffset(0);

    /// <summary>見えている行のうち一番長い行の右端へ（$）。</summary>
    public void ScrollToLineEnd() => SetHOffset(double.MaxValue);

    /// <summary>先頭へ（g）。</summary>
    public void GoToStart() => ScrollToHome();

    /// <summary>ダブルクリックで選んだ語（* と # で探す）。選んでいなければ null。</summary>
    public string? SelectedWord
    {
        get
        {
            if (_wordSel is not { } w || Doc is not { } doc) return null;
            try
            {
                string line = doc.GetLine(w.Line);
                return w.End <= line.Length && w.Start < w.End ? line[w.Start..w.End] : null;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { return null; }
        }
    }

    public void JumpToPercent(double pct)
    {
        if (_session is null) return;
        JumpToOffset((long)(_session.Document.Length * Math.Clamp(pct, 0, 1)));
    }

    /// <summary>その位置に出している行の行頭オフセット（行の無い所なら null）。</summary>
    public long? LineStartAt(Point p)
    {
        if (_session is null || p.Y < 0 || p.Y > Bounds.Height) return null;
        int row = (int)Math.Max(0, Math.Floor((p.Y - Padding) / LineHeight));
        var doc = _session.Document;
        if (FilterOn)
            return _session.FilterTopHitIndex + row is var hit && hit < _session.SearchHits.Count ? _session.SearchHits[hit] : null;
        if (_session.Mode == ViewMode.Line && _session.Index is { } index)
            return _session.TopLine + row < index.TotalLines ? doc.LineStartOffset(_session.TopLine + row) : null;
        long at = _session.TopByteOffset;
        for (int i = 0; i < row && at < doc.Length; i++) at = doc.NextLineStart(at);
        return at < doc.Length ? at : null;
    }

    /// <summary>現在の先頭表示位置のバイトオフセット（検索・ブックマークの次へ/前への基準）。</summary>
    public long CurrentOffset
    {
        get
        {
            if (_session is null) return 0;
            if (FilterOn)
            {
                int idx = Math.Clamp(_session.FilterTopHitIndex, 0, _session.SearchHits.Count - 1);
                return _session.SearchHits[idx];
            }
            if (_session.Mode == ViewMode.Line && _session.Index is not null)
                return _session.Document.LineStartOffset(_session.TopLine);
            return _session.TopByteOffset;
        }
    }

    // ── 入力 ──────────────────────────────────────────────────

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        Focus();

        var pt = e.GetCurrentPoint(this);
        if (pt.Properties.IsLeftButtonPressed && e.ClickCount == 2 && TextTargetable)
        {
            // ダブルクリック＝語を段階選択（1回目=最短語 / 2回目=トークン / 3回目=解除）
            CycleWordSelection(e.GetPosition(this));
            e.Handled = true;
        }
        else if (pt.Properties.IsLeftButtonPressed && LineSelectable)
        {
            // 語選択はここで消さない（ダブルクリックは cc=1 の押下が先行するため、
            // ここで消すと2回目以降が毎回リセットされ拡張できなくなる）。
            // クリアは実際に行ドラッグが始まった時点（OnPointerMoved）で行う。
            _selPressPoint = e.GetPosition(this);
            _selPressLine = LineFromPoint(_selPressPoint);
            _selPressPending = true;
            _selDragging = false;
            e.Pointer.Capture(this);
        }
        else if (pt.Properties.IsRightButtonPressed)
        {
            // 右クリック: 語（ダブルクリック済み or キャレット位置）があれば色パレット、
            // 無く行選択があれば copy/save メニュー
            var target = _wordSel ?? (TextTargetable ? WordAtPoint(e.GetPosition(this)) : null);
            if (target is { } w) { ShowColorPalette(w); e.Handled = true; }
            else if (HasLineSelection) { ShowSelectionMenu(); e.Handled = true; }
        }
        base.OnPointerPressed(e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_selPressPending || _selDragging)
        {
            var p = e.GetPosition(this);

            if (!_selDragging)
            {
                if (Math.Abs(p.X - _selPressPoint.X) + Math.Abs(p.Y - _selPressPoint.Y) < DragThresholdPx)
                {
                    base.OnPointerMoved(e);
                    return;
                }
                _selDragging = true;
                _selAnchor = _selExtent = _selPressLine;
                if (_wordSel is not null) { _wordSel = null; _wordStage = 0; } // 行ドラッグ開始で語選択を解除
            }

            _selExtent = LineFromPoint(p);

            // ビュー端でオートスクロール（距離で加速）
            int delta = 0;
            if (p.Y < 0) delta = -(1 + (int)Math.Min(50, -p.Y / LineHeight * 3));
            else if (p.Y > Bounds.Height) delta = 1 + (int)Math.Min(50, (p.Y - Bounds.Height) / LineHeight * 3);
            _selAutoDelta = delta;
            if (delta != 0)
            {
                _selAutoScroll ??= CreateSelAutoScrollTimer();
                if (!_selAutoScroll.IsEnabled) _selAutoScroll.Start();
            }
            else
            {
                _selAutoScroll?.Stop();
            }

            InvalidateVisual();
            NotifyChanged();
        }
        base.OnPointerMoved(e);
    }

    private DispatcherTimer CreateSelAutoScrollTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) =>
        {
            if (!_selDragging || _session is null || _selAutoDelta == 0) { timer.Stop(); return; }
            long total = _session.Index?.TotalLines ?? 0;
            _session.TopLine = Math.Clamp(_session.TopLine + _selAutoDelta, 0, Math.Max(0, total - 1));
            _selExtent = _selAutoDelta < 0
                ? _session.TopLine
                : Math.Min(total - 1, _session.TopLine + VisibleRows - 1);
            Refresh();
        };
        return timer;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_selDragging)
        {
            _selDragging = false;   // リリースで確定
            _selPressPending = false;
            _selAutoScroll?.Stop();
            InvalidateVisual();
            NotifyChanged();
        }
        else if (_selPressPending)
        {
            _selPressPending = false;   // 単クリック＝既存選択の解除
            if (_selAnchor is not null)
            {
                ClearLineSelection();
                InvalidateVisual();
                NotifyChanged();
            }
        }
        e.Pointer.Capture(null);
        base.OnPointerReleased(e);
    }

    private void ShowSelectionMenu()
    {
        var l = Localization.Localizer.Instance;
        var flyout = new MenuFlyout();
        var copy = new MenuItem { Header = l["MenuCopy"] };
        copy.Click += (_, _) => _ = CopyOrSaveSelectionAsync(toFile: false);
        var save = new MenuItem { Header = l["MenuSaveAs"] };
        save.Click += (_, _) => _ = CopyOrSaveSelectionAsync(toFile: true);
        flyout.Items.Add(copy);
        flyout.Items.Add(save);
        flyout.ShowAt(this, showAtPointer: true);
    }

    /// <summary>選択行を書き出す（コピー or ファイル保存。上限超のコピーは保存へ振替）。</summary>
    private async Task CopyOrSaveSelectionAsync(bool toFile)
    {
        if (!HasLineSelection || Doc is not { IsIndexed: true } doc) return;
        if (_selCopying) return;

        long top = SelTop, bottom = SelBottom;
        long rows = bottom - top + 1;
        if (!toFile && rows > CopyMaxLines) toFile = true;

        _selCopying = true;
        try
        {
            if (!toFile)
            {
                var sb = new System.Text.StringBuilder();
                for (long i = top; i <= bottom; i++)
                {
                    sb.AppendLine(doc.GetLine(i));
                    if ((i & 1023) == 1023) await Task.Yield();
                }
                var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                if (clipboard is not null)
                    await clipboard.SetTextAsync(sb.ToString());
            }
            else
            {
                var l = Localization.Localizer.Instance;
                var top2 = TopLevel.GetTopLevel(this);
                if (top2 is null) return;
                var file = await top2.StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
                {
                    Title = l["SaveSelectionTitle"],
                    SuggestedFileName = "selection.txt",
                    DefaultExtension = "txt",
                });
                if (file is null) return;
                // 一時ファイルに書いてから入れ替える。書き終わるまで、本体の窓は閉じるのを待つ。書けなければ理由を出す
                var result = await UwView.Services.SafeWrite.ToAsync(file.TryGetLocalPath(), file.OpenWriteAsync, async stream =>
                {
                    await using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false), 1 << 16);
                    for (long i = top; i <= bottom; i++)
                    {
                        await writer.WriteLineAsync(doc.GetLine(i));
                        if ((i & 1023) == 1023)
                        {
                            _selCopyStatus = ((double)(i - top + 1) / rows).ToString("P0", CultureInfo.CurrentCulture);
                            NotifyChanged();
                            await Task.Yield();
                        }
                    }
                });
                if (result.Outcome == UwView.Services.SafeWrite.Outcome.Failed)
                    await UwView.Services.SafeWrite.ShowFailureAsync(this, result.Error);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException) { /* 中断は黙って終了 */ }
        finally
        {
            _selCopying = false;
            _selCopyStatus = null;
            NotifyChanged();
        }
    }

    /// <summary>ダークのとき：同梱の淡い色は暗い色に替え、それ以外の明るい地で文字の色が無い区間は文字を黒にする。</summary>
    private static IReadOnlyList<HlSpan> DarkReadable(IReadOnlyList<HlSpan> spans)
    {
        HlSpan[]? changed = null;
        for (int i = 0; i < spans.Count; i++)
        {
            var sp = spans[i];
            if (sp.Bg == 0) continue;
            // 同梱のプリセットの淡い色は、暗い背景で読める色に替える
            if (HighlightPresets.DarkVariant(sp.Bg) is { } dark)
            {
                changed ??= [.. spans];
                changed[i] = sp with { Bg = dark };
                continue;
            }
            if (sp.Fg != 0 || UwView.Services.ThemeColors.Luminance(ColorFromArgb(sp.Bg)) < 0.45) continue;
            changed ??= [.. spans];
            changed[i] = sp with { Fg = 0xFF000000 };
        }
        return changed ?? spans;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        // Ctrl（Mac は ⌘）＋ホイール：文字の拡大・縮小（v1.8.2 extFS E-4）
        if (e.KeyModifiers.HasFlag(OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control) && e.Delta.Y != 0)
        {
            UwView.Services.ViewFont.Zoom(e.Delta.Y > 0 ? 1 : -1);
            e.Handled = true;
            return;
        }
        // 横: トラックパッドの横スワイプ（Delta.X）。Shift+縦ホイールも横に回す。
        if (e.Delta.X != 0)
        {
            SetHOffset(_hOffset - e.Delta.X * CellWidth * 3);
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && e.Delta.Y != 0)
        {
            SetHOffset(_hOffset - e.Delta.Y * CellWidth * 3);
            e.Handled = true;
            return;
        }

        int lines = (int)Math.Round(e.Delta.Y) * 3;
        if (lines == 0) lines = e.Delta.Y > 0 ? 3 : -3;
        ScrollByLines(-lines);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        int rows = VisibleRows;
        switch (e.Key)
        {
            case Key.Down: ScrollByLines(1); e.Handled = true; break;
            case Key.Up: ScrollByLines(-1); e.Handled = true; break;
            case Key.PageDown: ScrollByLines(rows - 1); e.Handled = true; break;
            case Key.PageUp: ScrollByLines(-(rows - 1)); e.Handled = true; break;
            // 横スクロール（§3-3）: ←→ で1文字ぶん、Home は行頭（横オフセット0）へ。
            // ファイル先頭/末尾は Cmd/Ctrl+Home / Cmd/Ctrl+End。
            case Key.Left: SetHOffset(_hOffset - CellWidth); e.Handled = true; break;
            case Key.Right: SetHOffset(_hOffset + CellWidth); e.Handled = true; break;
            case Key.Home when e.KeyModifiers.HasFlag(KeyModifiers.Control)
                            || e.KeyModifiers.HasFlag(KeyModifiers.Meta):
                ScrollToHome(); e.Handled = true; break;
            case Key.Home: SetHOffset(0); e.Handled = true; break;
            case Key.End: ScrollToEnd(); e.Handled = true; break;
            case Key.Escape when HasLineSelection:
                ClearLineSelection();
                Refresh();
                e.Handled = true;
                break;
            case Key.C when HasLineSelection
                         && (e.KeyModifiers.HasFlag(KeyModifiers.Control)
                          || e.KeyModifiers.HasFlag(KeyModifiers.Meta)):
                _ = CopyOrSaveSelectionAsync(toFile: false);
                e.Handled = true;
                break;
        }
        if (!e.Handled) base.OnKeyDown(e);
    }

    private void ScrollByLines(int delta)
    {
        if (_session is null || Doc is null || delta == 0) return;
        var doc = Doc;

        if (FilterOn)
        {
            _session.FilterTopHitIndex = (int)Math.Clamp(
                (long)_session.FilterTopHitIndex + delta, 0, _session.SearchHits.Count - 1);
            Refresh();
            return;
        }

        if (_session.Mode == ViewMode.Line)
        {
            long total = _session.Index?.TotalLines ?? 0;
            _session.TopLine = Math.Clamp(_session.TopLine + delta, 0, Math.Max(0, total - 1));
        }
        else
        {
            long off = _session.TopByteOffset;
            if (delta > 0)
                for (int i = 0; i < delta && off < doc.Length; i++)
                {
                    long next = doc.NextLineStart(off);
                    if (next >= doc.Length) break;
                    off = next;
                }
            else
                for (int i = 0; i < -delta && off > doc.BomLength; i++)
                    off = doc.PreviousLineStart(off);
            _session.TopByteOffset = off;
        }
        Refresh();
    }

    private void ScrollToHome()
    {
        if (_session is null || Doc is null) return;
        if (FilterOn) { _session.FilterTopHitIndex = 0; Refresh(); return; }
        if (_session.Mode == ViewMode.Line) _session.TopLine = 0;
        else _session.TopByteOffset = Doc.BomLength;
        Refresh();
    }

    private void ScrollToEnd()
    {
        if (_session is null || Doc is null) return;
        int rows = VisibleRows;
        if (FilterOn)
        {
            _session.FilterTopHitIndex = Math.Max(0, _session.SearchHits.Count - rows);
            Refresh();
            return;
        }
        if (_session.Mode == ViewMode.Line)
        {
            long total = _session.Index?.TotalLines ?? 0;
            _session.TopLine = Math.Max(0, total - rows);
        }
        else
        {
            long off = Doc.AlignToLineStart(Doc.Length);
            for (int i = 0; i < rows; i++) off = Doc.PreviousLineStart(off);
            _session.TopByteOffset = off;
        }
        Refresh();
    }

    // ── スクロールバー連携 ────────────────────────────────────

    private void OnScroll(object? sender, ScrollEventArgs e)
    {
        if (_updatingScroll || _session is null || Doc is null || _scroll is null) return;

        if (FilterOn)
            _session.FilterTopHitIndex = (int)Math.Clamp((long)_scroll.Value, 0, _session.SearchHits.Count - 1);
        else if (_session.Mode == ViewMode.Line)
            _session.TopLine = Math.Clamp((long)_scroll.Value, 0, Math.Max(0, (_session.Index?.TotalLines ?? 1) - 1));
        else
            _session.TopByteOffset = Doc.AlignToLineStart((long)_scroll.Value);

        InvalidateVisual();
        NotifyChanged();
    }

    private void NotifyChanged()
    {
        UpdateScrollBar();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateScrollBar()
    {
        if (_scroll is null) return;
        _updatingScroll = true;
        try
        {
            int rows = VisibleRows;
            if (_session is null || Doc is null)
            {
                _scroll.Minimum = 0; _scroll.Maximum = 0; _scroll.Value = 0; _scroll.ViewportSize = 1;
                return;
            }
            // Avalonia の ScrollBar では Maximum が Value の上限そのもの。
            // 総量をそのまま入れると末尾までドラッグしたときに先頭位置が範囲外になり
            // 1 行も描画されない（空白画面になる）ため、1 画面ぶん引いた値を上限にする。
            if (FilterOn)
            {
                _scroll.Minimum = 0;
                _scroll.Maximum = Math.Max(0, _session.SearchHits.Count - rows);
                _scroll.ViewportSize = rows;
                _scroll.LargeChange = Math.Max(1, rows - 1);
                _scroll.SmallChange = 1;
                _scroll.Value = Math.Clamp(_session.FilterTopHitIndex, 0, _scroll.Maximum);
            }
            else if (_session.Mode == ViewMode.Line)
            {
                long total = _session.Index?.TotalLines ?? 0;
                _scroll.Minimum = 0;
                _scroll.Maximum = Math.Max(0, total - rows);
                _scroll.ViewportSize = rows;
                _scroll.LargeChange = Math.Max(1, rows - 1);
                _scroll.SmallChange = 1;
                _scroll.Value = Math.Clamp(_session.TopLine, 0, _scroll.Maximum);
            }
            else
            {
                double bytesPerScreen = 80.0 * rows; // 1 行 ≒ 80 バイトと仮定した概算
                _scroll.Minimum = 0;
                _scroll.Maximum = Math.Max(0, Doc.Length - (long)bytesPerScreen);
                _scroll.ViewportSize = Math.Clamp(bytesPerScreen, 1, Math.Max(1, Doc.Length));
                _scroll.LargeChange = bytesPerScreen;
                _scroll.SmallChange = Math.Max(1, bytesPerScreen / rows);
                _scroll.Value = Math.Clamp(_session.TopByteOffset, 0, _scroll.Maximum);
            }
        }
        finally { _updatingScroll = false; }
    }

    // ── 描画 ──────────────────────────────────────────────────

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Background ?? UwView.Services.ThemeColors.ViewBackground, new Rect(Bounds.Size));

        var doc = Doc;
        if (_session is null || doc is null) return;

        double lh = LineHeight;
        int rows = VisibleRows + 1;

        // 可視行を収集: (行頭オフセット, テキスト, 表示行番号[1始まり・不明は-1])
        var visible = new List<(long Offset, string Text, long LineNo)>(rows);
        bool lineMode = _session.Mode == ViewMode.Line && doc.Index is not null;
        bool showNumbers;

        if (FilterOn)
        {
            var hits = _session.SearchHits;
            int top = Math.Clamp(_session.FilterTopHitIndex, 0, hits.Count - 1);
            _session.FilterTopHitIndex = top;
            bool indexed = doc.Index is not null;
            for (int r = 0; r < rows && top + r < hits.Count; r++)
            {
                long off = hits[top + r];
                long no = indexed ? doc.OffsetToLineIndex(off) + 1 : -1;
                visible.Add((off, doc.GetLineAtOffset(off), no));
            }
            showNumbers = ShowLineNumbers && indexed;
        }
        else if (lineMode)
        {
            long total = doc.Index!.TotalLines;
            for (int r = 0; r < rows; r++)
            {
                long idx = _session.TopLine + r;
                if (idx >= total) break;
                // 行の頭は、索引の目印から毎回数え直さず、前の行から順にたどる（長い行が並ぶと遅い）。
                // 目印のある行は目印から取る（途中のデータが未到着でも、その先の行の位置は変わらない）
                long start = r == 0 || idx % doc.BlockLines == 0
                    ? doc.LineStartOffset(idx) : doc.NextLineStart(visible[^1].Offset);
                visible.Add((start, doc.GetLine(idx), idx + 1));
            }
            showNumbers = ShowLineNumbers;
        }
        else
        {
            foreach (var (off, text) in doc.GetPageWithOffsets(_session.TopByteOffset, rows))
                visible.Add((off, text, -1));
            showNumbers = false;
        }

        // 行番号ガター
        double gutter = 0;
        var numberBrush = UwView.Services.ThemeColors.LineNumber;
        var textBrush = UwView.Services.ThemeColors.ViewText;
        if (showNumbers && visible.Count > 0)
        {
            long maxNo = 0;
            foreach (var v in visible) maxNo = Math.Max(maxNo, v.LineNo);
            int digits = Math.Max(6, maxNo.ToString(CultureInfo.InvariantCulture).Length);
            // 「ファイル番号:行番号」を出すときは、その幅で桁を数える（いちばん長い行で測る）
            if (LineLabel is not null)
            {
                int widestLabel = digits;
                foreach (var v in visible)
                    if (v.LineNo > 0) widestLabel = Math.Max(widestLabel, LineLabel(v.LineNo).Length);
                digits = widestLabel;
            }
            gutter = digits * _digitWidth + Padding * 2;
            ctx.FillRectangle(UwView.Services.ThemeColors.Gutter, new Rect(0, 0, gutter, Bounds.Height));
        }
        _lastGutter = gutter; // ピクセル→セル座標変換（矩形選択）用に保存

        // 検索ハイライト（§11-②）: 可視行だけ再マッチして背景色を塗る
        var hlRegex = _session.SearchHighlightRegex;
        var hlBrush = UwView.Services.ThemeColors.Match;            // 黄
        var bookmarkBrush = UwView.Services.ThemeColors.Bookmark;   // 青（§11-④）
        var emphasisBrush = UwView.Services.ThemeColors.Emphasis;   // 水色（ジャンプ先の行）
        var selBrush = UwView.Services.ThemeColors.Selection;       // 行選択（やや濃い水色）
        bool hasBookmarks = _session.Bookmarks.Count > 0;
        bool hasSel = HasLineSelection && lineMode && !FilterOn;
        long selTop = SelTop, selBottom = SelBottom;
        var wordBrush = UwView.Services.ThemeColors.Selection;      // 語選択（行選択と同色）
        bool dark = UwView.Services.ThemeColors.IsDark;

        // 横スクロール: 本文だけ _hOffset ぶん左へずらす（ガターは固定）。
        double x = gutter + Padding - _hOffset;
        double y = Padding;

        // ガター（行番号・ブックマーク）は先に描く。本文はこの後クリップして描画し、
        // 横スクロールしてもガターに潜り込まないようにする。
        {
            double gy = Padding;
            foreach (var (offset, _, lineNo) in visible)
            {
                if (hasBookmarks && _session.HasBookmark(offset))
                    ctx.FillRectangle(bookmarkBrush, new Rect(0, gy, 4, lh));
                if (showNumbers && lineNo > 0)
                {
                    var num = MakeText(LineLabel?.Invoke(lineNo) ?? lineNo.ToString(CultureInfo.InvariantCulture),
                                       numberBrush);
                    ctx.DrawText(num, new Point(gutter - Padding - num.Width, gy + RowMetrics.Shift(_baseline, num)));
                }
                gy += lh;
            }
        }

        double widest = 0;
        using var bodyClip = ctx.PushClip(
            new Rect(gutter, 0, Math.Max(0, Bounds.Width - gutter), Bounds.Height));

        foreach (var (offset, text, lineNo) in visible)
        {
            // 横スクロールバーの範囲用に可視行の幅を実測（全行走査はしない・§3-2）
            if (text.Length > 0)
                widest = Math.Max(widest, MakeText(text).WidthIncludingTrailingWhitespace);

            // 行選択の反転表示（行番号 lineNo は 1 始まり）
            if (hasSel && lineNo > 0 && lineNo - 1 >= selTop && lineNo - 1 <= selBottom)
                ctx.FillRectangle(selBrush, new Rect(gutter, y, Math.Max(0, Bounds.Width - gutter), lh));

            // 語選択の反転表示（クイック着色対象）
            if (_wordSel is { } ws && lineMode && lineNo - 1 == ws.Line && text.Length >= ws.End)
            {
                // 位置・幅は実際の描画幅で求める（検索ハイライトと同じ方式。
                // 固定幅で計算するとプロポーショナルフォントで塗る位置がずれる）
                double wx = x + (ws.Start == 0 ? 0 : MakeText(text[..ws.Start]).WidthIncludingTrailingWhitespace);
                double ww = MakeText(text[ws.Start..ws.End]).WidthIncludingTrailingWhitespace;
                ctx.FillRectangle(wordBrush, new Rect(wx, y, Math.Max(2, ww), lh));
            }

            // ジャンプ先の強調行: 行全体を水色に（マッチ部の黄はこの上に塗られる）
            if (_emphasizedOffset == offset)
                ctx.FillRectangle(emphasisBrush, new Rect(gutter, y, Math.Max(0, Bounds.Width - gutter), lh));

            // 色分けハイライタ（§5）: 可視行を再評価。背景は検索の黄より先（下）に塗る。
            IReadOnlyList<HlSpan> hlSpans = Highlighter is { IsEmpty: false } compiled && text.Length > 0
                ? compiled.Highlight(text)
                : System.Array.Empty<HlSpan>();
            // ダークで明るい地の着色は、文字を黒にして読めるようにする（利用者の色そのものは変えない。v1.8.2 extFS E-4）
            if (dark && hlSpans.Count > 0) hlSpans = DarkReadable(hlSpans);
            bool hlHasFg = false;
            foreach (var sp in hlSpans)
            {
                if (sp.Fg != 0) hlHasFg = true;
                if (sp.Bg == 0) continue;
                double sx = sp.Start == 0 ? 0 : MakeText(text[..sp.Start]).WidthIncludingTrailingWhitespace;
                double sw = MakeText(text.Substring(sp.Start, sp.Length)).WidthIncludingTrailingWhitespace;
                ctx.FillRectangle(new SolidColorBrush(ColorFromArgb(sp.Bg)), new Rect(x + sx, y, sw, lh));
            }

            // 検索ハイライトの黄（§5: 検索マッチが最優先。色分け背景の上に塗る）
            if (hlRegex is not null && text.Length > 0)
            {
                foreach (System.Text.RegularExpressions.Match m in hlRegex.Matches(text))
                {
                    if (m.Length == 0) continue;
                    double xStart = m.Index == 0 ? 0 : MakeText(text[..m.Index]).WidthIncludingTrailingWhitespace;
                    double w = MakeText(text.Substring(m.Index, m.Length)).WidthIncludingTrailingWhitespace;
                    ctx.FillRectangle(hlBrush, new Rect(x + xStart, y, w, lh));
                }
            }

            // 本文: 色分けの前景色があれば色付きラン描画（検索マッチ部は既定色に戻し必ず視認可）
            if (hlHasFg)
                DrawColoredText(ctx, text, hlSpans, hlRegex, x, y, textBrush);
            else
            {
                var body = MakeText(text, textBrush);
                ctx.DrawText(body, new Point(x, y + RowMetrics.Shift(_baseline, body)));
            }
            y += lh;
        }

        // 可視行の実測幅で横スクロール範囲を更新。ちらつき防止のため単調増加させ、
        // 表示内容が大きく変わるとき（ファイル切替・検索）は ResetHScroll でリセットする。
        if (widest > _maxLineWidth)
        {
            _maxLineWidth = widest;
            Dispatcher.UIThread.Post(UpdateHScroll, DispatcherPriority.Background);
        }
        else if (_hOffset > 0 && widest <= _hOffset)
        {
            // 長い行を右へスクロールしたまま短い行（例: ファイル末尾）へ移動すると、
            // 本文だけ画面外へ出て「行番号は見えるのに文字が出ない」状態になる。
            // _maxLineWidth は単調増加なので UpdateHScroll では引き戻せない。
            // 可視行がまったく見えないときだけ、見える位置まで戻す。
            double back = Math.Max(0, widest - BodyWidth * 0.5);
            _hOffset = back;
            Dispatcher.UIThread.Post(() => { UpdateHScroll(); InvalidateVisual(); },
                                     DispatcherPriority.Background);
        }
    }

    private static Color ColorFromArgb(uint c)
        => Color.FromArgb((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c);

    /// <summary>前景色付きの本文描画。検索マッチ範囲は既定色へ戻す（検索最優先・§5）。</summary>
    private void DrawColoredText(DrawingContext ctx, string text, IReadOnlyList<HlSpan> spans,
        System.Text.RegularExpressions.Regex? searchRegex, double x, double y, IBrush defaultBrush)
    {
        int n = text.Length;
        var fg = new uint[n];
        foreach (var sp in spans)
            if (sp.Fg != 0)
                for (int i = sp.Start, e = Math.Min(n, sp.Start + sp.Length); i < e; i++) fg[i] = sp.Fg;

        if (searchRegex is not null)
        {
            foreach (System.Text.RegularExpressions.Match m in searchRegex.Matches(text))
            {
                if (m.Length == 0) continue;
                for (int i = m.Index, e = Math.Min(n, m.Index + m.Length); i < e; i++) fg[i] = 0;
            }
        }

        double cx = x;
        int p = 0;
        while (p < n)
        {
            uint c = fg[p];
            int q = p + 1;
            while (q < n && fg[q] == c) q++;
            var seg = MakeText(text[p..q], c == 0 ? defaultBrush : new SolidColorBrush(ColorFromArgb(c)));
            ctx.DrawText(seg, new Point(cx, y + RowMetrics.Shift(_baseline, seg)));
            cx += seg.WidthIncludingTrailingWhitespace;
            p = q;
        }
    }

    protected override Size MeasureOverride(Size availableSize) => availableSize;

    private FormattedText MakeText(string s, IBrush? brush = null) => new(
        s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        _typeface, FontSize, brush ?? UwView.Services.ThemeColors.ViewText);
}
