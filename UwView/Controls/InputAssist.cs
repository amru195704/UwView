using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace UwView.Controls;

/// <summary>
/// 文字の入力欄の「×」（消す）ボタンと、以前の入力の一覧（指示-20261223-01）。
///
/// - 「×」は欄に文字があるときだけ欄の中の右端に出す。押すとその欄だけが空になり、カーソルは欄に残る
///   （空にするのは手で全部消したときと同じ。絞り込みの欄はそのまま全部の表示に戻る）。
/// - 一覧は欄の下に出す小さな枠で作る。欄の入力（カーソル）を奪わないので、日本語の変換の邪魔をしない。
///   欄を押すと開き、打つと候補が絞られ、新しい順・同じ物は 1 つ。選ぶと欄に入る。
/// - 覚えるのは実際に使った時だけ（<see cref="Remember(Control)"/>。Enter・欄から離れた時を選べる）。1 文字ごとには覚えない。
///   欄の種類ごとに分けて、設定と同じフォルダの input-history.json に残す。上限 20 件、壊れたファイルは写して空から始める。
/// - ライセンスキーの欄には <see cref="AddClear"/> だけを使う（覚えない・保存しない）。
///   ほかの欄にキーの形の文字が入っていても覚えない（<see cref="LooksLikeKey"/>。読み込んだ履歴からも外し、壊れたファイルの写しでは伏せる）。
/// - 日本語の変換中（未確定の文字があるとき）は、↓↑・Enter・Esc を一覧に取らせない（変換の操作のまま）。
/// - 複数行の欄では、↓↑・Enter は欄の働き（行の移動・改行）のまま。一覧からはクリックで選ぶ。
/// - 書く前にファイルを読み直して合わせる（同時に動いているもう一方が足した物を消さない）。
///
/// </summary>
public static class InputAssist
{
    /// <summary>覚える時。</summary>
    [Flags]
    public enum RememberOn
    {
        /// <summary>呼び出し側が <see cref="Remember(Control)"/> を呼んだ時だけ（実行のボタンなど）。</summary>
        Explicit = 0,
        /// <summary>欄で Enter を押した時。</summary>
        Enter = 1,
        /// <summary>欄から離れた時（打つたびに効く絞り込みの欄）。</summary>
        LostFocus = 2,
    }

    /// <summary>一覧の上限（置換の履歴と同じ）。</summary>
    public const int Limit = 20;

    /// <summary>履歴を置くフォルダ（起動時に各アプリが設定のフォルダを入れる）。null なら覚えない。</summary>
    public static Func<string?> Folder { get; set; } = () =>
    {
        if (OperatingSystem.IsBrowser()) return null;   // Web 版は覚えない（置き場所が無い）
        try { return Path.GetDirectoryName(UwView.Services.AppSettings.FilePath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    };

    /// <summary>文言の言語（日本語なら true）。</summary>
    public static Func<bool> Japanese { get; set; } = () => UwView.Core.SiteLinks.IsJapanese();

    /// <summary>
    /// 画面を開いたまま言語を替えたときに知らせる口（受け取った処理を登録し、返す物を Dispose すると外す）。
    /// null なら、窓を開き直したときにだけ文が替わる。
    /// </summary>
    public static Func<Action, IDisposable>? WatchLanguage { get; set; } = act =>
    {
        // 画面の言語（Localizer）が替わったら、「×」の文を替える
        System.ComponentModel.PropertyChangedEventHandler h = (_, _) => act();
        UwView.Localization.Localizer.Instance.PropertyChanged += h;
        return new Unwatch(() => UwView.Localization.Localizer.Instance.PropertyChanged -= h);
    };

    /// <summary>
    /// 製品が決める「覚えない物」（欄の種類・値）。当たる物は覚えず、読み込んだ履歴からも外す（例: コマンドの窓の license の行）。
    /// </summary>
    public static Func<string, string, bool>? Skip { get; set; }

    private static bool Excluded(string kind, string text) => LooksLikeKey(text) || Skip?.Invoke(kind, text) == true;

    private static string T(string ja, string en) => Japanese() ? ja : en;

    private sealed class Attached
    {
        public TextBox? Box;              // 一覧を付ける TextBox（AutoCompleteBox なら null）
        public required Control Owner;   // TextBox か AutoCompleteBox
        public Button? Clear;
        public string? Kind;
        public Popup? Popup;
        public StackPanel? List;
        public ScrollViewer? Scroll;
        public List<string> Shown = [];
        public int Selected = -1;
        public bool Setting;           // 一覧から入れている間（絞り直さない）
        public string? Chosen;         // 一覧から入れた文字。欄を押す・文字を変える・ほかの欄へ移るまで、一覧を開き直さない
        public Func<string, string>? ToStored;   // 覚える形にする（複数行を 1 行に、など）
        public Func<string, string>? FromStored; // 欄に戻す形にする
    }

    private static readonly ConditionalWeakTable<Control, Attached> s_attached = new();

    // ---------------------------------------------------------------- 「×」

    /// <summary>
    /// 欄に「×」を付ける（<see cref="TextBox"/> か <see cref="AutoCompleteBox"/>）。
    /// <paramref name="onCleared"/> は空にした後に呼ぶ（欄の文字が変わったときの処理とは別に、すぐ反映したい物）。
    /// </summary>
    public static void AddClear(Control box, Action? onCleared = null)
    {
        if (box is not (TextBox or AutoCompleteBox))
            throw new ArgumentException("TextBox か AutoCompleteBox だけに付けられます", nameof(box));
        var a = Get(box);
        if (a.Clear is not null) return;
        var owner = box;
        var button = new Button
        {
            Name = (owner.Name is { Length: > 0 } n ? n : "Input") + "Clear",
            Content = new TextBlock { Text = "×", FontSize = 14, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center },
            Padding = new Thickness(5, 0), MinWidth = 0, MinHeight = 0,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Stretch, Opacity = 0.65,
            Focusable = false, IsTabStop = false, Cursor = new Cursor(StandardCursorType.Hand),
            IsVisible = !string.IsNullOrEmpty(TextOf(box)),
        };
        a.Clear = button;
        void Texts()
        {
            string tip = T("入力を消す", "Clear");
            ToolTip.SetTip(button, tip);
            AutomationProperties.SetName(button, tip);
        }
        Texts();
        IDisposable? watch = null;
        button.AttachedToVisualTree += (_, _) =>
        {
            Texts();   // 言語を替えた後に窓を作り直したとき
            watch?.Dispose();
            watch = WatchLanguage?.Invoke(() => Dispatcher.UIThread.Post(Texts));   // 開いたまま替えたとき
        };
        button.DetachedFromVisualTree += (_, _) => { watch?.Dispose(); watch = null; };
        button.Click += (_, e) =>
        {
            e.Handled = true;
            Close(a);
            if (owner is AutoCompleteBox ac) ac.Text = ""; else ((TextBox)owner).Text = "";
            owner.Focus();
            onCleared?.Invoke();
        };
        void Update() => button.IsVisible = !string.IsNullOrEmpty(TextOf(owner)) && !(owner is TextBox { IsReadOnly: true });
        // 文字が替わったらすぐ（TextChanged は後で鳴る版がある）。読むだけに替わったときも
        owner.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty || e.Property == AutoCompleteBox.TextProperty || e.Property == TextBox.IsReadOnlyProperty) Update();
        };
        Host(a).Children.Insert(0, button);
    }

    private static string? TextOf(Control c) => c is AutoCompleteBox ac ? ac.Text : ((TextBox)c).Text;

    private static Attached Get(Control owner)
    {
        if (!s_attached.TryGetValue(owner, out var a))
        {
            a = new Attached { Owner = owner, Box = owner as TextBox };
            s_attached.Add(owner, a);
        }
        return a;
    }

    /// <summary>欄の中の右端の置き場（「×」と一覧の枠）。AutoCompleteBox は自分の置き場を中の欄に渡す。</summary>
    private static StackPanel Host(Attached a)
    {
        object? now = a.Owner is AutoCompleteBox ac ? ac.InnerRightContent : ((TextBox)a.Owner).InnerRightContent;
        if (now is StackPanel { Name: "InputAssistHost" } p) return p;
        var host = new StackPanel { Name = "InputAssistHost", Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Stretch };
        if (a.Owner is AutoCompleteBox acb) acb.InnerRightContent = host; else ((TextBox)a.Owner).InnerRightContent = host;
        return host;
    }

    // ---------------------------------------------------------------- 以前の入力

    /// <summary>
    /// 欄に「×」と以前の入力の一覧を付ける（<see cref="TextBox"/> だけ。<see cref="AutoCompleteBox"/> は自分の一覧を使う）。
    /// <paramref name="kind"/> は覚える欄の種類（同じ種類の欄は一覧を共にする）。
    /// </summary>
    public static void AddHistory(TextBox box, string kind, RememberOn on = RememberOn.Explicit, Action? onCleared = null,
                                  Func<string, string>? toStored = null, Func<string, string>? fromStored = null)
    {
        AddClear(box, onCleared);
        var a = Get(box);
        a.Kind = kind;
        a.ToStored = toStored;
        a.FromStored = fromStored;

        a.List = new StackPanel { Name = "InputHistoryList" };
        a.Scroll = new ScrollViewer
        {
            Content = a.List, MaxHeight = 260, Focusable = false,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        var frame = new Border
        {
            Child = a.Scroll, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(0, 2),
        };
        frame.Bind(Border.BackgroundProperty, frame.GetResourceObservable("SystemControlBackgroundAltHighBrush"));
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        a.Popup = new Popup
        {
            Name = (box.Name is { Length: > 0 } n ? n : "Input") + "History",
            Child = frame, PlacementTarget = box, Placement = PlacementMode.BottomEdgeAlignedLeft,
            IsLightDismissEnabled = false, Focusable = false,
        };
        Host(a).Children.Add(a.Popup);

        // 一覧から選んだ後（a.Chosen）は、フォーカスが戻っても開き直さない。開くかどうかは、鳴った時ではなく開く時に見る
        // （実際の窓では一覧が別の窓なので、選んだ時に欄がいったんフォーカスを失い、戻る。戻る順番には頼らない）
        void OpenSoon() => Dispatcher.UIThread.Post(() =>
        {
            if (a.Chosen is null && (box.IsFocused || box.IsKeyboardFocusWithin)) Open(a, false);
        }, DispatcherPriority.Background);
        box.GotFocus += (_, _) => OpenSoon();
        box.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (e.Source is Visual v && a.Clear is { } c && (v == c || c.IsVisualAncestorOf(v))) return;
            a.Chosen = null;   // 欄を押し直したら、また開く
            OpenSoon();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        box.TextChanged += (_, _) =>
        {
            if (a.Setting) return;
            if (a.Chosen is not null && (box.Text ?? "") == a.Chosen) return;   // 選んで入れた分が後で鳴った（版による）
            a.Chosen = null;   // 文字を打った・消した
            if (box.IsFocused || box.IsKeyboardFocusWithin) Open(a, true); else Close(a);
        };
        box.LostFocus += (_, _) =>
        {
            Close(a);
            // 同じ窓のほかの欄へ移ったなら、選んだ印を外す（一覧の窓へ移っただけのときは外さない）
            Dispatcher.UIThread.Post(() =>
            {
                if (TopLevel.GetTopLevel(box) is { } top && top.FocusManager?.GetFocusedElement() is Visual f
                    && f != box && !box.IsVisualAncestorOf(f) && TopLevel.GetTopLevel(f) == top)
                    a.Chosen = null;
            }, DispatcherPriority.Background);
            if (on.HasFlag(RememberOn.LostFocus)) Remember(box);
        };
        box.DetachedFromVisualTree += (_, _) => Close(a);
        box.AddHandler(InputElement.KeyDownEvent, (_, e) => OnKey(a, e, on), RoutingStrategies.Tunnel);
    }

    /// <summary>日本語などの変換中（未確定の文字がある）か。</summary>
    internal static bool Composing(TextBox box) =>
        box.GetVisualDescendants().OfType<TextPresenter>().Any(p => !string.IsNullOrEmpty(p.PreeditText));

    private static void OnKey(Attached a, KeyEventArgs e, RememberOn on)
    {
        // 変換中のキーは変換のもの（一覧に取らせない・覚えない）
        if (e.Key == Key.ImeProcessed || (a.Box is { } tb && Composing(tb))) return;
        bool open = a.Popup?.IsOpen == true && a.Shown.Count > 0;
        if (a.Box?.AcceptsReturn == true)
        {
            // 複数行の欄: ↓↑・Enter は行の移動・改行のまま。一覧はクリックで選ぶ（知らないうちに中身を置き換えない）
            if (e.Key == Key.Escape && a.Popup?.IsOpen == true) { Close(a); e.Handled = true; }
            return;
        }
        switch (e.Key)
        {
            case Key.Down when open:
                Select(a, Math.Min(a.Selected + 1, a.Shown.Count - 1)); e.Handled = true; break;
            case Key.Up when open:
                Select(a, Math.Max(a.Selected - 1, 0)); e.Handled = true; break;
            case Key.Down when a.Popup is not null && a.Popup.IsOpen == false && a.Kind is not null:
                a.Chosen = null; Open(a, false); if (a.Popup.IsOpen) { Select(a, 0); e.Handled = true; } break;
            case Key.Escape when a.Popup?.IsOpen == true:
                Close(a); e.Handled = true; break;
            case Key.Enter when open && a.Selected >= 0:
                // 一覧で選んでいる物を入れるだけ（もう一度 Enter で実行）
                Put(a, a.Shown[a.Selected]); e.Handled = true; break;
            case Key.Enter:
                Close(a);
                if (on.HasFlag(RememberOn.Enter)) Remember(a.Owner);
                break;
        }
    }

    private static void Open(Attached a, bool filter)
    {
        if (a.Box is null) return;
        if (a.Popup is null || a.List is null || a.Kind is null) return;
        if (a.Box.IsReadOnly || !a.Box.IsEffectivelyEnabled) { Close(a); return; }
        string text = a.Box.Text ?? "";
        var all = Items(a.Kind).Select(s => a.FromStored?.Invoke(s) ?? s).ToList();
        // 欄を押しただけなら全部、打っている間は含む物だけ（大小は区別しない）。今の文字と同じ物だけなら出さない。
        var shown = filter && text.Length > 0
            ? all.Where(s => Display(s).Contains(Display(text), StringComparison.OrdinalIgnoreCase)).ToList()
            : all;
        if (shown.Count == 0 || (shown.Count == 1 && shown[0] == text)) { Close(a); return; }
        a.Shown = shown;
        a.Selected = -1;
        a.List.Children.Clear();
        double width = Math.Max(a.Box.Bounds.Width, 160);
        for (int i = 0; i < shown.Count; i++)
        {
            int k = i;
            var row = new Border
            {
                Padding = new Thickness(8, 3), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand),
                Child = new TextBlock { Text = Display(shown[i]), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = width - 18 },
            };
            AutomationProperties.SetName(row, Display(shown[i]));
            row.PointerEntered += (_, _) => Highlight(a, k);   // 色だけ（Enter で入るのは ↓↑ で選んだ物だけ）
            row.PointerExited += (_, _) => Highlight(a, a.Selected);
            row.PointerPressed += (_, e) => { e.Handled = true; Put(a, a.Shown[k]); };
            a.List.Children.Add(row);
        }
        a.Popup.MinWidth = width;
        a.Popup.MaxWidth = Math.Max(width, 420);
        a.Popup.IsOpen = true;
    }

    /// <summary>一覧に出す 1 行の形（複数行は「 ; 」でつなぐ）。</summary>
    private static string Display(string s) => s.Contains('\n')
        ? string.Join(" ; ", s.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        : s;

    private static void Select(Attached a, int index)
    {
        if (a.List is null) return;
        a.Selected = index;
        Highlight(a, index);
        if (index >= 0 && index < a.List.Children.Count) a.List.Children[index].BringIntoView();
    }

    private static void Highlight(Attached a, int index)
    {
        if (a.List is null) return;
        for (int i = 0; i < a.List.Children.Count; i++)
        {
            if (a.List.Children[i] is not Border b) continue;
            if (i == index) b.Bind(Border.BackgroundProperty, b.GetResourceObservable("SystemControlHighlightListLowBrush"));
            else { b.ClearValue(Border.BackgroundProperty); b.Background = Brushes.Transparent; }
        }
    }

    private static void Put(Attached a, string text)
    {
        if (a.Box is null) return;
        a.Chosen = text;   // 選んだら閉じたまま（フォーカスが戻っても・文字の知らせが後で鳴っても開き直さない）
        a.Setting = true;
        try
        {
            a.Box.Text = text;
            a.Box.CaretIndex = text.Length;
        }
        finally { a.Setting = false; }
        Close(a);
        a.Box.Focus();
    }

    private static void Close(Attached a)
    {
        if (a.Popup is { IsOpen: true } p) p.IsOpen = false;
        a.Selected = -1;
    }

    /// <summary>欄の今の文字を覚える（実行した時に呼ぶ）。空・空白だけは覚えない。</summary>
    public static void Remember(Control box)
    {
        if (!s_attached.TryGetValue(box, out var a) || a.Kind is null || a.Box is null) return;
        string text = a.Box.Text ?? "";
        if (string.IsNullOrWhiteSpace(text)) return;
        Push(a.Kind, a.ToStored?.Invoke(text) ?? text);
    }

    // ---------------------------------------------------------------- キーの形

    // 自前のキー（YUVG・YUVGE・YUVC・YUDC・YUGC と試用の T）と、Polar・固定の試用キー（頭の Y の無い形）。
    // 頭の後ろに「-」で区切った英数字 3 字以上の組が 2 つ以上。前後が英数字・「-」でなく、前は「.」でもない。
    // 後ろの「.」は、すぐ後に英数字が続く（拡張子の形）ときだけキーではないとする。数字だけの組もキーとみなす（守りを優先）。
    private static readonly Regex s_keyShape = new(
        @"(?<![A-Za-z0-9.\-])Y?(?:UVGE|UVG|UVC|UDC|UGC)T?(?:-[A-Za-z0-9]{3,}){2,}(?![A-Za-z0-9\-])(?!\.[A-Za-z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    /// <summary>キー（追加機能キー・試用キー）の形の文字を含むか。含む値は、どの欄でも覚えない。</summary>
    public static bool LooksLikeKey(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        try { return s_keyShape.IsMatch(text); }
        catch (RegexMatchTimeoutException) { return true; }   // 判定できない物は覚えない方へ
    }

    // 壊れたファイルを写して残す前に伏せる、広めの形（覚えるかどうかの判定とは別）。前後の文字の条件を付けず、
    // 頭の後に「-」と英数字が続けば、組が 1 つでも・短くても（途中で切れていても）、続く英数字と「-」を全部伏せる。
    // JSON の書き方の「\u002d」（「-」）も「-」とみなす。キーでない物まで伏せてもよい（写しなので守りを優先）。
    private static readonly Regex s_keyLoose = new(
        @"Y?(?:UVGE|UVG|UVC|UDC|UGC)T?(?:-|\\u002[dD])[A-Za-z0-9](?:[A-Za-z0-9]|-|\\u002[dD])*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(500));

    /// <summary>壊れたファイルに、キーかもしれない所（広めの形）が残っているか。判定できなければ残っているとみなす。</summary>
    internal static bool MayHoldKey(string text)
    {
        try { return s_keyLoose.IsMatch(text); }
        catch (RegexMatchTimeoutException) { return true; }
    }

    /// <summary>キーかもしれない所（広めの形）を「*」に替える（壊れたファイルを写して残す前に）。</summary>
    internal static string MaskKeys(string text)
    {
        try { return s_keyLoose.Replace(text, m => new string('*', m.Length)); }
        catch (RegexMatchTimeoutException) { return new string('*', text.Length); }
    }

    /// <summary>まとめて覚える。</summary>
    public static void Remember(params Control[] boxes)
    {
        foreach (var b in boxes) Remember(b);
    }

    // ---------------------------------------------------------------- 保存

    private static Dictionary<string, List<string>>? s_items;
    private static string? s_loadedFrom;

    private static string? FilePath => Folder() is { Length: > 0 } d ? Path.Combine(d, "input-history.json") : null;

    /// <summary>種類ごとの一覧（新しい順）。</summary>
    public static IReadOnlyList<string> Items(string kind) =>
        Load().TryGetValue(kind, out var list) ? list.Where(s => !Excluded(kind, s)).ToList() : [];

    private static Dictionary<string, List<string>> Load()
    {
        string? path = FilePath;
        if (s_items is not null && s_loadedFrom == path) return s_items;
        s_loadedFrom = path;
        bool hadKeys = false;
        s_items = path is null ? [] : ReadFile(path, out hadKeys);
        if (path is not null && hadKeys) Save(path, null, null);   // 読んだ履歴にキーの形があれば、ファイルからも消す
        return s_items;   // 壊れていても履歴なしで動く（本質的な機能ではない）
    }

    /// <summary>ファイルを読む（キーの形の物・空・重複は外す）。読めなければ空。壊れていれば次の保存で写す印を付ける。</summary>
    private static Dictionary<string, List<string>> ReadFile(string path, out bool hadKeys)
    {
        hadKeys = false;
        var items = new Dictionary<string, List<string>>();
        try
        {
            if (!UwView.Core.SmallFile.CanRead(path)) return items;
            if (JsonSerializer.Deserialize<Dictionary<string, List<string>>>(UwView.Core.SmallFile.ReadText(path)) is { } d)
            {
                foreach (var (k, v) in d)
                {
                    if (v is null) continue;
                    if (v.Any(s => s is not null && Excluded(k, s))) hadKeys = true;
                    items[k] = v.Where(s => !string.IsNullOrWhiteSpace(s) && !Excluded(k, s)).Distinct().Take(Limit).ToList();
                }
                UwView.Core.SmallFile.ClearUnloadable(path);
            }
            else UwView.Core.SmallFile.MarkUnloadable(path);   // null も読めなかった物（次の保存で写して残す）
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (e is JsonException) UwView.Core.SmallFile.MarkUnloadable(path);   // 型の違う JSON も写して残す
        }
        return items;
    }

    /// <summary>使った文字を先頭へ（同じ物は上へ寄せる）。キーの形の文字を含む物は覚えない。</summary>
    public static void Push(string kind, string text)
    {
        if (string.IsNullOrWhiteSpace(text) || Excluded(kind, text)) return;
        var all = Load();
        Apply(all, kind, text);
        if (FilePath is { } path) Save(path, kind, text);
    }

    private static void Apply(Dictionary<string, List<string>> all, string kind, string text)
    {
        if (!all.TryGetValue(kind, out var list)) all[kind] = list = [];
        list.RemoveAll(s => s == text);
        list.Insert(0, text);
        if (list.Count > Limit) list.RemoveRange(Limit, list.Count - Limit);
    }

    /// <summary>
    /// 書く直前にファイルを読み直し、そこへ今の 1 件を足して書く（同時に動いているもう一方が足した物を消さない）。
    /// 読み直した分もキーの形の判定を通す。書いた中身を手元の一覧にする。
    /// </summary>
    private static void Save(string path, string? kind, string? text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var disk = ReadFile(path, out _);
            if (kind is not null && text is not null) Apply(disk, kind, text);
            string json = JsonSerializer.Serialize(disk);
            if (!MaskBrokenFile(path))
            {
                // 伏せた写しを用意できなかった: キーの入った写しを残さない方を選ぶ（壊れた履歴は消えてよい）
                UwView.Core.SmallFile.WriteText(path, json);
                UwView.Core.SmallFile.ClearUnloadable(path);
            }
            else UwView.Core.SmallFile.WriteJson(path, json);   // 壊れた履歴は .corrupt-<日時> へ写して残す（キーの形は伏せた後）
            s_items = disk;
            s_loadedFrom = path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* 保存できなくても動く */ }
    }

    /// <summary>
    /// 写して残すことになる壊れたファイルの中に、キーの形の文字があれば「*」に替えておく。
    /// 替えなくてよい・替えられた → true。替える物があったのに書けなかった → false（写しを残さない）。
    /// </summary>
    private static bool MaskBrokenFile(string path)
    {
        try
        {
            if (!UwView.Core.SmallFile.CanRead(path)) return true;
            string raw = UwView.Core.SmallFile.ReadText(path);
            bool broken = UwView.Core.SmallFile.IsMarkedUnloadable(path) || !UwView.Core.SmallFile.IsJson(System.Text.Encoding.UTF8.GetBytes(raw));
            if (!broken || !MayHoldKey(raw)) return true;
            bool marked = UwView.Core.SmallFile.IsMarkedUnloadable(path);
            UwView.Core.SmallFile.WriteText(path, MaskKeys(raw));
            if (marked) UwView.Core.SmallFile.MarkUnloadable(path);
            return !MayHoldKey(UwView.Core.SmallFile.ReadText(path));   // 伏せた後にも残るなら、写しを残さない
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary><see cref="WatchLanguage"/> の登録を外す物。</summary>
    public sealed class Unwatch(Action undo) : IDisposable
    {
        private Action? _undo = undo;
        public void Dispose() { _undo?.Invoke(); _undo = null; }
    }

    /// <summary>試験用に読み直す（ほかの製品の試験からも呼ぶ）。</summary>
    public static void Reset() { s_items = null; s_loadedFrom = null; }
}
