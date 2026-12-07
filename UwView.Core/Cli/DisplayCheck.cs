using System;

namespace UwView.Core.Cli;

/// <summary>
/// 画面を出す先があるか（Linux の DISPLAY）。画面を起動する前に見て、無ければ案内を出して失敗で終わるために使う。
/// </summary>
public static class DisplayCheck
{
    /// <summary>今の環境に画面を出す先が無いか（Linux で DISPLAY が空）。Linux 以外は常に false。</summary>
    public static bool Missing() => Missing(OperatingSystem.IsLinux(), Environment.GetEnvironmentVariable("DISPLAY"));

    /// <summary>判定の中身（試験用に、OS と DISPLAY の値を受け取る）。</summary>
    public static bool Missing(bool linux, string? display) => linux && string.IsNullOrEmpty(display);

    /// <summary>-open を断るときの文（先頭の「uvf: 」は呼び手が付ける）。</summary>
    public const string OpenJa = "画面を出す先（DISPLAY）がありません。-open は画面のある所で使ってください";

    /// <inheritdoc cref="OpenJa"/>
    public const string OpenEn = "no display (DISPLAY is not set). Use -open where there is a screen.";
}
