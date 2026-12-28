// 「改善提案」ボタン（主の窓の道具の並び・ヘルプのメニュー・について の窓）と、クラッシュの記録の窓の試験。共通の部品の試験は FeedbackTests.cs。
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using UwView.Localization;
using UwView.Services;
using Xunit;

namespace UwView.UiTests;

[Collection("CrashLog")]
public class FeedbackUiTests
{
    private static string[] Heads(NativeMenu m) => [.. m.Items.Select(i => i is NativeMenuItemSeparator ? "—" : ((NativeMenuItem)i).Header ?? "")];

    [AvaloniaFact]
    public void 道具の並びとヘルプとについての窓に改善があり押すと投稿ページを開く()
    {
        Localizer.Instance.SetLanguage("ja");
        // クラッシュの記録の無い置き場所（ほかの試験が記録を書いた置き場所を使わない）
        CrashLog.Install(Path.Combine(Path.GetTempPath(), "uw-feedback-ui-" + Guid.NewGuid().ToString("N"), "logs"), "UwView", "test");
        var (w, view, _) = UiHarness.OpenMainWindow();
        var opened = new List<string>();
        App.OpenFeedbackUrl = opened.Add;
        try
        {
            var b = view.GetVisualDescendants().OfType<Button>().Single(x => x.Name == "FeedbackButton");
            Assert.Equal("改善提案", b.Content);
            Assert.Equal("要望・不具合・その他を投稿ページに書きます（ブラウザで開きます）", ToolTip.GetTip(b));
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            string url = Assert.Single(opened);
            Assert.StartsWith(UwView.Services.Feedback.PageJa + "#app=UwView&ver=", url);
            Assert.Matches("&id=UwView-[2-9A-HJKMNP-Z]{4}-[2-9A-HJKMNP-Z]{4}", url);

            // ヘルプ（mac のメニューバー）: お問い合わせのすぐ下
            var help = NativeMenu.GetMenu(w)!.Items.OfType<NativeMenuItem>().Single(i => i.Header == Localizer.Instance["HelpMenu"]).Menu!;
            var heads = Heads(help);
            Assert.Equal("改善提案", heads[Array.IndexOf(heads, "お問い合わせ") + 1]);
            // ヘルプ（Windows・Linux の窓の中のメニュー）
            var win = w.FindControl<Menu>("WinMenu")!;
            var winHelp = win.Items.OfType<MenuItem>().Single(i => (string?)i.Header == Localizer.Instance["HelpMenu"]);
            var winHeads = winHelp.Items.Select(i => i is MenuItem mi ? (string?)mi.Header ?? "" : "—").ToArray();
            Assert.Equal("改善提案", winHeads[Array.IndexOf(winHeads, "お問い合わせ") + 1]);

            // について の窓
            var about = App.ShowAbout();
            Dispatcher.UIThread.RunJobs();
            var ab = about.GetVisualDescendants().OfType<Button>().Single(x => x.Name == "AboutFeedback");
            Assert.Equal("改善提案", ab.Content);
            opened.Clear();
            ab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.StartsWith(UwView.Services.Feedback.PageJa + "#app=UwView&", Assert.Single(opened));
            about.Close();

            // 英語
            Localizer.Instance.SetLanguage("en");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Feedback", b.Content);
            heads = Heads(help);
            Assert.Equal("Feedback", heads[Array.IndexOf(heads, "Support / Contact") + 1]);
            opened.Clear();
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.StartsWith(UwView.Services.Feedback.PageEn + "#app=UwView&", Assert.Single(opened));
        }
        finally
        {
            App.OpenFeedbackUrl = null;
            Localizer.Instance.SetLanguage("ja");
            w.Close();
        }
    }

    /// <summary>クラッシュの記録があるときの窓: 渡す文をそのまま見せ、選べて、写せる（日英）。</summary>
    [AvaloniaFact]
    public void クラッシュの記録の窓は渡す文をそのまま見せる()
    {
        var crash = new FeedbackCrash("time: 2026-12-26 22:10:05 +09:00\nversion: UwView 3.1.2\nwhere: UIThread\ntype: System.InvalidOperationException\nat A.B()",
                                      "time: 2026-12-26 22:10:05 +09:00\nversion: UwView 3.1.2\nwhere: UIThread\ntype: System.InvalidOperationException\nat A.B()\nat C.D()", "mark");
        var url = Feedback.BuildUrl(Feedback.PageJa, "UwView", "3.1.2", "macOS", "UwView-2345-6789", crash.Summary);
        var plan = new FeedbackPlan("https://example.invalid/feedback/#app=UwView", crash, url);
        foreach (bool ja in new[] { true, false })
        {
            var w = new FeedbackWindow(plan, ja);
            w.Show();
            try
            {
                Assert.Equal(url.CrashIncluded, w.CrashText.Text);
                Assert.True(w.CrashText.IsReadOnly);
                Assert.True(w.SendCrash.IsChecked);
                Assert.Equal(ja ? "改善提案の投稿" : "Send feedback", w.Title);
                Assert.Equal(ja ? "クラッシュの記録も送る" : "Also send the crash record", w.SendCrash.Content);
                Assert.Equal(ja ? "記録をコピー" : "Copy record", w.CopyButton.Content);
                Assert.Equal(ja ? "ページを開く" : "Open page", w.OpenButton.Content);
                foreach (Control c in new Control[] { w.CrashText, w.SendCrash, w.CopyButton, w.CancelButton, w.OpenButton })
                    Assert.NotNull(ToolTip.GetTip(c));
                w.SendCrash.IsChecked = false;
                w.OpenButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(FeedbackChoice.Open, w.Choice);   // 外すと記録を付けずに開く
            }
            finally { w.Close(); }
        }
    }
}
