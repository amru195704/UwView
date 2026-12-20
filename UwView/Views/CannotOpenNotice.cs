using System;
using UwView.Core;
using UwView.Localization;

namespace UwView.Views;

/// <summary>開けないファイルの知らせの文。黙って失敗させず、必ず理由を出す。</summary>
internal static class CannotOpenNotice
{
    /// <summary>自動テスト用の差し替え（お知らせの窓）。文言はここに届く。</summary>
    internal static Action<string>? Override { get; set; }

    private static bool Ja => Localizer.Instance.Culture.TwoLetterISOLanguageName == "ja";

    /// <summary>
    /// 受け付けられない理由の説明文。<b>「壊れています」とは言わない</b>——名前と中身が違うだけで、ファイル自体は正しいことが多い。
    /// 壊れていると言われた利用者が元のファイルを消してしまう恐れがあるので、消さないよう添える。
    /// </summary>
    public static string Text(CompressedReject reject, string fileName) => reject switch
    {
        CompressedReject.TarArchive => T(
            $"{fileName} は複数のファイルをまとめた tar です（先に展開してください）。",
            $"{fileName} is a tar archive holding several files (please extract it first)."),
        CompressedReject.Unreadable => T(
            $"{fileName} を読めませんでした（アクセスできないか、使用中かもしれません）。",
            $"{fileName} could not be read (no access, or it may be in use)."),
        _ => T(
            $"{fileName} は名前のとおりの形式として読めません（中身がその形ではありません）。"
            + "別の形式かもしれません。ファイルは消さないでください。",
            $"{fileName} cannot be read in the format its name suggests (the contents are not in that form). "
            + "It may be another format. Please keep the file."),
    };

    public static string Zip(string fileName) => T(
        $"{fileName} は zip です。展開してから開いてください。",
        $"{fileName} is a zip file. Please extract it first.");

    private static string T(string ja, string en) => Ja ? ja : en;
}
