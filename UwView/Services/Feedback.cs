// 「改善提案」ボタン: 要望・不具合・その他を書く投稿ページをブラウザで開く。アプリからは何も送らない。
// 送るのは、利用者がページで中身を見て送信を押したときだけ。値は URL の # の後ろに付ける（サーバーの記録と参照元に残さない）。
// 渡す物: app（製品名）・ver（版とビルド番号）・os（OS の種類・版・CPU）・id（端末番号）・crash（クラッシュの記録の要約。ある時だけ）。
// 端末番号はこのボタンのためだけに乱数で作り、「について」の窓にも同じ番号を出す（ライセンスの確認に使う番号は使わず、そこから計算もしない。機械名・ユーザー名も使わない）。
// クラッシュの記録は伏せた要約だけを渡す（時刻・版・どこで受け止めたか・例外の種類・スタックの上の方）。例外の文は渡さない。
// このファイルは Uw シリーズの画面のアプリで同じ物を使う。違うのは先頭の名前空間だけ。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace UwView.Services;

/// <summary>投稿ページに渡すクラッシュの記録（伏せた要約）。</summary>
/// <param name="Summary">ページに渡す要約（長さに収まらなければ URL を作るときにスタックの下を切る）。</param>
/// <param name="Full">「記録をコピー」で写す物（伏せた形・スタックを切らない）。</param>
/// <param name="Mark">渡した印に書く値（要約ごとの乱数）。</param>
internal sealed record FeedbackCrash(string Summary, string Full, string Mark);

/// <summary>作った URL と、実際に URL に入れたクラッシュの要約（入れなかったら null）。</summary>
internal sealed record FeedbackUrl(string Url, string? CrashIncluded);

internal static partial class Feedback
{
    /// <summary>投稿ページ（日本語）。</summary>
    public const string PageJa = "https://tech.y42u.net/feedback/";

    /// <summary>投稿ページ（英語）。</summary>
    public const string PageEn = "https://tech-en.y42u.net/feedback/";

    /// <summary>URL の全体の長さの上限（Windows の既定のブラウザに渡す道で確実に開ける長さ。2,083 字より短く取る）。</summary>
    public const int MaxUrlLength = 2000;

    /// <summary>端末番号を保存するファイルの名前（設定の置き場所の下）。</summary>
    public const string IdFileName = "feedback-id.txt";

    /// <summary>ページに渡したクラッシュの記録の印（crash.log と同じフォルダ）。</summary>
    public const string SentFileName = "crash.sent";

    /// <summary>端末番号の文字（読み違えやすい 0・O・1・I・L を使わない）。</summary>
    public const string IdAlphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";

    /// <summary>投稿ページが受け取る crash の長さの上限（超えるとページが全部捨てる）。</summary>
    public const int MaxCrashLength = 4000;

    /// <summary>要約に入れるスタックの行の上限（URL の長さに収まらなければ、さらに下を切る）。</summary>
    public const int MaxFrames = 20;

    // ── 端末番号 ─────────────────────────────────────────

    /// <summary>新しい端末番号（例: UwView-7K3F-92QD）。乱数だけで作る。</summary>
    public static string NewDeviceNumber(string app)
    {
        Span<char> c = stackalloc char[8];
        for (int i = 0; i < c.Length; i++) c[i] = IdAlphabet[RandomNumberGenerator.GetInt32(IdAlphabet.Length)];
        return $"{app}-{new string(c[..4])}-{new string(c[4..])}";
    }

    /// <summary>端末番号の形か（製品名-4 字-4 字）。</summary>
    public static bool IsDeviceNumber(string app, string? s)
        => s is not null && Regex.IsMatch(s, "^" + Regex.Escape(app) + "-[" + IdAlphabet + "]{4}-[" + IdAlphabet + "]{4}$");

    // この起動の間に返した番号（置き場所と製品名ごと）。保存できない環境でも、「について」に出した番号と「改善提案」で渡す番号を同じにする。
    private static readonly Dictionary<(string Folder, string App), string> Given = [];

    /// <summary>
    /// 保存した端末番号を返す。無い・形が違うときは作って保存する。保存できなくても作った番号を返す（窓も投稿ページも開く）。投げない。
    /// 同じ起動の間は同じ番号を返す（保存できていなければ、呼ばれるたびに同じ番号の保存を試みる）。
    /// 呼ぶのは「について」の窓を開いた時と「改善提案」を押した時だけ（起動だけでは作らない）。
    /// </summary>
    public static string DeviceNumber(string? settingsFolder, string app)
    {
        lock (Given)
        {
            string? path = null, saved = null;
            try
            {
                if (!string.IsNullOrEmpty(settingsFolder))
                {
                    path = Path.Combine(settingsFolder, IdFileName);
                    if (File.Exists(path))
                    {
                        string old = File.ReadAllText(path).Trim();
                        if (IsDeviceNumber(app, old)) saved = old;
                    }
                }
            }
            catch { /* 読めなければ作り直す */ }
            var key = (settingsFolder ?? "", app);
            if (!Given.TryGetValue(key, out string? id)) Given[key] = id = saved ?? NewDeviceNumber(app);
            if (saved is not null) return id;   // 形の合う番号が保存してあれば書き換えない
            try
            {
                if (path is not null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path, id + "\n", new UTF8Encoding(false));
                }
            }
            catch { /* 保存できなくても開く */ }
            return id;
        }
    }

    /// <summary>「について」の窓に出す端末番号の 1 行（見出しは投稿ページの欄と同じ）。</summary>
    public static string DeviceLine(string? settingsFolder, string app, bool ja)
        => (ja ? "端末番号: " : "Device number: ") + DeviceNumber(settingsFolder, app);

    // ── OS・版 ──────────────────────────────────────────

    /// <summary>OS の種類・版・CPU（例: macOS 26.2 Arm64・Windows 10.0.26100 X64・Linux Ubuntu 24.04.1 LTS X64）。ページの決まりの形に整える（CleanOs）。</summary>
    public static string OsText() => CleanOs(RawOsText());

    private static string RawOsText()
    {
        string arch = RuntimeInformation.OSArchitecture.ToString();
        try
        {
            if (OperatingSystem.IsMacOS()) return $"macOS {Environment.OSVersion.Version} {arch}";
            if (OperatingSystem.IsWindows()) return $"Windows {Environment.OSVersion.Version} {arch}";
            if (OperatingSystem.IsLinux())
            {
                string name = "";
                if (File.Exists("/etc/os-release"))
                    foreach (var line in File.ReadLines("/etc/os-release"))
                        if (line.StartsWith("PRETTY_NAME=", StringComparison.Ordinal)) { name = line[12..].Trim('"', ' '); break; }
                name = Regex.Replace(name, @"[^A-Za-z0-9 .()/+_-]", "").Trim();
                return (name.Length is > 0 and <= 60 ? $"Linux {name}" : "Linux") + " " + arch;
            }
        }
        catch { }
        return $"{RuntimeInformation.OSDescription} {arch}";
    }

    /// <summary>版とビルド番号（例: 3.1.2 (build 26.12.26.10)）。ページの決まりの形に整える（CleanVer）。</summary>
    public static string VersionText(string version, string? build)
        => CleanVer(string.IsNullOrEmpty(build) ? version : $"{version} (build {build})");

    /// <summary>ver の決まり: 数字で始まる 40 字まで。英数字・空白・. ( ) + _ - だけ（ほかの字は除く）。数字で始まらなければ 0。</summary>
    public static string CleanVer(string? s)
    {
        string v = Regex.Replace(Regex.Replace(s ?? "", @"[^A-Za-z0-9 .()+_-]", ""), " {2,}", " ").Trim();
        if (v.Length > 40) v = v[..40].TrimEnd();
        return v.Length > 0 && char.IsAsciiDigit(v[0]) ? v : "0";
    }

    /// <summary>os の決まり: 英字で始まる 80 字まで。英数字・空白・. , ; : ( ) / + _ - だけ（日本語などは除く）。英字で始まらなければ頭に OS を付ける。</summary>
    public static string CleanOs(string? s)
    {
        string v = Regex.Replace(Regex.Replace(s ?? "", @"[^A-Za-z0-9 .,;:()/+_-]", ""), " {2,}", " ").Trim();
        if (v.Length == 0 || !char.IsAsciiLetter(v[0])) v = ("OS " + v).Trim();
        if (v.Length > 80) v = v[..80].TrimEnd();
        return v;
    }

    // ── クラッシュの記録の要約 ────────────────────────────────
    // crash.log の文は読まない（例外の文が入っていて、行の形では見分けられないため）。CrashLog が例外を受け止めた時に、
    // 例外の物そのものから要約を作り、crash.log の横の crash-summary.json に新しい 1 件だけを書く（例外の文と ToString は使わない）。
    // 読むときも、型の名前とスタックの行が決まった形に合うかを確かめ、合わない物は捨てる（ファイルが壊れた・書き換えられた場合のため）。

    /// <summary>要約のファイルの名前（crash.log と同じフォルダ）。</summary>
    public const string SummaryFileName = "crash-summary.json";

    /// <summary>要約に残すスタックの行の上限（例外 1 つごと）。</summary>
    public const int MaxStoredFrames = 40;

    /// <summary>要約に残す内側の例外の数の上限。</summary>
    public const int MaxInner = 8;

    internal sealed class SummaryFile
    {
        public int Format { get; set; }
        public string? Time { get; set; }
        public string? App { get; set; }
        public string? Version { get; set; }
        public string? Where { get; set; }
        public string? Type { get; set; }
        public List<string>? Inner { get; set; }
        public List<SummaryBlock>? Stacks { get; set; }
        public string? Mark { get; set; }
    }

    internal sealed class SummaryBlock
    {
        public string? Type { get; set; }
        public List<string>? Frames { get; set; }
    }

    // JSON はソース生成で読み書きする（反射を使わない。Native AOT・反射を止めた製品でも同じ道を通る）
    [System.Text.Json.Serialization.JsonSourceGenerationOptions(WriteIndented = true)]
    [System.Text.Json.Serialization.JsonSerializable(typeof(SummaryFile))]
    internal sealed partial class SummaryJson : System.Text.Json.Serialization.JsonSerializerContext { }

    /// <summary>
    /// 要約を作る場所か（本当に落ちるときだけ: このあと落ちる AppDomain の例外・終了の処理に入っていない画面のスレッド・
    /// 投げ直す画面の起動と実行中）。落ちない記録（終了の処理の中・タスクの見落とし・ライセンスの確かめ直しなど、
    /// 記録して先へ進む物）は crash.log にだけ書き、要約には触らない。
    /// </summary>
    public static bool IsCrashWhere(string rawWhere) => WhereName(rawWhere) is "AppDomain-fatal" or "UIThread" or "Run";

    /// <summary>落ちる記録を書く前に呼ぶ: 古い要約を消す（消せなくても投げない）。</summary>
    public static void ForgetSummary(string crashLogPath)
    {
        try { File.Delete(Path.Combine(Path.GetDirectoryName(crashLogPath)!, SummaryFileName)); } catch { }
    }

    /// <summary>
    /// CrashLog が落ちる記録を 1 件 crash.log に書いた直後に呼ぶ。落ちない場所なら何もしない。
    /// 一時ファイルに書いてから置き換える。書けなければ古い要約を消す。投げない。
    /// 要約はこのファイルだけで完結する（読むときに crash.log は見ない。後で crash.log が伸びても・回っても・消えても渡せる）。
    /// </summary>
    public static void SaveSummary(string crashLogPath, string app, string version, string where, Exception? ex)
    {
        if (!IsCrashWhere(where)) return;
        string folder = Path.GetDirectoryName(crashLogPath)!;
        string path = Path.Combine(folder, SummaryFileName);
        try
        {
            var f = Build(app, version, where, ex);
            string tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(f, SummaryJson.Default.SummaryFile), new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(path); } catch { }
            try { foreach (var t in Directory.GetFiles(folder, SummaryFileName + ".*.tmp")) File.Delete(t); } catch { }
        }
    }

    private static SummaryFile Build(string app, string version, string where, Exception? ex)
    {
        var f = new SummaryFile
        {
            Format = 2,
            Time = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", System.Globalization.CultureInfo.InvariantCulture),
            App = app,
            Version = version,
            Where = WhereName(where),
            Type = ex is null ? "None" : TypeText(ex.GetType()),
            Inner = [],
            Stacks = [],
            Mark = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant(),
        };
        if (ex is null) return f;
        f.Stacks.Add(new SummaryBlock { Type = f.Type, Frames = FramesOf(ex) });
        // 内側の例外: 型の名前とスタックだけ（文は使わない）。AggregateException は InnerExceptions も
        var queue = new Queue<Exception>();
        void Push(Exception e)
        {
            if (e is AggregateException ag) foreach (var i in ag.InnerExceptions) queue.Enqueue(i);
            else if (e.InnerException is { } inner) queue.Enqueue(inner);
        }
        Push(ex);
        while (queue.Count > 0 && f.Inner.Count < MaxInner)
        {
            var e = queue.Dequeue();
            string t = TypeText(e.GetType());
            f.Inner.Add(t);
            f.Stacks.Add(new SummaryBlock { Type = t, Frames = FramesOf(e) });
            Push(e);
        }
        return f;
    }

    /// <summary>
    /// 例外のスタックの行。例外の物から StackTrace を作り直してその文を使う（例外の文・ToString・書き換えられた StackTrace の値は使わない）。
    /// 1 行ずつ決まった形に合うかを確かめ（CleanFrame）、合わない行は捨てる。Native AOT の「+ 0x…」は落とす。
    /// </summary>
    private static List<string> FramesOf(Exception e)
    {
        var list = new List<string>();
        try
        {
            string text = new System.Diagnostics.StackTrace(e, fNeedFileInfo: true).ToString();
            foreach (var raw in text.Split('\n'))
            {
                if (list.Count >= MaxStoredFrames) break;
                string l = Regex.Replace(raw.Trim(), @" \+ 0x[0-9A-Fa-f]+$", "", RegexOptions.CultureInvariant);
                if (CleanFrame(l) is { } ok) list.Add(ok);
            }
        }
        catch { }
        return list;
    }

    /// <summary>型の名前（型引数の中身は付けない。List`1 のまま）。</summary>
    private static string TypeText(Type? t)
    {
        if (t is null) return "";
        string n = t.FullName ?? t.Name;
        int i = n.IndexOf('[');
        return i > 0 ? n[..i] : n;
    }

    private static readonly Regex TypeRx = new(@"^[A-Za-z_][A-Za-z0-9_.`+]*(?:\[[A-Za-z0-9_.,`+\[\] ]*\])?$", RegexOptions.CultureInvariant);
    private static readonly Regex FileRx = new(@"^[A-Za-z0-9_.+-]{1,80}\.(?:cs|fs|vb|axaml|xaml)$", RegexOptions.CultureInvariant);
    private static readonly Regex FrameRx = new(
        @"^at [A-Za-z0-9_.<>`$|+\[\],~-]+\([A-Za-z0-9_.<>`$\[\],&* ]*\)(?: in [A-Za-z0-9_.+-]+\.(?:cs|fs|vb|axaml|xaml):line \d{1,7})?$",
        RegexOptions.CultureInvariant);

    /// <summary>型の名前が決まった形か（英数字と _ . ` + と型引数の [ ]。200 字まで）。</summary>
    public static bool IsTypeName(string? s) => s is { Length: > 0 and <= 200 } && TypeRx.IsMatch(s);

    /// <summary>
    /// スタックの 1 行を決まった形に整える。ソースのファイルはファイル名だけにし、.NET のスタックの形
    /// （at 名前(引数の型) [in ファイル名:line 行]）に合わなければ null（捨てる）。最後に Mask を通す。試験用に公開。
    /// </summary>
    public static string? CleanFrame(string? line)
    {
        if (string.IsNullOrWhiteSpace(line) || line.Length > 400) return null;
        string t = line.Trim();
        var fm = Regex.Match(t, @" in (.+):line (\d+)$", RegexOptions.CultureInvariant);
        if (fm.Success)
        {
            string file = fm.Groups[1].Value.Replace('\\', '/');
            file = file[(file.LastIndexOf('/') + 1)..];
            t = FileRx.IsMatch(file) ? t[..fm.Index] + " in " + file + ":line " + fm.Groups[2].Value : t[..fm.Index];   // 決まりに合わないファイル名は付けない
        }
        if (!FrameRx.IsMatch(t)) return null;
        string masked = Mask(t);
        return FrameRx.IsMatch(masked) ? masked : null;
    }

    /// <summary>
    /// まだページに渡していない要約があれば返す。無い・読めない・形が違う・渡した印と同じとき、crash.log も crash.log.1 も無い
    /// （利用者が記録を消した＝送るつもりが無い）ときは null（窓を出さずにページを開く）。crash.log は有無だけを見て、中身は読まない。投げない。
    /// </summary>
    public static FeedbackCrash? PendingCrash(string? crashLogPath)
    {
        try
        {
            if (string.IsNullOrEmpty(crashLogPath)) return null;
            string folder = Path.GetDirectoryName(crashLogPath)!;
            string path = Path.Combine(folder, SummaryFileName);
            if (!File.Exists(path) || new FileInfo(path).Length > 256 * 1024) return null;
            var f = System.Text.Json.JsonSerializer.Deserialize(File.ReadAllText(path), SummaryJson.Default.SummaryFile);
            if (f is null || f.Format != 2) return null;
            if (!File.Exists(crashLogPath) && !File.Exists(crashLogPath + ".1")) return null;
            var crash = FromFile(f);
            if (crash is null) return null;
            string sent = Path.Combine(folder, SentFileName);
            if (File.Exists(sent) && File.ReadAllText(sent).Trim() == crash.Mark) return null;
            return crash;
        }
        catch { return null; }
    }

    private static readonly Regex TimeRx = new(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} [+-]\d{2}:\d{2}$", RegexOptions.CultureInvariant);
    private static readonly Regex AppRx = new(@"^[A-Za-z][A-Za-z0-9]{0,19}$", RegexOptions.CultureInvariant);
    private static readonly Regex MarkRx = new(@"^[0-9a-f]{16}$", RegexOptions.CultureInvariant);
    private static readonly Regex WhereRx = new(@"^[A-Za-z0-9._-]{1,40}$", RegexOptions.CultureInvariant);

    /// <summary>要約のファイルから、窓で見せる文（＝渡す文）と、コピーする文を作る。合わない値は捨てる。</summary>
    private static FeedbackCrash? FromFile(SummaryFile f)
    {
        if (f.Time is null || !TimeRx.IsMatch(f.Time)) return null;
        if (f.App is null || !AppRx.IsMatch(f.App)) return null;
        if (f.Mark is null || !MarkRx.IsMatch(f.Mark)) return null;
        if (!IsTypeName(f.Type)) return null;
        string where = f.Where is not null && WhereRx.IsMatch(f.Where) ? f.Where : "Other";
        var head = new StringBuilder();
        head.Append("time: ").Append(f.Time).Append('\n');
        head.Append("version: ").Append(f.App).Append(' ').Append(CleanVer(f.Version)).Append('\n');
        head.Append("where: ").Append(where).Append('\n');
        head.Append("type: ").Append(f.Type).Append('\n');
        foreach (var i in (f.Inner ?? []).Take(MaxInner))
            if (IsTypeName(i)) head.Append("inner: ").Append(i).Append('\n');

        // スタック: 外側の例外の行、続けて内側の例外ごとに「--- 型」と行
        var all = new List<string>();
        bool first = true;
        foreach (var b in (f.Stacks ?? []).Take(MaxInner + 1))
        {
            if (!first)
            {
                if (!IsTypeName(b.Type)) break;
                all.Add("--- " + b.Type);
            }
            first = false;
            foreach (var fr in (b.Frames ?? []).Take(MaxStoredFrames))
                if (CleanFrame(fr) is { } ok) all.Add(ok);
        }
        var top = new List<string>();
        int n = 0;
        foreach (var l in all)
        {
            if (l.StartsWith("at ", StringComparison.Ordinal) && ++n > MaxFrames) break;
            top.Add(l);
        }
        string h = head.ToString();
        return new FeedbackCrash((h + string.Join("\n", top)).TrimEnd('\n'), (h + string.Join("\n", all)).TrimEnd('\n'), f.Mark);
    }

    /// <summary>ページに渡した印を書く（次からは自動で出さない）。書けなくても投げない。</summary>
    public static void MarkPassed(string? crashLogPath, FeedbackCrash crash)
    {
        try
        {
            if (string.IsNullOrEmpty(crashLogPath)) return;
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(crashLogPath)!, SentFileName), crash.Mark + "\n", new UTF8Encoding(false));
        }
        catch { }
    }

    /// <summary>
    /// 受け止めた場所を英数字の短い名前にする（ページの決まり）。CrashLog が書く日本語の場所の名前を決まった名前に替え、
    /// それ以外は英数字と . _ - だけを残す（40 字まで）。何も残らなければ Other。
    /// </summary>
    public static string WhereName(string raw)
    {
        string r = raw.Trim();
        if (r.StartsWith("AppDomain.UnhandledException", StringComparison.Ordinal))
            return r.Contains("このあと落ちる", StringComparison.Ordinal) ? "AppDomain-fatal" : "AppDomain";
        if (r.StartsWith("TaskScheduler.UnobservedTaskException", StringComparison.Ordinal)) return "UnobservedTask";
        if (r == "画面のスレッド（終了の処理）") return "UIThread-exit";
        if (r == "画面のスレッド") return "UIThread";
        if (r == "画面の起動・実行中") return "Run";
        if (r == "終了の処理") return "Exit";
        if (r.StartsWith("終了の処理", StringComparison.Ordinal)) return "ExitTask";
        if (r == "起動時のライセンスの確かめ直し") return "LicenseRecheck";
        string a = Regex.Replace(r, @"[^A-Za-z0-9._-]", "");
        if (a.Length > 40) a = a[..40];
        return a.Length > 0 ? a : "Other";
    }

    // ── 伏せる ──────────────────────────────────────────

    private static readonly Regex PathRx = new(
        @"(?:[A-Za-z]:[\\/]|\\\\[^\\\s]+\\|~/|/(?:Users|home|Volumes|private|var|tmp|mnt|media|root|opt|Applications|Library|run|srv|data)/)[^\r\n:*?""<>|]*",
        RegexOptions.CultureInvariant);
    private static readonly Regex MailRx = new(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+", RegexOptions.CultureInvariant);
    private static readonly Regex KeyGroupsRx = new(@"\b[A-Za-z0-9]{4,}(?:-[A-Za-z0-9]{4,}){2,}\b", RegexOptions.CultureInvariant);
    private static readonly Regex LongTokenRx = new(@"[A-Za-z0-9+/=_-]{20,}", RegexOptions.CultureInvariant);

    /// <summary>
    /// パス・ユーザー名・メール・キーの形の文字を伏せる（試験用に公開）。
    /// パスは &lt;path&gt;、ユーザー名は &lt;user&gt;、メールは &lt;mail&gt;、キーの形は &lt;key&gt; に替える。
    /// </summary>
    public static string Mask(string s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        s = PathRx.Replace(s, "<path>");
        s = MailRx.Replace(s, "<mail>");
        s = KeyGroupsRx.Replace(s, "<key>");
        s = LongTokenRx.Replace(s, t => t.Value.Count(char.IsDigit) >= 4 && t.Value.Count(char.IsLetter) >= 4 ? "<key>" : t.Value);
        string user = "";
        try { user = Environment.UserName; } catch { }
        if (user.Length >= 2)
            s = Regex.Replace(s, @"(?<![\p{L}\p{N}])" + Regex.Escape(user) + @"(?![\p{L}\p{N}])", "<user>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return s;
    }

    // ── URL ─────────────────────────────────────────────

    /// <summary>
    /// 投稿ページの URL を作る。値は # の後ろに付ける。crash が長くて全体が上限を超えるときはスタックの下の行から切り、
    /// 見出しだけでも収まらなければ crash を付けない。
    /// </summary>
    public static FeedbackUrl BuildUrl(string page, string app, string ver, string os, string id, string? crash, int maxLength = MaxUrlLength)
    {
        string baseUrl = page + "#app=" + Enc(app) + "&ver=" + Enc(ver) + "&os=" + Enc(os) + "&id=" + Enc(id);
        if (string.IsNullOrEmpty(crash)) return new FeedbackUrl(baseUrl, null);
        var lines = crash.Split('\n').ToList();
        while (lines.Count > 4 && string.Join("\n", lines).Length > MaxCrashLength) lines.RemoveAt(lines.Count - 1);   // ページの上限
        int headCount = Math.Min(4, lines.Count);   // time・version・where・type は切らない
        while (true)
        {
            string text = string.Join("\n", lines);
            string url = baseUrl + "&crash=" + Enc(text);
            if (url.Length <= maxLength && text.Length <= MaxCrashLength) return new FeedbackUrl(url, text);
            if (lines.Count <= headCount) return new FeedbackUrl(baseUrl, null);
            lines.RemoveAt(lines.Count - 1);
        }
    }

    private static string Enc(string s) => Uri.EscapeDataString(s);
}
