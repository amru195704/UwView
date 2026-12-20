using System;
using System.Linq;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using UwView.Controls;
using UwView.Localization;
using UwView.ViewModels;

namespace UwView.Views;

/// <summary>
/// フィルタ結果ポップアップの中身（UserControl）。
/// デスクトップは FilterResultsWindow がこれをホスト、ブラウザ(WASM)は OverlayLayer がホストする。
/// Window 固有機能（Close/Title）はイベントでホストへ委譲する。
/// </summary>
public partial class FilterResultsView : UserControl
{
    private readonly FilterResultsViewModel _vm;
    private bool _disposed;

    /// <summary>閉じる要求（ホストが Window.Close / オーバーレイ除去を行う）。</summary>
    public event Action? CloseRequested;

    /// <summary>
    /// 一覧の「閉じる」を出すか（既定は出す）。窓の右下に自分の「閉じる」を持つ入れ物（別の結果の窓）は消す——
    /// 集計・並べ替えの結果を一覧に重ねると、一覧の中の「閉じる」は隠れてしまうため。
    /// </summary>
    public bool ShowCloseButton
    {
        get => CloseButton.IsVisible;
        set { CloseButton.IsVisible = value; UpdateBottomBar(); }
    }

    /// <summary>下のバーは、閉じるか番号のファイルを出すときだけ。</summary>
    private void UpdateBottomBar() => BottomBar.IsVisible = CloseButton.IsVisible || _vm.IsResultSet;
    /// <summary>タイトル変化（デスクトップの Window.Title 用）。</summary>
    public event Action<string>? TitleChanged;

    public string CurrentTitle { get; private set; } = "";

    public FilterResultsView(FilterResultsViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();

        SaveButton.Click += OnSaveClick;
        // 抽出保存（F4-3）: 開いた時点で前回の指定を入れ直す。
        // 専用のボタンは置かない——「保存」と押した後の動きが同じで、
        // チェックを触っていないかぎり見分けがつかないため（9.8修正）。
        // 復元はこのオプションを出しているときだけ。出していなければ触らない
        if (_vm.AllowExtractOptions) UwView.Services.ExtractSaveOptions.ApplyTo(_vm);
        CancelSaveButton.Click += (_, _) => _vm.CancelSave();
        CloseButton.Click += (_, _) => CloseRequested?.Invoke();
        RowList.TextTransform = _vm.TextTransform;
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(_vm.TextTransform)) return;
            RowList.TextTransform = _vm.TextTransform;
            RowList.InvalidateVisual();
        };
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(_vm.IsResultSet)) UpdateBottomBar(); };
        ChangeLimitButton.Click += (_, _) => ViewModels.FilterResultsViewModel.OpenSearchLimitSettings?.Invoke();

        RowList.AttachScrollBar(RowScroll);
        RowList.AttachHScrollBar(RowHScroll);
        RowList.ScrollChanged += (_, _) =>
        {
            int rows = RowList.VisibleRows;
            bool shrank = rows < _visibleRows;
            _visibleRows = rows;
            // 末尾を追っている間に横スクロールバーが出て 1 行減っても、最後の行を隠さない
            if (_following && _atEnd && shrank) { RowList.TopRow = int.MaxValue; return; }
            _atEnd = RowList.TopRow + rows >= RowList.Count;
        };
        RowList.Rows = _vm.Rows;
        RowList.RowActivated += row => _vm.Jump(row);
        RowList.CursorChanged += row => _vm.OnCursor(row);
        FileListButton.Click += (_, _) => _vm.OpenFileList?.Invoke();
        RowList.CopyRequested += () => _ = CopySelectedAsync();
        // 一覧の Delete：選んだ行（無ければカーソルの行）のブックマークを外す。本文の印も外れる（v1.8.2 extFS E-2）
        RowList.DeleteRequested += () =>
        {
            var rows = RowList.HasSelection ? RowList.SelectedRowsInOrder() : RowList.CursorRow is { } r ? [r] : [];
            _vm.RemoveBookmarks(rows);
        };
        RowList.SelectionMenuRequested += ShowSelectionMenu;

        _vm.PropertyChanged += OnVmPropertyChanged;

        // 件数表示（「1/60 件」など）はコードで組み立てて焼き付くので、
        // 言語を切り替えたら作り直す。XAML の {loc:Localize} は自動で追従する
        void OnLanguage(object? _, System.ComponentModel.PropertyChangedEventArgs __) => _vm.RefreshTexts();
        Localizer.Instance.PropertyChanged += OnLanguage;
        _detach += () => Localizer.Instance.PropertyChanged -= OnLanguage;

        UpdateTitle();
    }

    /// <summary>
    /// 表示された時点で行リストへフォーカスを移し（矢印/Enter/Cmd+C を即使えるように）、
    /// 前回閉じたときの表示位置へ戻す。
    /// </summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // レイアウト確定後に実行する:
        // - TopRow はここより前だと VisibleRows が未定でクランプされてしまう
        // - Focus をアタッチ直前に呼ぶと WASM では効かず、最初のクリックが
        //   フォーカス移動に消費されて選択に反映されない
        Dispatcher.UIThread.Post(() =>
        {
            RowList.TopRow = _vm.SavedTopRow;
            RowList.Focus();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// 右クリックメニューへ項目を足すためのフック（拡張用）。
    /// 引数は選択先頭行のジャンプ先オフセット。null を返せば何も足さない。
    /// </summary>
    public Func<long, IReadOnlyList<MenuItem>?>? ExtraMenuItems { get; set; }

    /// <summary>選択行の右クリック → コピー / ファイルに保存（＋拡張の項目）。</summary>
    private void ShowSelectionMenu(PointerPressedEventArgs e)
    {
        var menu = new MenuFlyout();
        var copyItem = new MenuItem { Header = Localizer.Instance["MenuCopy"] };
        copyItem.Click += (_, _) => _ = CopySelectedAsync();
        var saveItem = new MenuItem { Header = Localizer.Instance["MenuSaveAs"] };
        saveItem.Click += (_, _) => _ = SaveSelectedAsync();
        menu.Items.Add(copyItem);
        menu.Items.Add(saveItem);

        if (ExtraMenuItems is not null
            && RowList.SelectedRowsInOrder().FirstOrDefault(r => r.IsHit) is { } hit
            && ExtraMenuItems(hit.ResolveJumpOffset()) is { Count: > 0 } extra)
        {
            menu.Items.Add(new Separator());
            foreach (var item in extra) menu.Items.Add(item);
        }
        menu.ShowAt(RowList, showAtPointer: true);
    }

    // XAMLプレビュー用（実行時は上のコンストラクタのみ使用）
    public FilterResultsView() : this(new FilterResultsViewModel(_ => { }, maxContext: 0)) { }

    /// <summary>
    /// ホストが閉じるときに呼ぶ（購読解除＋表示位置の保存）。多重呼び出し安全。
    /// VM は破棄しない: 閉じて開き直したときに ±N・表示位置を引き継ぐため、
    /// 所有者（MainView）が使い回す。VM の破棄は所有者が行う。
    /// </summary>
    public void DisposeView()
    {
        if (_disposed) return;
        _disposed = true;
        _vm.SavedTopRow = RowList.TopRow;
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _detach?.Invoke();
        _detach = null;
    }

    /// <summary>閉じるときに外す購読（言語切替など）。</summary>
    private Action? _detach;

    // ── 拡張用フック（矩形選択オーバーレイ・追加ボタンの挿入先）────
    public Avalonia.Controls.Panel ToolbarHost => ToolbarPanel;
    public Avalonia.Controls.Panel ListHost => ListArea;
    public FilterListView ResultsList => RowList;
    public FilterResultsViewModel ViewModel => _vm;

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FilterResultsViewModel.DocumentName))
            UpdateTitle();
        else if (e.PropertyName == nameof(FilterResultsViewModel.Rows))
        {
            // 追記で当たりが増えたとき: 末尾を出していたら末尾を追う。上を見ているときは動かさない
            _following = _vm.IsGrowing && _atEnd;
            RowList.Rows = _vm.Rows;
            if (_following) { RowList.TopRow = int.MaxValue; _atEnd = true; }
        }
    }

    /// <summary>一覧が末尾の行まで出しているか（行が増える前に見た答えを使う）。</summary>
    private bool _atEnd = true;
    private bool _following;
    private int _visibleRows;

    private void UpdateTitle()
    {
        string name = _vm.DocumentName;
        CurrentTitle = name.Length == 0
            ? Localizer.Instance["FilterResultsTitle"]
            : $"{Localizer.Instance["FilterResultsTitle"]} — {name}";
        TitleChanged?.Invoke(CurrentTitle);
    }

    // ── 選択行の copy / save ─────────────────────────────────

    /// <summary>選択行を表示順で返す。</summary>
    private List<FilterRow> SelectedRowsInOrder() => RowList.SelectedRowsInOrder();

    /// <summary>
    /// 選択行の copy/save の1行分。ツールバーの「行番号を含める」に従う
    /// （一覧全体の保存・矩形選択の copy/save と同じ扱いに統一）。
    ///
    /// 本文は<b>取得を待って</b>読む。表示用の同期 API はブラウザー版で未取得のチャンクを
    /// 空文字として返すので、そのまま書くと保存・コピーの結果が空行になる
    /// （再レビュー 2026-09-19 の指摘D。一覧全体の保存は先に直してあった）。
    /// </summary>
    private async System.Threading.Tasks.Task<string?> FormatRowAsync(
        FilterRow row, System.Threading.CancellationToken ct = default)
    {
        if (row.IsSeparator) return "⋯";
        if (await row.GetTextForSaveAsync(ct) is not { } raw) return null;
        string text = _vm.Shown(raw);
        return _vm.IncludeLineNumbersOnSave && row.LineNumberText.Length > 0
            ? row.LineNumberText + "\t" + text
            : text;
    }

    private async System.Threading.Tasks.Task CopySelectedAsync()
    {
        var rows = SelectedRowsInOrder();
        if (rows.Count == 0) return;
        var sb = new StringBuilder();
        foreach (var row in rows)
        {
            if (await FormatRowAsync(row) is not { } line) return;   // 読めなければコピーしない
            sb.AppendLine(line);
        }
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(sb.ToString());
    }

    private async System.Threading.Tasks.Task SaveSelectedAsync()
    {
        var rows = SelectedRowsInOrder();
        if (rows.Count == 0) return;
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localizer.Instance["SaveSelectionTitle"],
            SuggestedFileName = "selection.txt",
            DefaultExtension = "txt",
        });
        if (file is null) return;
        await SaveRowsAsync(rows, file.TryGetLocalPath(), file.OpenWriteAsync);
    }

    /// <summary>選んだ行を書く（試験から。置き場所の分からない書き出し先）。</summary>
    internal System.Threading.Tasks.Task SaveRowsAsync(List<FilterRow> rows, Func<System.Threading.Tasks.Task<Stream>> open)
        => SaveRowsAsync(rows, null, open);

    /// <summary>
    /// 選んだ行を書く。一時ファイルに書いてから入れ替えるので、途中で失敗しても切れたファイルは残らない。
    /// 書き終わるまで、本体の窓は閉じるのを待つ。書けなければ理由を出す。
    /// </summary>
    internal async System.Threading.Tasks.Task SaveRowsAsync(List<FilterRow> rows, string? path, Func<System.Threading.Tasks.Task<Stream>> open)
    {
        var result = await UwView.Services.SafeWrite.ToAsync(path, open, async stream =>
        {
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false), bufferSize: 1 << 16);
            for (int i = 0; i < rows.Count; i++)
            {
                // 本文を取得できなかったときは、空行を書いて済ませない（指摘D）
                string line = await FormatRowAsync(rows[i])
                    ?? throw new IOException(Ja ? "選択行の本文を取得できませんでした。保存を中止します。"
                                                : "Could not read a selected line. Save aborted.");
                await writer.WriteLineAsync(line);
                if ((i & 1023) == 1023) await System.Threading.Tasks.Task.Yield();
            }
        });
        if (result.Outcome == UwView.Services.SafeWrite.Outcome.Failed)
        {
            UwView.Services.OperationLog.Record(Ja ? "選択行の保存（失敗）" : "Save selection (failed)", TimeSpan.Zero, result.Error ?? "");
            await ShowSaveFailedAsync(result.Error);
        }
    }

    private static bool Ja => Localizer.Instance.Culture.TwoLetterISOLanguageName == "ja";

    private System.Threading.Tasks.Task ShowSaveFailedAsync(string? reason) => UwView.Services.SafeWrite.ShowFailureAsync(this, reason);

    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (_vm.IsSaving || _vm.Rows.Count == 0) return;
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;

        string baseName = Path.GetFileNameWithoutExtension(_vm.DocumentName);
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localizer.Instance["SaveFilterTitle"],
            SuggestedFileName = (baseName.Length == 0 ? "filter" : baseName + "-filter") + ".txt",
            DefaultExtension = "txt",
        });
        if (file is null) return;

        if (_vm.AllowExtractOptions)
            UwView.Services.ExtractSaveOptions.Remember(_vm);   // 次に開いたとき同じ指定で始める
        await SaveAllAsync(file.TryGetLocalPath(), file.OpenWriteAsync);
    }

    /// <summary>一覧の全部を書く（試験から。置き場所の分からない書き出し先）。</summary>
    internal System.Threading.Tasks.Task SaveAllAsync(Func<System.Threading.Tasks.Task<Stream>> open) => SaveAllAsync(null, open);

    /// <summary>
    /// 一覧の全部を書く。一時ファイルに書いてから入れ替えるので、中止・失敗のときは書きかけを残さず、
    /// 元から有ったファイルもそのまま。書き終わるまで、本体の窓は閉じるのを待つ。書けなければ理由を出す。
    /// </summary>
    internal async System.Threading.Tasks.Task SaveAllAsync(string? path, Func<System.Threading.Tasks.Task<Stream>> open)
    {
        bool ja = Ja;
        int rows = _vm.Rows.Count;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await UwView.Services.SafeWrite.ToAsync(path, open,
            stream => _vm.SaveAsync(stream, new UTF8Encoding(false)));
        watch.Stop();
        switch (result.Outcome)
        {
            case UwView.Services.SafeWrite.Outcome.Saved:
                UwView.Services.OperationLog.Record(ja ? "抽出保存" : "Save extract", watch.Elapsed,
                    ja ? $"{rows:N0} 行" : $"{rows:N0} lines");
                break;
            case UwView.Services.SafeWrite.Outcome.Failed:
                // 本文を取得できなかった場合もここへ来る（空行を書いて済ませない。指摘4）
                UwView.Services.OperationLog.Record(ja ? "抽出保存（失敗）" : "Save extract (failed)", watch.Elapsed, result.Error ?? "");
                await ShowSaveFailedAsync(result.Error);
                break;
        }
    }
}
