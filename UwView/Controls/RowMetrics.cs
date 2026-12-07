using System;
using Avalonia.Media;

namespace UwView.Controls;

/// <summary>
/// 行の高さと文字の基準線のそろえ方（本文と結果の一覧で共通）。
/// <para>
/// 設定で日本語を持たない字体を選ぶと、日本語は別の字体（代わりの字体）で描かれる。代わりの字体は背が高いことがあり、
/// 日本語のある行だけ文字が下がって、行番号（数字だけ）と本文の高さがずれた（v2.0.1 の検査の気づき §7-4）。
/// そこで、行の高さと基準線を「英数字＋日本語」の見本で 1 回測り、どの文字列もその基準線に合わせて描く。
/// 日本語を持つ字体（同梱の字体など）では、見本の高さは英数字だけのときと同じなので、見た目は変わらない。
/// </para>
/// </summary>
internal static class RowMetrics
{
    /// <summary>行の高さと基準線を測る見本（英数字と日本語）。</summary>
    public const string Sample = "Ag12漢";

    /// <summary>この文字列を行の基準線に合わせるために、下へずらす量（基準線が見本より上にある分）。</summary>
    public static double Shift(double rowBaseline, FormattedText text) => Math.Max(0, rowBaseline - text.Baseline);
}
