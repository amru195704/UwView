using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using UwView.Core.Cli;
using UwView.Localization;
using UwView.Services;

namespace UwView.ViewModels;

/// <summary>
/// 「コマンドライン」ダイアログ（v1.8.0 Finder Scope）の中身。画面を出さずに確かめられるよう、
/// 分ける・解釈・展開・実行・出力はすべてここに置く（§8）。コマンドごとの違いは <see cref="ICommandLineBackend"/>。
///
/// ［検索実行］は「基準フォルダーに <c>cd</c> して、コマンドの行を打った」のと同じ（§7.1）。
/// </summary>
public sealed partial class CommandLineViewModel : ObservableObject
{
    /// <summary>出力欄に見せる行の上限（全部は［保存…］で。§3.4）。</summary>
    public const int MaxOutputLines = 1_000_000;

    /// <summary>これを超える本数は警告する（止めない。§3.3）。</summary>
    public const int ManyFiles = 1000;

    private readonly ICommandLineBackend _backend;
    private CancellationTokenSource? _running;
    private string? _outputFile;
    private bool _indexShown;

    /// <param name="baseFolder">
    /// 今のタブのファイルのフォルダー。基準フォルダーの既定は（オーナー指示 2026-10-06）：
    /// ① ターミナルの -open で起動したなら打ったフォルダー（この起動で最初の 1 回だけ。あとで変えたものを上書きしない）
    /// ② 終了時の基準フォルダー（<see cref="AppSettings.CommandBaseFolder"/>。使っている間に変えればその値）
    /// ③ これ（今のタブのファイルのフォルダー） ④ 前回の履歴 ⑤ ホーム。
    /// </param>
    /// <param name="settings">履歴の置き場所（無ければ残さない）。開いたときの 2 つの欄と除外のチェックは前回値。</param>
    public CommandLineViewModel(ICommandLineBackend backend, string? baseFolder = null, AppSettings? settings = null)
    {
        _backend = backend;
        _settings = settings;
        var last = settings?.CommandHistory.FirstOrDefault();
        if (last is not null)
        {
            _filePattern = last.FilePattern;
            _searchPattern = last.SearchPattern;
            _followIgnore = last.FollowIgnore;
        }
        string? launched = s_launchFolderUsed ? null : UwView.Core.Cli.LaunchFolder.FromCli;
        s_launchFolderUsed = true;
        _baseFolder = launched
            ?? (settings?.CommandBaseFolder is { Length: > 0 } atExit && Directory.Exists(atExit) ? atExit
            : baseFolder is { Length: > 0 } && Directory.Exists(baseFolder) ? baseFolder
            : last?.BaseFolder is { Length: > 0 } before && Directory.Exists(before) ? before
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        RememberBaseFolder(_baseFolder);
        Refresh();
    }

    /// <summary>ターミナルのフォルダーは、この起動で最初に開いたときだけ使う。</summary>
    private static bool s_launchFolderUsed;

    /// <summary>いまの基準フォルダーを、終了時の値として覚える（保存は終了時にまとめて）。</summary>
    private void RememberBaseFolder(string folder)
    {
        if (_settings is not null && folder.Length > 0 && Directory.Exists(folder)) _settings.CommandBaseFolder = folder;
    }

    private readonly AppSettings? _settings;

    /// <summary>履歴（新しい順）。</summary>
    public IReadOnlyList<CommandHistoryEntry> History => _settings?.CommandHistory ?? [];

    /// <summary>履歴の 1 組を戻す（基準フォルダー・2 つの欄・除外のチェック）。</summary>
    public void Recall(CommandHistoryEntry entry)
    {
        if (Directory.Exists(entry.BaseFolder)) BaseFolder = entry.BaseFolder;
        FilePattern = entry.FilePattern;
        SearchPattern = entry.SearchPattern;
        FollowIgnore = entry.FollowIgnore;
    }

    private static Localizer L => Localizer.Instance;

    /// <summary>
    /// 状態の行の区切り。日本語は「・」、英語は半角の「·」（全角の記号は英語の字体に無く、Linux では別の記号に化ける。
    /// 指示-20261207-03）。
    /// </summary>
    private static string Dot => L.Culture.TwoLetterISOLanguageName == "ja" ? " ・ " : " · ";
    private static bool Japanese => L.Culture.TwoLetterISOLanguageName == "ja";

    public string Tool => _backend.Tool;

    /// <summary>
    /// 入力欄の分け方。その OS のターミナルと同じ（Windows は PowerShell：<c>\\</c> は文字のまま、逃がしは <c>`</c>。ほかは bash・zsh と同じ）。
    /// 下に出す「コマンドの行」は今までどおり POSIX の形（Windows は［コピー（PowerShell）］も出す）。
    /// </summary>
    public CommandLineSplitter.ShellStyle InputStyle
    {
        get => _inputStyle;
        set { _inputStyle = value; Refresh(); }
    }

    private CommandLineSplitter.ShellStyle _inputStyle = CommandLineSplitter.Native;

    [ObservableProperty] private string _baseFolder;
    [ObservableProperty] private string _filePattern = "";
    [ObservableProperty] private string _searchPattern = "";
    [ObservableProperty] private bool _followIgnore = true;

    /// <summary>2 つの欄から作った、コマンドとそっくり同じ 1 行（§3.2）。</summary>
    [ObservableProperty] private string _commandText = "";

    /// <summary>同じ 1 行の PowerShell 向け（Windows の［コピー（PowerShell）］。要裁定 §11-3）。</summary>
    [ObservableProperty] private string _commandTextPowerShell = "";

    /// <summary>書き方の誤り（コマンドと同じ言葉）。無ければ空。</summary>
    [ObservableProperty] private string _errorText = "";

    [ObservableProperty] private IReadOnlyList<CommandFileRow> _files = [];
    [ObservableProperty] private string _filesSummary = "";

    /// <summary>［作り直す…］を出すか（バックエンドが決める。§3.3）。</summary>
    [ObservableProperty] private bool _offersRebuild;

    /// <summary>出力欄の行（先頭 <see cref="MaxOutputLines"/> 行まで）。</summary>
    [ObservableProperty] private IReadOnlyList<string> _outputLines = [];

    /// <summary>コマンドが標準エラーに出した知らせ（色を変えて出す）。</summary>
    [ObservableProperty] private string _notice = "";

    /// <summary>0＝ファイル、1＝出力。</summary>
    [ObservableProperty] private int _selectedTab;

    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _status = "";

    /// <summary>出力が上限を超えて、先頭だけを見せているか。</summary>
    [ObservableProperty] private bool _outputTruncated;

    /// <summary>［検索実行］を押せるか（誤りが無く、走っていない）。</summary>
    public bool CanRun => ErrorText.Length == 0 && !IsRunning;

    partial void OnBaseFolderChanged(string value)
    {
        RememberBaseFolder(value);
        Refresh();
    }
    partial void OnFilePatternChanged(string value) => Refresh();
    partial void OnSearchPatternChanged(string value) => Refresh();
    partial void OnFollowIgnoreChanged(bool value) => Refresh();
    partial void OnErrorTextChanged(string value) => OnPropertyChanged(nameof(CanRun));
    partial void OnIsRunningChanged(bool value) => OnPropertyChanged(nameof(CanRun));

    /// <summary>
    /// ファイル指定パターンを 1 つの引数にする。引用符は要らない（付けても外して読む）。
    /// 空白を含む指定（<c>a.log b.log</c>）もコマンドの第 1 引数と同じく 1 つのまま渡す。
    /// </summary>
    private string? FileArgument()
    {
        string text = FilePattern.Trim();
        if (text.Length == 0) return null;
        if (text[0] is '\'' or '"' && CommandLineSplitter.Split(text, InputStyle) is { Error: null, Args: [string one] }) return one;
        return text;
    }

    /// <summary>2 つの欄から、コマンドの引数の列（argv）を作る（§7.2）。誤りがあれば null と言葉を返す。</summary>
    public (IReadOnlyList<string>? Argv, (string Ja, string En)? Error) BuildArgv()
    {
        var split = CommandLineSplitter.Split(SearchPattern, InputStyle);
        if (split.Error is { } bad) return (null, bad);
        var argv = new List<string>();
        // -open は画面の中では要らない（書いても外す。§5.1）。コマンドの行も外した形で出す
        var rest = split.Args.Contains("-open") ? [.. split.Args.Where(a => a != "-open")] : split.Args;
        // サブコマンド：コマンドではファイルより前に書く語
        if (rest.Count > 0 && _backend.IsSubcommand(rest[0])) { argv.Add(rest[0]); rest = [.. rest.Skip(1)]; }
        if (!_backend.TakesNoFile(rest))
        {
            if (FileArgument() is not { } file) return (null, ("ファイルを指定してください", "Specify the files"));
            // 検索語も段も無い（除外の指定・--rebuild だけ）なら、バックエンドが決めた引数で走らせる（§4）
            if (argv.Count == 0 && IgnoreOptions.Take(rest).Item2.All(a => a == "--rebuild"))
                argv.AddRange(_backend.WithoutSearch(file));
            else argv.Add(file);
        }
        argv.AddRange(rest);
        // ☑ を外したら --no-ignore と同じ（検索パターンにも書けば、両方ともオフ）
        if (!FollowIgnore && !argv.Contains("--no-ignore") && !_backend.TakesNoFile(rest)) argv.Add("--no-ignore");
        return (argv, null);
    }

    /// <summary>検索パターンに <c>-open</c> を書いたか（外して走らせ、その旨を出す）。</summary>
    private bool OpenTyped => CommandLineSplitter.Split(SearchPattern, InputStyle).Args.Contains("-open");

    private void Refresh()
    {
        var (argv, error) = BuildArgv();
        CommandText = argv is null ? Tool : Tool + " " + CommandLineSplitter.Join(argv);
        CommandTextPowerShell = argv is null ? Tool : Tool + " " + CommandLineSplitter.JoinPowerShell(argv);
        error ??= argv is null ? null : _backend.Check(argv);
        ErrorText = error is { } e ? (Japanese ? e.Ja : e.En) : "";
    }

    /// <summary>除外の設定（☑ と検索パターンの <c>--no-ignore</c>・<c>--ignore-file</c>）。</summary>
    private IgnoreOptions IgnoreFor(IReadOnlyList<string> argv)
    {
        var (ignore, _, _, _) = IgnoreOptions.Take(argv);
        ignore ??= IgnoreOptions.Default;
        return FollowIgnore ? ignore : ignore with { Enabled = false };
    }

    /// <summary>［ファイル展開］：ファイル指定パターンを広げて一覧にする（<c>--files</c> と同じ。§3.3）。</summary>
    /// <param name="report">所要時間を下の行に出すか（［ファイル展開］を押したとき。実行のあとの出し直しでは出さない）。</param>
    public async Task ExpandAsync(bool report = true)
    {
        var (argv, _) = BuildArgv();
        if (FileArgument() is not { } spec) { Files = []; FilesSummary = L["CmdNoFiles"]; return; }
        var ignore = IgnoreFor(argv ?? []);
        var watch = Stopwatch.StartNew();
        CommandFileList list;
        try { list = await WorkingFolder.Run(BaseFolder, () => _backend.Expand(spec, ignore, Japanese)); }
        catch (BraceLimitException e)
        {
            Files = [];
            FilesSummary = e.MessageFor(Japanese);   // 波かっこの組み合わせが多すぎる
            return;
        }
        watch.Stop();
        ShowFiles(list);
        // コマンド（uvf --files）と比べられるよう、所要時間を出す
        if (report) Status = L.Format("CmdExpandedIn", Seconds(watch.Elapsed));
    }

    /// <summary>所要時間の秒（コマンドの「0.00 秒」と同じ書き方）。</summary>
    internal static string Seconds(TimeSpan t) => t.TotalSeconds.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>直前の実行の所要時間（コマンドを走らせていた時間。窓に出す時間は入らない）。</summary>
    public TimeSpan LastElapsed { get; private set; }

    /// <summary>結果を窓に出し終えた（画面が呼ぶ）。窓に出すまでの時間を下の行に足す。</summary>
    public void NoteShown(TimeSpan elapsed)
    {
        if (!_lastCanceled) Status += Dot + L.Format("CmdShownIn", Seconds(elapsed));
    }

    private void ShowFiles(CommandFileList list)
    {
        Files = list.Rows;
        long total = list.Rows.Sum(r => r.Size ?? 0);
        var parts = new List<string> { L.Format("CmdFilesCount", list.Rows.Count.ToString("N0", L.Culture), FormatSize(total)) };
        if (list.Ignored > 0) parts.Add(L.Format("CmdFilesIgnored", list.Ignored.ToString("N0", L.Culture)));
        if (list.Rows.Count > ManyFiles) parts.Add(L.Format("CmdFilesMany", ManyFiles.ToString("N0", L.Culture)));
        if (list.Rows.Count == 0) parts.Add(L["CmdNoFiles"]);
        parts.AddRange(list.Notices);
        if (list.Index is { } index) parts.Add(index);
        FilesSummary = string.Join(Dot, parts);
        OffersRebuild = list.OffersRebuild;
        _indexShown = list.Index is not null;
        SelectedTab = 0;
    }

    /// <summary>
    /// ［検索実行］：基準フォルダーを作業フォルダーにして、コマンドを同じプロセスの中で走らせる。
    /// 文字の出力は出力欄、窓に出すものは呼び手（画面）が <see cref="CommandRunResult.ShowInGui"/> で出す。
    /// </summary>
    public async Task<CommandRunResult?> RunAsync()
    {
        var (built, _) = BuildArgv();
        if (built is null || !CanRun) return null;
        bool openIgnored = OpenTyped;
        if (await _backend.PrepareAsync(built, BaseFolder, Japanese) is not { } argv)
        {
            Status = L["CmdCanceled"];
            return null;
        }
        if (_settings is not null)
        {
            _settings.PushCommandHistory(new CommandHistoryEntry
            {
                BaseFolder = BaseFolder, FilePattern = FilePattern, SearchPattern = SearchPattern, FollowIgnore = FollowIgnore,
            });
            _settings.Save();
        }
        WrittenFile = null;
        _lastArgv = argv;
        string outFile = Path.Combine(Path.GetTempPath(), $"uv-cmd-{Guid.NewGuid():N}.out");
        CommandRunResult? result;
        string stderr;
        await using (var stdout = new FileStream(outFile, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16))
            (result, stderr) = await RunCoreAsync(argv, stdout, toWindow: true);
        if (result is not null && !_lastCanceled)
            Status = L.Format("CmdExit", result.ExitCode) + Dot + L.Format("CmdRanIn", Seconds(LastElapsed))
                     + (result.ShowInGui is null ? "" : Dot + L["CmdShownInWindow"]);
        Notice = (openIgnored ? L["CmdOpenIgnored"] + "\n" : "") + stderr;
        ShowOutput(outFile);
        if (result?.Written is { } written && File.Exists(written)) WrittenFile = written;
        // --tune --apply はコマンドが設定ファイルに書く。画面が持っている設定にも入れておく（後で古い値で上書きしない）
        if (_settings is not null && argv.Contains("--tune") && argv.Contains("--apply"))
            _settings.MaxThreads = CliSettings.ReadInt(AppSettings.AppDataFolder, UwView.Core.ThreadBudget.SettingsKey, _settings.MaxThreads);
        // --files は［ファイル展開］と同じく一覧にも出す（§5.1）。走らせたあとは予告も新しくする
        if (result is not null && (argv.Contains("--files") || _indexShown)) await ExpandAsync(report: false);
        if (argv.Contains("--files")) SelectedTab = 0;
        return result;
    }

    private IReadOnlyList<string>? _lastArgv;
    private bool _lastCanceled;

    /// <summary>書いたファイル（<c>-out</c>・<c>convert</c>）。「書きました」＋［開く］［フォルダーを表示］を出す。</summary>
    [ObservableProperty] private string? _writtenFile;

    /// <summary>基準フォルダーでコマンドを走らせる（進み具合・中止つき）。標準エラーの文字を一緒に返す。</summary>
    private async Task<(CommandRunResult? Result, string StdErr)> RunCoreAsync(IReadOnlyList<string> argv, Stream stdout, bool toWindow)
    {
        using var cts = new CancellationTokenSource();
        _running = cts;
        _lastCanceled = false;
        IsRunning = true;
        Status = L["CmdRunning"];
        var progress = new CommandProgress();
        using var ticking = new CancellationTokenSource();
        _ = TickAsync(progress, ticking.Token);
        var stderr = new StringWriter { NewLine = "\n" };
        CommandRunResult? result = null;
        try
        {
            var output = new CommandOutput { StdOut = stdout, StdErr = stderr };
            var watch = Stopwatch.StartNew();
            try
            {
                result = await WorkingFolder.RunAsync(BaseFolder, () => Task.Run(() =>
                {
                    CommandProgress.Current = progress;
                    return _backend.RunAsync(argv, output, Japanese, cts.Token, toWindow);
                }), cts.Token);
            }
            finally { LastElapsed = watch.Elapsed; }
        }
        catch (OperationCanceledException) { }
        finally
        {
            ticking.Cancel();
            IsRunning = false;
            _running = null;
        }
        // コマンドは中止を「中止しました」＋終了コード 2 で返す（例外にはしない）
        if (cts.IsCancellationRequested)
        {
            _lastCanceled = true;
            Status = L["CmdCanceled"];
        }
        return (result, stderr.ToString().TrimEnd('\n'));
    }

    /// <summary>走っている間、進み具合を 0.5 秒ごとに出す（何本目／全体・読んだ量・残りの目安・経過。§3.5）。</summary>
    private async Task TickAsync(CommandProgress progress, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await Task.Delay(500, ct);
                Status = Describe(progress.Read());
            }
        }
        catch (OperationCanceledException) { }
    }

    internal static string Describe(CommandProgress.Snapshot p)
    {
        var parts = new List<string> { L["CmdRunning"] };
        if (p.FilesTotal > 1)
            parts.Add(L.Format("CmdProgressFiles", p.FilesDone.ToString("N0", L.Culture), p.FilesTotal.ToString("N0", L.Culture)));
        if (p.BytesTotal > 0)
            parts.Add(p.FilesTotal > 1 ? L.Format("CmdProgressBytes", FormatSize(p.BytesDone), FormatSize(p.BytesTotal)) : FormatSize(p.BytesTotal));
        if (p.Remaining is { } left) parts.Add(L.Format("CmdProgressRemaining", FormatTime(left)));
        parts.Add(L.Format("CmdProgressElapsed", FormatTime(p.Elapsed)));
        return string.Join(Dot, parts);
    }

    private static string FormatTime(TimeSpan t) => t.TotalSeconds < 60
        ? (Japanese ? $"{t.TotalSeconds:F0} 秒" : $"{t.TotalSeconds:F0} s")
        : (Japanese ? $"{(int)t.TotalMinutes} 分 {t.Seconds} 秒" : $"{(int)t.TotalMinutes} min {t.Seconds} s");

    /// <summary>［作り直す…］：検索パターンに <c>--rebuild</c> を足す（コマンドの行にも出る。確認は画面がする）。</summary>
    public void AddRebuild()
    {
        if (!CommandLineSplitter.Split(SearchPattern, InputStyle).Args.Contains("--rebuild"))
            SearchPattern = (SearchPattern.TrimEnd() + " --rebuild").TrimStart();
    }

    /// <summary>［中止］。</summary>
    public void Cancel() => _running?.Cancel();

    private void ShowOutput(string file)
    {
        if (_outputFile is { } old && old != file) TryDelete(old);
        _outputFile = file;
        var lines = new List<string>();
        bool truncated = false;
        using (var reader = new StreamReader(file, Encoding.UTF8))
        {
            while (reader.ReadLine() is { } line)
            {
                if (lines.Count >= MaxOutputLines) { truncated = true; break; }
                lines.Add(line);
            }
        }
        OutputLines = lines;
        OutputTruncated = truncated;
        if (lines.Count > 0 || Notice.Length > 0) SelectedTab = 1;
    }

    /// <summary>出力の全部（［保存…］用。出力欄に見せた先頭だけでなく）。</summary>
    public string? OutputFile => _outputFile;

    /// <summary>
    /// ［保存…］：結果の全部を書く（§7.3）。コマンドの <c>-out</c> と同じ書き方で（形式は拡張子で決まる）、
    /// 窓に出した検索も文字で書く。走らせ方が無いもの（--help など）は出力欄をそのまま写す。
    /// </summary>
    public async Task SaveOutputAsync(string path)
    {
        if (_lastArgv is { } argv && _backend.SavePlan(argv, Path.GetFullPath(path)) is { } plan)
        {
            string full = Path.GetFullPath(path);
            string stderr;
            if (plan.WritesItself) (_, stderr) = await RunCoreAsync(plan.Argv, Stream.Null, toWindow: false);
            else
            {
                await using var target = new FileStream(full, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16);
                (_, stderr) = await RunCoreAsync(plan.Argv, target, toWindow: false);
            }
            if (stderr.Length > 0) Notice = stderr;
            if (!_lastCanceled)
            {
                Status = L.Format("CmdSaved", full) + Dot + L.Format("CmdRanIn", Seconds(LastElapsed));
                WrittenFile = File.Exists(full) ? full : null;
            }
            return;
        }
        if (_outputFile is { } file) File.Copy(file, path, overwrite: true);
    }

    /// <summary>ダイアログを閉じたとき（一時ファイルを消す）。</summary>
    public void Dispose()
    {
        Cancel();
        if (_outputFile is { } file) TryDelete(file);
        _outputFile = null;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):F2} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):F1} MB",
        >= 1L << 10 => $"{bytes / 1024.0:F0} KB",
        _ => $"{bytes} B",
    };
}
