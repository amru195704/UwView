using System;
using System.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using UwView.Services;

namespace UwView.UiTests;

/// <summary>
/// v2.0.1 の検査で出た気づきの直し（指示-20261207-03）。
/// 英語の状態表示に全角のかっこを使わないこと。
/// </summary>
public class Review1207Tests
{
    [AvaloniaFact]
    public void 英語の状態表示とヒントは半角のかっこで書く()
    {
        OperationLog.Clear();
        try
        {
            // 時間の単位は表示言語で変わるので、OperationLog.Format の結果をそのまま当てる
            var elapsed = TimeSpan.FromMilliseconds(41);
            string time = OperationLog.Format(elapsed);
            OperationLog.Record("Open", elapsed, "3 lines");
            Assert.Equal($"Last: Open {time} (3 lines)", OperationLog.Summary(ja: false));
            Assert.EndsWith($"Open  {time} (3 lines)", OperationLog.Tip(ja: false));
            // 全角のかっこ（英語の字体に無い）を英語では使わない
            Assert.DoesNotContain(OperationLog.Summary(ja: false), c => c is '（' or '）');
            Assert.DoesNotContain(OperationLog.Tip(ja: false), c => c is '（' or '）');
            // 日本語はこれまでどおり全角のかっこ
            Assert.Equal($"直前: Open {time}（3 lines）", OperationLog.Summary(ja: true));
        }
        finally { OperationLog.Clear(); }
    }

    [AvaloniaFact]
    public void 行の文字は見本の基準線にそろえて描く()
    {
        // 日本語を持たない字体を選ぶと、日本語のある行だけ基準線が下がり、行番号とずれた（§7-4）。
        // どの文字列も、見本（英数字＋日本語）の基準線までずらして描く
        FormattedText Make(string text) => new(text, System.Globalization.CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, new Typeface(new FontFamily("Inter")), 14, Brushes.Black);
        var row = Make(UwView.Controls.RowMetrics.Sample);
        foreach (string text in new[] { "12", "Ag", "漢字", "12 漢字 Ag" })
        {
            var ft = Make(text);
            double shift = UwView.Controls.RowMetrics.Shift(row.Baseline, ft);
            Assert.True(shift >= 0);
            if (ft.Baseline <= row.Baseline) Assert.Equal(row.Baseline, ft.Baseline + shift, 6);
        }
        Assert.Contains('漢', UwView.Controls.RowMetrics.Sample);   // 見本に日本語が入っていること
        Assert.True(row.Height >= Make("Ag12").Height);              // 見本の高さは英数字だけより低くならない
    }
    /// <summary>
    /// 起動の引数と OS の「開け」の合図に同じファイルが重なっても、タブは 1 つ（指示-20261208-04 の 1）。
    /// macOS は、引数に付けたファイルを合図でも届ける（uvf -open a.log・本体に直接 a.log）。
    /// </summary>
    [AvaloniaFact]
    public async Task 起動の引数と開けの合図が重なってもタブは1つ()
    {
        var (_, view, vm) = UiHarness.OpenMainWindow();
        string a = UiHarness.WriteTempFile(["a1", "a2"]);
        string b = UiHarness.WriteTempFile(["b1"]);
        try
        {
            // 画面ができる前に合図が届いていた形（引数の分と合わせて渡される）。書き方の違う同じパスも 1 つに数える
            string aDotted = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(a)!, ".", System.IO.Path.GetFileName(a));
            view.RunStartup([a, aDotted, b, a]);
            // 起動の分を開いている途中に、同じ合図が後から届いた形
            UwView.App.RequestOpenFiles!([a]);
            UwView.App.RequestOpenFiles!([b, a]);
            await UiHarness.WaitUntil(() => vm.Tabs.Count >= 2, "a と b が開く");
            for (int i = 0; i < 5; i++) await UiHarness.Pump();
            Assert.Equal(2, vm.Tabs.Count);
            Assert.Single(vm.Tabs, t => t.FilePath == a);
            Assert.Single(vm.Tabs, t => t.FilePath == b);
        }
        finally { System.IO.File.Delete(a); System.IO.File.Delete(b); }
    }

    /// <summary>もう開いているファイルを OS から渡されたら、タブを増やさずにそのタブへ移る（指示-20261208-02 の 3）。</summary>
    [AvaloniaFact]
    public async Task 開いているファイルをOSから渡してもタブは増えない()
    {
        var (_, _, vm) = UiHarness.OpenMainWindow();
        string a = UiHarness.WriteTempFile(["a1", "a2"]);
        string b = UiHarness.WriteTempFile(["b1", "b2"]);
        try
        {
            UiHarness.OpenFile(a);
            UiHarness.OpenFile(b);
            await UiHarness.WaitUntil(() => vm.Tabs.Count == 2, "2 つ開く");
            Assert.Equal(b, vm.ActiveTab!.FilePath);

            UiHarness.OpenFile(a);                 // もう開いている
            await UiHarness.Pump();
            Assert.Equal(2, vm.Tabs.Count);
            Assert.Equal(a, vm.ActiveTab!.FilePath);

            // 開いている物と新しい物をいっしょに渡すと、新しい物だけが増える
            string c = UiHarness.WriteTempFile(["c1"]);
            try
            {
                UwView.App.RequestOpenFiles!([b, c, c]);
                await UiHarness.WaitUntil(() => vm.Tabs.Count == 3, "新しい 1 つだけ増える");
                await UiHarness.Pump();
                Assert.Equal(3, vm.Tabs.Count);
                Assert.Equal(c, vm.ActiveTab!.FilePath);
            }
            finally { File.Delete(c); }
        }
        finally { File.Delete(a); File.Delete(b); }
    }
}
