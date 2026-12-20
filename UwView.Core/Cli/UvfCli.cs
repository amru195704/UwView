using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace UwView.Core.Cli;

/// <summary>uvf の2つの形のどちらか。</summary>
public enum UvfMode
{
    /// <summary><c>uvf -open [ファイル] [検索パターン]</c> … GUI を起動し、あれば開いて検索まで。</summary>
    OpenGui,
    /// <summary><c>uvf ファイル 検索パターン</c> … 検索して stdout に出す。</summary>
    Search,
    /// <summary><c>uvf ファイル 検索パターン -open</c> … 検索結果を GUI で表示する。</summary>
    SearchInGui,
}

/// <param name="IgnoreCase">-i … 大文字小文字を区別しない。</param>
/// <param name="Regex">-E … パターンを正規表現として扱う。</param>
/// <param name="Invert">-v … 当てはまら<b>ない</b>行を出す。</param>
/// <param name="Json">結果を JSON Lines で出す（<c>--json</c>。Wide Field v1.7.0 段階2）。</param>
/// <param name="File">
/// 指定文字列 (A)。1つのファイル名か、空白・カンマ区切り・ワイルドカードを含む<b>1つの文字列</b>
/// （段階3。引用符で囲むこと。<see cref="FileSet"/>）。
/// </param>
/// <param name="FileNames">各行にファイル名を前置するか（null＝複数ファイルのときだけ。grep と同じ）。</param>
/// <param name="ListFiles">検索せず、(A) が何に広がるかだけを出す（<c>--files</c>）。</param>
/// <param name="Output">当たりの出し方（<c>-c</c>・<c>-l</c>）。</param>
/// <param name="MaxCount">1 ファイルあたりこの件数で止める（<c>-m N</c>。grep と同じくファイルごと）。</param>
/// <param name="Ignore">除外の設定（<c>--no-ignore</c>・<c>--ignore-file</c>。null なら既定＝.ignore・.gitignore に従う）。</param>
public sealed record UvfInvocation(UvfMode Mode, string? File, string? Pattern,
                                   bool IgnoreCase = false, bool Regex = false, bool Invert = false,
                                   bool Json = false, bool? FileNames = null, bool ListFiles = false,
                                   IgnoreOptions? Ignore = null, bool Raw = false,
                                   HitOutput Output = HitOutput.Lines, int? MaxCount = null)
{
    /// <summary>ファイルの代わりに標準入力を探すか（<c>uvf - 語</c>。「-」という名前のファイルは <c>./-</c> と書く）。</summary>
    public bool FromStdin => File == UvfCli.StdinName;
}

/// <summary>当たりの出し方（v3.1.0。grep の <c>-c</c>・<c>-l</c> と同じ）。</summary>
public enum HitOutput
{
    /// <summary>当たった行を出す（既定）。</summary>
    Lines,
    /// <summary>件数だけを出す（<c>-c</c>。複数ファイルなら 0 件のファイルも <c>名前:0</c> と出す）。</summary>
    Count,
    /// <summary>当たったファイルの名前だけを出す（<c>-l</c>。1 つ見つけたらそのファイルはそこまで）。</summary>
    NamesOnly,
}

/// <summary>終了コード（grep 互換）。</summary>
public static class UvfExit
{
    public const int Found = 0;
    public const int NotFound = 1;
    public const int Error = 2;
}

/// <summary>uvf が外から受け取るもの（テストで差し替えるため、プロセス環境に直接触らない）。</summary>
public sealed class UvfEnvironment
{
    public required Stream StdOut { get; init; }
    public required TextWriter StdErr { get; init; }

    /// <summary>標準入力を開く（<c>uvf - 語</c>。null なら標準入力の無い所＝画面の［コマンドライン…］から走らせた）。</summary>
    public Func<Stream>? StdIn { get; init; }

    /// <summary>
    /// 標準入力を探すときの標準出力（<see cref="PipeOutput.OpenStandardOutput"/>。受け手が先に終わったら検索も終える）。
    /// null か、null を返すなら <see cref="StdOut"/> を使う。
    /// </summary>
    public Func<Stream?>? StdinOutput { get; init; }

    /// <summary>GUI を起動する（ファイル・検索パターンはどちらも省略可）。起動できなければ false。</summary>
    public Func<string?, string?, bool>? LaunchGui { get; init; }

    /// <summary>
    /// -open のとき、CLI が見つけた結果を書いたファイル（<see cref="CliHandoff"/>）。
    /// <see cref="LaunchGui"/> はこれが入っていれば GUI へ一緒に渡す（画面が検索し直さずに済む）。
    /// 自前の受け渡しを持つ呼び手は、ここを見なくてよい。
    /// </summary>
    public string? HandoffPath { get; set; }

    /// <summary>-open のとき、検索の種類（<c>i</c>/<c>E</c>/<c>v</c> の並び）。<see cref="LaunchGui"/> が GUI へ渡す。</summary>
    public string? SearchOptionLetters { get; set; }

    /// <summary>
    /// 複数ファイルの -open のとき、結果を書いたファイル（<see cref="MultiHandoff"/>）。
    /// <see cref="LaunchGui"/> はこれが入っていれば GUI へ渡す（ファイルと検索語は渡さない）。
    /// </summary>
    public string? MultiHandoffPath { get; set; }

    /// <summary>
    /// 画面を出す先が無いか（Linux で DISPLAY が無い。呼び手が <see cref="DisplayCheck.Missing()"/> で入れる）。
    /// -open は画面を起動する前にこれを見て、失敗で終わる
    ///（起動した画面は別のプロセスなので、そちらが案内を出して終わっても uvf は成功で終わっていた。指示-20261207-03）。
    /// </summary>
    public bool NoDisplay { get; init; }

    public bool Japanese { get; init; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja";

    /// <summary><c>--version</c> で出す版数（本体が渡す）。</summary>
    public string AppVersion { get; init; } = "";

    /// <summary><c>--version</c> で版数の後ろに出すビルド番号（画面の About と同じ値。無ければ出さない）。</summary>
    public string BuildNumber { get; init; } = "";

    /// <summary>
    /// 本体に任せるかを決めるときに広げた入力（<see cref="CompiledRegexRoute.ForUvf(IReadOnlyList{string}, out CompiledRegexRoute.ExpandedInput?)"/>）。
    /// 同じ指定なら、もう一度広げずに使う（8.6 万本で 1 回ぶんの列挙を省く）。
    /// </summary>
    public CompiledRegexRoute.ExpandedInput? Expanded { get; init; }

    /// <summary>設定ファイルの置き場（<c>--tune --apply</c> の保存先）。別の設定フォルダを持つ呼び手はそれを渡す。</summary>
    public string SettingsFolder { get; init; } = CliLanguage.FreeSettingsFolder;

    /// <summary>
    /// <c>--tune</c> が1回ぶんの走査に使う処理（null なら平文の走査＝無料版の経路）。
    /// 別の経路で探す呼び手はその処理を渡す（本番と同じ経路で測らないと勧める本数がずれる）。
    /// </summary>
    public TuneRunner.Scan? TuneScan { get; init; }

    /// <summary><c>--tune</c> で測った経路の呼び名（表示用）。</summary>
    public string TuneScanName { get; init; } = "";

    /// <summary>媒体から読む量に対する走査量の倍率（平文は 1。圧縮したものを読む経路なら 1 より大きい）。</summary>
    public double TuneMediumRatio { get; init; } = 1;

    /// <summary>
    /// <c>--version</c>／<c>--help</c> の最後に支援の案内を 1 行出すか（無料版の <c>uvf</c> だけが true にする。
    /// 既定は false＝別の名前で同じ動きを使うコマンドには出ない）。通常の出力・パイプには出さない。
    /// 設定で止めた人（<see cref="CliSettings.ReadSupportStoppedFrom"/>）にも出さない。指示-20261113-05。
    /// </summary>
    public bool SupportNotice { get; init; }

    /// <summary>
    /// 表示に使うコマンド名（既定は "uvf"）。同じ動きを別の名前のコマンドから使うときは、その名前を入れる。
    /// </summary>
    public string ToolName { get; init; } = "uvf";
}

/// <summary>
/// 無料版 UwView の CLI（9.14修正）。<b>次の2つの形だけ</b>を受け付ける。
///
/// 別の実行ファイルは持たない。<b>GUI 本体（UwView）を <c>--uvf</c> 付きで起動すると CLI として動く</b>
/// （配布物の <c>uvf</c> はその呼び出しを書いただけのスクリプト）。CLI 専用の実行ファイルを入れると
/// .NET 一式をもう1つ抱えることになり、配布物が約 30MB 増えるため（9.14修正）。
/// <code>
/// uvf -open [ファイル] [検索パターン]     GUI を起動。ファイルがあれば開き、パターンがあれば検索まで
/// uvf ファイル 検索パターン [-open]       検索。-open なら結果を GUI で、無ければ stdout へ
/// </code>
///
/// 検索は GUI と同じ <see cref="DocumentSession.StartSearchAsync"/>（大文字小文字を区別する、
/// 正規表現ではない普通の検索）。GUI で開くときも GUI 側で同じ検索をやり直すので、結果は一致する。
///
/// ここにある機能は上の2つの形だけ。
/// </summary>
public static class UvfCli
{
    /// <summary>
    /// 1 本のファイルを探す前に断る判定（既定は null＝断らない）。断るときは日本語・英語の文を返す。
    /// 呼び手が、この CLI では扱わない種類のファイルを起動時に登録する。
    /// </summary>
    public static Func<string, (string Ja, string En)?>? RejectFile { get; set; }

    /// <summary>ファイルの所にこれだけを書くと標準入力を探す（grep・ripgrep と同じ）。</summary>
    public const string StdinName = "-";

    /// <summary>標準入力の当たりに付ける名前（<c>-H</c>・<c>-l</c>。grep と同じ。読むスクリプトのため、表示の言語で変えない）。</summary>
    public const string StdinLabel = "(standard input)";

    /// <summary>索引の目印の間隔（画面の既定と同じ。<see cref="LineDocument"/> の blockLines）。</summary>
    private const int IndexBlockLines = 256;

    /// <summary>GUI へ検索パターンを渡す引数名（GUI 側の App と同じ）。</summary>
    public const string SearchArgument = "--uvf-search";

    /// <summary>
    /// GUI へ検索の種類を渡す引数名。値は <c>i</c>（大小無視）<c>E</c>（正規表現）<c>v</c>（含まない）の並び。
    /// 受け渡しが使えなかったとき、画面が<b>違う条件で検索し直さない</b>ために要る。
    /// </summary>
    public const string OptionsArgument = "--uvf-search-opts";

    /// <summary>この呼び出しの種類を <see cref="OptionsArgument"/> の値にする。</summary>
    public static string OptionLetters(UvfInvocation inv)
        => (inv.IgnoreCase ? "i" : "") + (inv.Regex ? "E" : "") + (inv.Invert ? "v" : "");

    /// <summary>
    /// <c>--version</c> の頭（コマンドと製品名。指示-20261219-32: ほかの 5 製品と同じ <c>uvf (UwView) 2.0.5 (build …)</c> の形にそろえた）。
    /// </summary>
    internal static string VersionTool(string tool) => tool switch
    {
        "uvf" => "uvf (UwView)",
        "uvg" => "uvg (UwVGrep)",
        _ => tool,
    };

    public static string Usage(bool ja, string tool = "uvf") => (ja
        ? """
          使い方（この2つの形だけです）:
            uvf -open [ファイル] [検索パターン]   GUI を起動。ファイルがあれば開き、パターンがあれば検索まで
            uvf ファイル 検索パターン [オプション]  検索して結果を出す

          オプション:
            -i        大文字小文字を区別しない
            -E        パターンを正規表現として扱う（.NET の正規表現。詳しくは uvf --help regex）
            -v        当てはまらない行を出す
            -w        単語として探す（前後が単語の切れ目のものだけ。ERROR で ERRORS には当たらない）
            -c        件数だけを出す（複数ファイルなら「ファイル名:件数」。0 件のファイルも出します）
            -l        当たったファイルの名前だけを出す
            -m N      N 件で止める（複数ファイルなら 1 ファイルにつき N 件）
            --json    1行に1つの JSON で出す（{"n":行番号,"line":"本文"}）
            -H / -h   ファイル名を必ず付ける／付けない（既定は複数ファイルのときだけ付ける）
                      -h を単独で書くと使い方を表示します
            --files   検索せず、指定が何に広がるかだけを出す（除外した本数も出します）
            --ignore-file <ファイル>  除外の規則を足す（何回でも。.gitignore と同じ書き方）
            --no-ignore  .ignore・.gitignore による除外をしない（--ignore-file で足した規則は効く）
            --no-ignore-files  --ignore-file で足した規則も使わない
            -open     結果を stdout ではなく GUI で表示する（-i/-E/-v/-w と併用できます）

          標準入力（ファイルの所に - と書く）:
            docker logs app 2>&1 | uvf - ERROR     ほかのコマンドの出力を探します（届いた分から出します）
            gzip -dc app.log.gz | uvf - ERROR      展開するコマンドがあれば、圧縮したログも探せます
            -open・--files とは一緒に使えません。「-」という名前のファイルは ./- と書きます

          ファイルの指定: '*.log'（今のフォルダー）'**/*.log'（サブフォルダーも）'a.log,b.log'（複数）'*.{txt,log}'（どちらか）
            必ず引用符で囲みます。詳しくは uvf --help files

          複数ファイル（引用符で囲むこと。シェルに展開させない）:
            uvf '*.log' ERROR              ワイルドカード
            uvf '**/*.log' ERROR           サブフォルダーも含めて探します
            uvf 'a.log b.log' ERROR        空白区切り
            uvf 'logs/*.log,err/*.log' 語  カンマ区切り（名前に空白を含むパスはこちら）
            出力は「ファイル名:行番号<TAB>本文」。並びは指定した順です
            uvf -open '*.log' ERROR        結果を画面で見る（ダブルクリックで元のファイルのその行へ）
              行番号欄は「ファイル番号:行番号」。番号と実ファイルの対応は画面の「ファイル一覧」で見られます
              元のファイルを開き直してから移るので、大きいファイルは少し待ちます
            zip は対象外です（1つずつ展開してから探してください）
            ワイルドカードで広げたファイルのうち、.ignore・.gitignore に当たるものは探しません
            （ripgrep と同じ規則。名前を書いたファイルは除外しません。詳しくは uvf --help files）

          入力の種類（名前と中身で見分けます。次の形式は理由を出して断り、文字化けしたまま探しません）:
            gz bz2 xz lzma zst lz4 br  扱えません（展開してから探してください。この形式は UwVGrep（追加機能）の機能です）
            docx xlsx pdf Word・Excel・PDF。扱えません（この形式は UwVGrep（追加機能）の機能です）
            zip          扱えません（展開してから探してください。この形式は UwVGrep（追加機能）の機能です）
            pbf          扱えません（OSM の pbf。この形式は UwVGrep（追加機能）の機能です）
            tar.gz       扱えません（複数ファイルをまとめた tar のため。展開してから探してください）
            それ以外      テキストとして扱います

          そのほか:
            uvf --tune [ファイル] [--apply]   この機械に合うスレッド数を実測する（--apply で設定に保存）
            uvf --version   版数を出す
            uvf --help      この使い方を出す
            uvf --help files / --help regex   ファイルの指定・正規表現の詳しい説明

          出力は「行番号<TAB>本文」。終了コード: 0=見つかった 1=見つからない 2=エラー

          詳しい使い方: @MANUAL@
          """
        : """
          Usage (only these two forms):
            uvf -open [file] [pattern]       launch the app; open the file and search if given
            uvf file pattern [options]       search and print the results

          Options:
            -i        ignore case
            -E        treat the pattern as a regular expression (.NET regex; see uvf --help regex)
            -v        print the lines that do NOT match
            -w        match whole words only (ERROR does not match ERRORS)
            -c        print only the number of matching lines ("file:count" with several files, including zeros)
            -l        print only the names of the files that match
            -m N      stop after N matching lines (per file, with several files)
            --json    print one JSON object per line ({"n":<line>,"line":"<text>"})
            -H / -h   always / never prefix the file name (default: only with several files)
                      -h on its own prints this usage
            --files   list what the specification expands to, without searching (and how many were excluded)
            --ignore-file <file>  add exclusion rules (repeatable; same syntax as .gitignore)
            --no-ignore  do not exclude files by .ignore / .gitignore (rules added with --ignore-file still apply)
            --no-ignore-files  do not use the rules added with --ignore-file either
            -open     show the results in the app instead of stdout (can be combined with -i/-E/-v/-w)

          Standard input (write - in place of the file):
            docker logs app 2>&1 | uvf - ERROR     search the output of another command (printed as it arrives)
            gzip -dc app.log.gz | uvf - ERROR      search a compressed log if you have the command to expand it
            Cannot be combined with -open or --files. For a file named "-", write ./-

          Files: '*.log' (this folder) '**/*.log' (subfolders too) 'a.log,b.log' (several) '*.{txt,log}' (either)
            Always quote them. For details: uvf --help files

          Several files (quote them; do not let the shell expand them):
            uvf '*.log' ERROR              wildcard
            uvf '**/*.log' ERROR           subfolders included
            uvf 'a.log b.log' ERROR        separated by spaces
            uvf 'logs/*.log,err/*.log' p   separated by commas (use commas for paths with spaces)
            Output is "file:line<TAB>text", in the order you wrote them.
            uvf -open '*.log' ERROR        see the results in the app (double-click to go to that line of the file)
              The line column shows "file number:line"; the app's file list maps numbers to files.
              The file is reopened before moving, so large files take a moment.
            zip files are not searched (extract them first).
            Files found by wildcards are skipped when .ignore / .gitignore exclude them
            (the same rules as ripgrep; files you name are never excluded; see uvf --help files).

          Input types (decided by the name and the contents; the formats below are refused with the reason, never searched as garbled text):
            gz bz2 xz lzma zst lz4 br  not supported (decompress first; these formats are an add-on feature of UwVGrep)
            docx xlsx pdf Word, Excel, PDF; not supported (these formats are an add-on feature of UwVGrep)
            zip          not supported (extract it first; this format is an add-on feature of UwVGrep)
            pbf          not supported (OSM pbf; this format is an add-on feature of UwVGrep)
            tar.gz       not supported (a tar bundles several files; extract it first)
            anything else treated as text

          Also:
            uvf --tune [file] [--apply]   measure the best thread count on this machine (--apply saves it)
            uvf --version   print the version
            uvf --help      print this usage
            uvf --help files / --help regex   details on specifying files / regular expressions

          Output is "line<TAB>text". Exit codes: 0=found 1=not found 2=error

          More: @MANUAL@
          """).Replace("uvf ", tool + " ").Replace("@MANUAL@", ManualUrl(ja, tool));

    /// <summary>
    /// --help の最後の「詳しい使い方」の行き先（指示-20261219-14。公開しているページだけ）。
    /// uvf は Uw情報サイトの uvf コマンド操作マニュアル（英語のページもある）、uvg は y4u技術実験室の UwVGrep の画面説明の CLI の節（日本語だけ）。
    /// uvg --help そのものは UwViewPro の CliCommandLine の文で、ここは uvg が検索を uvf の処理に任せて誤りの案内を出すときに使う。
    /// </summary>
    public static string ManualUrl(bool ja, string tool) => tool == "uvg"
        ? "https://tech.y42u.net/uwvgrep-screens/#cli"
        : ja ? "https://uvp.y42u.net/uvf-manuaru/" : "https://uvp.y42u.net/en/uvf-manuaru-en/";

    public static (UvfInvocation? Invocation, string? ErrorJa, string? ErrorEn) Parse(IReadOnlyList<string> argv)
    {
        if (argv.Count == 0)
            return (null, "引数がありません", "No arguments");

        // 1) uvf -open [ファイル] [検索パターン]
        if (argv[0] == "-open")
        {
            var rest = argv.Skip(1).ToList();
            if (rest.Contains("-open"))
                return (null, "-open は1回だけ書いてください", "Write -open only once");
            if (rest.Count > 2)
                return (null, $"引数が多すぎます: {string.Join(' ', rest.Skip(2))}",
                              $"Too many arguments: {string.Join(' ', rest.Skip(2))}");
            if (rest.Count > 0 && rest[0] == StdinName) return StdinWithOpen;
            return (new UvfInvocation(UvfMode.OpenGui,
                                      rest.Count > 0 ? rest[0] : null,
                                      rest.Count > 1 ? rest[1] : null), null, null);
        }

        // 2) uvf ファイル 検索パターン [-i] [-E] [-v] [-open]
        // 除外の指定（--no-ignore・--ignore-file <path>。位置は自由。指示書 §12）
        var (ignore, args, ignoreJa, ignoreEn) = IgnoreOptions.Take(argv);
        if (ignoreJa is not null) return (null, ignoreJa, ignoreEn);
        bool open = args.Count > 0 && args[^1] == "-open";
        if (open) args.RemoveAt(args.Count - 1);
        if (args.Contains("-open"))
            return (null, "-open は先頭か末尾に書いてください", "Put -open at the start or at the end");

        // 検索の指定。同じものを2回書いても害はないので黙って受ける
        bool icase = false, regex = false, invert = false, json = false, listFiles = false, raw = false;
        bool? fileNames = null;
        bool word = false, count = false, names = false;
        int? maxCount = null;
        for (int i = args.Count - 1; i >= 0; i--)
        {
            switch (args[i])
            {
                case "-w": word = true; break;
                case "-c": count = true; break;
                case "-l": names = true; break;
                case "-m":
                    if (i + 1 >= args.Count || !int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int max) || max < 1)
                        return (null, "-m の後には 1 以上の件数を書いてください（例: -m 10）",
                                      "-m needs a whole number of 1 or more (e.g. -m 10)");
                    maxCount ??= max;      // 2 回書いたら後に書いたほう
                    args.RemoveAt(i + 1);
                    break;
                case "-i": icase = true; break;
                case "-E": regex = true; break;
                case "-v": invert = true; break;
                case "--json": json = true; break;
                case "-H": fileNames = true; break;    // 常にファイル名を付ける（grep と同じ）
                case "-h": fileNames = false; break;   // 常に付けない（同上）
                case "--files": listFiles = true; break;
                case "--raw": raw = true; break;       // Excel のセルを元の値で（v1.8.3.2）
                default: continue;
            }
            args.RemoveAt(i);
        }

        if (args.Count > 0 && args[0] == StdinName)
        {
            if (open) return StdinWithOpen;
            if (listFiles)
                return (null, "--files と標準入力（-）は一緒に使えません", "--files cannot be combined with standard input (-)");
        }

        // --files は「(A) が何に広がるか」を見るだけなので、検索語は要らない
        if (listFiles && args.Count == 1)
            return (new UvfInvocation(UvfMode.Search, args[0], null, ListFiles: true, Ignore: ignore), null, null);

        // シェルが展開してしまった形（uvf a.log b.log c.log 語）。黙って受けると指定 (A) が分からない
        //（指示書 §2.2b）。引用符で囲むよう促す
        if (args.Count > 2 && args.Take(args.Count - 1).All(File.Exists))
            return (null,
                "複数のファイルが直接渡されました（シェルが展開した可能性があります）。"
                + $"引用符で囲んでください: uvf '{string.Join(' ', args.Take(args.Count - 1))}' {args[^1]}",
                "Several files were passed directly (your shell may have expanded them). "
                + $"Quote them: uvf '{string.Join(' ', args.Take(args.Count - 1))}' {args[^1]}");

        if (args.Count != 2)
            return (null, "ファイルと検索パターンを1つずつ指定してください",
                          "Specify exactly one file and one search pattern");

        if (json && open)
            return (null, "--json と -open は一緒に使えません（--json は画面ではなく標準出力の形です）",
                          "--json cannot be combined with -open (--json is a stdout format)");
        if (count && names)
            return (null, "-c と -l は一緒に使えません（-c は件数、-l は当たったファイルの名前を出します）",
                          "-c cannot be combined with -l (-c prints counts, -l prints the names of matching files)");
        if ((count || names) && json)
            return (null, $"{(count ? "-c" : "-l")} と --json は一緒に使えません", $"{(count ? "-c" : "-l")} cannot be combined with --json");
        if ((count || names || maxCount is not null) && open)
        {
            string with = count ? "-c" : names ? "-l" : "-m";
            return (null, $"{with} と -open は一緒に使えません（{with} は標準出力の形です）",
                          $"{with} cannot be combined with -open ({with} shapes what is printed)");
        }

        // -w は、前後を単語の境目で挟んだ正規表現にして探す（uvg の -w と同じ。-open の画面にもこの式で渡る）。
        // 式の書き間違いは、挟む前の式で知らせる
        string pattern = args[1];
        if (word && pattern.Length > 0)
        {
            if (regex && RegexDialect.Check(pattern, icase) is { } invalid) return (null, invalid.Ja, invalid.En);
            pattern = WordPattern(pattern, regex);
            regex = true;
        }

        return (new UvfInvocation(open ? UvfMode.SearchInGui : UvfMode.Search, args[0], pattern,
                                  icase, regex, invert, json, fileNames, listFiles, ignore, raw,
                                  count ? HitOutput.Count : names ? HitOutput.NamesOnly : HitOutput.Lines, maxCount), null, null);
    }

    private static (UvfInvocation?, string?, string?) StdinWithOpen
        => (null, "標準入力（-）と -open は一緒に使えません（画面は標準入力を読めません）。ファイルに保存してから開いてください",
                  "Standard input (-) cannot be combined with -open (the app cannot read standard input). Save it to a file and open that");

    /// <summary>単語として探す式（<c>-w</c>）。前後を単語の境目（<c>\b</c>）で挟む。</summary>
    public static string WordPattern(string pattern, bool regex)
        => $@"\b{(regex ? $"(?:{pattern})" : Regex.Escape(pattern))}\b";

    /// <summary>
    /// 支援の案内の 1 行（<c>--version</c>／<c>--help</c> の最後だけ。指示-20261113-05）。
    /// 版数の 1 行目は変えない（読むスクリプトを壊さない）。
    /// </summary>
    private static async Task WriteSupportLineAsync(UvfEnvironment env, bool ja, CancellationToken ct)
    {
        if (!env.SupportNotice) return;
        if (CliSettings.ReadSupportStoppedFrom(CliSettings.PathFor(env.SettingsFolder))) return;
        await WriteLineAsync(env.StdOut, SupportPromptText.CliLine(ja), ct);
    }

    public static async Task<int> RunAsync(IReadOnlyList<string> argv, UvfEnvironment env, CancellationToken ct = default)
    {
        bool ja = env.Japanese;
        string T(string j, string e) => ja ? j : e;
        string tool = env.ToolName;
        void Err(string m) => env.StdErr.WriteLine(tool + ": " + m);

        // --tune: この機械で何スレッドが良いかを測る（Wide Field v1.7.0 段階1-b）
        if (argv.Count > 0 && argv[0] == "--tune")
            return await TuneAsync(argv, env, T, Err, ct);

        // --help files / --help regex: ファイルの指定・正規表現の詳しい説明（指示書 §9.3・§10.3）
        if (argv.Count == 2 && argv[0] is "--help" or "-h" or "-help" or "--Help"
            && CliHelpTopics.Find(argv[1], ja, tool) is { } topic)
        {
            await WriteLineAsync(env.StdOut, topic, ct);
            return UvfExit.Found;
        }

        // --version / --help（無かったので入れた。9.21修正）
        if (argv.Count == 1)
        {
            switch (argv[0])
            {
                case "--version" or "-version" or "--Version":
                    await WriteLineAsync(env.StdOut,
                        AppEdition.VersionLine(VersionTool(tool), env.AppVersion.Length > 0 ? env.AppVersion : "?", env.BuildNumber), ct);
                    await WriteSupportLineAsync(env, ja, ct);
                    return UvfExit.Found;
                case "--help" or "-h" or "-help" or "--Help":
                    await WriteLineAsync(env.StdOut, Usage(ja, tool), ct);
                    await WriteSupportLineAsync(env, ja, ct);
                    return UvfExit.Found;
            }
        }

        var (inv, errJa, errEn) = Parse(argv);
        if (inv is null)
        {
            Err(ja ? errJa! : errEn!);
            env.StdErr.WriteLine(Usage(ja, tool));
            return UvfExit.Error;
        }

        // 複数ファイルの指定（空白・カンマ・ワイルドカード）は、ここで一覧に広げる。
        // 単一ファイルのときは従来どおり素通りさせる（出力を1バイトも変えないため。§2.6）
        IReadOnlyList<string>? many = null;
        string? ignoredNotice = null;
        if (inv.FromStdin && env.StdIn is null)
        {
            Err(T("ここでは標準入力（-）を使えません。ファイルを指定してください",
                  "Standard input (-) is not available here. Specify a file"));
            return UvfExit.Error;
        }
        if (inv.File is { Length: > 0 } specification && !inv.FromStdin
            && (FileSet.IsMultiple(specification) || inv.FileNames == true || inv.ListFiles))
        {
            long te = Stopwatch.GetTimestamp();
            FileSet.Result found;
            try
            {
                found = env.Expanded is { } pre && pre.Specification == specification
                    ? pre.Result
                    : FileSet.Expand(specification, ignore: inv.Ignore);
            }
            catch (BraceLimitException e)
            {
                Err(e.MessageFor(ja));
                return UvfExit.Error;
            }
            if (Environment.GetEnvironmentVariable("UV_TRACE") == "1")
                env.StdErr.WriteLine($"uv_trace: multi files={found.Files.Count} t_expand={Stopwatch.GetElapsedTime(te).TotalSeconds:F3}");
            // 調べる用：UV_LISTONLY=1 なら広げるだけで探さない（広げる時間だけを測る）
            if (Environment.GetEnvironmentVariable("UV_LISTONLY") == "1") return UvfExit.Found;
            foreach (string miss in found.Missing)
                env.StdErr.WriteLine(found.MissingNotice(miss, ja, tool));
            ignoredNotice = found.IgnoredNotice(ja, tool);
            if (found.Files.Count == 0)
            {
                // 空白で割れた結果すべて外れた＝名前に空白を含むパスの可能性（§2.2b）
                if (!specification.Contains(',') && specification.Contains(' '))
                    Err(T("空白を含むパスは、カンマで区切ってください: uvf 'C:/Program Files/app/*.log,D:/logs/*.log' 語",
                          "For paths containing spaces, separate them with commas: "
                          + "uvf 'C:/Program Files/app/*.log,D:/logs/*.log' pattern"));
                return UvfExit.Error;
            }
            if (found.Files.Count > ManyFilesLimit())
                env.StdErr.WriteLine(T(
                    $"{tool}: {found.Files.Count:N0} 件が対象です（続けます。{FileSet.ManyFilesEnvironmentVariable} で目安を変えられます）",
                    $"{tool}: {found.Files.Count:N0} files matched (continuing; change the hint with {FileSet.ManyFilesEnvironmentVariable})"));
            many = found.Files;
        }

        if (inv.ListFiles)
        {
            // 検索せず、(A) が何に広がるかだけ見せる（番号と実ファイル名の対応表）
            var list = many ?? (inv.File is { Length: > 0 } one && File.Exists(one) ? [one] : []);
            if (list.Count == 0) { Err(T("1件も当たりません", "Nothing matched")); return UvfExit.Error; }
            var text = new StringBuilder();
            for (int i = 0; i < list.Count; i++) text.Append(i + 1).Append('\t').Append(list[i]).Append('\n');
            await WriteLineAsync(env.StdOut, text.ToString().TrimEnd('\n'), ct);
            // 除外した本数は最後に stderr へ（一覧そのものは rg --files と同じ形のまま。指示書 §12.2）
            if (ignoredNotice is not null) env.StdErr.WriteLine(ignoredNotice);
            return UvfExit.Found;
        }

        if (many is null && inv.File is not null && !inv.FromStdin && !File.Exists(inv.File))
        {
            Err(T($"ファイルが見つかりません: {inv.File}", $"File not found: {inv.File}"));
            return UvfExit.Error;
        }
        if (many is null && inv.File is not null && !inv.FromStdin && RejectFile?.Invoke(inv.File) is { } rejected)
        {
            Err(T(rejected.Ja, rejected.En));
            return UvfExit.Error;
        }
        if (inv.Pattern is { Length: 0 })
        {
            Err(T("検索パターンが空です", "The search pattern is empty"));
            return UvfExit.Error;
        }

        // 正規表現の書き間違いは、探し始める前にここで伝える。
        // -open の結果集めは下の try の外で走るので、そちらでは例外が素通りしていた
        //（再レビュー 2026-09-19 の指摘F。画面も起動しないまま終了コード2で返す）
        // POSIX 文字クラス（[[:alpha:]]）は黙って別の意味で探すので、書き換えを案内して止める。
        // \p{Han} などの用字名は書き換え先を添える（指示書 §10.2）
        if (inv.Regex && inv.Pattern is { Length: > 0 } pattern
            && RegexDialect.Check(pattern, inv.IgnoreCase) is { } invalid)
        {
            Err(T(invalid.Ja, invalid.En));
            return UvfExit.Error;
        }

        // 複数ファイルの -open（実装指示書_uvf複数ファイルGUI表示とタブ §4）。CLI で探して結果を画面へ渡す。
        // 画面は複数ファイルを探し直せないので、先頭の -open でも検索語があればここで探す
        if (inv.Mode is UvfMode.OpenGui or UvfMode.SearchInGui && env.NoDisplay)
        {
            Err(T(DisplayCheck.OpenJa, DisplayCheck.OpenEn));
            return UvfExit.Error;
        }

        if (many is not null && inv.Mode is UvfMode.OpenGui or UvfMode.SearchInGui)
            return await OpenManyInGuiAsync(many, inv, env, T, Err, ct);

        if (inv.Mode is UvfMode.OpenGui or UvfMode.SearchInGui)
        {
            string? file = inv.File is null ? null : Path.GetFullPath(inv.File);

            // 検索まで頼まれているなら、ここで探してから渡す（画面が同じ検索をやり直さずに済む。
            // 50GB なら丸ごと読み直す時間がそのまま浮く。9.18修正）。
            // -i / -E / -v もここで解決するので、そのまま -open に付けられる（同 2026-09-18）
            if (inv.Mode == UvfMode.SearchInGui && file is not null && inv.Pattern is { Length: > 0 })
            {
                env.SearchOptionLetters = OptionLetters(inv);
                var check = CompressedInput.Probe(file);
                CommandProgress.Current?.Plan(1, CommandProgress.SizeOf(file));
                // Word・Excel・PDF は画面が文字を取り出してから探す（中身はバイナリなので、ここでは集めない）
                if (!check.IsCompressed && !check.IsRejected && !OfficeDocumentFile.Probe(file).IsOffice)
                    env.HandoffPath = await CollectForGuiAsync(file, inv, ct);
            }

            if (env.LaunchGui is null || !env.LaunchGui(file, inv.Pattern))
            {
                if (env.HandoffPath is { } stale) { try { File.Delete(stale); } catch (IOException) { } }
                Err(T("UwView（GUI）が見つかりません。インストールされているか確認してください",
                      "UwView (the app) was not found. Check that it is installed."));
                return UvfExit.Error;
            }
            return UvfExit.Found;
        }

        // gz は展開しながら探す（gzip -dc | grep と同じ。9.19修正）。
        // 読めない gz・zip は、理由を添えて断る（「圧縮ファイルです」だけだと、
        // 中身が gzip でない .gz にも同じ文が出て分からない。9.21修正）。
        // 複数ファイルのときは、この判定を通さない（1ファイル専用の経路）
        var compressed = CompressedKind.None;   // 展開しながら探す形式（gz・bz2・xz・lzma・zstd）
        var officeKind = OfficeKind.None;       // 文字を取り出しながら探す形式（Word・Excel・PDF。v1.8.3.2）
        if (many is null && !inv.FromStdin && OfficeDocumentFile.Probe(inv.File!) is { IsOffice: true } office)
        {
            // .docx・.xlsx の中身は zip なので、zip より先に見る。古い形式・パスワード付きは理由を出して断る
            if (office.IsRejected)
            {
                Err(OfficeNotice(office, inv.File!, T));
                return UvfExit.Error;
            }
            officeKind = office.Kind;
        }
        if (many is null && !inv.FromStdin && officeKind == OfficeKind.None)
        {
            // pbf はここでは探さない。テキストとして走査すると「1件も無い」と答えてしまう
            if (OsmPbfFile.Is(inv.File!))
            {
                Err(T($"{Path.GetFileName(inv.File!)} は OSM の pbf です。この形式は UwVGrep（追加機能）の機能です",
                      $"{Path.GetFileName(inv.File!)} is an OSM pbf file; this format is an add-on feature of UwVGrep"));
                return UvfExit.Error;
            }
            var probe = CompressedInput.Probe(inv.File!);
            if (!probe.IsRejected && CompressedFormats.IsSingleStream(probe.Kind)) compressed = probe.Kind;
            if (compressed == CompressedKind.None && (probe.IsCompressed || probe.IsRejected))
            {
                Err(RejectText(probe.Reject, inv.File!, tool, T));
                return UvfExit.Error;
            }
        }

        // 展開に使うスレッド数は段階1の設定そのもの（xz の並列展開が使う。指示書 §4.2）
        CompressedFormats.DecodeThreads = ThreadBudget.Resolve(
            Environment.GetEnvironmentVariable(ThreadBudget.FreeEnvironmentVariable),
            CliSettings.ReadInt(env.SettingsFolder, ThreadBudget.SettingsKey, 0));

        try
        {
            if (many is not null) return await SearchManyAsync(many, inv, env, T, ct);
            if (inv.FromStdin) return await SearchStdinAsync(inv, env, T, Err, ct);
            CommandProgress.Current?.Plan(1, CommandProgress.SizeOf(inv.File!));
            return await SearchToStdoutAsync(inv.File!, compressed, inv, env, T, Err, ct, officeKind);
        }
        catch (Documents.OfficeRejectedException e)
        {
            // Word・Excel・PDF が読めない（パスワード付き・文字の無い PDF・壊れている）
            Err(e.Text(ja));
            return UvfExit.Error;
        }
        catch (Utf32RejectedException e)
        {
            // UTF-32 は扱わない（オーナー指示 2026-10-24）
            Err(e.Text(ja));
            return UvfExit.Error;
        }
        catch (InvalidDataException) when (compressed != CompressedKind.None)
        {
            // 文字コードの判定など、検索を始める前に読めなくなった場合
            Err(NotReadable(inv.File!, compressed, T, partialOutput: false));
            return UvfExit.Error;
        }
        catch (OperationCanceledException)
        {
            Err(T("中止しました", "Cancelled"));
            return UvfExit.Error;
        }
        catch (RegexParseException e)
        {
            // 正規表現の書き間違い。異常終了ではなく、書き方の誤りとして伝える
            //（ソースレビュー 2026-09-19 の指摘8）
            Err(T($"正規表現が正しくありません: {e.Message}", $"Invalid regular expression: {e.Message}"));
            return UvfExit.Error;
        }
        catch (RegexMatchTimeoutException)
        {
            Err(T("正規表現の処理に時間がかかりすぎました（式を見直してください）",
                  "The regular expression took too long (try a simpler pattern)"));
            return UvfExit.Error;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Err(e.Message);
            return UvfExit.Error;
        }
    }

    /// <summary>
    /// <c>--tune [ファイル] [--apply]</c>: 実測して勧める本数を出す。
    /// <c>--apply</c> なら設定に保存する（表を読んで画面に打ち込む手順を挟むとやらない人が出るため）。
    /// </summary>
    public static async Task<int> TuneAsync(IReadOnlyList<string> argv, UvfEnvironment env,
                                              Func<string, string, string> t, Action<string> err,
                                              CancellationToken ct)
    {
        bool apply = argv.Contains("--apply");
        string? target = argv.Skip(1).FirstOrDefault(a => !a.StartsWith("--"));
        if (target is not null && !File.Exists(target))
        {
            err(t($"ファイルが見つかりません: {target}", $"File not found: {target}"));
            return UvfExit.Error;
        }

        int logical = ThreadBudget.LogicalProcessors;
        env.StdErr.WriteLine(t($"{env.ToolName}: 測っています（管理者権限は要りません。ほかの処理は止めてください）",
                               $"{env.ToolName}: measuring (no administrator rights needed; please leave the machine idle)"));
        TuneRunner.Result result;
        try
        {
            result = await Task.Run(
                () => TuneRunner.Run(target, logical, m => env.StdErr.WriteLine("  " + m), ct,
                                     env.TuneScan, env.TuneMediumRatio), ct);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            err(e.Message);
            return UvfExit.Error;
        }

        string what = env.TuneScanName.Length > 0 ? env.TuneScanName : t("平文の走査", "plain scan");
        await WriteLineAsync(env.StdOut, TuneRunner.Format(result, env.Japanese,
                                                           target ?? t("一時ファイル", "a temporary file"), logical, what), ct);
        if (!apply)
        {
            await WriteLineAsync(env.StdOut, t($"  --apply を付けると設定（{ThreadBudget.SettingsKey}）に保存します",
                                               $"  Add --apply to save this into the settings ({ThreadBudget.SettingsKey})"), ct);
            return UvfExit.Found;
        }

        string folder = env.SettingsFolder;
        bool saved = CliSettings.WriteInt(folder, ThreadBudget.SettingsKey, result.Recommended);
        await WriteLineAsync(env.StdOut, saved
            ? t($"  設定に保存しました（{ThreadBudget.SettingsKey} = {result.Recommended}）",
                $"  Saved to the settings ({ThreadBudget.SettingsKey} = {result.Recommended})")
            : t("  設定に保存できませんでした", "  Could not save the settings"), ct);
        return saved ? UvfExit.Found : UvfExit.Error;
    }

    private static async Task WriteLineAsync(Stream stdout, string text, CancellationToken ct)
    {
        await using var w = new StreamWriter(stdout, new UTF8Encoding(false), 1 << 12, leaveOpen: true) { NewLine = "\n" };
        await w.WriteLineAsync(text.AsMemory(), ct);
    }

    /// <summary>件数を知らせる目安（環境変数で変えられる。止めることはしない）。</summary>
    private static int ManyFilesLimit()
        => int.TryParse(Environment.GetEnvironmentVariable(FileSet.ManyFilesEnvironmentVariable), out int n) && n > 0
            ? n : FileSet.ManyFiles;

    /// <summary>
    /// 複数ファイルを検索して出す（Wide Field v1.7.0 段階3）。
    /// 出力は grep 互換の <c>ファイル名:行番号&lt;TAB&gt;本文</c>。並びは指定順を守る（§2.1・§2.2）。
    /// </summary>
    private static async Task<int> SearchManyAsync(IReadOnlyList<string> files, UvfInvocation inv,
                                                   UvfEnvironment env, Func<string, string, string> t,
                                                   CancellationToken ct)
    {
        // .gz は展開しながら探す（段階5・9.23修正「uvf でも '*.log,*.gz' を」）。
        // zip と、受け付けないもの（tar.gz など）は<b>黙って素通りさせず</b>、
        // 名指しして外す——平文として走査すると1件も当たらず「エラーは無い」と誤読させる
        int requested = files.Count;     // 名前を前に付けるかは<b>指定が何件に当たったか</b>で決める
        var compressed = new List<string>();
        var searchable = new List<string>();
        var searchableKinds = new List<CompressedKind>();
        var searchableOffices = new List<OfficeKind>();   // Word・Excel・PDF は取り出しながら探す（v1.8.3.2）
        var unavailable = new List<string>();             // 読む部品が無い形式（同じ案内を 1 本ずつ繰り返さず、1 つの文にまとめる）
        var looks = Survey(files);
        for (int i = 0; i < files.Count; i++)
        {
            string file = files[i];
            if (looks[i].Pbf)
            {
                compressed.Add(file);
                env.StdErr.WriteLine(t($"{env.ToolName}: pbf は対象外です（この形式は UwVGrep（追加機能）の機能です）: {file}",
                                       $"{env.ToolName}: pbf files are not searched (this format is an add-on feature of UwVGrep): {file}"));
                continue;
            }
            if (looks[i].Office is { Reject: OfficeReject.Unavailable } || looks[i].Probe.Reject == CompressedReject.Unavailable)
            {
                compressed.Add(file);
                unavailable.Add(file);
                continue;
            }
            if (looks[i].Office is { IsRejected: true } rejectedOffice)
            {
                compressed.Add(file);
                env.StdErr.WriteLine($"{env.ToolName}: {OfficeNotice(rejectedOffice, file, t)}");
                continue;
            }
            if (looks[i].Office is { IsDocument: true } office)
            {
                searchable.Add(file);
                searchableKinds.Add(CompressedKind.None);
                searchableOffices.Add(office.Kind);
                continue;
            }
            var probe = looks[i].Probe;
            if (probe.Kind == CompressedKind.Zip || probe.IsRejected)
            {
                compressed.Add(file);
                env.StdErr.WriteLine(probe.Kind == CompressedKind.Zip && !probe.IsRejected
                    ? t($"{env.ToolName}: zip は検索の対象外です（展開してから検索してください）: {file}",
                        $"{env.ToolName}: zip files are not searched (extract them first): {file}")
                    : RejectText(probe.Reject, file, env.ToolName, t));
            }
            else
            {
                searchable.Add(file);
                searchableKinds.Add(probe.Kind);
                searchableOffices.Add(OfficeKind.None);
            }
        }
        if (searchable.Count == 0)
        {
            WarnUnavailable();
            return NoSearchable();
        }
        files = searchable;

        var options = OptionsOf(inv);
        var watch = Stopwatch.StartNew();
        int threads = ThreadBudget.Resolve(
            Environment.GetEnvironmentVariable(ThreadBudget.FreeEnvironmentVariable),
            CliSettings.ReadInt(env.SettingsFolder, ThreadBudget.SettingsKey, 0),
            m => env.StdErr.WriteLine($"{env.ToolName}: {m}"));

        MultiFileSearch.Result outcome;
        await using (var w = new StreamWriter(env.StdOut, new UTF8Encoding(false), 1 << 16, leaveOpen: true) { NewLine = "\n" })
            outcome = await MultiFileSearch.RunAsync(
                files, options, inv.Invert, inv.Json, lineNumbers: true,
                // 外したファイルがあっても出力の形を変えない（grep と同じく、当たった件数で決める）
                withFileName: inv.FileNames ?? requested > 1,
                threads, w, ct, searchableKinds, verifyPlain: true, searchableOffices, inv.Raw, inv.Output);

        // 開いてみたら平文でなかったもの（中身が pbf・zip・受け付けない圧縮）を、並びどおりに知らせる
        foreach (var (file, pbf, probe, office) in outcome.Skipped ?? [])
        {
            compressed.Add(file);
            if (office.Reject == OfficeReject.Unavailable || probe.Reject == CompressedReject.Unavailable)
            {
                unavailable.Add(file);
                continue;
            }
            env.StdErr.WriteLine(office.IsOffice ? $"{env.ToolName}: {OfficeNotice(office, file, t)}"
                : pbf
                ? t($"{env.ToolName}: pbf は対象外です（この形式は UwVGrep（追加機能）の機能です）: {file}",
                    $"{env.ToolName}: pbf files are not searched (this format is an add-on feature of UwVGrep): {file}")
                : probe.Kind == CompressedKind.Zip && !probe.IsRejected
                    ? t($"{env.ToolName}: zip は検索の対象外です（展開してから検索してください）: {file}",
                        $"{env.ToolName}: zip files are not searched (extract them first): {file}")
                    : RejectText(probe.Reject, file, env.ToolName, t));
        }
        WarnUnavailable();
        if (outcome.Skipped is { Count: > 0 } && outcome.Skipped.Count == files.Count) return NoSearchable();

        // -l は 1 ファイル 1 件で止めているので、件数ではなくファイルの数
        env.StdErr.WriteLine(inv.Output == HitOutput.NamesOnly
            ? t($"{env.ToolName}: {outcome.Hits:N0} ファイルに見つかりました（{files.Count:N0} ファイル中・{watch.Elapsed.TotalSeconds:F2} 秒）",
                $"{env.ToolName}: found in {outcome.Hits:N0} files (of {files.Count:N0} files, {watch.Elapsed.TotalSeconds:F2}s)")
            : t($"{env.ToolName}: {outcome.Hits:N0} 件（{files.Count:N0} ファイル{UpTo(inv, true)}・{watch.Elapsed.TotalSeconds:F2} 秒）",
                $"{env.ToolName}: {outcome.Hits:N0} results ({files.Count:N0} files{UpTo(inv, false)}, {watch.Elapsed.TotalSeconds:F2}s)"));

        foreach (var (file, error) in outcome.Failed) env.StdErr.WriteLine(FailedLine(env, file, error));

        if (outcome.Truncated && !StopsByRequest(inv))
        {
            env.StdErr.WriteLine(t(
                $"結果が上限（{SearchService.DefaultMaxHits:N0} 件）で打ち切られました。出力は不完全です",
                $"Results were cut off at the limit ({SearchService.DefaultMaxHits:N0}). The output is incomplete."));
            return UvfExit.Error;
        }
        // 1つでも読めなければ、読めたぶんは出したうえで exit 2（§2.3）。
        // 圧縮ファイルを飛ばしたときも同じ（探せなかったものがある、と分かるように）
        if (outcome.Failed.Count > 0 || compressed.Count > 0) return UvfExit.Error;
        return outcome.Hits > 0 ? UvfExit.Found : UvfExit.NotFound;

        void WarnUnavailable()
        {
            if (unavailable.Count > 0) env.StdErr.WriteLine($"{env.ToolName}: {FormatReaders.UnavailableMany(unavailable, env.Japanese)}");
        }

        int NoSearchable()
        {
            env.StdErr.WriteLine(t($"{env.ToolName}: 探せるファイルがありません",
                                   $"{env.ToolName}: no searchable files"));
            return UvfExit.Error;
        }
    }

    /// <summary>
    /// 検索の前に「pbf か・圧縮か」を見る。名前が圧縮・zip・pbf らしいものだけ開いて確かめ、ほかは平文として
    /// 検索で開いたときに先頭で確かめる（<see cref="MultiFileSearch"/> の verifyPlain）。
    /// pbf の判定・圧縮の判定・検索の前の判定で 1本ずつ順に3回開いていて、カーネル 8.6 万本で検索の前に
    /// 約 22 秒かかった（2026-10-02）。開くこと自体が重い（8.6 万本を1回開くだけで約 2 秒）ので、1回で済ませる。
    /// </summary>
    private static (bool Pbf, CompressedProbe Probe, OfficeProbe? Office)[] Survey(IReadOnlyList<string> files)
    {
        var looks = new (bool Pbf, CompressedProbe Probe, OfficeProbe? Office)[files.Count];
        Parallel.For(0, files.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(8, Environment.ProcessorCount * 2) }, i =>
        {
            string file = files[i];
            // 名前が Word・Excel・PDF らしいものは中身で確かめる（名前で分からないものは、検索で開いたときに見る。v1.8.3）
            if (OfficeDocumentFile.NameLooksOffice(file) && OfficeDocumentFile.Probe(file) is { IsOffice: true } office)
            {
                looks[i] = (false, CompressedProbe.Plain, office);
                return;
            }
            if (!CompressedInput.NameLooksCompressed(file) && !file.EndsWith(".pbf", StringComparison.OrdinalIgnoreCase))
            {
                looks[i] = (false, CompressedProbe.Plain, null);   // 検索で開いたときに確かめる
                return;
            }
            Span<byte> head = stackalloc byte[OsmPbfFile.HeadBytes];
            int got;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
                got = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                looks[i] = (false, CompressedInput.Probe(file), null);   // 読めない理由は従来の判定で出す
                return;
            }
            if (OsmPbfFile.IsHead(head[..got])) { looks[i] = (true, CompressedProbe.Plain, null); return; }
            looks[i] = (false, CompressedInput.PlainFromHead(file, head[..got]) ?? CompressedInput.Probe(file), null);
        });
        return looks;
    }

    /// <summary>
    /// Word・Excel・PDF の案内（v1.8.3 extFS E-5）。読めるものは「この版では探せない」、
    /// 古い形式・パスワード付きは読めないので、その理由を出す。
    /// </summary>
    private static string OfficeNotice(OfficeProbe office, string path, Func<string, string, string> t)
    {
        string name = Path.GetFileName(path);
        if (office.Reject == OfficeReject.Unavailable)
            return t(FormatReaders.UnavailableMany([path], true), FormatReaders.UnavailableMany([path], false));
        return office.IsRejected
            ? t(OfficeDocumentFile.RejectText(office.Reject, name, true), OfficeDocumentFile.RejectText(office.Reject, name, false))
            : t(OfficeDocumentFile.UnsupportedText(name, true), OfficeDocumentFile.UnsupportedText(name, false));
    }

    /// <summary>
    /// 受け付けられない入力の案内（理由ごと）。<b>「壊れています」とは言わない</b>
    ///（別形式・作り方の違いのことが多く、元のファイルを消されかねない。9.21修正）。
    /// </summary>
    private static string RejectText(CompressedReject reject, string path, string tool,
                                     Func<string, string, string> t)
    {
        string name = Path.GetFileName(path);
        return reject switch
        {
            CompressedReject.NotGzip => t(
                $"{name} は gzip として読めません（名前は .gz ですが、中身が gzip の形ではありません）。"
                + "別の形式かもしれません。元のファイルは消さないでください。",
                $"{name} cannot be read as gzip (the name ends with .gz but the contents are not gzip). "
                + "It may be another format. Please keep the original file."),
            CompressedReject.NotZip => t(
                $"{name} は zip として読めません（名前は .zip ですが、中身が zip の形ではありません）。"
                + "別の形式かもしれません。元のファイルは消さないでください。",
                $"{name} cannot be read as zip (the name ends with .zip but the contents are not zip). "
                + "It may be another format. Please keep the original file."),
            CompressedReject.TarArchive => t(
                $"{name} は複数のファイルをまとめた tar です（先に展開してください）。",
                $"{name} is a tar archive holding several files (please extract it first)."),
            CompressedReject.WrongFormat => t(
                $"{name} は名前のとおりの圧縮形式として読めません（中身がその形ではありません）。"
                + "別の形式かもしれません。元のファイルは消さないでください。",
                $"{name} cannot be read in the format its name suggests (the contents are not in that form). "
                + "It may be another format. Please keep the original file."),
            CompressedReject.NestedCompression => t(
                $"{name} は圧縮が二重にかかっています。1回だけ圧縮したものを扱えます（一度展開してから試してください）。",
                $"{name} is compressed twice. This tool handles a file compressed once (please decompress it once first)."),
            CompressedReject.NotText => t(
                $"{name} の中身はテキストではありません（画像やデータベースなどを gzip したものに見えます）。"
                + "探せるのはテキストだけです。元のファイルは消さないでください。",
                $"{name} does not contain text (it looks like an image or a database compressed with gzip). "
                + "Only text can be searched. Please keep the original file."),
            CompressedReject.NestedGzip => t(
                $"{name} は gzip が二重にかかっています。1回だけ gzip したものを扱えます"
                + "（一度 gunzip してから試してください）。",
                $"{name} is gzip-compressed twice. This tool handles a file compressed once "
                + "(please gunzip it once first)."),
            CompressedReject.Corrupt => t(
                $"{name} は {CompressedFormats.NameOf(path)} として読めません（先頭を展開できませんでした）。"
                + "別の形式か、途中で切れている可能性があります。元のファイルは消さないでください。",
                $"{name} cannot be read as {CompressedFormats.NameOf(path)} (the beginning could not be decompressed). "
                + "It may be another format, or cut short. Please keep the original file."),
            CompressedReject.Unreadable => t(
                $"{name} を読めませんでした（アクセスできないか、使用中かもしれません）。",
                $"{name} could not be read (no access, or the file is in use)."),
            CompressedReject.Unavailable => t(
                FormatReaders.UnavailableMany([path], true), FormatReaders.UnavailableMany([path], false)),
            // 理由が無い＝形としては正しい圧縮ファイル（いまは zip）。画面でも開けないので、展開を案内する
            _ => t("zip は展開してから探してください。" + FormatReaders.UnavailableText(name, "zip", true),
                   "Please extract the zip file first. " + FormatReaders.UnavailableText(name, "zip", false)),
        };
    }

    /// <summary>
    /// gz を最後まで読めなかったときの案内。
    ///
    /// <b>「壊れています」とは言わない。</b>ここに来るのは「途中で切れている」か
    /// 「1つのファイルを1回 gzip したもの、という想定と違う作り方」がほとんどで、
    /// ファイル自体は正しいことが多い。壊れていると言われた利用者が元のファイルを
    /// 消してしまう恐れがあるので、そう言い切らず、消さないよう添える（9.21修正）。
    /// </summary>
    private static string NotReadable(string path, CompressedKind kind, Func<string, string, string> t, bool partialOutput)
    {
        string name = Path.GetFileName(path);
        string format = CompressedFormats.Name(kind);
        string ja = $"{name} を最後まで読めませんでした（{format} として読み切れません）。"
                    + "途中で切れているか、作り方が想定と違うファイルかもしれません。";
        string en = $"{name} could not be read to the end (it could not be read through as {format}). "
                    + "It may be cut short, or made in a way this tool does not expect.";
        if (partialOutput)
        {
            ja += "ここまでの出力は不完全です。";
            en += " The output so far is incomplete.";
        }
        return t(ja + "元のファイルは消さないでください。", en + " Please keep the original file.");
    }

    /// <summary>
    /// -open のときに、CLI 側で検索して結果を画面へ渡せる形にする（見つからなければ null＝画面が検索する）。
    /// 出すのは行頭の位置だけなので、50GB でも数MB にしかならない。
    /// </summary>
    private static async Task<string?> CollectForGuiAsync(string path, UvfInvocation inv, CancellationToken ct)
    {
        try
        {
            await using var src = new SequentialFileByteSource(path);
            var detected = EncodingDetector.Detect(src);
            if (Utf32Rejected.IsUtf32(detected)) return null;   // 画面が開くときに断る
            var options = new SearchOptions(inv.Pattern!, UseRegex: inv.Regex, IgnoreCase: inv.IgnoreCase);

            var hits = new List<long>();
            var lines = new List<long>();
            // 検索のついでに索引の目印も集める（画面がファイルを読み直さずに済む）。
            // ただし走査は 0x0A を区切りとするので、それで正しい文字コード・改行のときだけ渡す
            //（UTF-16 や CR 単独は画面側で作らせる。ソースレビュー 2026-09-19 の指摘2）
            var sep = LineSeparator.For(detected.Encoding, EncodingDetector.DetectNewline(src));
            bool canHandOverIndex = sep is { UnitSize: 1, Value: (byte)'\n' };
            var marks = canHandOverIndex ? new RawGrep.IndexMarks(IndexBlockLines) : null;
            var outcome = await RawGrep.RunAsync(src, detected.BomLength, detected.Encoding, options, inv.Invert,
                                                 (line, lineStart, _) => { hits.Add(lineStart); lines.Add(line); },
                                                 ct, marks);
            return new CliHandoff(inv.Pattern!, inv.IgnoreCase, inv.Regex, inv.Invert,
                                  src.Length, outcome.Truncated, [.. hits], [.. lines],
                                  marks is null ? 0 : IndexBlockLines, marks is null ? null : [.. marks.Marks],
                                  marks?.NewlineCount ?? 0, marks?.LastByte ?? 0).WriteTemp();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
                                       or OperationCanceledException)
        {
            return null;   // 渡せなくても困らない（画面が普通に検索する）
        }
    }

    /// <summary>
    /// 複数ファイルの結果を画面で開く（§4.1）。番号 1 のファイルがメインに出て、結果の窓が <c>n:行番号</c> で出る。
    /// 渡す件数は画面の設定「1回の検索で保持する最大ヒット数」まで。無制限でも <see cref="SearchService.LegacyDefaultMaxHits"/>
    /// で止める（本文も渡すので、数千万件を画面に抱えさせない。uvf の制限 §4.6）。
    /// </summary>
    private static async Task<int> OpenManyInGuiAsync(
        IReadOnlyList<string> files, UvfInvocation inv, UvfEnvironment env,
        Func<string, string, string> t, Action<string> err, CancellationToken ct)
    {
        int limit = CliSettings.ReadSearchMaxHits(env.SettingsFolder);
        if (limit <= 0) limit = SearchService.LegacyDefaultMaxHits;
        int threads = ThreadBudget.Resolve(
            Environment.GetEnvironmentVariable(ThreadBudget.FreeEnvironmentVariable),
            CliSettings.ReadInt(env.SettingsFolder, ThreadBudget.SettingsKey, 0),
            m => env.StdErr.WriteLine($"{env.ToolName}: {m}"));

        var (handoff, failed) = await CollectManyForGuiAsync(files, inv, limit, threads, ct);
        foreach (var (file, error) in failed) env.StdErr.WriteLine(FailedLine(env, file, error));
        if (handoff.Truncated)
            env.StdErr.WriteLine(t($"{env.ToolName}: 結果が上限（{limit:N0} 件）で止まりました。画面にはそこまでを出します",
                                   $"{env.ToolName}: results stopped at the limit ({limit:N0}); the app shows them up to there"));

        if (handoff.WriteTemp() is not { } path)
        {
            err(t("結果を画面へ渡すファイルを書けませんでした（一時フォルダーを確認してください）",
                  "Could not write the results for the app (check the temporary folder)"));
            return UvfExit.Error;
        }
        env.MultiHandoffPath = path;
        if (env.LaunchGui is null || !env.LaunchGui(null, null))
        {
            try { File.Delete(path); } catch (IOException) { }
            err(t("UwView（GUI）が見つかりません。インストールされているか確認してください",
                  "UwView (the app) was not found. Check that it is installed."));
            return UvfExit.Error;
        }
        return UvfExit.Found;
    }

    /// <summary>
    /// 画面へ渡すために複数ファイルを探す。並びは指定順（番号は <c>--files</c> と同じ）。
    /// 探せないもの（zip・pbf・読めない圧縮）も番号だけは持たせる（番号がずれると CLI と話が合わない）。
    /// </summary>
    /// <summary>
    /// 複数の指定で読めなかった 1 本の知らせ。UTF-32 は断った理由を、指定した場所つきの名前で 1 回だけ出す
    ///（「読めませんでした: d/x.txt（UTF-32 files …: x.txt）」と英語・名前 2 回になっていた。検査課 2026-10-24 §4-1）。
    /// </summary>
    private static string FailedLine(UvfEnvironment env, string file, Exception error)
        => error is Utf32RejectedException
            ? $"{env.ToolName}: {Utf32Rejected.Message(file, env.Japanese)}"
            : env.Japanese
                ? $"{env.ToolName}: 読めませんでした: {file}（{error.Message}）"
                : $"{env.ToolName}: could not read: {file} ({error.Message})";

    internal static async Task<(MultiHandoff Handoff, List<(string File, Exception Error)> Failed)> CollectManyForGuiAsync(
        IReadOnlyList<string> files, UvfInvocation inv, int limit, int threads, CancellationToken ct)
    {
        var entries = new MultiHandoffFile[files.Count];
        var offices = new OfficeKind[files.Count];   // Word・Excel・PDF は取り出した文字を探す（画面も同じ文字を開く。v1.8.3.2）
        for (int i = 0; i < files.Count; i++)
        {
            string file = files[i];
            var probe = CompressedInput.Probe(file);
            var office = OfficeDocumentFile.Probe(file);
            offices[i] = office.Kind;
            bool canOpen = office.IsOffice ? office.IsDocument
                : !OsmPbfFile.Is(file) && probe.Kind != CompressedKind.Zip && !probe.IsRejected;
            var info = new FileInfo(file);
            entries[i] = new MultiHandoffFile(Path.GetFullPath(file), file, info.Exists ? info.Length : 0,
                                              info.Exists ? info.LastWriteTimeUtc.Ticks : 0,
                                              canOpen ? probe.Kind : CompressedKind.None, canOpen);
        }

        var failed = new List<(string File, Exception Error)>();
        if (inv.Pattern is not { } pattern)
            return (new MultiHandoff(inv.File!, null, inv.IgnoreCase, inv.Regex, inv.Invert, false, entries, []), failed);

        var options = new SearchOptions(pattern, UseRegex: inv.Regex, IgnoreCase: inv.IgnoreCase, MaxHits: 0);
        var perFile = new List<MultiHandoffHit>?[files.Count];
        long taken = 0;
        bool truncated = false;
        using var full = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var slots = new SemaphoreSlim(Math.Max(1, threads));
        int decodeThreads = CompressedFormats.DecodeThreadsFor(entries.Select(e => e.Kind).ToArray(), threads);

        var progress = CommandProgress.Current;
        progress?.Plan(entries.Count(e => e.CanOpen), entries.Where(e => e.CanOpen).Sum(e => e.Length));
        var tasks = new List<Task>();
        for (int i = 0; i < files.Count; i++)
        {
            if (!entries[i].CanOpen) continue;
            int index = i;
            tasks.Add(Task.Run(async () =>
            {
                await slots.WaitAsync(ct);
                try
                {
                    var hits = new List<MultiHandoffHit>();
                    perFile[index] = hits;
                    var kind = entries[index].Kind;
                    await using IByteSource src = offices[index] != OfficeKind.None
                        ? new CompressedStreamByteSource(files[index], offices[index], inv.Raw)
                        : kind != CompressedKind.None
                        ? new CompressedStreamByteSource(files[index], kind, decodeThreads)
                        : new SequentialFileByteSource(files[index]);
                    var detected = EncodingDetector.Detect(src);
                    Utf32Rejected.ThrowIf(detected, Path.GetFileName(files[index]));
                    var encoding = detected.Encoding;
                    await RawGrep.RunAsync(src, detected.BomLength, encoding, options, inv.Invert,
                        (line, lineStart, text) =>
                        {
                            if (Interlocked.Increment(ref taken) > limit) { truncated = true; full.Cancel(); return; }
                            hits.Add(new MultiHandoffHit(index, line, lineStart, Head(encoding, text)));
                        },
                        full.Token);
                }
                catch (OperationCanceledException) when (full.IsCancellationRequested && !ct.IsCancellationRequested)
                {
                    truncated = true;   // 上限に届いた（ほかのファイルが止めたときもここ）
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    lock (failed) failed.Add((files[index], e));
                }
                finally
                {
                    slots.Release();
                    progress?.FileDone(entries[index].Length);
                }
            }, ct));
        }
        await Task.WhenAll(tasks);

        // 並べるのは指定順。上限で止めたときは、並べた先頭から上限までにそろえる
        var all = new List<MultiHandoffHit>();
        foreach (var list in perFile)
            if (list is not null) all.AddRange(list);
        if (all.Count > limit) { all.RemoveRange(limit, all.Count - limit); truncated = true; }
        return (new MultiHandoff(inv.File!, pattern, inv.IgnoreCase, inv.Regex, inv.Invert, truncated, entries, all),
                failed);

        static string Head(Encoding encoding, ReadOnlySpan<byte> text)
        {
            // 長い行は先頭だけ（一覧で読むには足りる）。先に切ってから直す（数 MB の行を丸ごと直さない）
            var head = text.Length > MultiHandoff.MaxTextLength * 4 ? text[..(MultiHandoff.MaxTextLength * 4)] : text;
            string s = encoding.GetString(head);
            return s.Length > MultiHandoff.MaxTextLength ? s[..MultiHandoff.MaxTextLength] : s;
        }
    }

    /// <summary>検索の条件（<c>-m N</c> は N 件、<c>-l</c> は 1 件で止める）。</summary>
    private static SearchOptions OptionsOf(UvfInvocation inv)
        => new(inv.Pattern!, UseRegex: inv.Regex, IgnoreCase: inv.IgnoreCase,
               MaxHits: inv.Output == HitOutput.NamesOnly ? 1 : inv.MaxCount);

    /// <summary>上限で止めるのが頼まれたことか（<c>-m</c>・<c>-l</c>。出力が欠けた誤りとは扱わない）。</summary>
    private static bool StopsByRequest(UvfInvocation inv) => inv.Output == HitOutput.NamesOnly || inv.MaxCount is not null;

    /// <summary>件数の行に添える「1 ファイル N 件まで」（<c>-m</c>）。</summary>
    private static string UpTo(UvfInvocation inv, bool ja)
        => inv.MaxCount is not { } n ? "" : ja ? $"・1 ファイル {n:N0} 件まで" : $", up to {n:N0} per file";

    /// <summary>
    /// 標準入力を探す（<c>uvf - 語</c>。v3.1.0）。届いた分から探し、当たった行は次を待つ前に流す
    ///（<c>docker logs -f app | uvf - ERROR</c> のように終わらない入力でも、すぐ出る）。
    /// </summary>
    private static async Task<int> SearchStdinAsync(UvfInvocation inv, UvfEnvironment env, Func<string, string, string> t,
                                                    Action<string> err, CancellationToken ct)
    {
        await using var input = env.StdIn!();
        await using var src = new StdinByteSource(input, ct);
        byte[] head = new byte[Utf32Rejected.HeadBytes];
        int got = src.Read(0, head);
        // 圧縮・PDF・Word・Excel をそのまま流されたら断る（文字化けしたまま探さない）
        var kind = CompressedFormats.Sniff(head.AsSpan(0, got), "");
        if (kind != CompressedKind.None || head.AsSpan(0, got).StartsWith("%PDF-"u8))
        {
            string name = kind != CompressedKind.None ? CompressedFormats.Name(kind) : "PDF";
            err(t($"標準入力の中身は {name} です。テキストに戻してから渡してください（例: gzip -dc app.log.gz | {env.ToolName} - ERROR）",
                  $"Standard input is {name}, not text. Turn it into text first (e.g. gzip -dc app.log.gz | {env.ToolName} - ERROR)"));
            return UvfExit.Error;
        }
        try
        {
            return await SearchSourceAsync(src, StdinLabel, inv.FileNames == true ? StdinLabel : null, CompressedKind.None, inv, env, t, err, ct,
                                           env.StdinOutput?.Invoke());
        }
        catch (OutputClosedException) { return UvfExit.Found; }   // 受け手はもう要らない（| head）。書いた＝見つかっている
        catch (InvalidDataException)
        {
            int mb = StdinByteSource.WindowBytes >> 20;
            err(t($"標準入力に {mb} MB を超える行があるので、途中で止めました（出力は不完全です）。ファイルに保存してから探してください",
                  $"Stopped: standard input has a line longer than {mb} MB, so the output is incomplete. Save it to a file and search that"));
            return UvfExit.Error;
        }
    }

    /// <summary>
    /// 1回読みの検索（指示書 2026-09-17）。索引を作らず、通しで読みながら
    /// 行番号・一致・本文をまとめて出す。読みは <see cref="SequentialFileByteSource"/>（pread）。
    /// 50GB の実測で 203 秒 → 60 秒台（媒体の帯域に近い）。
    /// -i / -E / -v も同じ1回読みで扱う。
    /// </summary>
    private static async Task<int> SearchToStdoutAsync(
        string path, CompressedKind compressed, UvfInvocation inv, UvfEnvironment env,
        Func<string, string, string> t, Action<string> err, CancellationToken ct, OfficeKind office = OfficeKind.None)
    {
        await using IByteSource src = office != OfficeKind.None
            ? new CompressedStreamByteSource(path, office, inv.Raw)    // Word・Excel・PDF は取り出した文字を探す
            : compressed != CompressedKind.None
            ? new CompressedStreamByteSource(path, compressed)
            // 調べる用：UV_SOURCE=mmap なら mmap で読む（既定は pread。実装指示書 2026-10-03「hot の読み速度」）
            : Environment.GetEnvironmentVariable("UV_SOURCE") == "mmap" ? new MmapByteSource(path)
            : new SequentialFileByteSource(path);
        return await SearchSourceAsync(src, path, null, compressed, inv, env, t, err, ct);
    }

    /// <summary>1 つの入力（1 本のファイル・標準入力）を探して標準出力に出す。</summary>
    /// <param name="path">入力の名前（<c>-l</c> と案内に使う）。</param>
    /// <param name="prefix">各行の頭に付ける名前（付けないなら null）。</param>
    private static async Task<int> SearchSourceAsync(
        IByteSource src, string path, string? prefix, CompressedKind compressed, UvfInvocation inv, UvfEnvironment env,
        Func<string, string, string> t, Action<string> err, CancellationToken ct, Stream? output = null)
    {
        var options = OptionsOf(inv);
        var watch = Stopwatch.StartNew();
        var detected = EncodingDetector.Detect(src);
        Utf32Rejected.ThrowIf(detected, Path.GetFileName(path));
        var encoding = detected.Encoding;

        RawGrepOutcome outcome;
        await using (var w = new StreamWriter(output ?? env.StdOut, new UTF8Encoding(false), 1 << 16, leaveOpen: true) { NewLine = "\n" })
        {
            var writer = w;
            var lines = new HitLineWriter();
            if (src is StdinByteSource live)
            {
                live.BeforeWait = () => writer.Flush();
                if (output is PipeOutput pipe) live.OutputGone = () => pipe.ReaderGone;
            }
            try
            {
                outcome = await RawGrep.RunAsync(src, detected.BomLength, encoding, options, inv.Invert,
                                                 inv.Output == HitOutput.Lines ? Write : static (_, _, _) => { }, ct);
                if (inv.Output == HitOutput.Count) writer.WriteLine(prefix is null ? $"{outcome.Hits}" : $"{prefix}:{outcome.Hits}");
                else if (inv.Output == HitOutput.NamesOnly && outcome.Hits > 0) writer.WriteLine(path);
            }
            catch (InvalidDataException) when (compressed != CompressedKind.None)
            {
                await w.FlushAsync(ct);
                err(NotReadable(path, compressed, t, partialOutput: true));
                return UvfExit.Error;
            }
            catch (Documents.OfficeRejectedException e)
            {
                // 文字の無い PDF は、読み終えたところで分かる（それまでに出した行はそのまま）
                await w.FlushAsync(ct);
                err(t(e.Japanese, e.English));
                return UvfExit.Error;
            }

            void Write(long line, long _, ReadOnlySpan<byte> text)
            {
                if (inv.Json)
                {
                    // 1行に1つのオブジェクト（§2.4）。単一ファイルなので file は付けない
                    writer.WriteLine(JsonLines.Hit(prefix, line + 1, encoding.GetString(text)));
                    return;
                }
                lines.Write(writer, prefix, lineNumbers: true, line, text, encoding);
            }
        }

        env.StdErr.WriteLine(inv.Output == HitOutput.NamesOnly
            ? t($"{env.ToolName}: {(outcome.Hits > 0 ? "見つかりました" : "見つかりません")}（{watch.Elapsed.TotalSeconds:F2} 秒）",
                $"{env.ToolName}: {(outcome.Hits > 0 ? "found" : "not found")} ({watch.Elapsed.TotalSeconds:F2}s)")
            : t($"{env.ToolName}: {outcome.Hits:N0} 件（{watch.Elapsed.TotalSeconds:F2} 秒{UpTo(inv, true)}）",
                $"{env.ToolName}: {outcome.Hits:N0} results ({watch.Elapsed.TotalSeconds:F2}s{UpTo(inv, false)})"));

        if (outcome.Truncated && !StopsByRequest(inv))
        {
            err(t($"結果が上限（{SearchService.DefaultMaxHits:N0} 件）で打ち切られました。出力は不完全です",
                  $"Results were cut off at the limit ({SearchService.DefaultMaxHits:N0}). The output is incomplete."));
            return UvfExit.Error;
        }
        return outcome.Hits > 0 ? UvfExit.Found : UvfExit.NotFound;
    }

}
