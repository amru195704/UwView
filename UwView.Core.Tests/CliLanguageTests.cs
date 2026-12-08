using System.Globalization;
using UwView.Core.Cli;

namespace UwView.Core.Tests;

/// <summary>CLI の表示言語はアプリの設定で選んだ言語（9.14修正）。</summary>
public class CliLanguageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "uvf-clilang-" + Guid.NewGuid().ToString("N"));

    public CliLanguageTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string Settings(string json)
    {
        string path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void 設定で選んだ言語がOSより優先される()
    {
        var saved = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("ja-JP");
            Assert.False(CliLanguage.IsJapaneseFromSettings(Settings("""{ "Language": "en", "License": {} }""")));
            CultureInfo.CurrentUICulture = new CultureInfo("en-US");
            Assert.True(CliLanguage.IsJapaneseFromSettings(Settings("""{ "Language": "ja" }""")));
        }
        finally { CultureInfo.CurrentUICulture = saved; }
    }

    [Fact]
    public void 未設定や読めない設定ならOSの表示言語に従う()
    {
        var saved = CultureInfo.CurrentUICulture;
        try
        {
            foreach (var (culture, ja) in new[] { ("ja-JP", true), ("en-US", false), ("fr-FR", false) })
            {
                CultureInfo.CurrentUICulture = new CultureInfo(culture);
                Assert.Equal(ja, CliLanguage.IsJapaneseFromSettings(Path.Combine(_dir, "missing.json")));
                Assert.Equal(ja, CliLanguage.IsJapaneseFromSettings(Settings("""{ "Language": null }""")));
                Assert.Equal(ja, CliLanguage.IsJapaneseFromSettings(Settings("""{ "Language": "" }""")));
                Assert.Equal(ja, CliLanguage.IsJapaneseFromSettings(Settings("{ broken")));
            }
        }
        finally { CultureInfo.CurrentUICulture = saved; }
    }
    // ── OS の言語（設定で選んでいないとき。画面と CLI が同じ関数で決める。指示-20261208-02 の 4）──

    [Theory]
    [InlineData("ja", true)]
    [InlineData("ja-JP", true)]
    [InlineData("ja_JP.UTF-8", true)]
    [InlineData("JA_jp", true)]
    [InlineData("en-US", false)]
    [InlineData("jav", false)]          // ジャワ語
    [InlineData("C", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void 言語の名前が日本語かを見分ける(string? name, bool expected)
        => Assert.Equal(expected, OsLanguage.StartsWithJa(name));

    [Fact]
    public void CultureInfoで分かるときはOSに聞かない()
    {
        Assert.True(OsLanguage.IsJapanese("ja-JP", () => throw new InvalidOperationException("聞いてはいけない")));
        Assert.False(OsLanguage.IsJapanese("en-US", () => "ja-JP"));
    }

    [Fact]
    public void CultureInfoが言語なしならOSに聞く()
    {
        // CLI（ICU を使わない作り）はいつもここを通る。前は、ここで必ず英語になっていた
        Assert.True(OsLanguage.IsJapanese("", () => "ja_JP.UTF-8"));
        Assert.False(OsLanguage.IsJapanese("", () => "en_US.UTF-8"));
        Assert.False(OsLanguage.IsJapanese("", () => null));
        Assert.False(OsLanguage.IsJapanese("", () => throw new DllNotFoundException()));   // 聞けなければ英語
    }

    [Fact]
    public void 環境変数は先に書いた物が勝ち空は飛ばす()
    {
        Assert.Equal("ja_JP.UTF-8", OsLanguage.FromEnvironment(null, "", "ja_JP.UTF-8"));
        Assert.Equal("C", OsLanguage.FromEnvironment("C", "ja_JP.UTF-8", "ja_JP.UTF-8"));
        Assert.Null(OsLanguage.FromEnvironment(null, "", null));
    }

    [Fact]
    public void このPCのOSに聞いても落ちない()
    {
        string? name = OsLanguage.QueryOs();
        if (OperatingSystem.IsMacOS()) Assert.False(string.IsNullOrEmpty(name), "mac の優先する言語が取れない");
    }
}
