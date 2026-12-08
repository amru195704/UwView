using System.Globalization;
using System.Runtime.InteropServices;

namespace UwView.Core.Cli;

/// <summary>
/// OS の表示言語が日本語か。画面（App の ResolveLanguage）と CLI（<see cref="CliLanguage"/>）が同じこの関数で決める。
///
/// CLI は ICU を使わない作り（InvariantGlobalization）なので、<see cref="CultureInfo.CurrentUICulture"/> がいつも「言語なし」になり、
/// 設定で言語を選んでいない PC では、画面は日本語・CLI は英語、と食い違っていた（指示-20261208-02 の 4）。
/// そこで、CultureInfo で分からないときは OS に直接聞く:
/// Windows は GetUserDefaultUILanguage、mac は優先する言語の先頭、Linux は LC_ALL → LC_MESSAGES → LANG。
/// </summary>
public static class OsLanguage
{
    /// <summary>OS の表示言語が日本語か（分からなければ false＝英語）。</summary>
    public static bool IsJapanese()
        => IsJapanese(CultureInfo.CurrentUICulture.Name, Query);

    /// <summary>決め方そのもの（試験用に分けてある）。culture が空（言語なし）のときだけ OS に聞く。</summary>
    public static bool IsJapanese(string cultureName, Func<string?> queryOs)
    {
        if (!string.IsNullOrEmpty(cultureName)) return StartsWithJa(cultureName);
        try { return StartsWithJa(queryOs()); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException
                                       or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>言語の名前（ja・ja-JP・ja_JP.UTF-8 など）が日本語か。</summary>
    public static bool StartsWithJa(string? name)
        => name is { Length: >= 2 } && name.StartsWith("ja", StringComparison.OrdinalIgnoreCase)
           && (name.Length == 2 || !char.IsLetter(name[2]));

    /// <summary>Linux などの環境変数から言語の名前を取る（先に書いた物が勝つ。空は飛ばす）。</summary>
    public static string? FromEnvironment(params string?[] values)
    {
        foreach (string? v in values)
            if (!string.IsNullOrEmpty(v)) return v;
        return null;
    }

    /// <summary>OS に聞いた言語の名前（CultureInfo を見ない。試験からも呼ぶ）。</summary>
    public static string? QueryOs() => Query();

    private static string? Query()
    {
        if (OperatingSystem.IsWindows())
            return (GetUserDefaultUILanguage() & 0x3FF) == 0x11 ? "ja" : "other";
        if (OperatingSystem.IsMacOS()) return MacPreferredLanguage();
        return FromEnvironment(Environment.GetEnvironmentVariable("LC_ALL"),
                               Environment.GetEnvironmentVariable("LC_MESSAGES"),
                               Environment.GetEnvironmentVariable("LANG"));
    }

    [DllImport("kernel32.dll")]
    private static extern ushort GetUserDefaultUILanguage();

    // ── mac: 優先する言語の先頭（システム設定の「言語と地域」。別のプロセスは起こさない）──
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const uint Utf8 = 0x08000100;

    [DllImport(CoreFoundation)] private static extern IntPtr CFLocaleCopyPreferredLanguages();
    [DllImport(CoreFoundation)] private static extern nint CFArrayGetCount(IntPtr array);
    [DllImport(CoreFoundation)] private static extern IntPtr CFArrayGetValueAtIndex(IntPtr array, nint index);
    [DllImport(CoreFoundation)] private static extern byte CFStringGetCString(IntPtr str, byte[] buffer, nint size, uint encoding);
    [DllImport(CoreFoundation)] private static extern void CFRelease(IntPtr obj);

    private static string? MacPreferredLanguage()
    {
        IntPtr list = CFLocaleCopyPreferredLanguages();
        if (list == IntPtr.Zero) return null;
        try
        {
            if (CFArrayGetCount(list) < 1) return null;
            var buffer = new byte[64];
            if (CFStringGetCString(CFArrayGetValueAtIndex(list, 0), buffer, buffer.Length, Utf8) == 0) return null;
            int n = Array.IndexOf(buffer, (byte)0);
            return System.Text.Encoding.UTF8.GetString(buffer, 0, n < 0 ? buffer.Length : n);
        }
        finally { CFRelease(list); }
    }
}
