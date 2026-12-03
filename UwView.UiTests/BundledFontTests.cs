using System;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Platform;

namespace UwView.UiTests;

/// <summary>
/// 同梱の等幅の字体（Noto Sans Mono CJK JP・OFL 1.1）が本体に入っていて、名前で引けて、日本語と数字を同じ字体で描けること。
/// 本文（ログ）とコマンドラインの等幅に使う（UwView.Desktop の Program が ViewFont.BundledFamily に入れる）。
/// あわせて、画面の既定の字体が日本語を持つ字体を先にしていること（Inter に日本語が混ざると数字・英字が上にずれる）。
/// </summary>
public class BundledFontTests
{
    private const string Bundled = "avares://UwView.Desktop/Assets/Fonts#Noto Sans Mono CJK JP";

    [AvaloniaFact]
    public void 同梱の等幅の字体を読めて_日本語と数字を描ける()
    {
        Assert.True(AssetLoader.Exists(new Uri("avares://UwView.Desktop/Assets/Fonts/NotoSansMonoCJKjp-Regular.otf")));
        Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(new FontFamily(Bundled)), out var g));
        Assert.Equal("Noto Sans Mono CJK JP", g!.FamilyName);
        Assert.NotEqual(0, g.CharacterToGlyphMap['補']);   // 日本語も同じ字体で描ける
        Assert.NotEqual(0, g.CharacterToGlyphMap['7']);
    }

    [AvaloniaFact]
    public void 本体は同梱の字体を本文の既定に入れる()
    {
        // Program.BundledMono（UwView.Desktop）と同じ文字列であること（Program は internal なので名前を読む）
        var t = Type.GetType("UwView.Desktop.Program, UwView.Desktop", throwOnError: true)!;
        var f = t.GetField("BundledMono");
        Assert.Equal(Bundled, f!.GetRawConstantValue());
    }

    [AvaloniaFact]
    public void 画面の既定の字体は日本語を持つ字体を先にする()
    {
        var f = Assert.IsType<FontFamily>(Avalonia.Application.Current!.Resources["ContentControlThemeFontFamily"]);
        Assert.Equal("Hiragino Sans", f.FamilyNames[0]);
        Assert.Contains("Inter", f.FamilyNames);
    }
}
