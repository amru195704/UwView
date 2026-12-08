using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using UwView.Core;
using UwView.Localization;
using UwView.Services;
using UwView.ViewModels;

namespace UwView.Views;

public partial class MainView : UserControl
{
    private MainViewModel? _vm;
    private DocumentSession? _statusSession;
    private bool _suppressEncodingApply;
    private bool _suppressToggleApply;

    public MainView()
    {
        InitializeComponent();

        UwView.Controls.TabStripScroll.Attach(TabScroll, TabStripControl);
        TextView.AttachScrollBar(VScroll);
        TextView.AttachHScrollBar(HScroll);
        TextView.StateChanged += (_, _) => UpdateStatus();

        OpenButton.Click += OnOpenClick;
        CloseButton.Click += (_, _) => CloseActiveTab();
        JumpButton.Click += OnJumpClick;

        // File メニュー（メニューバー）→ このメイン画面の操作へ委譲
        App.RequestOpenFile = () => OnOpenClick(this, new RoutedEventArgs());
        App.RequestCloseTab = CloseActiveTab;
        App.RequestCommandLine = OpenCommandLine;
        CommandLineButton.Click += (_, _) => OpenCommandLine();
        App.RequestCloseAll = () =>
        {
            if (_vm is null) return;
            foreach (var t in _vm.Tabs.ToList()) _vm.RequestClose(t);
        };
        // 終了時（× ボタン等）に現在の表示位置まで含めて記録する
        App.RequestSaveSession = SaveSession;
        CancelButton.Click += (_, _) => _vm?.ActiveTab?.Session.CancelIndex();
        LineNumberCheck.IsCheckedChanged += (_, _) =>
        {
            TextView.ShowLineNumbers = LineNumberCheck.IsChecked ?? true;
            TextView.InvalidateVisual();
        };
        EncodingCombo.SelectionChanged += OnEncodingChanged;

        // 検索（§11-①②⑥）
        SearchButton.Click += (_, _) => StartSearch();
        SearchBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { StartSearch(); e.Handled = true; } };
        SearchBoxPlain.KeyDown += (_, e) => { if (e.Key == Key.Enter) { StartSearch(); e.Handled = true; } };
        if (OperatingSystem.IsBrowser())
        {
            // WASM: IME 変換中の文字が二重に入る不具合を避けて素の TextBox を使う
            SearchBox.IsVisible = false;
            SearchBoxPlain.IsVisible = true;
        }
        ClearSearchButton.Click += (_, _) => ClearSearch();
        NextHitButton.Click += (_, _) => GoToHit(next: true);
        PrevHitButton.Click += (_, _) => GoToHit(next: false);
        Minimap.JumpRequested += (_, pct) => { TextView.JumpToPercent(pct); TextView.Focus(); };
        TextView.StateChanged += (_, _) => Minimap.ViewOffset = TextView.CurrentOffset;

        // UI 言語切替（§販売戦略 §4）
        LanguageCombo.SelectionChanged += OnLanguageChanged;

        // フィルタ結果ポップアップ（§11-⑤改め 機能修正指示書_検索フィルタPopup.md。
        // inline フィルタ表示は廃止し、別ウィンドウ（ジャンプ／保存）に一本化）
        FilterResultsButton.Click += (_, _) => OnFilterResultsClick();
        FileListButton.Click += (_, _) => OpenFileList();

        // 色分けハイライタ（実装指示書_Ver1.1_色分けハイライタ）
        HighlighterButton.Click += (_, _) => OpenHighlighter();
        ApplyHighlighter(); // 起動時から保存済みセットを適用

        // V1.1.1: 選択語のクイック着色（右クリック色パレット）
        TextView.ColorLabelRequested += OnColorLabelRequested;
        TextView.OpenHighlighterRequested += () => OpenHighlighter();

        // Ver1.1-A: 検索履歴・定義済みフィルタ
        SaveFilterButton.Click += (_, _) => SaveCurrentAsFilter();
        PredefinedCombo.SelectionChanged += (_, _) =>
        {
            if (PredefinedCombo.SelectedItem is Services.PredefinedFilter f)
            {
                ApplyPredefinedFilter(f);
                PredefinedCombo.SelectedItem = null; // 再選択できるようリセット
            }
        };

        // ブックマーク（§11-④）
        BookmarkToggleButton.Click += (_, _) => ToggleBookmarkHere();
        NextBookmarkButton.Click += (_, _) => GoToBookmark(next: true);
        PrevBookmarkButton.Click += (_, _) => GoToBookmark(next: false);
        AttachShortcuts();
        AttachChangeBanner();
        StartOriginalWatch();

        // リアルタイム Tail（§11-③）
        TailToggle.IsCheckedChanged += (_, _) =>
        {
            if (_suppressToggleApply || _vm?.ActiveTab is not { } t) return;
            if (TailToggle.IsChecked == true) { t.Session.StartTail(); TextView.GoToEnd(); }
            else t.Session.StopTail();
        };

        // V1.1.1: お気に入りトグル・スタート画面
        FavoriteToggle.IsCheckedChanged += (_, _) =>
        {
            if (_suppressFavApply) return;
            ToggleFavorite();
        };
        StartOpenButton.Click += OnOpenClick;
        StartRecentList.DoubleTapped += (_, _) => OpenStartSelection(StartRecentList);
        StartFavoritesList.DoubleTapped += (_, _) => OpenStartSelection(StartFavoritesList);

        DataContextChanged += OnDataContextChanged;
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);

        OperationLog.Changed += UpdateLastOperation;
        UpdateLastOperation();

        Loaded += (_, _) =>
        {
            // OS から「これを開け」と言われたときの受け口を差し込む。
            // 起動後に Finder から開かれた場合はここが呼ばれる（タブが増える）
            App.RequestOpenFiles = paths => _ = OpenFromOsAsync(paths.ToList());

            // 起動の引数と、画面ができる前に届いた分を合わせて開く。
            // ダブルクリック起動では argv ではなく Apple Event で届くので、両方を見る
            var args = (App.LaunchFileArgs ?? System.Array.Empty<string>())
                .Concat(App.TakePendingOpen())
                .ToArray();
            RunStartup(args);

            // 支援の案内の帯（起動直後。無料版の本体だけ・条件を満たした日だけ。指示-20261113-05）
            PreferencesWindow.SupportBannerClosed = HideSupportBanner;   // 設定で止めたら出ている帯も畳む
            ShowSupportBannerIfDue(DateOnly.FromDateTime(DateTime.Now));
        };
    }

    private bool _suppressFavApply;

    /// <summary>今のタブを閉じる。結果セットのメインは閉じずに理由を出す（§5.5）。</summary>
    private void CloseActiveTab()
    {
        if (_vm?.ActiveTab is not { } t) return;
        if (!t.CanClose) { SetTransientStatus(L["MainTabCannotClose"]); return; }
        _vm.RequestClose(t);
    }

    private void OpenStartSelection(ListBox list)
    {
        if (list.SelectedItem is StartItem item) OpenFromList(item.Path);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.CloseTabRequested -= OnCloseTabRequested;
        }
        _vm = DataContext as MainViewModel;
        if (_vm is not null)
        {
            _vm.PropertyChanged += OnVmPropertyChanged;
            _vm.CloseTabRequested += OnCloseTabRequested;
            // AND・NOT・OR のひな形を、初めてのときだけ定義済み★に入れる（v1.8.2 extFS E-1）
            if (PredefinedTemplates.AddOnce(UwView.App.Settings, Ja)) UwView.App.Settings.Save();
            LoadFilterState(); // Ver1.1-A: 検索履歴・定義済みフィルタを反映
            UwView.App.Settings.PruneMissing(); // V1.1.1: 欠損 Recent/Favorites を間引く
            _vm.RefreshStartLists();
            UpdateFavoriteButton();
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ActiveTab))
            SwitchActive(_vm?.ActiveTab);
    }

    // ── タブ切替（状態保持で即時・索引再構築なし §4.7）──────────

    private void SwitchActive(DocumentTabViewModel? tab)
    {
        if (_statusSession is not null)
        {
            _statusSession.IndexProgressChanged -= OnActiveIndexProgress;
            _statusSession.SearchUpdated -= OnSearchUpdated;
            _statusSession.TailGrew -= OnTailGrew;
            _statusSession.BookmarksChanged -= OnBookmarksChanged;
            if (_statusSession.Source is INotifyDataArrived oldNotify)
                oldNotify.DataArrived -= OnDataArrived;
        }

        TextView.Session = tab?.Session;
        TextView.ResetHScroll();   // タブ切替で横スクロール範囲をリセット
        Minimap.Session = tab?.Session;
        _statusSession = tab?.Session;

        if (_statusSession is not null)
        {
            _statusSession.IndexProgressChanged += OnActiveIndexProgress;
            _statusSession.SearchUpdated += OnSearchUpdated;
            _statusSession.TailGrew += OnTailGrew;
            _statusSession.BookmarksChanged += OnBookmarksChanged;
            // Blob 等の async I/O 実装: 裏でチャンクが届いたら再描画（WASM 用）
            if (_statusSession.Source is INotifyDataArrived notify)
                notify.DataArrived += OnDataArrived;
        }

        // ツールバーの文字コード選択・検索条件・トグル状態を Active タブのものへ復元
        _suppressEncodingApply = true;
        _vm!.SelectedEncoding = _vm.EncodingOptions.First(
            o => o.Choice == (tab?.SelectedEncoding ?? EncodingChoice.Auto));
        _suppressEncodingApply = false;

        _suppressToggleApply = true;
        TailToggle.IsChecked = tab?.Session.IsTailing ?? false;
        TailToggle.IsEnabled = tab?.Session.SupportsTail ?? false;
        _suppressToggleApply = false;

        ApplyExternalChange(tab);   // 裏にいる間に外で変わっていたら、ここで帯を出す・読み直す

        // フィルタ結果ポップアップはアクティブタブに連動（公開版は1ウィンドウ）
        _filterResultsVm?.SetSession(tab?.Session);

        var search = tab?.Session.ActiveSearch;
        _vm.SearchText = search?.Pattern ?? "";
        _vm.SearchIsRegex = search?.UseRegex ?? false;
        _vm.SearchIgnoreCase = search?.IgnoreCase ?? false;

        UpdateEncodingInfo();
        UpdateSearchInfo();
        UpdateStatus();
        UpdateFavoriteButton(); // V1.1.1
        ApplyHighlighter();     // V1.1.1: タブ別ハイライタを適用
        Minimap.ViewOffset = TextView.CurrentOffset;
        if (tab is not null) TextView.Focus();
    }

    // ── 検索（§11-①②⑥）────────────────────────────────────

    private static bool Ja => L.Culture.TwoLetterISOLanguageName == "ja";

    /// <summary>ステータスバーの「直前: …」を入れ直す。</summary>
    private void UpdateLastOperation()
    {
        LastOpText.Text = OperationLog.Summary(Ja);
        ToolTip.SetTip(LastOpText, OperationLog.Tip(Ja));
    }

    // ── 時間のかかる処理の進捗ダイアログ ──────────
    //
    // 検索が終わったことと所要時間は、これまでステータスバーにしか出ていなかった。
    // 終わると同時に結果一覧が前に出るので、その表示は読む前に隠れてしまう。
    // 件数と所要時間を出したダイアログを残し、
    // 閉じてから結果一覧を出す（読んでから次へ進む）。

    private EditProgressWindow? _taskWindow;      // デスクトップ
    private TaskProgressView? _taskView;          // ブラウザ（WASM）: ウィンドウが作れない
    private Action? _taskOverlayRemove;
    private DispatcherTimer? _taskTicker;

    /// <summary>進捗ダイアログが出ているか。</summary>
    private bool TaskProgressActive => _taskWindow is not null || _taskView is not null;

    /// <summary>
    /// 時間のかかる処理の進捗ダイアログを出す。
    /// progress は 0..1 と補足文言を返す。完了・中止は EndTaskProgress で閉じる。
    /// </summary>
    private void BeginTaskProgress(string title, Func<(double Fraction, string Note)> progress, Action onCancel)
    {
        EndTaskProgress(null);

        if (TopLevel.GetTopLevel(this) is Window owner)   // デスクトップ: 別ウィンドウ
        {
            var w = new EditProgressWindow(title);
            w.Cancelled += onCancel;
            w.Closed += (_, _) => { _taskWindow = null; _taskTicker?.Stop(); };
            _taskWindow = w;
            w.Show();
            var size = owner.FrameSize ?? owner.ClientSize;
            w.Position = new Avalonia.PixelPoint(
                owner.Position.X + (int)((size.Width - w.Width) / 2),
                owner.Position.Y + (int)(size.Height / 4));
        }
        else                                              // ブラウザ(WASM): アプリ内オーバーレイ
        {
            var v = new TaskProgressView(title);
            v.Cancelled += onCancel;
            v.CloseRequested += RemoveTaskOverlay;
            _taskView = v;
            _taskOverlayRemove = ShowOverlay(v, preferredWidth: 460, centered: true);
        }

        _taskTicker = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _taskTicker.Tick += (_, _) =>
        {
            if (!TaskProgressActive) { _taskTicker?.Stop(); return; }
            var (f, note) = progress();
            _taskWindow?.ReportFraction(f, note);
            _taskView?.ReportFraction(f, note);
        };
        _taskTicker.Start();
    }

    private void RemoveTaskOverlay()
    {
        _taskOverlayRemove?.Invoke();
        _taskOverlayRemove = null;
        _taskView = null;
        _taskTicker?.Stop();
    }

    /// <summary>
    /// 進捗ダイアログに結果を出して残す（summary が null ならそのまま閉じる）。
    /// 結果と所要時間はユーザーが「閉じる」を押すまで読める。
    /// </summary>
    /// <param name="onClosed">
    /// ダイアログが閉じたあとにやること。結果一覧のように、完了表示を隠してしまうものはここで出す
    /// （件数と所要時間を読んでから次が出る）。
    /// </param>
    private void EndTaskProgress(string? summary, Action? onClosed = null)
    {
        _taskTicker?.Stop();
        _taskTicker = null;

        if (_taskWindow is { } w)
        {
            // 中止・失敗でも「かかった時間」は残す価値がある（summary に理由が入る）
            OperationLog.Record(w.Title ?? "", w.Elapsed, summary);
            if (onClosed is not null) w.Closed += (_, _) => onClosed();
            if (summary is null) { w.CloseNow(); _taskWindow = null; return; }
            w.Finish(summary);
            _taskWindow = null;   // 以降はユーザーが閉じる
            return;
        }

        if (_taskView is { } v)
        {
            OperationLog.Record(v.TitleText, v.Elapsed, summary);
            if (onClosed is not null) v.CloseRequested += onClosed;
            if (summary is null) { RemoveTaskOverlay(); onClosed?.Invoke(); return; }
            v.Finish(summary);
            _taskView = null;     // 以降はユーザーが閉じる（CloseRequested で外れる）
            return;
        }

        onClosed?.Invoke();
    }

    private void StartSearch()
    {
        if (_vm?.ActiveTab is not { } tab) return;
        var text = (_vm.SearchText ?? "").Trim();
        if (text.Length == 0) { ClearSearch(); return; }

        _autoPopupPending = true; // 完了時に結果一覧を自動表示
        _currentHitOrdinal = 0;   // 新しい検索なので「C/Total」の C をリセット
        ForgetMultiSearch(tab.Session);
        TextView.ClearEmphasis(); // 前の検索/ジャンプの強調を消し、次へ/前への基準もリセット
        PushSearchHistory(text); // Ver1.1-A: 検索履歴に追加

        var session = tab.Session;
        BeginTaskProgress(
            Ja ? $"検索: {text}" : $"Search: {text}",
            () => (session.SearchProgress,
                   Ja ? $"{session.SearchHits.Count:N0} 件見つかりました"
                      : $"{session.SearchHits.Count:N0} hits so far"),
            onCancel: () => session.CancelSearch());

        _ = session.StartSearchAsync(new SearchOptions(text, _vm.SearchIsRegex, _vm.SearchIgnoreCase));
        TextView.Refresh(); // ハイライト regex は即時有効
    }

    /// <summary>
    /// CLI（uvf -open）から来た検索パターンで検索する。
    /// uvf の stdout 出力と同じ答えになるよう、<b>普通の検索・大小区別</b>で行う
    /// （画面のチェック状態は使わない）。結果の出し方は画面で検索したときと同じ。
    /// </summary>
    internal async Task SearchFromCliAsync(string pattern, string? hitsPath = null, string? options = null)
    {
        if (_vm?.ActiveTab is not { } tab) return;

        // CLI がすでに探してあれば、その結果をそのまま使う（同じ検索をやり直さない）。
        // 行番号も渡ってくるので<b>索引の完成を待たない</b>——本文は行頭位置から直接読める
        //（9.18修正「索引作成の待ちが余計」）。索引は裏で作られ続ける
        if (hitsPath is not null && UwView.Core.Cli.CliHandoff.TakeFrom(hitsPath) is { } handoff
            && handoff.Matches(tab.Session.Source.Length))
        {
            // CLI が検索のついでに作った索引があれば、それを使う（ファイルを読み直さない）
            if (handoff.BuildIndex(tab.Session.Document.BomLength, tab.Session.Newline) is { } cliIndex)
                tab.Session.AdoptIndex(cliIndex);

            _vm.SearchIsRegex = handoff.Regex;
            _vm.SearchIgnoreCase = handoff.IgnoreCase;
            _vm.SearchText = handoff.Pattern;
            PushSearchHistory(handoff.Pattern);
            // 進捗ダイアログは出していないので、完了時の自動ポップアップはここで直接行う
            _autoPopupPending = false;
            tab.Session.AdoptSearchResults(handoff.ToOptions(), handoff.Hits, handoff.Truncated, handoff.Lines);
            UpdateSearchInfo();
            Minimap.InvalidateVisual();
            TextView.Refresh();
            if (handoff.Hits.Length > 0) OpenFilterResults();
            return;
        }

        // ここから先は画面で検索し直す道。結果一覧が行番号を出せるよう、索引の完成を待つ
        if (!tab.Session.IsIndexed)
        {
            var done = new TaskCompletionSource();
            void OnDone(object? s, EventArgs e) => done.TrySetResult();
            tab.Session.IndexCompleted += OnDone;
            if (!tab.Session.IsIndexed) await done.Task;
            tab.Session.IndexCompleted -= OnDone;
        }

        // 受け渡しが使えなかったとき（ファイルが変わった・壊れていた）は画面で検索し直す。
        // ただし -v は画面に受け口が無いので、勝手に「含む行」を出すのではなく理由を伝えて止める
        if (options?.Contains('v') == true)
        {
            SetTransientStatus(Ja
                ? "-v の結果を受け取れませんでした（ファイルが変わった可能性）。uvf をもう一度実行してください"
                : "The -v results could not be handed over (the file may have changed). Run uvf again.");
            _vm.SearchText = pattern;
            return;
        }

        _vm.SearchIsRegex = options?.Contains('E') == true;
        _vm.SearchIgnoreCase = options?.Contains('i') == true;
        _vm.SearchText = pattern;
        StartSearch();
    }

    // ── Ver1.1-A: 検索履歴・定義済みフィルタ ──────────────────────

    private void PushSearchHistory(string pattern)
    {
        if (_vm is null) return;
        UwView.App.Settings.PushSearchHistory(pattern);
        UwView.App.Settings.Save();
        _vm.SearchHistory.Clear();
        foreach (var p in UwView.App.Settings.SearchHistory) _vm.SearchHistory.Add(p);
    }

    private void LoadFilterState()
    {
        if (_vm is null) return;
        _vm.SearchHistory.Clear();
        foreach (var p in UwView.App.Settings.SearchHistory) _vm.SearchHistory.Add(p);
        _vm.PredefinedFilters.Clear();
        foreach (var f in UwView.App.Settings.PredefinedFilters) _vm.PredefinedFilters.Add(f);
    }

    private void ApplyPredefinedFilter(Services.PredefinedFilter? f)
    {
        if (f is null || _vm is null) return;
        _vm.SearchText = f.Pattern;
        _vm.SearchIsRegex = f.IsRegex;
        _vm.SearchIgnoreCase = f.IgnoreCase;
        // ひな形は探さず、最初の語を選んだ状態にする（打てばそのまま置き換わる。v1.8.2 extFS E-1）
        if (PredefinedTemplates.FirstPlaceholder(f) is { } word) { SelectInSearchBox(word.Start, word.Length); return; }
        StartSearch();
    }

    /// <summary>検索欄の中の文字を選ぶ（欄に文字が入ってから選ぶので、後回しにする）。</summary>
    private void SelectInSearchBox(int start, int length)
    {
        SearchBox.Focus();
        Dispatcher.UIThread.Post(() =>
        {
            if (SearchBox.GetVisualDescendants().OfType<TextBox>().FirstOrDefault() is not { } box) return;
            box.Focus();
            box.SelectionStart = start;
            box.SelectionEnd = start + length;
        });
    }

    /// <summary>定義済み★の行の「×」：その定義済みを消す（ひな形も消せる。消したものは戻さない）。</summary>
    private void OnPredefinedDeleteClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as Control)?.DataContext is not Services.PredefinedFilter f) return;
        PredefinedCombo.IsDropDownOpen = false;
        UwView.App.Settings.PredefinedFilters.RemoveAll(x => x.Name == f.Name);
        UwView.App.Settings.Save();
        LoadFilterState();
    }

    private void SaveCurrentAsFilter()
    {
        if (_vm is null) return;
        var pattern = (_vm.SearchText ?? "").Trim();
        if (pattern.Length == 0) return;
        var filter = new Services.PredefinedFilter
        {
            Name = pattern, Pattern = pattern,
            IsRegex = _vm.SearchIsRegex, IgnoreCase = _vm.SearchIgnoreCase,
        };
        // 同名は置き換え
        UwView.App.Settings.PredefinedFilters.RemoveAll(x => x.Name == filter.Name);
        UwView.App.Settings.PredefinedFilters.Add(filter);
        UwView.App.Settings.Save();
        LoadFilterState();
    }

    private void ClearSearch()
    {
        if (_vm?.ActiveTab is not { } tab) return;
        _autoPopupPending = false;
        _currentHitOrdinal = 0;
        TextView.ClearEmphasis();
        ForgetMultiSearch(tab.Session);
        tab.Session.ClearSearch();
        _vm.SearchText = "";
        TextView.Refresh();
        Minimap.InvalidateVisual();
    }

    // ── 色分けハイライタ（実装指示書_Ver1.1_色分けハイライタ）──────────

    private HighlighterWindow? _highlighterWindow;

    /// <summary>アクティブタブのハイライタセット（タブ別。無ければ既定を割当・作成）。</summary>
    private HlSet ActiveHlSet()
    {
        var cfg = UwView.App.Settings.Highlighters;
        var tab = _vm?.ActiveTab;
        string? id = tab?.HighlighterSetId ?? cfg.ActiveSetId;
        var set = cfg.Sets.Find(s => s.Id == id) ?? cfg.Sets.FirstOrDefault();
        if (set is null)
        {
            set = new HlSet(Guid.NewGuid().ToString("N"), L["HlDefaultSetName"], new List<HlRule>());
            cfg.Sets.Add(set);
            cfg.ActiveSetId = set.Id;
        }
        if (tab is not null && tab.HighlighterSetId is null) tab.HighlighterSetId = set.Id; // 既定を割当
        return set;
    }

    private void ApplyHighlighter()
    {
        TextView.Highlighter = CompiledHighlighter.Build(ActiveHlSet());
        TextView.Refresh();
    }

    /// <summary>V1.1.1: 選択語を literal・大小区別の規則として着色（hex=null で解除）。1語=1規則。</summary>
    private void OnColorLabelRequested(string word, string? hex)
    {
        if (string.IsNullOrEmpty(word)) return;
        var set = ActiveHlSet();
        var rule = set.Rules.Find(r => !r.IsRegex && !r.IgnoreCase && r.Pattern == word);
        if (hex is null)
        {
            if (rule is not null) set.Rules.Remove(rule);
            SetTransientStatus(L.Format("ColorCleared", word));
        }
        else if (rule is not null)
        {
            rule.Background = hex; // 既存語の色を更新
            SetTransientStatus(L.Format("Colored", word));
        }
        else
        {
            set.Rules.Insert(0, new HlRule(word, isRegex: false, ignoreCase: false, background: hex));
            SetTransientStatus(L.Format("Colored", word));
        }
        TextView.ClearWordSelection();
        TextView.Highlighter = CompiledHighlighter.Build(set);
        TextView.Refresh();
        UwView.App.Settings.Save();
    }

    private bool _highlighterOverlayOpen;

    private void OpenHighlighter()
    {
        if (_highlighterWindow is not null) { _highlighterWindow.Activate(); return; }
        if (_highlighterOverlayOpen) return;             // ブラウザ: 既にオーバーレイ表示中
        var cfg = UwView.App.Settings.Highlighters;
        var tab = _vm?.ActiveTab;
        var set = ActiveHlSet();           // このタブのセット（既定割当込み）
        cfg.ActiveSetId = set.Id;          // ダイアログはこのセットを編集対象にする
        string origActiveId = cfg.ActiveSetId ?? "";
        var vm = new HighlighterViewModel(cfg);
        // 編集中はプレビューのみ（保存は「保存」「設定」まで行わない）
        vm.Changed += (_, _) => { TextView.Highlighter = vm.Compile(); TextView.Refresh(); };
        Action applied = () =>                            // 保存/設定: このタブのセットを更新・永続化
        {
            if (tab is not null) tab.HighlighterSetId = cfg.ActiveSetId;
            UwView.App.Settings.Save();
        };
        Action cancelled = () =>                          // キャンセル/×: 破棄・編集前へ戻す
        {
            cfg.ActiveSetId = origActiveId;
            TextView.Highlighter = CompiledHighlighter.Build(ActiveHlSet());
            TextView.Refresh();
        };

        if (TopLevel.GetTopLevel(this) is Window owner)   // デスクトップ: 別ウィンドウ
        {
            _highlighterWindow = new HighlighterWindow(vm) { Applied = applied, Cancelled = cancelled };
            _highlighterWindow.Closed += (_, _) => _highlighterWindow = null;
            _highlighterWindow.Show(owner);
        }
        else                                              // ブラウザ(WASM): アプリ内オーバーレイ
        {
            var view = new HighlighterView(vm) { Applied = applied, Cancelled = cancelled };
            _highlighterOverlayOpen = true;
            var remove = ShowOverlay(view, preferredWidth: 900); // 列が多いので広め
            view.CloseRequested += () => { remove(); view.NotifyClosed(); _highlighterOverlayOpen = false; };
        }
    }

    // ── フィルタ結果ポップアップ（公開版: 1ウィンドウ・アクティブタブ連動）────

    private FilterResultsWindow? _filterResultsWindow;
    private FilterResultsView? _filterResultsView;       // ブラウザ: オーバーレイ中身
    private FilterResultsViewModel? _filterResultsVm;
    private bool _autoPopupPending;

    /// <summary>検索結果一覧が出ているか（自動テスト用）。</summary>
    internal bool FilterResultsOpen => _filterResultsWindow is not null || _filterResultsView is not null;

    /// <summary>この窓を親にして、別の窓を出せるか（閉じた窓・見えていない窓を親にすると Avalonia が例外を投げる）。</summary>
    public static bool CanOwnWindows(Window owner) => owner.IsVisible && owner.PlatformImpl is not null;

    private void OpenFilterResults()
    {
        if (_filterResultsWindow is not null)             // デスクトップ: 既に開いていれば前面へ
        {
            _filterResultsVm!.SetSession(_vm?.ActiveTab?.Session);
            _filterResultsWindow.Activate();
            return;
        }
        if (_filterResultsView is not null)               // ブラウザ: 既にオーバーレイ表示中
        {
            _filterResultsVm!.SetSession(_vm?.ActiveTab?.Session);
            return;
        }

        // VM は閉じても破棄せず使い回す（±N・表示位置・件数を引き継ぐため）
        _filterResultsVm ??= new FilterResultsViewModel(
            onJump: off =>
            {
                TextView.JumpToOffsetCentered(off);
                if (_vm?.ActiveTab is { } t) { SetCurrentHitOrdinal(t.Session, off); UpdateSearchInfo(); }
                TextView.Focus();
            },
            maxContext: 1); // 前後は ±1 まで
        _filterResultsVm.SetSession(_vm?.ActiveTab?.Session);

        if (TopLevel.GetTopLevel(this) is Window owner)   // デスクトップ: 別ウィンドウ
        {
            // 終了の途中（本体の窓がもう閉じている）に呼ばれることがある: 検索の完了の小窓を出したまま終了すると、
            // その小窓が閉じた合図でここに来る。閉じた窓を親にすると例外で落ちるので、何もしない（指示-20261208-02 の 1）
            if (!CanOwnWindows(owner)) return;
            _filterResultsWindow = new FilterResultsWindow(_filterResultsVm);
            _filterResultsWindow.Closed += (_, _) => _filterResultsWindow = null;
            _filterResultsWindow.Show(owner);
        }
        else                                              // ブラウザ(WASM): アプリ内オーバーレイ
        {
            var view = new FilterResultsView(_filterResultsVm);
            _filterResultsView = view;
            var remove = ShowOverlay(view, preferredWidth: 660);   // 本体のスクロールバーぶん狭くする
            view.CloseRequested += () =>
            {
                remove();
                view.DisposeView();
                _filterResultsView = null;
            };
        }
    }

    /// <summary>
    /// ブラウザ(WASM)などウィンドウを開けない環境で、ダイアログの中身を
    /// アプリ内オーバーレイとして表示する。メインを同時に見られるよう画面右側にドッキングし、
    /// 左側（メイン表示）は暗転させず操作もそのまま通す。戻り値はオーバーレイを除去するアクション。
    /// </summary>
    /// <param name="centered">
    /// true なら画面中央に小さく浮かせる（進捗ダイアログのように、中身の高さだけあれば足りるもの）。
    /// 既定は右端へ全高でドッキング（結果一覧のように本文と並べて読むもの）。
    /// </param>
    private Action ShowOverlay(Control content, double preferredWidth = 720, bool centered = false)
    {
        var layer = Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(this);
        if (layer is null) return static () => { };

        var frame = new Border
        {
            HorizontalAlignment = centered
                ? Avalonia.Layout.HorizontalAlignment.Center
                : Avalonia.Layout.HorizontalAlignment.Right,   // 画面右端へドッキング
            VerticalAlignment = centered
                ? Avalonia.Layout.VerticalAlignment.Top
                : Avalonia.Layout.VerticalAlignment.Stretch,
            Width = preferredWidth,
            // 右端にドッキングするとき、本体の縦スクロールバー（16px）を隠さないよう右を空ける
            // （9.23修正: ポップアップの右のバーで本体のバーが半分消える）
            Margin = centered
                ? new Avalonia.Thickness(0, 80, 0, 0)
                : new Avalonia.Thickness(0, 6, 26, 6),
            Background = UwView.Services.ThemeColors.Surface,
            BorderBrush = UwView.Services.ThemeColors.Get("Uv_999999", new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromRgb(0x99, 0x99, 0x99))),
            BorderThickness = new Avalonia.Thickness(1),
            CornerRadius = new Avalonia.CornerRadius(6),
            ClipToBounds = true,
            Child = content,
            BoxShadow = new Avalonia.Media.BoxShadows(
                new Avalonia.Media.BoxShadow
                {
                    Blur = 14, OffsetX = -3, OffsetY = 0,
                    Color = Avalonia.Media.Color.FromArgb(0x40, 0, 0, 0),
                }),
        };

        // OverlayLayer は Canvas 系で子をシュリンクラップして左上に置くため、
        // ホストをレイヤー全体のサイズに明示的に合わせ、その中で frame を右寄せする。
        // ホスト背景は null＝空き領域（左側=メイン表示）は当たり判定が無くクリックが素通りする。
        var host = new Panel();
        host.Children.Add(frame);
        void SizeHost()
        {
            host.Width = layer.Bounds.Width;
            host.Height = layer.Bounds.Height;
        }
        SizeHost();
        EventHandler onLayout = (_, _) => SizeHost();
        layer.LayoutUpdated += onLayout;
        layer.Children.Add(host);
        return () =>
        {
            layer.LayoutUpdated -= onLayout;
            layer.Children.Remove(host);
        };
    }

    private void GoToHit(bool next)
    {
        if (_vm?.ActiveTab is not { } tab) return;
        // 基準は「画面内にある直近ジャンプ先（強調行）」→ 無ければ現在表示位置。
        // 中央寄せジャンプ後は画面上端が半画面ぶんズレるため強調行を優先するが、
        // 行番号ジャンプや手動スクロールで移動したら、その位置を起点にする
        // （例: ヒット1000行へジャンプ→10行へ行ジャンプ→「次へ」は10行目以降を探す）。
        long from = TextView.EmphasizedOffsetIfVisible ?? TextView.CurrentOffset;
        long? hit = next ? tab.Session.NextHit(from) : tab.Session.PrevHit(from);
        if (hit is { } off)
        {
            TextView.JumpToOffsetCentered(off); // 画面中央寄せ＋該当行全体を強調
            SetCurrentHitOrdinal(tab.Session, off);  // メイン画面の「C/Total」
            _filterResultsVm?.SetCurrentOffset(off); // 結果一覧の「C/Total」
            UpdateSearchInfo();
            TextView.Focus();
        }
    }

    private void GoToBookmark(bool next)
    {
        if (_vm?.ActiveTab is not { } tab) return;
        long from = TextView.CurrentOffset;
        long? mark = next ? tab.Session.NextBookmark(from) : tab.Session.PrevBookmark(from);
        if (mark is { } off)
        {
            TextView.JumpToOffset(off);
            TextView.Focus();
        }
    }

    private void OnTailGrew(object? sender, EventArgs e)
    {
        // 追記検知: 末尾追従して再描画（索引も増分拡張済み）
        TextView.GoToEnd();
        Minimap.InvalidateVisual();
        UpdateStatus();
    }

    private void OnSearchUpdated(object? sender, EventArgs e)
    {
        // 件数表示とミニマップの無効化は軽いので毎バッチ反映する（進捗が止まって見えないように）。
        // 重いのは結果一覧の再構築で、そちらは FilterResultsViewModel 側で間引いている。
        UpdateSearchInfo();
        Minimap.InvalidateVisual();

        // 正規表現の書き間違いで始められなかったとき: 進捗を閉じて理由を出す
        //（閉じないと「実行中」のまま残り、×でも消せない。ソースレビュー 2026-09-19 の指摘8）
        if (_autoPopupPending && _vm?.ActiveTab?.Session is { IsSearching: false, SearchInvalid: true })
        {
            _autoPopupPending = false;
            EndTaskProgress(null);
            SetTransientStatus(Ja ? "正規表現が正しくありません" : "Invalid regular expression");
            return;
        }

        // 検索完了 → 所要時間を残し、ヒットありなら結果一覧を自動ポップアップ
        if (_autoPopupPending && _vm?.ActiveTab?.Session is { IsSearching: false } s
            && s.ActiveSearch is not null)
        {
            _autoPopupPending = false;

            // 結果一覧は完了ダイアログを閉じてから出す（先に出すと件数と所要時間が隠れる）
            bool any = s.SearchHits.Count > 0;
            EndTaskProgress(
                Ja ? $"{s.SearchHits.Count:N0} 件見つかりました"
                   : $"Found {s.SearchHits.Count:N0} matches",
                onClosed: any ? OpenFilterResults : null);
        }
    }

    /// <summary>現在表示中の検索位置（1始まり。0=未ジャンプ）。件数表示 "C/Total" の C。</summary>
    private long _currentHitOrdinal;

    /// <summary>検索ヒットへ移動したときに C を更新する（メイン画面・結果一覧の双方から）。</summary>
    private void SetCurrentHitOrdinal(DocumentSession s, long offset)
    {
        if (s.SearchHits.Count == 0) { _currentHitOrdinal = 0; return; }
        _currentHitOrdinal = s.HitIndexOfOffset(offset) + 1;
    }

    private void UpdateSearchInfo()
    {
        if (_vm is null) return;
        var s = _vm.ActiveTab?.Session;
        if (s is null || s.ActiveSearch is null) { _vm.SearchInfo = ""; return; }

        if (s.IsSearching)
        {
            _vm.SearchInfo = L.Format("SearchProgress", s.SearchProgress.ToString("P0", L.Culture), N(s.SearchHits.Count));
            return;
        }

        // ジャンプ済みなら「現在位置/総数」（例: 3/8,739 件）、未ジャンプなら総数のみ
        string count = _currentHitOrdinal > 0
            ? L.Format("SearchHitsCurrent", N(_currentHitOrdinal), N(s.SearchHits.Count))
            : L.Format("SearchHits", N(s.SearchHits.Count));
        _vm.SearchInfo = count + (s.SearchTruncated ? L["SearchTruncated"] : "");
    }

    private void OnActiveIndexProgress(object? sender, EventArgs e) => UpdateStatus();

    private void OnDataArrived(object? sender, EventArgs e)
        => Dispatcher.UIThread.Post(() =>
        {
            TextView.Refresh();
            // WASM: 未取得だった本文が届いたので、結果一覧の行も作り直して表示を埋める
            _filterResultsVm?.Rebuild();
        });

    // ── ファイルを開く（複数選択・D&D で一括追加）──────────────

    private async void OnOpenClick(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;

        // 圧縮ファイル（.gz/.zip）は開き方を選ばせる必要があるので、
        // パスが取れる head ではパスで受け取ってから分岐する
        if (App.DocumentOpener.SupportsPathPicking)
        {
            var paths = await App.DocumentOpener.PickPathsAsync(top);
            if (paths.Count > 0) await OpenPathsAsync(paths);
            return;
        }

        var sessions = await App.DocumentOpener.PickFilesAsync(top);
        AddSessions(sessions);
        foreach (var name in Utf32Rejected.TakePending())   // Web 版で断った UTF-32
            await NoticeAsync(Utf32Rejected.Message(name, Ja));
    }

    // ── 圧縮ファイルを開く ──
    //
    // gz/zip は「展開してから開く」か、差し込まれた変換で開くかを選ばせる。
    // 展開は基本機能——gunzip してから開く手作業を1クリックにするのが値打ち。

    /// <summary>
    /// 「変換して開く」の処理（呼び手が起動時に差し込む）。
    /// 戻り値は開いたタブ（失敗・中止なら null）。null のままなら選択肢はグレーアウト。
    /// </summary>
    public static Func<MainView, string, CompressedKind, Task<DocumentTabViewModel?>>? ConvertAndOpenHandler { get; set; }


    /// <summary>起動のときに開いている途中のファイル。同じ物が OS の合図で後から届いても、もう 1 つ開かない。</summary>
    private readonly System.Collections.Generic.List<string> _startupOpening = [];

    /// <summary>
    /// 起動のときに開くファイルから、重なりを除く（指示-20261208-04 の 1）。
    /// macOS は、起動の引数に付けたファイルを「開け」の合図でも届けるので、同じファイルが 2 回並ぶ。
    /// </summary>
    internal static System.Collections.Generic.List<string> DistinctPaths(System.Collections.Generic.IEnumerable<string> paths)
    {
        var list = new System.Collections.Generic.List<string>();
        foreach (string p in paths)
            if (!list.Exists(q => SamePath(q, p))) list.Add(p);
        return list;
    }

    /// <summary>
    /// OS から渡されたファイルを開く（Finder の「このアプリケーションで開く」・ドラッグ・open -a）。
    /// もう開いているファイルは、タブを増やさずにそのタブへ移る（指示-20261208-02 の 3）。
    /// </summary>
    internal async Task OpenFromOsAsync(System.Collections.Generic.IReadOnlyList<string> paths)
    {
        if (_vm is null) return;
        var fresh = new System.Collections.Generic.List<string>();
        UwView.ViewModels.DocumentTabViewModel? already = null;
        foreach (string path in paths)
        {
            if (_vm.Tabs.FirstOrDefault(t => SamePath(t.FilePath, path)) is { } open) already = open;
            else if (_startupOpening.Exists(p => SamePath(p, path))) continue;   // 起動の引数で開いている途中
            else if (!fresh.Exists(p => SamePath(p, path))) fresh.Add(path);
        }
        if (fresh.Count > 0) await OpenPathsAsync(fresh);
        else if (already is not null) _vm.ActiveTab = already;
    }

    /// <summary>パスをまとめて開く。圧縮ファイルは方式を尋ねてから開く。</summary>
    public async Task OpenPathsAsync(System.Collections.Generic.IReadOnlyList<string> paths)
    {
        DocumentTabViewModel? last = null;
        foreach (string path in paths)
        {
            // Word・Excel・PDF は文字を取り出して開く（v1.8.3.2。それまでは断っていた）。
            // .docx・.xlsx は中身が zip なので、zip の判定より先に見る
            if (OfficeDocumentFile.Probe(path) is { IsOffice: true } office)
            {
                last = await OpenOfficeAsync(path, office) ?? last;
                continue;
            }

            var probe = CompressedInput.Probe(path);

            if (probe.IsRejected)
            {
                // 黙って失敗させない。理由を出して次へ
                await NoticeAsync(CompressedOpenDialog.RejectMessage(probe.Reject,
                    System.IO.Path.GetFileName(path), CompressedFormats.NameOf(path)));
                continue;
            }

            if (probe.Kind == CompressedKind.Zip)
            {
                // zip は工程B（エントリ選択）まで開かない。gz の展開に入れると「壊れています」になる
                await NoticeAsync(CompressedOpenDialog.ZipNotSupportedMessage(
                    System.IO.Path.GetFileName(path)));
                continue;
            }

            last = probe.IsCompressed
                ? await OpenCompressedAsync(path, probe.Kind) ?? last
                : OpenPath(path) ?? last;
        }
        if (last is not null && _vm is not null) _vm.ActiveTab = last;
    }

    private async Task<DocumentTabViewModel?> OpenCompressedAsync(string path, CompressedKind kind)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return null;   // ブラウザ版は対象外
        string name = System.IO.Path.GetFileName(path);

        // 中身が UTF-32 なら、開き方を尋ねる前・展開する前に断る（頭だけを展開して見る。検査課 2026-10-24 §4-3）
        if (await Utf32Rejected.CompressedIsUtf32Async(path, kind))
        {
            await NoticeAsync(Utf32Rejected.Message(name, Ja));
            return null;
        }

        var method = await CompressedOpenDialog.AskAsync(owner, name, kind);
        if (method == CompressedOpenMethod.Cancel) return null;

        if (method == CompressedOpenMethod.Convert)
            return ConvertAndOpenHandler is null ? null : await ConvertAndOpenHandler(this, path, kind);

        return await ExpandAndOpenAsync(owner, path, name, kind);
    }

    /// <summary>圧縮（gz・bz2・xz・lzma・zstd）を平文に展開してから通常オープンする（§2A）。</summary>
    private async Task<DocumentTabViewModel?> ExpandAndOpenAsync(Window owner, string path, string name, CompressedKind kind)
    {
        string dst = kind == CompressedKind.Gzip
            ? CompressedInput.DerivePlainPath(path)
            : CompressedFormats.PlainPath(path, kind);

        // 既に同名の平文がある: 開き直すか展開し直すかを尋ねる（勝手に上書きしない）
        if (System.IO.File.Exists(dst))
        {
            bool reuse = await ConfirmDialog.AskAsync(owner,
                Ja ? "展開済みのファイルがあります" : "An expanded file already exists",
                Ja ? $"{System.IO.Path.GetFileName(dst)} が既にあります。そちらを開きますか？"
                   : $"{System.IO.Path.GetFileName(dst)} already exists. Open it instead?",
                Ja ? "それを開く" : "Open it",
                Ja ? "展開し直す" : "Expand again");
            if (reuse) return OpenPath(dst);
        }

        // 空き容量の事前チェック。展開後サイズは事前に分からない（gzip の ISIZE は
        // 4GB 超で mod 2^32 になるため使えない）ので、圧縮サイズ×4 を目安にする
        long guess = CompressedInput.GuessPlainSize(path);
        if (CompressedInput.FreeSpaceFor(dst) is { } free && guess > 0 && free < guess)
        {
            bool go = await ConfirmDialog.AskAsync(owner,
                Ja ? "空き容量が足りないかもしれません" : "Disk space may be short",
                CompressedOpenDialog.LowSpaceMessage(guess, free),
                Ja ? "続ける" : "Continue", Ja ? "やめる" : "Cancel");
            if (!go) return null;
        }

        using var cts = new System.Threading.CancellationTokenSource();
        double fraction = 0;
        BeginTaskProgress(
            Ja ? $"展開: {name}" : $"Expanding: {name}",
            () => (fraction, Ja ? "圧縮側の読み進み" : "read from the compressed file"),
            onCancel: cts.Cancel);

        try
        {
            long written = await CompressedInput.ExpandAsync(path, kind, dst,
                new Progress<double>(f => fraction = f), cts.Token);
            EndTaskProgress(Ja ? $"{written:N0} バイトに展開しました"
                               : $"Expanded to {written:N0} bytes");
            return OpenPath(dst);
        }
        catch (OperationCanceledException)
        {
            EndTaskProgress(Ja ? "中止しました" : "Cancelled");
            return null;
        }
        catch (InvalidDataException)
        {
            EndTaskProgress(Ja ? "最後まで読めませんでした" : "Could not read to the end");
            await NoticeAsync(CompressedOpenDialog.CorruptAfterExpandMessage(name, CompressedFormats.Name(kind)));
            return null;
        }
        catch (IOException ex)
        {
            EndTaskProgress(Ja ? "書き込みに失敗しました" : "Write failed");
            await NoticeAsync(Ja
                ? $"{name} を展開できませんでした（ディスクの空き容量不足かもしれません）。\n{ex.Message}"
                : $"Could not expand {name} (the disk may be full).\n{ex.Message}");
            return null;
        }
    }

    /// <summary>お知らせを1つ出す（確認ではないので選択肢は「閉じる」だけ）。</summary>
    private async Task NoticeAsync(string message)
    {
        if (CompressedOpenDialog.NoticeOverride is { } stub) { stub(message); return; }
        if (TopLevel.GetTopLevel(this) is not Window owner) { SetTransientStatus(message); return; }
        await ConfirmDialog.AskAsync(owner,
            Ja ? "開けません" : "Cannot open", message,
            Ja ? "閉じる" : "Close", Ja ? "閉じる" : "Close");
    }

    private DocumentTabViewModel? AddSessions(IEnumerable<DocumentSession> sessions)
    {
        if (_vm is null) return null;
        DocumentTabViewModel? last = null;
        foreach (var session in sessions)
        {
            var tab = new DocumentTabViewModel(session, t => _vm!.RequestClose(t));
            AttachBookmarkMemory(session);
            WatchExternalChanges(session);
            // 開いてから行索引ができるまでを測る（大きなファイルではここが一番待たされる）
            var watch = System.Diagnostics.Stopwatch.StartNew();
            session.IndexCompleted += (_, _) => OnIndexCompleted(tab, watch);
            _vm.Tabs.Add(tab);
            last = tab;
            RecordRecent(session.FilePath); // V1.1.1: 最近使ったファイル

            _ = session.BuildIndexAsync(); // 各タブ独立に背景索引
        }
        if (last is not null)
            _vm.ActiveTab = last;
        SaveSession();
        return last;
    }

    // ── V1.1.1: セッション復元・最近使ったファイル・お気に入り ─────────

    /// <summary>
    /// 設定に残すパス。Word・Excel・PDF は一時フォルダーの取り出した文字を開いているので、元のファイルに戻す
    ///（一時の .txt を残すと、元が変わっても古い取り出しを開き続け、一時フォルダーが消えると無効になる。2026-10-10 レビュー指摘）。
    /// </summary>
    private static string PersistedPath(string path) => Services.OfficeTextCache.OriginalOf(path) ?? path;

    private void RecordRecent(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        UwView.App.Settings.PushRecentFile(PersistedPath(path), DateTime.UtcNow.Ticks);
        UwView.App.Settings.Save();
        _vm?.RefreshStartLists();
    }

    /// <summary>現在のタブ群を LastSession として保存（前回スクロール位置も記録）。</summary>
    private void SaveSession()
    {
        if (_vm is null) return;
        var s = new Services.SessionState { ActiveIndex = Math.Max(0, _vm.Tabs.IndexOf(_vm.ActiveTab!)) };
        foreach (var tab in _vm.Tabs)
        {
            if (string.IsNullOrEmpty(tab.FilePath)) continue; // Browser Blob 等は復元不可
            s.Docs.Add(new Services.OpenDoc
            {
                Path = PersistedPath(tab.FilePath),
                LastTopLine = tab.Session.TopLine,
                LastTopOffset = TopOffsetOf(tab.Session), // 復元の主キー（索引不要で戻せる）
            });
        }
        UwView.App.Settings.LastSession = s.Docs.Count > 0 ? s : null;
        UwView.App.Settings.Save();
    }

    /// <summary>
    /// セッションの「画面先頭行のバイトオフセット」を得る（復元用）。
    /// 行モードは索引経由で行→オフセットに変換、ページモードはそのまま。
    /// </summary>
    private static long TopOffsetOf(DocumentSession s)
    {
        try
        {
            if (s.Mode == ViewMode.Line && s.IsIndexed)
                return s.Document.LineStartOffset(s.TopLine);
        }
        catch { /* 索引不整合時はページ位置で代替 */ }
        return s.TopByteOffset;
    }

    /// <summary>パス1件を開いてタブに追加（Recent/Favorites/復元用）。開けなければ null。</summary>
    private DocumentTabViewModel? OpenPath(string path)
    {
        if (Utf32Rejected.FileIsUtf32(path))
        {
            // UTF-32 は扱わない。黙って失敗させず、理由を出す（オーナー指示 2026-10-24）
            _ = NoticeAsync(Utf32Rejected.Message(System.IO.Path.GetFileName(path), Ja));
            return null;
        }
        if (UwView.App.DocumentOpener.OpenLocalPath(path) is not { } session) return null;
        return AddSessions(new[] { session });
    }

    /// <summary>スタート画面/一覧からのオープン要求。欠損は通知して間引く。</summary>
    private void OpenFromList(string path)
    {
        if (!System.IO.File.Exists(path))
        {
            UwView.App.Settings.PruneMissing();
            UwView.App.Settings.Save();
            _vm?.RefreshStartLists();
            SetTransientStatus(L.Format("FileMissing", System.IO.Path.GetFileName(path)));
            return;
        }
        _ = OpenPathsAsync(new[] { path });
    }

    /// <summary>アクティブタブのお気に入りを切替。</summary>
    private void ToggleFavorite()
    {
        if (_vm?.ActiveTab?.FilePath is not { Length: > 0 } path) return;
        UwView.App.Settings.ToggleFavorite(PersistedPath(path));
        UwView.App.Settings.Save();
        _vm.RefreshStartLists();
        UpdateFavoriteButton();
    }

    private void UpdateFavoriteButton()
    {
        bool fav = _vm?.ActiveTab?.FilePath is { Length: > 0 } p && UwView.App.Settings.IsFavorite(PersistedPath(p));
        _suppressFavApply = true;
        FavoriteToggle.IsChecked = fav;
        _suppressFavApply = false;
        FavoriteToggle.IsEnabled = _vm?.ActiveTab?.FilePath is { Length: > 0 };
    }

    private DispatcherTimer? _noticeTimer;

    /// <summary>ステータスバーへ一時通知（数秒で消える）。</summary>
    private void SetTransientStatus(string text)
    {
        if (_vm is null) return;
        _vm.Notice = text;
        _noticeTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _noticeTimer.Stop();
        _noticeTimer.Tick -= OnNoticeTick;
        _noticeTimer.Tick += OnNoticeTick;
        _noticeTimer.Start();
    }

    private void OnNoticeTick(object? sender, EventArgs e)
    {
        _noticeTimer?.Stop();
        if (_vm is not null) _vm.Notice = "";
    }

    /// <summary>起動シーケンス: ファイル指定があればそれのみ、無ければ前回セッションの復元を確認。</summary>
    public async void RunStartup(string[] fileArgs)
    {
        // uvf -open '*.log' 語: 複数ファイルの結果を受けて開く（ファイル指定・前回の復元より先）
        if (UwView.App.PendingCliMulti is { } multi)
        {
            UwView.App.PendingCliMulti = null;
            await StartMultiAsync(multi);
            return;
        }

        var existing = DistinctPaths(fileArgs.Where(System.IO.File.Exists));
        if (existing.Count > 0)
        {
            _startupOpening.AddRange(existing);
            try { await OpenPathsAsync(existing); } // 指定ファイルのみ・確認なし・復元しない（§2-3）
            finally { _startupOpening.Clear(); }
            // uvf -open から検索パターンが来ていれば、開いたファイルで検索まで行う
            if (UwView.App.PendingCliSearch is { } pattern)
            {
                UwView.App.PendingCliSearch = null;
                string? hits = UwView.App.PendingCliHits;
                string? opts = UwView.App.PendingCliOptions;
                UwView.App.PendingCliHits = null;
                UwView.App.PendingCliOptions = null;
                await SearchFromCliAsync(pattern, hits, opts);
            }
            return;
        }

        var last = UwView.App.Settings.LastSession;
        if (!UwView.App.Settings.RestoreSession || last is null || last.Docs.Count == 0) return;

        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        bool restore = await ConfirmDialog.AskAsync(owner,
            L["RestoreTitle"], L.Format("RestorePrompt", N(last.Docs.Count)),
            L["RestoreYes"], L["RestoreNo"]);
        if (!restore) return; // キャンセル: LastSession は保持し次回また尋ねる

        int missing = 0;
        DocumentTabViewModel? active = null;
        for (int i = 0; i < last.Docs.Count; i++)
        {
            var d = last.Docs[i];
            if (!System.IO.File.Exists(d.Path)) { missing++; continue; }
            // Word・Excel・PDF は元のファイルで残してあるので、取り出して開く（取り出し済みならすぐ）
            var tab = OfficeDocumentFile.Probe(d.Path) is { IsOffice: true } office
                ? await OpenOfficeAsync(d.Path, office)
                : OpenPath(d.Path);
            if (tab is not null)
            {
                RestorePosition(tab, d); // 前回位置へ（バイト位置基準＝索引を待たない）
                if (i == last.ActiveIndex) active = tab;
            }
        }
        if (active is not null) _vm!.ActiveTab = active;
        if (missing > 0)
            SetTransientStatus(L.Format("RestoreMissing", N(last.Docs.Count), N(missing)));
    }

    /// <summary>索引完了後に適用する復元行（旧設定＝バイト位置未記録のときのみ使用）。</summary>
    private readonly Dictionary<DocumentTabViewModel, long> _pendingRestoreLine = new();

    /// <summary>
    /// 復元位置を適用する。開いた直後はページモード（索引なし）なので、
    /// バイト位置を入れておけば即座に前回位置付近が表示され、索引完了時の
    /// 行モード昇格で <c>OffsetToLineIndex</c> により正しい行番号へ引き継がれる。
    /// </summary>
    private void RestorePosition(DocumentTabViewModel tab, Services.OpenDoc d)
    {
        var s = tab.Session;
        if (d.LastTopOffset > 0)
        {
            var doc = s.Document;
            long max = Math.Max(0, doc.Length - 1);
            long top = doc.AlignToLineStart(Math.Min(d.LastTopOffset, max));
            if (top >= doc.Length && doc.Length > 0)      // ファイルが縮んだ等: 末尾行を表示
                top = doc.PreviousLineStart(doc.Length);
            s.TopByteOffset = top;
            if (s.Mode == ViewMode.Line && s.IsIndexed)   // 既に索引済み（再オープン等）
                s.TopLine = doc.OffsetToLineIndex(top);
        }
        else if (d.LastTopLine > 0)
        {
            // 旧設定にはバイト位置が無いので、索引完了後に行番号で適用する
            _pendingRestoreLine[tab] = d.LastTopLine;
        }
    }

    private void OnIndexCompleted(DocumentTabViewModel tab, System.Diagnostics.Stopwatch watch)
    {
        watch.Stop();
        OperationLog.Record(Ja ? "開く" : "Open", watch.Elapsed,
            tab.Session.Index is { } ix
                ? (Ja ? $"{ix.TotalLines:N0} 行" : $"{ix.TotalLines:N0} lines")
                : null);

        // 旧設定からの復元（行番号）は索引完了後にだけ適用できる
        if (_pendingRestoreLine.Remove(tab, out long line) && tab.Session.Index is { } idx)
            tab.Session.TopLine = Math.Clamp(line, 0, Math.Max(0, idx.TotalLines - 1));

        if (_vm?.ActiveTab == tab)
        {
            TextView.Refresh(); // ページモード→行モード昇格を反映
            UpdateStatus();
        }
    }

    // ── タブを閉じる（Dispose で mmap 解放）────────────────────

    private async void OnCloseTabRequested(object? sender, DocumentTabViewModel tab)
    {
        if (_vm is null) return;
        int idx = _vm.Tabs.IndexOf(tab);
        bool wasActive = _vm.ActiveTab == tab;
        _vm.Tabs.Remove(tab);
        ForgetMultiTab(tab);

        if (wasActive)
        {
            _vm.ActiveTab = _vm.Tabs.Count > 0
                ? _vm.Tabs[Math.Min(idx, _vm.Tabs.Count - 1)]
                : null;
            if (_vm.ActiveTab is null)
            {
                TextView.Session = null;
                UpdateStatus();
                UpdateFavoriteButton();
            }
        }
        SaveSession(); // V1.1.1: タブ構成の変化を記録
        await tab.DisposeAsync();
    }

    // ── ドラッグ&ドロップ ─────────────────────────────────────

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        var files = e.DataTransfer.TryGetFiles();
        if (files is null) return;
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count == 0) return;

        // ブラウザ版はパスを持てないので、従来どおりセッションを直接作る
        if (!App.DocumentOpener.SupportsPathPicking)
        {
            AddSessions(paths.Select(App.DocumentOpener.OpenLocalPath).OfType<DocumentSession>().ToList());
            return;
        }
        await OpenPathsAsync(paths);   // 圧縮ファイルなら方式を尋ねる
    }

    // ── 文字コード手動切替（索引再構築なし §4.6）──────────────

    private void OnEncodingChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressEncodingApply || _vm?.ActiveTab is not { } tab || _vm.SelectedEncoding is null) return;
        tab.SelectedEncoding = _vm.SelectedEncoding.Choice;
        tab.Session.SetEncoding(ResolveEncoding(tab.Session.DetectedEncoding, tab.SelectedEncoding));
        UpdateEncodingInfo();
        TextView.Refresh();
    }

    private static Encoding ResolveEncoding(DetectedEncoding detected, EncodingChoice choice) => choice switch
    {
        EncodingChoice.Auto => detected.Encoding,
        EncodingChoice.Utf8 or EncodingChoice.Utf8Bom => new UTF8Encoding(false),
        EncodingChoice.ShiftJis => EncodingDetector.ShiftJis,
        EncodingChoice.EucJp => EncodingDetector.EucJp,
        EncodingChoice.Utf16Le => Encoding.Unicode,
        EncodingChoice.Utf16Be => Encoding.BigEndianUnicode,
        _ => detected.Encoding
    };

    // ── ジャンプ ──────────────────────────────────────────────

    private void OnJumpClick(object? sender, RoutedEventArgs e)
    {
        if (_vm?.ActiveTab is not { } tab) return;
        var doc = tab.Session.Document;
        var text = (_vm.JumpText ?? "").Trim();
        if (text.Length == 0) return;

        if (text.EndsWith('%'))
        {
            if (double.TryParse(text.TrimEnd('%').Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
                TextView.JumpToPercent(pct / 100.0);
        }
        else if (TextView.Mode == ViewMode.Line &&
                 long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var line))
        {
            TextView.JumpToLineCentered(line - 1); // 中央寄せ＋その行を強調（検索移動と同じ）
        }
        else if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var off))
        {
            TextView.JumpToPercent(doc.Length > 0 ? (double)off / doc.Length : 0); // ページモードはバイト位置扱い
        }
        TextView.Focus();
    }

    // ── ステータス更新 ────────────────────────────────────────

    private static Localizer L => Localizer.Instance;
    private static string N(long n) => n.ToString("N0", L.Culture);

    private void UpdateEncodingInfo()
    {
        if (_vm?.ActiveTab is not { } tab) { if (_vm is not null) _vm.EncodingInfo = ""; return; }
        var name = tab.Session.Document.Encoding.WebName;
        _vm.EncodingInfo = tab.SelectedEncoding == EncodingChoice.Auto
            ? L.Format("EncodingInfoAuto", name, tab.Session.DetectedEncoding.DisplayName)
            : L.Format("EncodingInfoManual", name);
    }

    private void UpdateStatus()
    {
        if (_vm is null) return;
        if (_vm.ActiveTab is not { } tab)
        {
            _vm.ModeInfo = ""; _vm.PositionInfo = ""; _vm.EncodingInfo = "";
            _vm.IsIndexing = false; _vm.IndexProgress = 0;
            return;
        }

        var s = tab.Session;
        _vm.IsIndexing = s.IsIndexing;
        _vm.IndexProgress = s.IndexProgress;

        // ブラウザ版は索引を作っている間、縦スクロールバーを使えなくする（9.23修正:
        // 開いている最中に操作すると止まる）。索引がまだ無いので、任意の位置へ飛ぼうとすると
        // その都度ファイルを読みに行くことになり、WASM では固まって見える
        if (OperatingSystem.IsBrowser())
        {
            VScroll.IsEnabled = !s.IsIndexing;
            ToolTip.SetTip(VScroll, s.IsIndexing
                ? L["ScrollDisabledWhileIndexing"]
                : null);
        }

        if (TextView.Mode == ViewMode.Line && TextView.TotalLines is { } total)
        {
            _vm.ModeInfo = L["ModeLine"];
            _vm.PositionInfo = L.Format("PositionLine", N(total), N(TextView.TopLine + 1));
        }
        else
        {
            _vm.ModeInfo = L["ModePage"];
            _vm.PositionInfo = L.Format("PositionPage",
                (TextView.Percent * 100).ToString("0.0", L.Culture), N(TextView.TopByteOffset / 1024));
        }

        // 行選択の状態（選択行数・保存進捗）をステータスへ追記
        if (TextView.SelectionInfo is { } selInfo)
            _vm.PositionInfo += (Ja ? "　" : "  ") + selInfo;
    }

    // ── UI 言語切替（§販売戦略 §4）────────────────────────────

    private void OnLanguageChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_vm?.SelectedLanguage is not { } lang) return;
        L.SetLanguage(lang.Code);
        App.Settings.Language = lang.Code;
        App.Settings.Save();

        // 文字コード「自動」ラベルを言語に追従（他は universal 名なので不変）
        _suppressEncodingApply = true;
        bool autoSelected = _vm.SelectedEncoding?.Choice == EncodingChoice.Auto;
        _vm.EncodingOptions[0] = new EncodingOption(EncodingChoice.Auto, L["EncodingAuto"]);
        if (autoSelected) _vm.SelectedEncoding = _vm.EncodingOptions[0];
        _suppressEncodingApply = false;

        // 動的文字列（コード生成分）を今の言語で作り直す
        _vm.RaiseFilePathChanged();
        OperationLog.Clear();          // 記録は「そのとき表示していた言語」の文字列なので持ち越さない
        UpdateEncodingInfo();
        UpdateSearchInfo();
        UpdateStatus();
    }
}
