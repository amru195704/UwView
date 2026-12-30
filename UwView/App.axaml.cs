using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Data.Core;
using Avalonia.Data.Core.Plugins;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using UwView.Localization;
using UwView.Services;
using UwView.ViewModels;
using UwView.Views;

namespace UwView;

public partial class App : Application
{
    /// <summary>head ごとのファイルオープン実装。Browser head は起動前に差し替える。</summary>
    public static IDocumentOpener DocumentOpener { get; set; } = new DesktopDocumentOpener();

    public static AppSettings Settings { get; private set; } = new();

    /// <summary>ファイル指定起動の引数（ダブルクリック/D&D/CLI）。V1.1.1: あればそれのみ開き復元しない。</summary>
    public static string[]? LaunchFileArgs { get; private set; }

    /// <summary>
    /// CLI（uvf -open）から渡された検索パターン。開いたファイルでこの語を検索する。
    /// 画面ができたら <see cref="Views.MainView"/> が取り出して使う。
    /// </summary>
    public static string? PendingCliSearch { get; internal set; }

    /// <summary>uvf -open が渡してきた検索結果の置き場所（一度使ったら消える）。</summary>
    public static string? PendingCliHits { get; internal set; }

    /// <summary>uvf -open が渡してきた検索の種類（i/E/v の並び）。</summary>
    public static string? PendingCliOptions { get; internal set; }

    /// <summary>uvf -open '*.log' 語 が渡してきた複数ファイルの結果の置き場所（<see cref="UwView.Core.Cli.MultiHandoff"/>）。</summary>
    public static string? PendingCliMulti { get; internal set; }

    /// <summary>起動引数から <c>--uvf-multi &lt;path&gt;</c> を取り除き、残りを返す。</summary>
    internal static string[] ExtractCliMulti(string[] args, out string? multiPath)
    {
        multiPath = null;
        var rest = new System.Collections.Generic.List<string>(args.Length);
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == UwView.Core.Cli.MultiHandoff.Argument && i + 1 < args.Length)
            {
                multiPath = args[++i];
                continue;
            }
            rest.Add(args[i]);
        }
        return [.. rest];
    }

    /// <summary>uvf が GUI を起動するときに付ける引数名（uvf 側と同じ）。</summary>
    public const string CliSearchArgument = "--uvf-search";

    /// <summary>
    /// 起動引数から <c>--uvf-search &lt;base64&gt;</c> を取り除き、残り（ファイル指定）を返す。
    /// 壊れていたら検索だけ諦める（ファイルは普通に開く。起動は止めない）。
    /// </summary>
    internal static string[] ExtractCliSearch(string[] args, out string? pattern)
        => ExtractCliSearch(args, out pattern, out _);

    /// <param name="hitsPath">CLI が見つけた結果の置き場所（<see cref="UwView.Core.Cli.CliHandoff"/>）。</param>
    internal static string[] ExtractCliSearch(string[] args, out string? pattern, out string? hitsPath)
        => ExtractCliSearch(args, out pattern, out hitsPath, out _);

    /// <param name="options">検索の種類（i/E/v の並び）。</param>
    internal static string[] ExtractCliSearch(string[] args, out string? pattern, out string? hitsPath,
                                              out string? options)
    {
        pattern = null;
        hitsPath = null;
        options = null;
        var rest = new System.Collections.Generic.List<string>(args.Length);
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == CliSearchArgument && i + 1 < args.Length)
            {
                try { pattern = System.Text.Encoding.UTF8.GetString(System.Convert.FromBase64String(args[++i])); }
                catch (System.FormatException) { pattern = null; }
                continue;
            }
            if (args[i] == UwView.Core.Cli.CliHandoff.Argument && i + 1 < args.Length)
            {
                hitsPath = args[++i];
                continue;
            }
            if (args[i] == UwView.Core.Cli.UvfCli.OptionsArgument && i + 1 < args.Length)
            {
                options = args[++i];
                continue;
            }
            rest.Add(args[i]);
        }
        return [.. rest];
    }

    public override void Initialize()
    {
        // 題名に出す版数（試験用ビルドだけ使う。dist ごとに上がるので取り違えない）
        UwView.Core.AppEdition.Version = VersionText(typeof(App).Assembly);
        AvaloniaXamlLoader.Load(this);
        UwView.Controls.ToolbarIcon.RegisterThemeIcons(this);   // アイコン（ライト／ダーク。v1.8.2 extFS E-4）
    }

    /// <summary>保存済み言語 → 無ければ OS の UI カルチャ（ja 以外は en）。</summary>
    private static string ResolveLanguage(AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.Language))
            return settings.Language!;
        return UwView.Core.Cli.OsLanguage.IsJapanese() ? "ja" : "en";   // CLI（uvf・uvg）と同じ決め方
    }

    /// <summary>
    /// Finder の「このアプリケーションで開く」・アイコンへのドラッグ&ドロップ・
    /// <c>open -a UwView file.log</c> で渡されたファイル。
    ///
    /// macOS ではこの3つは<b>いずれも同じ Apple Event</b>（開くドキュメント）として届く。
    /// argv ではないので、起動引数とは別に受ける必要がある。
    /// </summary>
    private static readonly List<string> _pendingOpen = [];

    /// <summary>ファイルを開く係（メイン画面が起動時に差し込む）。</summary>
    public static Action<string[]>? RequestOpenFiles;

    /// <summary>
    /// OS から渡されたファイルを開く。
    /// 画面がまだ無い（＝ダブルクリックでの起動直後）なら溜めておき、
    /// 画面ができたときに <see cref="TakePendingOpen"/> で引き取ってもらう。
    /// </summary>
    public static void OpenFromOs(IEnumerable<string> paths)
    {
        var list = paths.Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p)).ToArray();
        if (list.Length == 0) return;

        if (RequestOpenFiles is { } open) open(list);
        else _pendingOpen.AddRange(list);
    }

    /// <summary>溜めてあった分を引き取る（引き取ったら空にする）。</summary>
    public static string[] TakePendingOpen()
    {
        var a = _pendingOpen.ToArray();
        _pendingOpen.Clear();
        return a;
    }

    /// <summary>OS からのファイル通知を購読する（対応していないプラットフォームでは何もしない）。</summary>
    private void HookFileActivation()
    {
        // 受け口は Application の機能として取る（ApplicationLifetime は受け口を持たないので、そこから取ると
        // 何も届かず、Mac の「このアプリケーションで開く」・open -a でファイルが開かなかった。指示-20261207-03）
        var activatable = TryGetFeature(typeof(IActivatableLifetime)) as IActivatableLifetime
                          ?? ApplicationLifetime as IActivatableLifetime;
        if (activatable is null) return;

        activatable.Activated += (_, e) =>
        {
            if (e is not FileActivatedEventArgs f) return;
            OpenFromOs(f.Files.Select(i => i.TryGetLocalPath()).Where(p => p is not null)!);
        };
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // 言語を VM 生成より先に適用（EncodingOptions 等の初期ラベルを正しい言語に）
        Settings = AppSettings.Load();
        UwView.Services.AppSettingsRef.Current = Settings; // 共有VMからの参照先
        UwView.Services.AppTheme.Apply(Settings.Theme);   // テーマ（OS に合わせる・ライト・ダーク。v1.8.2 extFS E-4）
        Localizer.Instance.SetLanguage(ResolveLanguage(Settings));

        HookFileActivation();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // uvf -open から来た検索パターンを抜く（残りがファイル指定）
            LaunchFileArgs = ExtractCliSearch(ExtractCliMulti(desktop.Args ?? [], out var multi),
                                              out var pattern, out var hitsPath, out var opts);
            PendingCliMulti = multi;
            PendingCliSearch = pattern;
            PendingCliHits = hitsPath;
            PendingCliOptions = opts;
            desktop.MainWindow = new MainWindow
            {
                DataContext = new MainViewModel()
            };
            // 終了時: 現在の表示位置までを記録してから確定保存
            //（SaveSession を呼ばないと、タブを開いた時点の位置しか残らず復元がずれる）
            desktop.ShutdownRequested += (_, _) =>
            {
                RequestSaveSession?.Invoke();
                Settings.Save();
            };
            Services.CrashLog.WatchUi(desktop);
        }
        else if (ApplicationLifetime is IActivityApplicationLifetime singleViewFactoryApplicationLifetime)
        {
            singleViewFactoryApplicationLifetime.MainViewFactory = () => new MainView { DataContext = new MainViewModel() };
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleViewPlatform)
        {
            var view = new MainView { DataContext = new MainViewModel() };
            // ブラウザ版は扱える大きさに限りがあるので、先にお断りを出してから使ってもらう。
            // WASM にはウィンドウが無く ShowDialog が使えないため、画面に重ねる（2026-09-09 指示）
            singleViewPlatform.MainView = System.OperatingSystem.IsBrowser()
                ? new BrowserStartupNotice(view)
                : view;
        }

        // アプリ名のメニューの文言（起動のときと、言語を切り替えたとき）
        SetupAppMenu();
        Localizer.Instance.PropertyChanged += (_, _) => SetupAppMenu();

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>macOS アプリメニュー（App.axaml の NativeMenu）の文言を UI 言語へ合わせる。</summary>
    private void SetupAppMenu()
    {
        bool ja = Localizer.Instance.Culture.TwoLetterISOLanguageName == "ja";
        // 定義順: [0]=About, [1]=区切り, [2]=設定, [3]=区切り, [4]=隠す, [5]=ほかを隠す, [6]=すべてを表示, [7]=区切り, [8]=終了
        if (Avalonia.Controls.NativeMenu.GetMenu(this) is not { } menu) return;
        if (menu.Items is [Avalonia.Controls.NativeMenuItem about, ..])
            about.Header = ja ? "UwView について" : "About UwView";
        if (menu.Items.Count > 2 && menu.Items[2] is Avalonia.Controls.NativeMenuItem settings)
            settings.Header = Localizer.Instance["SettingsOpen"];
        Set(4, ja ? "UwView を隠す" : "Hide UwView");
        Set(5, ja ? "ほかを隠す" : "Hide Others");
        Set(6, ja ? "すべてを表示" : "Show All");
        Set(8, ja ? "UwView を終了" : "Quit UwView");

        void Set(int i, string text)
        {
            if (i < menu.Items.Count && menu.Items[i] is Avalonia.Controls.NativeMenuItem item) item.Header = text;
        }
    }

    // mac のアプリ名のメニュー: 隠す・ほかを隠す・すべてを表示・終了（終了は ShutdownRequested を通るので、タブの構成も今までどおり残る）
    private void OnHideClick(object? sender, System.EventArgs e) => Services.MacAppMenu.Hide();
    private void OnHideOthersClick(object? sender, System.EventArgs e) => Services.MacAppMenu.HideOthers();
    private void OnShowAllClick(object? sender, System.EventArgs e) => Services.MacAppMenu.ShowAll();
    private void OnQuitClick(object? sender, System.EventArgs e)
        => (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.TryShutdown();

    // ── File / Help メニューの動作（File 操作は現在のメイン画面へ委譲）────
    public static System.Action? RequestOpenFile;
    /// <summary>メニュー「ファイル → コマンドライン…」（v1.8.0 Finder Scope §2）。</summary>
    public static System.Action? RequestCommandLine;
    public static System.Action? RequestCloseTab;
    public static System.Action? RequestCloseAll;
    public static System.Action? RequestExportBookmarks;
    /// <summary>終了時に現在のタブ構成・表示位置を LastSession へ記録する（MainView が設定）。</summary>
    public static System.Action? RequestSaveSession;

    internal static void OpenExternal(string url)
    {
        if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } w })
            _ = w.Launcher.LaunchUriAsync(new System.Uri(url));
    }

    /// <summary>
    /// 「改善提案」: 要望・不具合・その他を書く投稿ページをブラウザで開く（値は URL の # の後ろ）。
    /// まだ渡していないクラッシュの記録があれば、先に小さな窓で渡す文を見せる。
    /// </summary>
    internal static void OpenFeedback(Avalonia.Controls.Window? owner = null)
    {
        owner ??= (Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        _ = Services.FeedbackFlow.RunAsync(owner, FeedbackValues(), OpenFeedbackUrl ?? OpenFeedbackPage);
    }

    /// <summary>「改善提案」で渡す値（「について」の窓の端末番号も、ここの製品名と置き場所を使う）。</summary>
    private static Services.FeedbackContext FeedbackValues()
    {
        var asm = typeof(App).Assembly;
        bool ja = Localizer.Instance.Culture.TwoLetterISOLanguageName == "ja";
        string? folder = null;
        try { folder = System.IO.Path.GetDirectoryName(Services.AppSettings.FilePath); } catch { }
        return new Services.FeedbackContext("UwView", VersionText(asm), BuildNo(asm), folder, Services.CrashLog.FilePath, ja);
    }

    /// <summary>試験用: 投稿ページを開く代わりに呼ぶ。</summary>
    internal static System.Action<string>? OpenFeedbackUrl;

    /// <summary>
    /// 投稿ページを既定のブラウザで開く。値は URL の # の後ろにあるので、シェルを通さずに URL をそのまま 1 つの引数で渡す
    /// （Linux の Avalonia の Launcher はシェルを通し、「#」が「\#」に変わる）。起動できなければ今までの開き方へ。
    /// </summary>
    internal static void OpenFeedbackPage(string url)
    {
        try
        {
            System.Diagnostics.ProcessStartInfo psi;
            if (System.OperatingSystem.IsWindows())
                psi = new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true };
            else
            {
                psi = new System.Diagnostics.ProcessStartInfo(System.OperatingSystem.IsMacOS() ? "/usr/bin/open" : "xdg-open") { UseShellExecute = false };
                psi.ArgumentList.Add(url);
            }
            using var p = System.Diagnostics.Process.Start(psi);
            if (p is not null) return;
        }
        catch (System.Exception e) when (e is System.ComponentModel.Win32Exception or System.InvalidOperationException or System.PlatformNotSupportedException) { }
        OpenExternal(url);
    }

    private void OnAboutClick(object? sender, System.EventArgs e) => ShowAbout();

    /// <summary>アプリ名メニューの「設定…」（Mac。v1.8.2 extFS E-3）。</summary>
    private void OnSettingsClick(object? sender, System.EventArgs e)
        => Views.PreferencesWindow.Open((Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow);

    /// <summary>
    /// 表示する版数。4つ目まで使っている版（1.6.6.1 のような修正版）は4つ目まで出す
    /// （3つで切っていたため 1.6.6.1 が「1.6.6」と表示されていた。9.21修正）。
    /// 5つ目まで使う版（1.7.3.6.2）は .NET の版数に入らないので、csproj の InformationalVersion から出す。
    /// 4つ目が 0 の版（1.8.2.0）も csproj のとおりに出す（「1.8.2」と出て配布物の名前と合わなかった。2026-10-09）。
    /// </summary>
    public static string VersionText(System.Reflection.Assembly assembly)
    {
        string? info = System.Reflection.CustomAttributeExtensions
            .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(assembly)?.InformationalVersion?.Split('+')[0];
        if (info is not null && System.Text.RegularExpressions.Regex.IsMatch(info, @"^\d+(\.\d+){3,}$")) return info;
        var v = assembly.GetName().Version;
        if (v is null) return "1.0";
        return v.Revision > 0 ? v.ToString(4) : v.ToString(3);
    }

    internal static Avalonia.Controls.Window ShowAbout()
    {
        bool ja = Localizer.Instance.Culture.TwoLetterISOLanguageName == "ja";
        string ver = VersionText(typeof(App).Assembly);
        string build = BuildNo(typeof(App).Assembly);
        var fb = FeedbackValues();
        var win = new Avalonia.Controls.Window
        {
            Title = UwView.Core.AppEdition.Decorate(ja ? "UwView について" : "About UwView"),
            Width = 400, SizeToContent = Avalonia.Controls.SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.CenterOwner,
            Content = new Avalonia.Controls.StackPanel
            {
                Margin = new Thickness(28, 24),
                Spacing = 6,
                Children =
                {
                    new Avalonia.Controls.TextBlock
                    { Text = UwView.Core.AppEdition.Decorate("UwView"), FontSize = 26, FontWeight = Avalonia.Media.FontWeight.Bold },
                    new Avalonia.Controls.TextBlock
                    { Text = string.IsNullOrEmpty(build) ? $"Version {ver}" : $"Version {ver}  (build {build})" },
                    // 選んで写せる。Tab では止まらず、右クリックのメニューも出さない（見た目と操作は前のまま）
                    new Avalonia.Controls.SelectableTextBlock
                    { Name = "AboutDevice", IsTabStop = false, ContextFlyout = null, Background = Avalonia.Media.Brushes.Transparent, Text = Services.Feedback.DeviceLine(fb.SettingsFolder, fb.App, ja) },
                    new Avalonia.Controls.TextBlock
                    {
                        Text = ja ? "巨大テキストファイルを一瞬で開く軽量ビューア"
                                  : "A lightweight viewer that opens huge text files instantly",
                        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                    },
                    new Avalonia.Controls.TextBlock
                    { Text = "© 2026 amru195704 (Y4U)", Margin = new Thickness(0, 10, 0, 0) },
                    MakeLink(ja ? "公式サイト（最新情報）" : "Official site / News", UwView.Core.SiteLinks.OfficialLink),
                    MakeLink(ja ? "概要（UwViewとは）" : "About UwView", UwView.Core.SiteLinks.AboutLink),
                    MakeLink(ja ? "お問い合わせ" : "Support / Contact", UwView.Core.SiteLinks.SupportLink),
                    MakeFeedbackButton(ja),
                    MakeLink("GitHub", UwView.Core.SiteLinks.GitHubRepoLink),
                },
            },
        };
        if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
            win.ShowDialog(owner);
        else
            win.Show();
        return win;
    }

    /// <summary>ビルド番号（コンパイル日時 yy.MM.dd.HH）を AssemblyMetadata から取得。</summary>
    private static string BuildNo(System.Reflection.Assembly asm)
    {
        foreach (var a in asm.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false))
            if (a is System.Reflection.AssemblyMetadataAttribute m && m.Key == "BuildNumber")
                return m.Value ?? "";
        return "";
    }

    /// <summary>について の窓の「改善提案」（お問い合わせのすぐ下）。</summary>
    private static Avalonia.Controls.Button MakeFeedbackButton(bool ja)
    {
        var b = new Avalonia.Controls.Button
        {
            Name = "AboutFeedback",
            Content = Localizer.Instance["HelpFeedback"],
            Margin = new Thickness(0, 2, 0, 2),
        };
        Avalonia.Controls.ToolTip.SetTip(b, Localizer.Instance["FeedbackTip"]);
        b.Click += (_, _) => OpenFeedback(Avalonia.Controls.TopLevel.GetTopLevel(b) as Avalonia.Controls.Window);
        return b;
    }

    /// <summary>ラベル付きリンク（表示文字は label、開く先は url）。</summary>
    private static Avalonia.Controls.TextBlock MakeLink(string label, string url)
    {
        var link = MakeLink(url);
        link.Text = label;
        return link;
    }

    /// <summary>クリックで既定ブラウザを開くリンク風 TextBlock。</summary>
    private static Avalonia.Controls.TextBlock MakeLink(string url)
    {
        var link = new Avalonia.Controls.TextBlock
        {
            Text = url,
            Foreground = UwView.Services.ThemeColors.Get("Uv_1A6FE8", new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromRgb(0x1A, 0x6F, 0xE8))),
            TextDecorations = Avalonia.Media.TextDecorations.Underline,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        link.PointerPressed += (sender, args) =>
        {
            if (sender is Avalonia.Controls.TextBlock tb
                && Avalonia.Controls.TopLevel.GetTopLevel(tb) is { } top)
                _ = top.Launcher.LaunchUriAsync(new System.Uri(url));
        };
        return link;
    }
}