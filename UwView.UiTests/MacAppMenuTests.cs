// mac のアプリ名のメニュー（隠す・終了など）とメニューバーの見出しの文言が、画面の言語に合うかの試験。
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using UwView.Localization;
using Xunit;

namespace UwView.UiTests;

public class MacAppMenuTests
{
    private static string[] Heads(NativeMenu m) => [.. m.Items.Select(i => i is NativeMenuItemSeparator ? "—" : ((NativeMenuItem)i).Header ?? "")];

    private static readonly string[] Ja =
        ["UwView について", "—", "設定…", "—", "UwView を隠す", "ほかを隠す", "すべてを表示", "—", "UwView を終了"];

    private static readonly string[] En =
        ["About UwView", "—", "Settings…", "—", "Hide UwView", "Hide Others", "Show All", "—", "Quit UwView"];

    [AvaloniaFact]
    public void アプリ名のメニューは言語を切り替えるとその言語になる()
    {
        var menu = NativeMenu.GetMenu(Application.Current!)!;
        try
        {
            Localizer.Instance.SetLanguage("en");
            Assert.Equal(En, Heads(menu));
            Localizer.Instance.SetLanguage("ja");
            Assert.Equal(Ja, Heads(menu));
            Localizer.Instance.SetLanguage("en");
            Assert.Equal(En, Heads(menu));
        }
        finally { Localizer.Instance.SetLanguage("ja"); }
        Assert.Equal(["Cmd+OemComma", "Cmd+H", "Alt+Cmd+H", "Cmd+Q"],
            menu.Items.OfType<NativeMenuItem>().Where(i => i.Gesture is not null).Select(i => i.Gesture!.ToString().Replace("Meta", "Cmd").Replace("Win", "Cmd")));
    }

    /// <summary>既定の英語の項目（Services・Hide・Quit など）を出さない設定が、本物の起動の道に入っている。</summary>
    [Fact]
    public void 既定の英語の項目を出さない()
    {
        var program = Assembly.Load("UwView.Desktop").GetType("UwView.Desktop.Program", throwOnError: true)!;
        var options = (MacOSPlatformOptions)program.GetField("MacOptions", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        Assert.True(options.DisableDefaultApplicationMenuItems);
    }

    [AvaloniaFact]
    public void 言語を切り替えるとメニューバーの見出しと中の項目もその言語になる()
    {
        Localizer.Instance.SetLanguage("ja");
        var (w, _, _) = UiHarness.OpenMainWindow();
        try
        {
            var menu = NativeMenu.GetMenu(w)!;
            var items = menu.Items.ToList();
            string[] All() => [.. Heads(menu), .. menu.Items.OfType<NativeMenuItem>().SelectMany(i => Heads(i.Menu!))];
            string[] ja = ["ファイル", "ヘルプ", "開く…", "コマンドライン…", "ブックマークを書き出す…", "—", "閉じる", "すべて閉じる",
                "使い方", "最新情報", "お問い合わせ", "改善提案", "—", "GitHub: UwView", "GitHub: amru195704", "—", "コマンドライン設定…"];
            Assert.Equal(ja, All());
            Localizer.Instance.SetLanguage("en");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(["File", "Help"], Heads(menu));
            Assert.DoesNotContain(All(), h => h.Any(c => c >= 0x3000));
            Localizer.Instance.SetLanguage("ja");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(ja, All());
            Assert.Equal(items, menu.Items.ToList());   // 入れ直しても同じ項目・同じ並び
        }
        finally { Localizer.Instance.SetLanguage("ja"); w.Close(); }
    }
}
