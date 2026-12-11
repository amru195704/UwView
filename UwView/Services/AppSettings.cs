using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using UwView.Core;

namespace UwView.Services;

/// <summary>定義済みフィルタ（実装指示書_その他4機能 §A）。名前付きの検索パターン。</summary>
public sealed class PredefinedFilter
{
    public string Name { get; set; } = "";
    public string Pattern { get; set; } = "";
    public bool IsRegex { get; set; }
    public bool IgnoreCase { get; set; }

    /// <summary>
    /// ひな形のときの、置き換えて使う語（例 <c>語1</c>・<c>語2</c>）。選ぶと検索欄に入り、最初の語が選ばれた状態になる
    ///（そのまま探さない。v1.8.2 extFS E-1）。ひな形でなければ null。
    /// </summary>
    public List<string>? Placeholders { get; set; }

    public override string ToString() => Name; // ComboBox 等の既定表示
}

/// <summary>ファイルごとの復元状態（実装指示書_その他4機能 §C）。キー=パス、妥当性=長さ+mtime。</summary>
public sealed class PerFileState
{
    public string PathKey { get; set; } = "";
    public long Length { get; set; }
    public long MtimeTicks { get; set; }
    public int Mode { get; set; }               // 0=Page, 1=Line
    public long TopByteOffset { get; set; }
    public long TopLine { get; set; }
    public string? Encoding { get; set; }        // EncodingChoice の名前
    public bool IsTailing { get; set; }
    public List<long> Bookmarks { get; set; } = new();
    public string? ActiveSetId { get; set; }     // 色分けハイライタのアクティブセット

    /// <summary>先頭と、記録したときの末尾の手前の指紋（追記だけかを見分ける。<see cref="BookmarkMemory"/>）。</summary>
    public string? HeadHash { get; set; }
    public string? TailHash { get; set; }
}

/// <summary>
/// 「コマンドライン」ダイアログの 1 回分。基準フォルダー・2 つの欄・除外のチェックを<b>1 組で</b>残す
///（相対パスの指定は基準フォルダーとそろって初めて意味を持つ。Finder Scope §3.1）。
/// </summary>
public sealed class CommandHistoryEntry
{
    public string BaseFolder { get; set; } = "";
    public string FilePattern { get; set; } = "";
    public string SearchPattern { get; set; } = "";
    public bool FollowIgnore { get; set; } = true;

    public bool SameAs(CommandHistoryEntry other)
        => BaseFolder == other.BaseFolder && FilePattern == other.FilePattern
           && SearchPattern == other.SearchPattern && FollowIgnore == other.FollowIgnore;
}

/// <summary>最近使ったファイルの1件（V1.1.1 §2-2）。</summary>
public sealed class RecentEntry
{
    public string Path { get; set; } = "";
    public long LastOpenedUtcTicks { get; set; }
}

/// <summary>復元対象の開いていたドキュメント1件（V1.1.1 §2-2。軽いスクロール位置復元）。</summary>
public sealed class OpenDoc
{
    public string Path { get; set; } = "";
    /// <summary>前回の表示先頭行（行モード時。ページモードは 0）。旧設定からの復元用。</summary>
    public long LastTopLine { get; set; }
    /// <summary>
    /// 前回の表示先頭行の<b>バイトオフセット</b>。復元の主キー。
    /// 起動直後は索引が無く行番号では移動できないため、バイト位置なら
    /// ページモードのまま即座に前回位置付近へ戻せる（索引完了後に行番号へ自動変換される）。
    /// </summary>
    public long LastTopOffset { get; set; }
}

/// <summary>セッション復元（実装指示書_その他4機能 §D / V1.1.1 §2）。</summary>
public sealed class SessionState
{
    public List<OpenDoc> Docs { get; set; } = new();
    public int ActiveIndex { get; set; }
}

/// <summary>ライセンスの記録の入れ物（無料版の UwView では使わない。値は入らない）。</summary>
public sealed class LicenseData
{
    public string? Key { get; set; }
    public string? ActivationId { get; set; }
    /// <summary>最後の検証結果（"granted" / "revoked" / "disabled" / null）。</summary>
    public string? LastStatus { get; set; }
    /// <summary>最後にオンライン検証が成功した時刻（UTC ticks。0=未検証）。</summary>
    public long LastValidatedUtcTicks { get; set; }
    /// <summary>ライセンスの失効時刻（UTC ticks。0=無期限=買い切り）。</summary>
    public long ExpiresUtcTicks { get; set; }
    /// <summary>初回起動時刻（UTC ticks。トライアル起算。0=未設定）。</summary>
    public long FirstRunUtcTicks { get; set; }

    /// <summary>初回起動時刻の封（書き換えると試用は使えない扱いになる）。</summary>
    public string? FirstRunSeal { get; set; }
}

/// <summary>ファイル一覧の開く先（メイン・追加のタブ・外部のアプリ）。</summary>
public enum FileListOpenMode
{
    /// <summary>メインに出す（メインの中身を差し替える）。</summary>
    Main,
    /// <summary>追加のタブで開く（メイン＋7 個まで）。</summary>
    Tab,
    /// <summary>元のファイルを、拡張子に合った外部のアプリで開く。</summary>
    App,
}

/// <summary>ユーザー設定（言語・Ver1.1 機能など）を JSON で永続化。保存不可な環境は握りつぶす。</summary>
public sealed class AppSettings
{
    // 上限（実装指示書の推奨値）
    public const int SearchHistoryLimit = 50;
    public const int PerFileStateLimit = 500;
    public const int RecentFilesLimit = 15; // V1.1.1 §3-5

    /// <summary>UI 言語（"ja" / "en"）。null なら OS の UI カルチャに従う。</summary>
    public string? Language { get; set; }

    // ── ライセンス（無料版の UwView では使わない。値は入らない）──
    public LicenseData License { get; set; } = new();

    /// <summary>
    /// 支援の案内（帯）の記録（初めて使った日・使った日の数・出した日など。手元だけで持ち外部へ送らない。指示-20261112-07）。
    /// ライセンスの記録（<see cref="LicenseData"/>）とは別に持つ。
    /// </summary>
    public SupportPromptState SupportBanner { get; set; } = new();

    // ── Ver1.1: 色分けハイライタ ──
    public HighlighterConfig Highlighters { get; set; } = new();

    // ── Ver1.1: A 検索履歴・定義済みフィルタ ──
    public List<string> SearchHistory { get; set; } = new();
    public List<PredefinedFilter> PredefinedFilters { get; set; } = new();
    /// <summary>AND・NOT・OR のひな形を入れたか（入れるのは 1 回だけ。消したものは戻さない。v1.8.2 extFS E-1）。</summary>
    public bool PredefinedTemplatesAdded { get; set; }

    /// <summary>結果の一覧に出すもの（0=当たり＋ブックマーク・1=ブックマークだけ・2=当たりだけ。v1.8.2 extFS E-2）。</summary>
    public int ResultListMode { get; set; }

    /// <summary>キーの割り当て（［標準］と違う操作だけ。操作の名前 → キー。v1.8.2 extFS E-3）。</summary>
    public Dictionary<string, List<string>>? KeyBindings { get; set; }

    // ── v1.8.2 extFS E-4: フォントとテーマ ──
    /// <summary>テーマ（System＝OS に合わせる・Light・Dark）。</summary>
    public string Theme { get; set; } = "System";
    /// <summary>本文のフォント（null なら既定の Cascadia Mono・Menlo・Consolas…）。</summary>
    public string? BodyFontFamily { get; set; }
    /// <summary>本文の文字の大きさ（null なら既定の 14。結果の一覧は 2 小さい）。</summary>
    public double? BodyFontSize { get; set; }

    // ── Ver1.1: B Follow 中の自動更新 ──
    public bool FollowAutoRefresh { get; set; } = true;

    // ── Ver1.1: C ファイルごとの状態復元 ──
    public List<PerFileState> PerFileStates { get; set; } = new();

    // ── Ver1.1 / V1.1.1: D セッション・最近・お気に入り ──
    public SessionState? LastSession { get; set; }
    public bool RestoreSession { get; set; } = true;
    public List<RecentEntry> RecentFiles { get; set; } = new();
    public List<string> Favorites { get; set; } = new();

    // ── 抽出保存。直近の指定を覚えて「抽出保存」で使い回す（この版では使わない）──
    /// <summary>既定は true（保存の行番号は従来から既定で付いていた）。</summary>
    public bool ExtractIncludeLineNumbers { get; set; } = true;
    public bool ExtractIncludeHeader { get; set; }

    /// <summary>既定は true（従来の保存は表示中の文脈行もそのまま書いていた）。</summary>
    public bool ExtractIncludeContext { get; set; } = true;

    /// <summary>
    /// 予約項目（この版では読み書きしない）。
    /// 公開していない機能なので、ここでは意味を書かない。
    /// </summary>
    public bool CommandModeEnabled { get; set; } = true;

    /// <summary>
    /// ファイル一覧の「タブで開く」（1.8.3.0 まで。オン＝追加タブ・オフ＝メイン）。
    /// 今は <see cref="FileListOpenMode"/> と同じ値に保つ（前の設定ファイルを読んだとき、ここから引き継ぐ）。
    /// </summary>
    public bool FileListOpenInTab { get; set; }

    /// <summary>ファイル一覧の開く先（main・tab・app）。無ければ <see cref="FileListOpenInTab"/> から決める。</summary>
    public string? FileListOpen { get; set; }

    /// <summary>
    /// ファイル一覧の開く先（メイン・タブ・アプリ。既定はメイン）。次に開いたときも同じ状態で始める
    ///（実装指示書_uvf複数ファイルGUI表示とタブ §5.2。アプリは 2026-10-10 オーナー依頼）。
    /// </summary>
    [JsonIgnore]
    public FileListOpenMode FileListOpenMode
    {
        get => FileListOpen switch
        {
            "main" => FileListOpenMode.Main,
            "tab" => FileListOpenMode.Tab,
            "app" => FileListOpenMode.App,
            _ => FileListOpenInTab ? FileListOpenMode.Tab : FileListOpenMode.Main,
        };
        set
        {
            FileListOpen = value switch { FileListOpenMode.Tab => "tab", FileListOpenMode.App => "app", _ => "main" };
            FileListOpenInTab = value == FileListOpenMode.Tab;
        }
    }

    /// <summary>
    /// ファイル一覧で、当たりのあったファイルだけを出すか（uvf の複数ファイルの結果。既定はオン）。
    /// 指定が広いと当たらないファイルが何百本も並び、探したいものが埋もれる（9.29修正）。
    /// </summary>
    public bool FileListHitsOnly { get; set; } = true;

    /// <summary>
    /// 変換して開いたタブの元のファイルを見張る（既定 true）。Word・Excel・PDF から取り出した文字のタブなど。
    /// 元が変わったら帯で知らせ、［読み直す］で取り出し直し・作り直す（2026-10-14 レビュー P2）。
    /// </summary>
    public bool WatchOriginalFile { get; set; } = true;

    /// <summary>
    /// 1回の検索で保持する最大ヒット数（0＝無制限）
    /// （指示書 2026-09-15「検索上限のパラメータ化」）。この版では使わない。
    /// </summary>
    /// <summary>1回の検索で保持する最大ヒット数（0＝無制限・既定）。</summary>
    public int SearchMaxHits { get; set; }

    /// <summary>
    /// 検索に使うスレッド数（0＝既定の <see cref="UwView.Core.ThreadBudget.Default"/>）。
    /// 環境変数（UVF_MAX_THREADS など）の方が優先される。`--tune --apply` がここへ書く
    /// （Wide Field v1.7.0 段階1-a）。
    /// </summary>
    public int MaxThreads { get; set; }

    /// <summary>
    /// 設定フォルダ名（%AppData%/&lt;この名前&gt;/settings.json）。
    /// 既定は "UwView"。別の名前で動くアプリは起動時に自分の名前へ変え、設定を分ける。
    /// </summary>
    public static string AppDataFolder = "UwView";

    private static string DirFor(string folder) =>
        UwView.Core.AppDataLocation.Folder(folder);   // ~/.config が無くても今いるフォルダに書かない（2026-11-27）

    [JsonIgnore]
    public static string FilePath => Path.Combine(DirFor(AppDataFolder), "settings.json");

    /// <summary>
    /// 独自フォルダへ切替えた直後、現行ファイルが無ければ旧共有ファイルから一度だけ移行コピーする。
    /// （共有ファイルから専用ファイルへ移す際に設定を引き継ぐ）
    /// </summary>
    /// <param name="includeLicense">
    /// false の場合、ライセンス（キー・トライアル起算等）は引き継がず新規のまま起算する。
    /// 検索履歴・お気に入り・言語等の道具設定はどちらの場合も引き継ぐ。
    /// </param>
    public static void SeedFromLegacyIfMissing(string legacyFolder, bool includeLicense = true)
    {
        try
        {
            var current = FilePath;
            if (File.Exists(current)) return;
            var legacy = Path.Combine(DirFor(legacyFolder), "settings.json");
            if (!UwView.Core.SmallFile.CanRead(legacy)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(current)!);
            if (includeLicense)
            {
                File.Copy(legacy, current);
                return;
            }
            var settings = JsonSerializer.Deserialize(UwView.Core.SmallFile.ReadText(legacy), SettingsJsonContext.Default.AppSettings)
                           ?? new AppSettings();
            settings.License = new LicenseData();
            File.WriteAllText(current, JsonSerializer.Serialize(settings, SettingsJsonContext.Default.AppSettings));
        }
        catch { /* 移行できなくても新規既定で続行 */ }
    }

    public static AppSettings Load()
    {
        try
        {
            if (UwView.Core.SmallFile.CanRead(FilePath))
            {
                var loaded = JsonSerializer.Deserialize(UwView.Core.SmallFile.ReadText(FilePath), SettingsJsonContext.Default.AppSettings);
                if (loaded is null) { UwView.Core.SmallFile.MarkUnloadable(FilePath); return new AppSettings(); }   // null も読めなかった物（次の保存で写して残す）
                UwView.Core.SmallFile.ClearUnloadable(FilePath);
                // v1.6.0 の既定（100万件）が保存されているだけなら、新しい既定＝無制限に読み替える
                // （2026-09-16 裁定。自分で 100万件と決めた人は、設定画面で入れ直せば同じ値を保てる）
                if (loaded.SearchMaxHits == UwView.Core.SearchService.LegacyDefaultMaxHits) loaded.SearchMaxHits = 0;
                return loaded;
            }
        }
        catch (Exception e)
        {
            // 破損・アクセス不可時は既定へフォールバック。JSON としては読めるが型が違う物も、次の保存の前に .corrupt-<日時> へ写して残す
            // （WriteJson は JSON として壊れた物しか見分けない。GeoApl開発課の気づき・指示-20261211-10）。読めない物には今までどおり書かない
            if (e is JsonException or NotSupportedException or InvalidOperationException or FormatException or OverflowException or ArgumentException)
                try { UwView.Core.SmallFile.MarkUnloadable(FilePath); } catch { }
        }
        return new AppSettings();
    }

    /// <summary>
    /// 最後の保存で書けなかった理由（書けたら null）。設定が読めない間・フォルダやファイルに書けないときに入る。
    /// 前は黙って失敗し、変えた設定が次の起動で元に戻っていた（検査 -04 §10-1・指示-20261209-19）。変えた値はこの起動の間は残る。
    /// </summary>
    public static string? LastSaveError { get; private set; }

    /// <summary>
    /// 保存に失敗するたびと、失敗の後で保存できたときに呼ぶ（<see cref="LastSaveError"/> を見て、知らせを出すか消す。
    /// 検査 -20 B-2: 前は保存し直しても知らせが残った）。呼ぶスレッドは決まらない。画面は UI スレッドへ回して知らせる。
    /// </summary>
    public static event Action? SaveStateChanged;

    /// <summary>
    /// 保存のときに、読めるが JSON として壊れていた設定ファイルを写して残した先（まだ知らせていなければ）。画面は帯で知らせて <see cref="TakeCorruptKept"/> で消す。
    /// 前は壊れた設定を既定で上書きし、履歴・お気に入り・キー割り当てなどが黙って消えた（外部からの指摘・指示-20261210-32）。
    /// </summary>
    public static string? LastCorruptKept { get; private set; }

    /// <summary>写して残した先を返して消す（知らせは 1 回だけ）。</summary>
    public static string? TakeCorruptKept() { var k = LastCorruptKept; LastCorruptKept = null; return k; }

    public void Save()
    {
        try
        {
            var path = FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // 破損に備え原子的書き込み（temp→rename・V1.1.1 §2-2）
            var json = JsonSerializer.Serialize(this, SettingsJsonContext.Default.AppSettings);
            // あるが読めない設定には書かない（読めずに既定で動いているときに、元の設定を既定で上書きしない）。
            // 読めるが JSON として壊れている設定は、書く前に settings.json.corrupt-<日時> へ写して残す（指示-20261210-32）。
            // リンクは切らず、権限は保つ（2026-12-09 検査 -02 の A-1・A-2）
            var kept = UwView.Core.SmallFile.WriteJson(path, json);
            bool changed = LastSaveError is not null || kept is not null;
            LastSaveError = null;
            if (kept is not null) LastCorruptKept = kept;
            if (changed) SaveStateChanged?.Invoke();
        }
        catch (Exception e)
        {
            if (OperatingSystem.IsBrowser()) return;   // 保存できない所（WASM 等）は前どおり黙る
            LastSaveError = UwView.Core.SmallFile.Reason(e);
            SaveStateChanged?.Invoke();
        }
    }

    // ── 検索履歴・最近ファイルの MRU 更新ヘルパ ──

    public void PushSearchHistory(string pattern)
    {
        if (string.IsNullOrEmpty(pattern)) return;
        SearchHistory.RemoveAll(p => p == pattern);
        SearchHistory.Insert(0, pattern);
        if (SearchHistory.Count > SearchHistoryLimit)
            SearchHistory.RemoveRange(SearchHistoryLimit, SearchHistory.Count - SearchHistoryLimit);
    }

    /// <summary>
    /// 頻度集計の式の履歴（この版では使わない）。検索語とは別に持つ——
    /// 集計式は `k="([^"]+)"` のような正規表現で、検索窓の候補に混ぜると互いに邪魔になる。
    /// </summary>
    public List<string> TallyHistory { get; set; } = new();

    /// <summary>
    /// 「コマンドライン」の基準フォルダー（終了時の値。次に GUI から開いたときの既定。オーナー指示 2026-10-06）。
    /// ターミナルの -open で起動したときは、打ったフォルダーのほうを先に使う。
    /// </summary>
    public string? CommandBaseFolder { get; set; }

    /// <summary>「コマンドライン」ダイアログの履歴（新しい順・上限 <see cref="CommandHistoryLimit"/>。Finder Scope §3.1）。</summary>
    public List<CommandHistoryEntry> CommandHistory { get; set; } = new();

    public const int CommandHistoryLimit = 50;

    public void PushCommandHistory(CommandHistoryEntry entry)
    {
        CommandHistory.RemoveAll(e => e.SameAs(entry));
        CommandHistory.Insert(0, entry);
        if (CommandHistory.Count > CommandHistoryLimit)
            CommandHistory.RemoveRange(CommandHistoryLimit, CommandHistory.Count - CommandHistoryLimit);
    }

    /// <summary>「開く」で 2 本以上選んだとき、別々に開くか、まとめて開くかを尋ねるか（Finder Scope §2。「次から尋ねない」で false）。</summary>
    public bool AskBundleOnMultiOpen { get; set; } = true;

    public void PushTallyHistory(string pattern)
    {
        if (string.IsNullOrEmpty(pattern)) return;
        TallyHistory.RemoveAll(p => p == pattern);
        TallyHistory.Insert(0, pattern);
        if (TallyHistory.Count > SearchHistoryLimit)
            TallyHistory.RemoveRange(SearchHistoryLimit, TallyHistory.Count - SearchHistoryLimit);
    }

    /// <summary>最近使ったファイルへ追加（新しい順・重複排除・上限15・V1.1.1 §2-3）。</summary>
    public void PushRecentFile(string path, long nowUtcTicks)
    {
        if (string.IsNullOrEmpty(path)) return;
        RecentFiles.RemoveAll(e => PathEq(e.Path, path));
        RecentFiles.Insert(0, new RecentEntry { Path = path, LastOpenedUtcTicks = nowUtcTicks });
        if (RecentFiles.Count > RecentFilesLimit)
            RecentFiles.RemoveRange(RecentFilesLimit, RecentFiles.Count - RecentFilesLimit);
    }

    /// <summary>存在しなくなった Recent/Favorites を間引く（読込時・クリック時）。</summary>
    public void PruneMissing()
    {
        RecentFiles.RemoveAll(e => !File.Exists(e.Path));
        Favorites.RemoveAll(p => !File.Exists(p));
    }

    public bool IsFavorite(string path) => Favorites.Exists(p => PathEq(p, path));

    /// <summary>お気に入りを追加/解除（追加順保持・重複排除）。追加したら true。</summary>
    public bool ToggleFavorite(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        int i = Favorites.FindIndex(p => PathEq(p, path));
        if (i >= 0) { Favorites.RemoveAt(i); return false; }
        Favorites.Add(path);
        return true;
    }

    private static bool PathEq(string a, string b) =>
        string.Equals(a, b, System.OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>per-file 状態を upsert（LRU: 先頭が最新、上限超で末尾を捨てる）。</summary>
    public void UpsertPerFileState(PerFileState state)
    {
        PerFileStates.RemoveAll(s => s.PathKey == state.PathKey);
        PerFileStates.Insert(0, state);
        if (PerFileStates.Count > PerFileStateLimit)
            PerFileStates.RemoveRange(PerFileStateLimit, PerFileStates.Count - PerFileStateLimit);
    }

    public PerFileState? FindPerFileState(string pathKey, long length, long mtimeTicks)
    {
        var s = PerFileStates.Find(x => x.PathKey == pathKey);
        // 別物（長さ/mtime 不一致）なら復元しない
        return s is not null && s.Length == length && s.MtimeTicks == mtimeTicks ? s : null;
    }
}

// トリミング/AOT 安全な source-generated シリアライザ（AppSettings から到達する型は自動包含）
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>ハイライタセットのエクスポート/インポート（.uwvhl・実装指示書 §4）。</summary>
public static class HighlighterIo
{
    /// <summary>セット群を .uwvhl（JSON 配列）で書き出す。</summary>
    public static string Export(IEnumerable<HlSet> sets)
        => JsonSerializer.Serialize(new List<HlSet>(sets), HlJsonContext.Default.ListHlSet);

    /// <summary>.uwvhl を読み、既存 ID と衝突しないものだけ返す（klogg 準拠・同一IDはスキップ）。</summary>
    public static List<HlSet> Import(string json, IEnumerable<string> existingIds)
    {
        var incoming = JsonSerializer.Deserialize(json, HlJsonContext.Default.ListHlSet) ?? new List<HlSet>();
        var have = new HashSet<string>(existingIds);
        var result = new List<HlSet>();
        foreach (var s in incoming)
        {
            if (string.IsNullOrEmpty(s.Id) || have.Contains(s.Id)) continue;
            s.ReadOnly = false; // 取り込んだセットは編集可
            result.Add(s);
            have.Add(s.Id);
        }
        return result;
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(List<HlSet>))]
internal sealed partial class HlJsonContext : JsonSerializerContext
{
    // 生成器が List<HlSet> を ListHlSet として公開
}
