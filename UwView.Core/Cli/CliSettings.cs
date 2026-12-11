using System.Text.Json;
using System.Text.Json.Nodes;

namespace UwView.Core.Cli;

/// <summary>
/// CLI がアプリの設定ファイルを読む係。
/// 読めない・無い・形が違うときは既定値を返す（CLI を設定ファイルの状態で止めない）。
///
/// 書き込みは <c>--tune --apply</c> だけが使う（Wide Field v1.7.0 段階1-b）。
/// 表を読んで画面に打ち込む手順を挟むとやらない人が出るため、CLI から保存できるようにしてある。
/// </summary>
public static class CliSettings
{
    /// <summary>画面の設定「1回の検索で保持する最大ヒット数」（AppSettings.SearchMaxHits と同じ名前）。</summary>
    public const string SearchMaxHitsKey = "SearchMaxHits";

    public static string PathFor(string appDataFolder) => Path.Combine(
        AppDataLocation.Root(), appDataFolder, "settings.json");   // ~/.config が無くても今いるフォルダを読まない（2026-11-27）

    /// <summary>
    /// 設定の「1回の検索で保持する最大ヒット数」（0＝無制限）。設定が無ければ無制限。
    /// v1.6.0 の既定（<see cref="SearchService.LegacyDefaultMaxHits"/>＝100万件）が保存されているだけなら、
    /// 新しい既定＝無制限として読む（9.16修正）。
    /// </summary>
    public static int ReadSearchMaxHits(string appDataFolder) => ReadSearchMaxHitsFrom(PathFor(appDataFolder));

    public static int ReadSearchMaxHitsFrom(string settingsPath)
    {
        int n = ReadIntFrom(settingsPath, SearchMaxHitsKey, 0);
        return n == SearchService.LegacyDefaultMaxHits ? 0 : n;
    }

    public static int ReadInt(string appDataFolder, string key, int fallback)
        => ReadIntFrom(PathFor(appDataFolder), key, fallback);

    public static int ReadIntFrom(string settingsPath, string key, int fallback)
        => Read(settingsPath, key) is JsonValue v && v.TryGetValue(out int n) ? n : fallback;

    public static string? ReadStringFrom(string settingsPath, string key)
        => Read(settingsPath, key) is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    /// <summary>
    /// 設定ファイルの1つのキーを書き替える（ほかのキーはそのまま）。書けたら true。
    /// 設定ファイルがまだ無ければ作る。画面が開いていると、画面の保存で上書きされることがある。
    /// </summary>
    public static bool WriteInt(string appDataFolder, string key, int value)
        => WriteIntTo(PathFor(appDataFolder), key, value);

    public static bool WriteIntTo(string settingsPath, string key, int value)
    {
        try
        {
            // 無ければ新しく作る。あるが読めない（権限・大きすぎる・通常のファイルでない）なら、ここで例外になり、書かない
            // （読めないまま書き戻すと、ほかのキーを失う。2026-12-09 検査 -02 の A-1）
            // JSON として読めるが設定の形（object）でない物（[]・null など）も、書かない（指示-20261211-10。前は空から書き直して中身を失った）
            JsonObject root;
            if (SmallFile.ReadForUpdate(settingsPath) is { } text)
            {
                if (JsonNode.Parse(text) is JsonObject existing) root = existing;
                else return false;
            }
            else root = new JsonObject();
            root[key] = value;
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
            // 書き切ってから置き換える（途中で落ちても設定を壊さない。リンクは切らず、権限は保つ）
            SmallFile.WriteText(settingsPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return true;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>設定の支援の案内の記録（AppSettings.SupportBanner と同じ名前）。</summary>
    public const string SupportBannerKey = "SupportBanner";

    /// <summary>
    /// 支援の案内を止めているか（設定の「支援の案内を表示しない」＝<c>SupportBanner.Disabled</c>、
    /// または帯の［支援する］を押した＝<c>SupportBanner.Supported</c>）。読めなければ false（止めていない）。
    /// CLI の <c>--version</c>／<c>--help</c> の最後の 1 行もこれで止まる（指示-20261113-05）。
    /// </summary>
    public static bool ReadSupportStoppedFrom(string settingsPath)
        => Read(settingsPath, SupportBannerKey) is JsonObject o
           && (IsTrue(o["Disabled"]) || IsTrue(o["Supported"]));

    private static bool IsTrue(JsonNode? n) => n is JsonValue v && v.TryGetValue(out bool b) && b;

    private static JsonNode? Read(string settingsPath, string key)
    {
        try
        {
            if (UwView.Core.SmallFile.CanRead(settingsPath) && JsonNode.Parse(UwView.Core.SmallFile.ReadText(settingsPath)) is JsonObject root)
                return root[key];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return null;
    }
}
