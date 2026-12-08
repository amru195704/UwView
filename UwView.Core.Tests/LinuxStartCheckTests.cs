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

    /// <summary>
    /// libicu の無い所でも、設定で選んだ言語が環境変数（LANG など）に勝つ（指示-20261208-04 の 4）。
    /// 設定ファイルは JSON の部品を使わずにバイトで読む（libicu が無いと、ふつうの読み方は落ちる）。
    /// </summary>
    [Fact]
    public void libicuが無くても設定で選んだ言語が勝つ()
    {
        static string? L(string json) => LinuxStartCheck.LanguageInSettings(System.Text.Encoding.UTF8.GetBytes(json));

        Assert.Equal("en", L("{\"Language\":\"en\"}"));
        Assert.Equal("ja", L("{\n  \"Theme\": \"Dark\",\n  \"Language\" :\t\"ja\",\n  \"X\": 1\n}"));
        Assert.Equal("ja", L("\uFEFF{\"Language\":\"ja\"}"));                          // BOM 付き
        Assert.Null(L("{\"Language\":null}"));                                           // 選んでいない
        Assert.Null(L("{\"Language\":\"\"}"));
        Assert.Null(L("{\"Language\":\"fr\"}"));                                         // 知らない言語は選んでいない扱い（画面と同じ）
        Assert.Null(L("{\"Theme\":\"Dark\"}"));
        Assert.Null(L(""));
        // 入れ子の中・値の側・文字列の中の "Language" は見ない
        Assert.Null(L("{\"LastSession\":{\"Language\":\"en\"}}"));
        Assert.Equal("ja", L("{\"A\":{\"Language\":\"en\"},\"B\":[\"Language\",\"en\"],\"Language\":\"ja\"}"));
        Assert.Equal("ja", L("{\"Note\":\"Language\",\"Language\":\"ja\"}"));
        Assert.Equal("en", L("{\"Note\":\"a\\\"b {[ \\\\\",\"Language\":\"en\"}"));   // 文字列の中の引用符・かっこ
        // 壊れていても例外を投げない
        Assert.Null(L("{\"Language\":\"ja"));
        Assert.Null(L("{\"Language\""));
        Assert.Null(L("}}}]]\"Language\":\"ja\""));
        Assert.Null(L("{\"Language"));

        // 設定で選んだ言語があればそれ、無ければ環境変数（LC_ALL → LC_MESSAGES → LANG）
        Assert.False(LinuxStartCheck.JapaneseWithoutIcu("en", null, null, "ja_JP.UTF-8"));
        Assert.True(LinuxStartCheck.JapaneseWithoutIcu("ja", "C", null, "en_US.UTF-8"));
        Assert.True(LinuxStartCheck.JapaneseWithoutIcu(null, null, null, "ja_JP.UTF-8"));
        Assert.False(LinuxStartCheck.JapaneseWithoutIcu(null, "C", null, "ja_JP.UTF-8"));
    }

    /// <summary>
    /// 設定ファイルは通常のファイルだけを読む。名前付きパイプ・フォルダ・デバイスは、待たずに「読めない」として返す
    /// （2026-12-08 検査 -05 の気づき 2: 名前付きパイプだと、開く所で相手を待ち続けて起動が返らなかった）。
    /// OS の関数（open・statx・read）を使うので Linux だけで確かめる。
    /// </summary>
    [Fact]
    public async Task 設定ファイルが通常のファイルでなければ待たずに読めない扱い()
    {
        if (!OperatingSystem.IsLinux()) return;
        string dir = Path.Combine(Path.GetTempPath(), "uvf-startcheck-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            string file = Path.Combine(dir, "settings.json");
            File.WriteAllText(file, "{\"Language\":\"en\"}");
            Assert.Equal("en", LinuxStartCheck.LanguageInSettingsFile(file));

            string empty = Path.Combine(dir, "empty.json");
            File.WriteAllText(empty, "");
            Assert.Null(LinuxStartCheck.LanguageInSettingsFile(empty));
            Assert.Null(LinuxStartCheck.LanguageInSettingsFile(Path.Combine(dir, "none.json")));
            Assert.Null(LinuxStartCheck.LanguageInSettingsFile(dir));              // フォルダ
            Assert.Null(LinuxStartCheck.LanguageInSettingsFile("/dev/zero"));     // デバイス（読めば終わらない）
            Assert.Null(LinuxStartCheck.LanguageInSettingsFile(null));

            // 通常のファイルへのリンクは読む
            string link = Path.Combine(dir, "link.json");
            File.CreateSymbolicLink(link, file);
            Assert.Equal("en", LinuxStartCheck.LanguageInSettingsFile(link));

            // 名前付きパイプ（書く相手がいない）: 待たずに返る
            string fifo = Path.Combine(dir, "fifo.json");
            using (var mk = System.Diagnostics.Process.Start("mkfifo", fifo)) mk.WaitForExit();
            Assert.True(File.Exists(fifo));
            var read = Task.Run(() => LinuxStartCheck.LanguageInSettingsFile(fifo));
            Assert.Same(read, await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(5))));   // 5 秒待っても返らなければ失敗
            Assert.Null(await read);

            // 大きなファイルは先頭（1 MiB）だけ見る
            string big = Path.Combine(dir, "big.json");
            File.WriteAllText(big, "{\"Pad\":\"" + new string('x', 2 << 20) + "\",\"Language\":\"en\"}");
            Assert.Null(LinuxStartCheck.LanguageInSettingsFile(big));
        }
        finally { Directory.Delete(dir, recursive: true); }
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
