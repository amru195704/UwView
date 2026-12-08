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
/// <para>
/// ICU が無いときは、言語・書式に触れる処理（数値の書式・Console・ふつうの設定の読み込み）を使わない。
/// 設定で選んだ言語だけは、設定ファイルをバイトのまま読んで見る（<see cref="LanguageInSettings"/>。指示-20261208-04 の 4）。
/// </para>
/// </summary>
public static class LinuxStartCheck
{
    /// <summary>画面を起動できなければ案内を出して終了コードを返す。起動できそうなら null（そのまま起動を続ける）。</summary>
    /// <param name="app">案内の先頭に出すアプリの名前。</param>
    /// <param name="cli">画面の無い所で使うよう案内するコマンドの名前。</param>
    /// <param name="japaneseFromSettings">アプリの設定で選んだ言語が日本語か（ICU があるときだけ呼ぶ）。</param>
    /// <param name="settingsFolder">設定フォルダの名前（UwView・UwViewPro）。ICU が無いときに、設定で選んだ言語を見るのに使う。</param>
    public static int? Run(string app, string cli, Func<bool> japaneseFromSettings, string? settingsFolder = null)
    {
        if (!OperatingSystem.IsLinux()) return null;
        bool noDisplay = string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"));
        bool noIcu = IcuMissing();
        if (!noDisplay && !noIcu) return null;

        // ICU が無いときは、ふつうの読み方で設定を読むと落ちる。設定で選んだ言語はバイトのまま読み、
        // 選んでいなければ（読めなければ）環境変数の言語で決める。ICU のある所と同じく、設定で選んだ言語が勝つ
        bool ja = noIcu
            ? JapaneseWithoutIcu(settingsFolder is null ? null : LanguageInSettingsFile(SettingsPath(settingsFolder)),
                                 Environment.GetEnvironmentVariable("LC_ALL"), Environment.GetEnvironmentVariable("LC_MESSAGES"),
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

    /// <summary>ICU が無いときの言語。設定で選んだ言語（ja・en）があればそれ、無ければ環境変数の言語。</summary>
    public static bool JapaneseWithoutIcu(string? settingsLanguage, params string?[] env) => settingsLanguage switch
    {
        "ja" => true,
        "en" => false,
        _ => Japanese(env),
    };

    /// <summary>
    /// 設定ファイルの場所（$XDG_CONFIG_HOME か ~/.config の下）。Linux だけで使う。決められなければ null。
    /// 例外を投げない（ICU が無いと、例外の文を作る所でも落ちる）。
    /// </summary>
    private static string? SettingsPath(string settingsFolder)
    {
        string? root = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrEmpty(root) || root[0] != '/')
        {
            string? home = Environment.GetEnvironmentVariable("HOME");
            if (string.IsNullOrEmpty(home) || home[0] != '/') return null;
            root = home.TrimEnd('/') + "/.config";
        }
        return root.TrimEnd('/') + "/" + settingsFolder + "/settings.json";
    }

    /// <summary>設定ファイルで選んだ言語（"ja"・"en"）。無い・読めない・選んでいないなら null。</summary>
    internal static string? LanguageInSettingsFile(string? path)
    {
        if (path is null) return null;
        // .NET のファイルの部品は使わず、OS の関数で読む。理由は 2 つ:
        //   1. 例外で失敗を知ると、ICU の無い所では例外の文を作る所で落ちる（権限の無い設定ファイルで確かめた）。
        //   2. 設定ファイルの場所に名前付きパイプなどが置かれていると、ふつうに開くと相手を待ち続けて起動が返らない
        //      （2026-12-08 検査 -05 の気づき 2）。待たない開き方をして、通常のファイルと分かってから読む。
        // どこかで安全に読めなければ null（＝環境変数の言語で決める）。
        try
        {
            int fd = open(path, 0x0 /* O_RDONLY */ | 0x800 /* O_NONBLOCK */ | 0x100 /* O_NOCTTY */ | 0x80000 /* O_CLOEXEC */);
            if (fd < 0) return null;                       // 無い・権限が無い
            try
            {
                long size = RegularFileSize(fd);
                if (size <= 0) return null;                // 通常のファイルでない・空・種類を確かめられない
                byte[] buf = new byte[(int)Math.Min(size, MaxSettingsBytes)];   // 設定は数 KB。大きすぎる物は先頭だけ見る
                int n = 0;
                while (n < buf.Length)
                {
                    nint got;
                    unsafe { fixed (byte* p = buf) got = read(fd, p + n, (nint)(buf.Length - n)); }
                    if (got <= 0) break;
                    n += (int)got;
                }
                return LanguageInSettings(buf.AsSpan(0, n));
            }
            finally { close(fd); }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    /// <summary>設定ファイルを読む上限（これより先は見ない）。</summary>
    private const int MaxSettingsBytes = 1 << 20;

    /// <summary>
    /// 開いたファイルが通常のファイルなら大きさ、そうでなければ（フォルダ・名前付きパイプ・デバイス・ソケット）-1。
    /// OS の statx を使う（どの CPU でも同じ並びの構造体。古い libc で statx が無ければ、確かめられないので -1）。
    /// </summary>
    private static unsafe long RegularFileSize(int fd)
    {
        IntPtr libc = IntPtr.Zero;
        if (!NativeLibrary.TryLoad("libc.so.6", out libc) && !NativeLibrary.TryLoad("libc", out libc)) return -1;
        if (!NativeLibrary.TryGetExport(libc, "statx", out IntPtr statx)) return -1;
        byte* st = stackalloc byte[256];
        new Span<byte>(st, 256).Clear();
        byte empty = 0;
        const int AtEmptyPath = 0x1000;
        const uint StatxType = 0x1, StatxSize = 0x200;
        var call = (delegate* unmanaged<int, byte*, int, uint, byte*, int>)statx;
        if (call(fd, &empty, AtEmptyPath, StatxType | StatxSize, st) != 0) return -1;
        uint mask = *(uint*)st;
        if ((mask & StatxType) == 0 || (mask & StatxSize) == 0) return -1;
        ushort mode = *(ushort*)(st + 28);
        if ((mode & 0xF000) != 0x8000 /* S_IFREG */) return -1;
        ulong size = *(ulong*)(st + 40);
        return size > long.MaxValue ? long.MaxValue : (long)size;
    }

    [DllImport("libc", EntryPoint = "open")]
    private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "read")]
    private static extern unsafe nint read(int fd, byte* buf, nint count);

    [DllImport("libc", EntryPoint = "close")]
    private static extern int close(int fd);

    /// <summary>
    /// 設定ファイルの中身（UTF-8 の JSON）から、いちばん外の <c>"Language"</c> の値を取り出す。"ja"・"en" 以外は null。
    /// JSON の部品を使わず、バイトを前から見るだけ（ICU が無い所でも落ちない。壊れた JSON でも例外を投げない）。
    /// </summary>
    public static string? LanguageInSettings(ReadOnlySpan<byte> json)
    {
        ReadOnlySpan<byte> key = "Language"u8;
        int depth = 0;
        for (int i = 0; i < json.Length; i++)
        {
            byte c = json[i];
            if (c == (byte)'{' || c == (byte)'[') { depth++; continue; }
            if (c == (byte)'}' || c == (byte)']') { depth--; continue; }
            if (c != (byte)'"') continue;

            int start = i + 1, end = StringEnd(json, start);
            if (end < 0) return null;
            i = end;
            if (depth != 1 || !json[start..end].SequenceEqual(key)) continue;

            int j = SkipSpace(json, end + 1);
            if (j >= json.Length || json[j] != (byte)':') continue;      // 値の側の "Language" だった
            j = SkipSpace(json, j + 1);
            if (j >= json.Length || json[j] != (byte)'"') return null;   // null・数など＝選んでいない
            int vEnd = StringEnd(json, j + 1);
            if (vEnd < 0) return null;
            ReadOnlySpan<byte> v = json[(j + 1)..vEnd];
            return v.SequenceEqual("ja"u8) ? "ja" : v.SequenceEqual("en"u8) ? "en" : null;
        }
        return null;
    }

    /// <summary>文字列の終わりの引用符の位置（無ければ -1）。<c>\"</c> は終わりに数えない。</summary>
    private static int StringEnd(ReadOnlySpan<byte> json, int from)
    {
        for (int i = from; i < json.Length; i++)
        {
            if (json[i] == (byte)'\\') { i++; continue; }
            if (json[i] == (byte)'"') return i;
        }
        return -1;
    }

    private static int SkipSpace(ReadOnlySpan<byte> json, int from)
    {
        while (from < json.Length && json[from] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') from++;
        return from;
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
