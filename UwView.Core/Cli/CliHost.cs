using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace UwView.Core.Cli;

/// <summary>
/// GUI 本体を CLI として動かすときの、プロセス環境まわり。
/// </summary>
public static class CliHost
{
    /// <summary>
    /// CLI の出力先を整える。Main の先頭で CLI と分かったら最初に呼ぶ。
    ///
    /// <b>Windows だけ必要。</b>GUI の exe は「コンソールを持たない種類（WinExe）」なので、
    /// コマンドプロンプトから起動しても標準出力がどこにもつながっていない。
    /// リダイレクト（<c>&gt; out.txt</c> や <c>| findstr</c>）されていればその先へ出るのでそのまま使い、
    /// つながっていない出力だけを、呼び出し元のコンソールにつなぎ直す。
    /// AttachConsole は、つながっていた標準入出力もコンソールの物に替えることがある。そのままだと
    /// <c>type app.log | uvf - 語</c> がキーボードを待ち、<c>uvf … &gt; out.txt</c> の結果がファイルに入らないので、
    /// つながっていた物は、つなぐ前に控えて元に戻す。
    /// </summary>
    public static void PrepareConsole()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            ConnectLostOutputs(new WindowsConsole());
            Console.OutputEncoding = new UTF8Encoding(false);   // 日本語の診断が化けないように
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or IOException) { }
    }

    /// <summary>
    /// つながっていない出力だけをコンソールにつなぐ。どちらもつながっていれば何もしない。
    /// 標準入力は、つながっていなければ、つないだ後のコンソールの物のままにする（キーボードから読む）。
    /// Windows の口を分けてあるのは、ほかの OS でも試験できるようにするため。
    /// </summary>
    internal static void ConnectLostOutputs(IConsoleWiring windows)
    {
        IntPtr input = windows.Get(StdInputHandle), output = windows.Get(StdOutputHandle), error = windows.Get(StdErrorHandle);
        bool inLost = !windows.IsAttached(input), outLost = !windows.IsAttached(output), errLost = !windows.IsAttached(error);
        if (!outLost && !errLost || !windows.AttachToParent()) return;

        if (!inLost) windows.Set(StdInputHandle, input);
        if (!outLost) windows.Set(StdOutputHandle, output);
        if (!errLost) windows.Set(StdErrorHandle, error);
        if (windows.OpenScreen() is not { } screen) return;
        if (outLost) windows.Set(StdOutputHandle, screen);
        if (errLost) windows.Set(StdErrorHandle, screen);
    }

    /// <summary>標準入出力のつなぎ替えに使う Windows の口。</summary>
    internal interface IConsoleWiring
    {
        IntPtr Get(int which);
        void Set(int which, IntPtr handle);
        /// <summary>ファイル・パイプなど、使える所につながっているか。</summary>
        bool IsAttached(IntPtr handle);
        /// <summary>呼び出し元のコンソールにつなぐ。標準入出力の 3 つとも、コンソールの物に替わることがある。</summary>
        bool AttachToParent();
        /// <summary>コンソールの画面を開く。開けなければ null。</summary>
        IntPtr? OpenScreen();
    }

    private sealed class WindowsConsole : IConsoleWiring
    {
        public IntPtr Get(int which) => GetStdHandle(which);
        public void Set(int which, IntPtr handle) => SetStdHandle(which, handle);
        public bool IsAttached(IntPtr h) => h != IntPtr.Zero && h != InvalidHandle && GetFileType(h) != FileTypeUnknown;
        public bool AttachToParent() => AttachConsole(AttachParentProcess);
        public IntPtr? OpenScreen()
        {
            IntPtr h = CreateFileW("CONOUT$", GenericRead | GenericWrite, FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            return h == InvalidHandle ? null : h;
        }
    }

    /// <summary>Windows の標準出力のハンドル。</summary>
    internal static IntPtr StandardOutputHandle() => GetStdHandle(StdOutputHandle);

    /// <summary>
    /// GUI を起動する（-open）。<b>自分自身の実行ファイル</b>を、CLI の目印を付けずに起動し直す。
    /// 同じ実行ファイルなので「GUI が見つからない」は起きない。
    /// </summary>
    public static bool LaunchSelfAsGui(IEnumerable<string> guiArgs)
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return false;
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
            foreach (string a in guiArgs) psi.ArgumentList.Add(a);
            LaunchFolder.Pass(psi);   // 画面の「コマンドライン」の基準フォルダーを、打ったフォルダーにする
            using var p = Process.Start(psi);
            return p is not null;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    // ── Windows のコンソール ─────────────────────────────────

    internal const int StdInputHandle = -10, StdOutputHandle = -11, StdErrorHandle = -12;
    private const int AttachParentProcess = -1;
    private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, FileShareWrite = 2, OpenExisting = 3;
    private const uint FileTypeUnknown = 0;
    private static readonly IntPtr InvalidHandle = new(-1);

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AttachConsole(int processId);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GetStdHandle(int which);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetStdHandle(int which, IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint GetFileType(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security,
                                             uint disposition, uint flags, IntPtr template);
}
