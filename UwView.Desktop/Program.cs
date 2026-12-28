using System;
using System.Linq;
using Avalonia;
using UwView.Core.Cli;

namespace UwView.Desktop;

sealed class Program
{
    /// <summary>先頭にこれが付いて起動されたら CLI（uvf）として動く。配布物の uvf スクリプトが付ける。</summary>
    public const string CliMarker = "--uvf";

    /// <summary>同梱の等幅の字体（Assets/Fonts/NotoSansMonoCJKjp-Regular.otf・OFL 1.1）。</summary>
    public const string BundledMono = "avares://UwView.Desktop/Assets/Fonts#Noto Sans Mono CJK JP";

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static int Main(string[] args)
    {
        // CLI は画面を作る前に分岐する（Avalonia を初期化しないので Dock にも出ない）
        if (args.Length > 0 && args[0] == CliMarker)
            return RunCli(args[1..]);
        // 「コマンドライン」ダイアログの試験用の口（画面は出さない。v1.8.0 Finder Scope §9）
        if (args.Length > 0 && args[0] == UwView.Services.CommandLineTest.Marker)
        {
            UwView.Core.EncodingDetector.EnsureCodePagesRegistered();
            UwView.Core.AppEdition.Version = UwView.App.VersionText(typeof(UwView.App).Assembly);
            return UwView.Services.CommandLineTest.Run(new UwView.Services.UvfCommandBackend(), args[1..],
                CliLanguage.IsJapanese(CliLanguage.FreeSettingsFolder));
        }

        // 末尾追従と、外での変化の試験用の口（画面は出さない。v1.8.2 extFS E-0 §1.4）
        if (args.Length > 0 && args[0] == UwView.Services.FollowTest.Marker)
        {
            UwView.Core.EncodingDetector.EnsureCodePagesRegistered();
            return UwView.Services.FollowTest.Run(new UwView.Services.DesktopDocumentOpener(), s => s.BuildIndexAsync(),
                args[1..], CliLanguage.IsJapanese(CliLanguage.FreeSettingsFolder));
        }

        // Linux で画面を出す先（DISPLAY）や libicu が無いときは、落ちる前に案内を出して終わる
        //（画面の部品を読み込む前・言語や書式に触れる前に見る。LinuxStartCheck）
        if (LinuxStartCheck.Run("UwView", "uvf", Japanese, CliLanguage.FreeSettingsFolder) is { } failed) return failed;

        // 本文（ログ）とコマンドラインの等幅に、同梱の字体を先に使う（日本語も持つ等幅。PC に無くても同じ字で描き、
        // 日本語と数字・英字の基準線がそろう）
        UwView.Services.ViewFont.BundledFamily ??= BundledMono;

        // 支援の案内（帯）は無料版の本体だけが出す（同じ部品を使う別のアプリでは出ない。指示-20261113-05）
        UwView.Core.SupportPrompt.Available = true;
        // 画面を出す先や画面用のライブラリ（libfontconfig・libX11 など）が無い Linux では、スタックを出して落ちず、案内を出す
        // 処理されなかった例外を設定の置き場所の logs/crash.log に残す（「改善提案」ボタンで、伏せた要約を投稿ページに渡せる）
        UwView.Services.CrashLog.Install(
            System.IO.Path.Combine(System.IO.Path.GetDirectoryName(UwView.Services.AppSettings.FilePath)!, "logs"),
            "UwView", UwView.App.VersionText(typeof(UwView.App).Assembly));
        return LinuxStartCheck.Guard("UwView", "uvf", Japanese,
                                     () => UwView.Services.CrashLog.Run(() => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args)));
    }

    /// <summary>アプリの設定で選んだ言語が日本語か。</summary>
    private static bool Japanese() => CliLanguage.IsJapanese(CliLanguage.FreeSettingsFolder);

    private static int RunCli(string[] args)
    {
        CompiledRegexRoute.TraceChildStarted("uvf");
        CliHost.PrepareConsole();
        UwView.Core.EncodingDetector.EnsureCodePagesRegistered();

        using var cts = new System.Threading.CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        UvfEnvironment? env = null;
        env = new UvfEnvironment
        {
            StdOut = Console.OpenStandardOutput(),
            StdErr = Console.Error,
            StdIn = Console.OpenStandardInput,   // uvf - 語（ほかのコマンドの出力を探す）
            StdinOutput = PipeOutput.OpenStandardOutput,
            Japanese = CliLanguage.IsJapanese(CliLanguage.FreeSettingsFolder),   // アプリの設定で選んだ言語
            AppVersion = UwView.App.VersionText(typeof(UwView.App).Assembly),    // --version で出す版数
            BuildNumber = UwView.Core.AppEdition.BuildNumberOf(typeof(UwView.App).Assembly),
            NoDisplay = DisplayCheck.Missing(),   // 画面の無い所の -open は、画面を起動せずに失敗で終わる
            SupportNotice = true,   // --version／--help の最後に支援の案内を 1 行（無料版の uvf だけ。指示-20261113-05）
            // -open: 自分自身を GUI として起動し直す（検索パターンとファイルを渡す）。
            // CLI が先に探して結果を持っていれば、その置き場所も渡す（画面は検索し直さない）
            LaunchGui = (file, pattern) => CliHost.LaunchSelfAsGui(
                (pattern is not null && file is not null
                    ? new[] { UvfCli.SearchArgument, Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(pattern)) }
                    : Array.Empty<string>())
                .Concat(env!.SearchOptionLetters is { Length: > 0 } opts
                    ? new[] { UvfCli.OptionsArgument, opts } : Array.Empty<string>())
                .Concat(env!.HandoffPath is { } hits ? new[] { CliHandoff.Argument, hits } : Array.Empty<string>())
                .Concat(env!.MultiHandoffPath is { } multi ? new[] { MultiHandoff.Argument, multi } : Array.Empty<string>())
                .Concat(file is null ? Array.Empty<string>() : new[] { file })),
        };
        return UvfCli.RunAsync(args, env, cts.Token).GetAwaiter().GetResult();
    }

    /// <summary>mac: アプリ名のメニューに Avalonia の英語の既定の項目を出さない（隠す・終了などは App.axaml に画面の言語で置く）。</summary>
    internal static readonly MacOSPlatformOptions MacOptions = new() { DisableDefaultApplicationMenuItems = true };

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
    {
        AppBuilder b = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(MacOptions)
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
        // Linux: 日本語の字体が PC に無いと、メニュー・ボタン・状態表示の日本語が「≣」になる。画面の文字の字体（Inter）に無い字は、
        // 同梱の字体で描く（本文と同じ Noto Sans Mono CJK JP。mac・Windows は OS の日本語の字体のまま。指示-20261208-02 の 2）
        if (OperatingSystem.IsLinux())
            b = b.With(new Avalonia.Media.FontManagerOptions
            {
                FontFallbacks = [new Avalonia.Media.FontFallback { FontFamily = new Avalonia.Media.FontFamily(BundledMono) }],
            });
        return b;
    }
}
