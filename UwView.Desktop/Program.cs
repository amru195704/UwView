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

        // 本文（ログ）とコマンドラインの等幅に、同梱の字体を先に使う（日本語も持つ等幅。PC に無くても同じ字で描き、
        // 日本語と数字・英字の基準線がそろう）
        UwView.Services.ViewFont.BundledFamily ??= BundledMono;

        // 支援の案内（帯）は無料版の本体だけが出す（同じ部品を使う別のアプリでは出ない。指示-20261113-05）
        UwView.Core.SupportPrompt.Available = true;
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex) when (ex.Message.Contains("XOpenDisplay", StringComparison.Ordinal))
        {
            // 画面の無い環境（Linux で DISPLAY が無い）: 例外の中身を出して落ちず、CLI を案内する（UwDiff・UwVCmp と同じ）
            Console.Error.WriteLine(CliLanguage.IsJapanese(CliLanguage.FreeSettingsFolder)
                ? "UwView: 画面を出す先（DISPLAY）がありません。画面の無い所では CLI の uvf を使ってください。"
                : "UwView: no display (DISPLAY is not set). Use the uvf command where there is no screen.");
            return 1;
        }
        return 0;
    }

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
            Japanese = CliLanguage.IsJapanese(CliLanguage.FreeSettingsFolder),   // アプリの設定で選んだ言語
            AppVersion = UwView.App.VersionText(typeof(UwView.App).Assembly),    // --version で出す版数
            BuildNumber = UwView.Core.AppEdition.BuildNumberOf(typeof(UwView.App).Assembly),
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

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
