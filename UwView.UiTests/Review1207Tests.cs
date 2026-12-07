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
}
