// 処理されなかった例外の記録（画面のアプリ）。Uw シリーズの画面のアプリで同じファイルを使う。違うのは先頭の名前空間だけ。
// 受け止めるもの: AppDomain.UnhandledException・TaskScheduler.UnobservedTaskException・画面のスレッド（Dispatcher.UIThread.UnhandledException）・
// 画面の起動から終了まで（Main の StartWithClassicDesktopLifetime）で投げられた例外。
// 書くもの: 時刻・アプリ・版・OS・どこで受け止めたか・例外の名前と文とスタック（Exception.ToString）。ファイルの中身・キーは書かない（例外の文にパスが入ることはある）。
// 「改善提案」ボタンはこの記録を読まない。落ちる所で受け止めた 1 件を書くたびに、例外の物そのものから作った要約（型の名前とスタックだけ。
// 例外の文は入れない）を同じフォルダの crash-summary.json に書き、ボタンはそれだけを読む（Feedback.cs）。落ちない記録（終了の処理の中・
// タスクの見落とし・記録して先へ進む物）は要約にしない。要約が書けなくても、この記録と落ち方は変わらない。
// 書く場所: アプリの設定の置き場所の下の logs/crash.log（利用者のファイルと混ざらない）。1 MB を超えたら crash.log.1 に回す。
// 終了の処理（画面のイベントの輪を抜けるところから先）で投げられた例外は、記録したうえで静かに終える（終了コード 0）。
// .NET の外で落ちたとき・強制終了・電源断では記録が残らないことがある。
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace UwView.Services;

internal static class CrashLog
{
    /// <summary>試験用の切り替え: "1" なら終了の処理（窓がすべて閉じてイベントの輪を抜けたあと）でわざと例外を投げる。</summary>
    public const string TestThrowOnExitEnv = "UW_TEST_THROW_ON_EXIT";

    /// <summary>試験用の例外の文（ログでこの文を探す）。</summary>
    public const string TestThrowMessage = "試験用: 終了の処理で投げた例外（UW_TEST_THROW_ON_EXIT=1）";

    private static readonly object Gate = new();
    private static string? _folder;
    private static string _app = "", _version = "";
    private static volatile bool _shuttingDown;
    private static bool _installed;

    /// <summary>終了の処理に入ったか（ShutdownRequested が取り消されずに通った・Exit が来た・イベントの輪を抜けた）。</summary>
    public static bool ShuttingDown => _shuttingDown;

    /// <summary>記録のファイル（Install の前は null）。</summary>
    public static string? FilePath => _folder is null ? null : Path.Combine(_folder, "crash.log");

    /// <summary>
    /// 起動の最初に呼ぶ（画面を作る前）。folder はアプリの設定の置き場所の下の logs など。
    /// 2 回呼んでも受け止めは 1 回だけ付く（置き場所と名前は後の値に替わる）。
    /// </summary>
    public static void Install(string folder, string app, string version)
    {
        lock (Gate)
        {
            _folder = folder;
            _app = app;
            _version = version;
            if (_installed) return;
            _installed = true;
        }
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Write(e.IsTerminating ? "AppDomain.UnhandledException（このあと落ちる）" : "AppDomain.UnhandledException", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Write("TaskScheduler.UnobservedTaskException", e.Exception);
            e.SetObserved();
        };
    }

    /// <summary>
    /// 画面の起動のあと（OnFrameworkInitializationCompleted）で呼ぶ。画面のスレッドの例外を記録し、
    /// 終了の処理に入ってからの例外は受け止めて静かに終える。
    /// </summary>
    public static void WatchUi(IClassicDesktopStyleApplicationLifetime desktop)
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Write(_shuttingDown ? "画面のスレッド（終了の処理）" : "画面のスレッド", e.Exception);
            if (_shuttingDown) e.Handled = true;
        };
        // アプリ自身の受け手のあとに付ける（WatchUi はそれらを付けたあとで呼ぶ）。取り消されたら終了の処理に入っていない
        desktop.ShutdownRequested += (_, e) => { if (!e.Cancel) _shuttingDown = true; };
        desktop.Exit += (_, _) => _shuttingDown = true;
    }

    /// <summary>
    /// Main の画面の起動を包む。中で投げられた例外は記録し、終了の処理に入っていたら終了コード 0 で静かに終える。
    /// そうでなければ記録してから投げ直す（今までどおり落ちるが、名前が残る）。画面の無い環境（XOpenDisplay）は記録せずにそのまま投げる。
    /// </summary>
    public static int Run(Func<int> start)
    {
        try
        {
            int code = start();
            _shuttingDown = true;   // イベントの輪を抜けた
            if (Environment.GetEnvironmentVariable(TestThrowOnExitEnv) == "1")
                throw new InvalidOperationException(TestThrowMessage);
            return code;
        }
        catch (Exception ex) when (!ex.Message.Contains("XOpenDisplay", StringComparison.Ordinal))
        {
            Write(_shuttingDown ? "終了の処理" : "画面の起動・実行中", ex);
            if (_shuttingDown) return 0;
            throw;
        }
    }

    /// <summary>終了の処理の中の 1 つの仕事を包む（例外は記録して先へ進む）。</summary>
    public static void Guard(string where, Action action)
    {
        try { action(); }
        catch (Exception ex) { Write(where, ex); }
    }

    /// <summary>試験用: 終了の処理の印を外す（同じプロセスで続けて試すため）。</summary>
    internal static void ResetForTest() => _shuttingDown = false;

    /// <summary>1 件書く。書けなくても投げない。</summary>
    public static void Write(string where, Exception? ex)
    {
        try
        {
            string? path = FilePath;
            if (path is null) return;
            var sb = new StringBuilder();
            sb.Append("=== ").Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz"))
              .Append(' ').Append(_app).Append(' ').Append(_version)
              .Append(" (").Append(RuntimeInformation.OSDescription).Append(' ').Append(RuntimeInformation.ProcessArchitecture).Append(")\n");
            sb.Append("場所: ").Append(where).Append('\n');
            sb.Append(ex?.ToString() ?? "(例外の中身なし)").Append("\n\n");
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > 1_000_000) File.Move(path, path + ".1", overwrite: true);
                bool crash = Feedback.IsCrashWhere(where);
                if (crash) Feedback.ForgetSummary(path);   // 新しい要約が書けなかったときに古い要約を残さない
                File.AppendAllText(path, sb.ToString(), new UTF8Encoding(false));
                // 要約（本当に落ちるときだけ。Feedback.SaveSummary は投げない。書けなければ古い要約を消す）
                if (crash) Feedback.SaveSummary(path, _app, _version, where, ex);
            }
        }
        catch
        {
            // 記録できなくても、元の動き（落ちる・続ける）は変えない
        }
    }
}
