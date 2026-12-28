// 「改善提案」ボタンを押したときの流れと、クラッシュの記録があるときの小さな窓。
// 記録が無ければ窓を出さずに投稿ページを開く。あれば渡す文をそのまま見せ、「クラッシュの記録も送る」を選べるようにする。
// アプリからは送らない（送ったかどうかも分からないので「送った」とは書かない）。ページに渡した記録は、次から自動では出さない。
// このファイルは Uw シリーズの画面のアプリで同じ物を使う。違うのは先頭の名前空間だけ。
using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;

namespace UwView.Services;

/// <summary>アプリごとの値。JaOnly なら言語に関わらず日本語のページだけを開く。</summary>
internal sealed record FeedbackContext(string App, string Version, string? Build, string? SettingsFolder, string? CrashLogPath, bool Ja, bool JaOnly = false)
{
    public string Page => Ja || JaOnly ? Feedback.PageJa : Feedback.PageEn;
}

/// <summary>押したときに開く URL（記録なし）と、記録を付けた URL（ある時だけ）。</summary>
internal sealed record FeedbackPlan(string PlainUrl, FeedbackCrash? Crash, FeedbackUrl? WithCrash);

internal enum FeedbackChoice { Cancel, Open, OpenWithCrash }

internal static class FeedbackFlow
{
    /// <summary>試験用: 窓を出す代わりに呼ぶ（null なら窓を出す）。</summary>
    public static Func<FeedbackPlan, FeedbackChoice>? ChooseForTest;

    /// <summary>端末番号を用意し、渡す URL を作る（画面を使わない）。</summary>
    public static FeedbackPlan Prepare(FeedbackContext ctx)
    {
        string id = Feedback.DeviceNumber(ctx.SettingsFolder, ctx.App);
        string ver = Feedback.VersionText(ctx.Version, ctx.Build);
        string os = Feedback.OsText();
        string plain = Feedback.BuildUrl(ctx.Page, ctx.App, ver, os, id, null).Url;
        var crash = Feedback.PendingCrash(ctx.CrashLogPath);
        if (crash is null) return new FeedbackPlan(plain, null, null);
        var with = Feedback.BuildUrl(ctx.Page, ctx.App, ver, os, id, crash.Summary);
        return with.CrashIncluded is null ? new FeedbackPlan(plain, null, null) : new FeedbackPlan(plain, crash, with);
    }

    /// <summary>「改善提案」ボタン・メニューから呼ぶ。open は既定のブラウザで URL を開く処理（アプリの今の物）。投げない。</summary>
    public static async Task RunAsync(Window? owner, FeedbackContext ctx, Action<string> open)
    {
        FeedbackPlan plan;
        try { plan = Prepare(ctx); }
        catch { plan = new FeedbackPlan(ctx.Page, null, null); }
        try
        {
            if (plan.Crash is null || plan.WithCrash is null) { open(plan.PlainUrl); return; }
            FeedbackChoice choice;
            if (ChooseForTest is { } f) choice = f(plan);
            else
            {
                var win = new FeedbackWindow(plan, ctx.Ja || ctx.JaOnly);
                if (owner is not null) await win.ShowDialog(owner);
                else
                {
                    var done = new TaskCompletionSource();
                    win.Closed += (_, _) => done.TrySetResult();
                    win.Show();
                    await done.Task;
                }
                choice = win.Choice;
            }
            switch (choice)
            {
                case FeedbackChoice.OpenWithCrash:
                    open(plan.WithCrash.Url);
                    Feedback.MarkPassed(ctx.CrashLogPath, plan.Crash);
                    break;
                case FeedbackChoice.Open:
                    open(plan.PlainUrl);
                    break;
            }
        }
        catch { }
    }
}

/// <summary>クラッシュの記録があるときの窓（渡す文をそのまま見せる）。</summary>
internal sealed class FeedbackWindow : Window
{
    public FeedbackChoice Choice { get; private set; } = FeedbackChoice.Cancel;

    /// <summary>試験用に部品を見せる。</summary>
    public CheckBox SendCrash { get; }
    public TextBox CrashText { get; }
    public Button CopyButton { get; }
    public Button OpenButton { get; }
    public Button CancelButton { get; }
    public TextBlock Note { get; }

    private readonly FeedbackPlan _plan;

    public FeedbackWindow(FeedbackPlan plan, bool ja)
    {
        _plan = plan;
        string T(string j, string e) => ja ? j : e;
        Title = T("改善提案の投稿", "Send feedback");
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var intro = new TextBlock
        {
            Text = T("前回、アプリが思わぬ形で止まった記録があります。投稿ページに次の要約を渡せます。"
                     + "例外の文・ファイルの名前と場所・キーは入れていません。ページで中身を確かめてから送信してください。",
                     "The app recorded an unexpected stop last time. You can pass the summary below to the feedback page. "
                     + "It does not include the error message, file names or locations, or keys. Check it on the page before you send it."),
            TextWrapping = TextWrapping.Wrap,
        };
        CrashText = new TextBox
        {
            Text = plan.WithCrash?.CrashIncluded ?? "",
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Menlo, Consolas, monospace"),
            FontSize = 12,
            Height = 220,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(CrashText, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        SendCrash = new CheckBox { Content = T("クラッシュの記録も送る", "Also send the crash record"), IsChecked = true };
        Note = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.8 };
        CopyButton = new Button { Content = T("記録をコピー", "Copy record") };
        CancelButton = new Button { Content = T("やめる", "Cancel"), IsCancel = true };
        OpenButton = new Button { Content = T("ページを開く", "Open page"), IsDefault = true };
        ToolTip.SetTip(CrashText, T("投稿ページに渡す文です（読むだけ）", "The text passed to the feedback page (read-only)"));
        ToolTip.SetTip(SendCrash, T("外すと、クラッシュの記録を付けずにページを開きます", "Clear it to open the page without the crash record"));
        ToolTip.SetTip(CancelButton, T("ページを開かずに閉じます（Esc）", "Closes without opening the page (Esc)"));
        ToolTip.SetTip(CopyButton, T("伏せた形の記録の全体をクリップボードに写します", "Copies the whole masked record to the clipboard"));
        ToolTip.SetTip(OpenButton, T("ブラウザで投稿ページを開きます（送信はページで）", "Opens the feedback page in your browser (you send it from the page)"));

        CopyButton.Click += async (_, _) =>
        {
            try
            {
                if (Clipboard is { } c) await c.SetTextAsync(_plan.Crash?.Full ?? "");
                Note.Text = T("記録を写しました（伏せた形）。", "Copied the record (masked).");
            }
            catch { Note.Text = T("写せませんでした。", "Could not copy."); }
        };
        CancelButton.Click += (_, _) => { Choice = FeedbackChoice.Cancel; Close(); };
        OpenButton.Click += (_, _) =>
        {
            Choice = SendCrash.IsChecked == true ? FeedbackChoice.OpenWithCrash : FeedbackChoice.Open;
            Close();
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { Choice = FeedbackChoice.Cancel; Close(); } };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(CopyButton);
        buttons.Children.Add(CancelButton);
        buttons.Children.Add(OpenButton);
        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 10 };
        panel.Children.Add(intro);
        panel.Children.Add(CrashText);
        panel.Children.Add(SendCrash);
        panel.Children.Add(Note);
        panel.Children.Add(buttons);
        Content = panel;
    }
}
