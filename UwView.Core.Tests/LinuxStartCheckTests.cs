using UwView.Core.Cli;

namespace UwView.Core.Tests;

/// <summary>
/// Linux で画面を起動する前の確かめ（指示-20261207-03）。画面を出す先（DISPLAY）・libicu・画面用のライブラリが無いときに、
/// スタックを出して落ちずに出す案内の中身。実際に libicu の無い所で落ちないことは、コンテナで確かめる。
/// </summary>
public class LinuxStartCheckTests
{
    [Fact]
    public void 画面が無ければCLIを案内し_あればlibicuを案内する()
    {
        Assert.Equal("UwView: no display (DISPLAY is not set). Use the uvf command where there is no screen.",
                     LinuxStartCheck.Message("UwView", "uvf", ja: false, noDisplay: true));
        Assert.Contains("DISPLAY", LinuxStartCheck.Message("UwView", "uvf", ja: true, noDisplay: true));
        Assert.Contains("uvf", LinuxStartCheck.Message("UwView", "uvf", ja: true, noDisplay: true));
        Assert.Contains("libicu", LinuxStartCheck.Message("UwView", "uvf", ja: false, noDisplay: false));
        Assert.Contains("libicu", LinuxStartCheck.Message("UwView", "uvf", ja: true, noDisplay: false));
        // 名前は呼び手が渡したものが出る
        Assert.StartsWith("App: ", LinuxStartCheck.Message("App", "cmd", ja: false, noDisplay: false));
        Assert.Contains("the cmd command", LinuxStartCheck.Message("App", "cmd", ja: false, noDisplay: true));
        // 英語の文は半角だけ
        Assert.DoesNotContain(LinuxStartCheck.Message("UwView", "uvf", ja: false, noDisplay: true), c => c > 0x7F);
        Assert.DoesNotContain(LinuxStartCheck.Message("UwView", "uvf", ja: false, noDisplay: false), c => c > 0x7F);
    }

    [Fact]
    public void 言語と名前と設定の読み方()
    {
        Assert.True(LinuxStartCheck.Japanese(null, "", "ja_JP.UTF-8"));
        Assert.False(LinuxStartCheck.Japanese("C", null, "ja_JP.UTF-8"));   // 先に見るもの（LC_ALL）で決まる
        Assert.False(LinuxStartCheck.Japanese(null, null, null));

        Assert.Equal("libicuuc.so.50", LinuxStartCheck.IcuName(50));
        Assert.Equal("libicuuc.so.74", LinuxStartCheck.IcuName(74));
        Assert.Equal("libicuuc.so.255", LinuxStartCheck.IcuName(255));

        Assert.True(LinuxStartCheck.InvariantRequested("1", null));
        Assert.True(LinuxStartCheck.InvariantRequested("True", null));
        Assert.True(LinuxStartCheck.InvariantRequested(null, true));
        Assert.False(LinuxStartCheck.InvariantRequested("0", false));
        Assert.False(LinuxStartCheck.InvariantRequested(null, null));
    }

    [Fact]
    public void 足りないライブラリの名前を例外から取り出す()
    {
        var inner = new DllNotFoundException(
            "Unable to load shared library 'libSkiaSharp' or one of its dependencies. In order to help diagnose...\n"
            + "libfontconfig.so.1: cannot open shared object file: No such file or directory\n"
            + "/app/libSkiaSharp: cannot open shared object file: No such file or directory");
        var ex = new TypeInitializationException("SkiaSharp.SKImageInfo", inner);
        Assert.Equal("libfontconfig.so.1: cannot open shared object file: No such file or directory",
                     LinuxStartCheck.MissingLibrary(ex));
        Assert.Null(LinuxStartCheck.MissingLibrary(new InvalidOperationException("x")));
        Assert.Null(LinuxStartCheck.MissingLibrary(null));
        Assert.Contains("libfontconfig.so.1", LinuxStartCheck.MissingLibraryMessage("UwView", "uvf", ja: false, "libfontconfig.so.1: ..."));
        Assert.Contains("uvf", LinuxStartCheck.MissingLibraryMessage("UwView", "uvf", ja: true, "x"));
    }

    [Fact]
    public void 起動の途中の例外は案内にして終了コード1で返す()
    {
        var saved = Console.Error;
        var err = new StringWriter();
        Console.SetError(err);
        try
        {
            Assert.Equal(7, LinuxStartCheck.Guard("UwView", "uvf", () => false, () => 7));   // 起動できたらその終了コード
            Assert.Equal(1, LinuxStartCheck.Guard("UwView", "uvf", () => false,
                                                  () => throw new InvalidOperationException("XOpenDisplay failed")));
            Assert.Contains("no display", err.ToString());
            // ほかの例外はそのまま出す（握りつぶさない）
            Assert.Throws<InvalidOperationException>(() => LinuxStartCheck.Guard("UwView", "uvf", () => false,
                                                                                 () => throw new InvalidOperationException("x")));
        }
        finally { Console.SetError(saved); }
    }

    [Fact]
    public void Linux以外では確かめをせずに起動を続ける()
    {
        if (OperatingSystem.IsLinux()) return;   // Linux では DISPLAY と libicu の有無で結果が変わる（コンテナで確かめる）
        Assert.Null(LinuxStartCheck.Run("UwView", "uvf", () => throw new InvalidOperationException("設定は読まない")));
    }
}
