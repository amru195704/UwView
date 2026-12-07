using System;
using System.Runtime.InteropServices;
using System.Text;

namespace UwView.Core.Cli;

/// <summary>
/// Linux で画面を起動する前の確かめ。画面を出す先（DISPLAY）と、国際化のライブラリ（ICU・libicu）を見る。
/// <para>
/// .NET は ICU が無いと、言語や書式に最初に触れた所でプロセスごと落ちる（捕まえられない。スタックが出て終了コード 134）。
/// 画面の無いサーバーには libicu も画面用のライブラリ（libfontconfig など）も無いことがあり、
/// 「画面がありません。uvf を使ってください」の案内まで届かなかった（指示-20261207-03）。
/// そこで、起動してすぐ、画面の部品を読み込む前・言語や書式に触れる前にここで確かめる。
/// </para>
/// <para>ICU が無いときは、言語・書式に触れる処理（数値の書式・Console・設定の読み込み）を使わない。</para>
/// </summary>
public static class LinuxStartCheck
{
    /// <summary>画面を起動できなければ案内を出して終了コードを返す。起動できそうなら null（そのまま起動を続ける）。</summary>
    /// <param name="app">案内の先頭に出すアプリの名前。</param>
    /// <param name="cli">画面の無い所で使うよう案内するコマンドの名前。</param>
    /// <param name="japaneseFromSettings">アプリの設定で選んだ言語が日本語か（ICU があるときだけ呼ぶ）。</param>
    public static int? Run(string app, string cli, Func<bool> japaneseFromSettings)
    {
        if (!OperatingSystem.IsLinux()) return null;
        bool noDisplay = string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"));
        bool noIcu = IcuMissing();
        if (!noDisplay && !noIcu) return null;

        // ICU が無いときは設定を読まず（読むと落ちる）、環境変数の言語で決める
        bool ja = noIcu
            ? Japanese(Environment.GetEnvironmentVariable("LC_ALL"), Environment.GetEnvironmentVariable("LC_MESSAGES"),
                       Environment.GetEnvironmentVariable("LANG"))
            : japaneseFromSettings();
        WriteError(Message(app, cli, ja, noDisplay));
        return 1;
    }

    /// <summary>出す文。画面が無いなら uvf の案内、画面があるなら libicu を入れる案内。</summary>
    public static string Message(string app, string cli, bool ja, bool noDisplay) => (ja, noDisplay) switch
    {
        (true, true) => NoDisplay(app, cli, ja: true),
        (false, true) => NoDisplay(app, cli, ja: false),
        (true, false) => app + ": ICU のライブラリ（libicu）が入っていないため、画面を起動できません。"
                         + "パッケージ libicu を入れてから起動してください（CLI の " + cli + " は libicu が無くても使えます）。",
        (false, false) => app + ": cannot start the app because the ICU library (libicu) is not installed. "
                          + "Install the libicu package and start again (the " + cli + " command works without libicu).",
    };

    /// <summary>画面を出す先が無いときの文。</summary>
    public static string NoDisplay(string app, string cli, bool ja) => ja
        ? app + ": 画面を出す先（DISPLAY）がありません。画面の無い所では CLI の " + cli + " を使ってください。"
        : app + ": no display (DISPLAY is not set). Use the " + cli + " command where there is no screen.";

    /// <summary>環境変数の言語が日本語か（先に見るものから順に、空でない最初の値で決める）。</summary>
    public static bool Japanese(params string?[] values)
    {
        foreach (string? v in values)
            if (!string.IsNullOrEmpty(v)) return v.StartsWith("ja", StringComparison.Ordinal);
        return false;
    }

    /// <summary>ICU を使わない設定（その場合は libicu が無くても落ちない）か。</summary>
    public static bool InvariantRequested(string? env, bool? appSwitch)
        => appSwitch == true || env == "1" || string.Equals(env, "true", StringComparison.OrdinalIgnoreCase);

    private static bool IcuMissing()
    {
        bool? sw = AppContext.TryGetSwitch("System.Globalization.Invariant", out bool on) ? on : null;
        if (InvariantRequested(Environment.GetEnvironmentVariable("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"), sw)) return false;

        // .NET と同じく、版の番号が付いた名前（libicuuc.so.74 など）を、新しい方から読み込めるか試す
        for (int major = 255; major >= 50; major--)
        {
            if (!NativeLibrary.TryLoad(IcuName(major), out IntPtr handle)) continue;
            NativeLibrary.Free(handle);
            return false;
        }
        return true;
    }

    /// <summary>ICU の共有ライブラリの名前（数値の書式を使わずに番号を付ける）。</summary>
    public static string IcuName(int major)
    {
        Span<char> digits = stackalloc char[3];
        int n = 0;
        if (major >= 100) digits[n++] = (char)('0' + major / 100);
        if (major >= 10) digits[n++] = (char)('0' + major / 10 % 10);
        digits[n++] = (char)('0' + major % 10);
        return string.Concat("libicuuc.so.", digits[..n]);
    }

    /// <summary>
    /// 標準エラーへ UTF-8 で 1 行書く。Console は通さない（Console は端末の文字コードを調べるときに ICU に触れ、
    /// LANG に文字コードが付いている環境〔ja_JP.UTF-8 など〕では、案内を書く所で落ちた）。
    /// </summary>
    private static void WriteError(string message)
    {
        try
        {
            using var handle = new Microsoft.Win32.SafeHandles.SafeFileHandle((IntPtr)2, ownsHandle: false);
            using var stderr = new System.IO.FileStream(handle, System.IO.FileAccess.Write, bufferSize: 0);
            byte[] bytes = Encoding.UTF8.GetBytes(message + "\n");
            stderr.Write(bytes, 0, bytes.Length);
        }
        catch (Exception e) when (e is System.IO.IOException or ObjectDisposedException or UnauthorizedAccessException
                                       or NotSupportedException or ArgumentException) { }
    }

    /// <summary>
    /// 画面の部品が読み込めなかった例外から、足りないライブラリの名前を含む行を取り出す（無ければ null）。
    /// 画面はあるが画面用のライブラリ（libfontconfig・libX11 など）が入っていない Linux で、スタックの代わりに出す。
    /// </summary>
    public static string? MissingLibrary(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
        {
            if (e is not DllNotFoundException) continue;
            foreach (string line in e.Message.Split('\n'))
                if (line.Contains("cannot open shared object file", StringComparison.Ordinal)) return line.Trim();
            return e.Message.Split('\n')[0].Trim();
        }
        return null;
    }

    /// <summary>画面用のライブラリが足りないときの文。</summary>
    public static string MissingLibraryMessage(string app, string cli, bool ja, string detail) => ja
        ? app + ": 画面に要るライブラリが入っていないため、起動できません（" + detail + "）。"
          + "画面の無い所では CLI の " + cli + " を使ってください。"
        : app + ": cannot start the app because a library it needs for the screen is not installed (" + detail + "). "
          + "Use the " + cli + " command where there is no screen.";

    /// <summary>
    /// 画面を起動して、画面を出す先や画面用のライブラリが無かったときは、スタックを出して落ちずに案内を出す。
    /// 戻り値は終了コード（起動できたら画面の終了コード、案内を出したら 1）。
    /// </summary>
    public static int Guard(string app, string cli, Func<bool> japaneseFromSettings, Func<int> start)
    {
        try { return start(); }
        catch (Exception ex) when (ex.Message.Contains("XOpenDisplay", StringComparison.Ordinal))
        {
            Console.Error.WriteLine(NoDisplay(app, cli, japaneseFromSettings()));
            return 1;
        }
        catch (Exception ex) when (OperatingSystem.IsLinux() && MissingLibrary(ex) is { } detail)
        {
            Console.Error.WriteLine(MissingLibraryMessage(app, cli, japaneseFromSettings(), detail));
            return 1;
        }
    }
}
