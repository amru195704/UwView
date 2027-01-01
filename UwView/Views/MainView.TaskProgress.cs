using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using UwView.Core;
using UwView.Services;

namespace UwView.Views;

/// <summary>
/// 時間のかかる処理（検索・圧縮の展開・文字の取り出し）の進捗ダイアログと、その終わらせ方。
///
/// 検索が終わったことと所要時間は、これまでステータスバーにしか出ていなかった。
/// 終わると同時に結果一覧が前に出るので、その表示は読む前に隠れてしまう。
/// 件数と所要時間を出したダイアログを残し、閉じてから結果一覧を出す（読んでから次へ進む）。
///
/// ダイアログは親を持たず（macOS で画面に出なくなるため）、タスクバーにも出ない。1 つでも残ると
/// 「最後の窓が閉じたら終わる」に届かず、本体を閉じてもプログラムが残るので、次の 3 つを守る。
/// ・結果を出して待っているダイアログは、本体の窓と一緒に閉じる。
/// ・まだ動いている展開・取り出しは、本体の窓を閉じただけなら最後まで書き、終わったところでダイアログを閉じる。
///   検索は、結果を見せる先がもう無いので止める。
/// ・終わりの知らせが来ない終わり方（タブを替えた・閉じた・検索を消した・失敗した）でも、必ず終わらせる
///   （実行中のダイアログは閉じるのを断るので、終わらせ忘れると、何度終了しても終われない）。
/// </summary>
public partial class MainView
{
    private EditProgressWindow? _taskWindow;      // デスクトップ
    private TaskProgressView? _taskView;          // ブラウザ（WASM）: ウィンドウが作れない
    private Action? _taskOverlayRemove;
    private DispatcherTimer? _taskTicker;

    /// <summary>いま実行中の進捗ダイアログ（デスクトップは窓・ブラウザは中身）。</summary>
    private Control? CurrentTask => (Control?)_taskWindow ?? _taskView;

    /// <summary>いまの検索の進捗ダイアログ（ほかの処理のダイアログに替わっていれば、<see cref="CurrentTask"/> と違う）。</summary>
    private Control? _searchTask;
    private DocumentSession? _searchSession;

    /// <summary>いまのダイアログで「中止」（実行中の ×・終了を含む）が来たか。</summary>
    private bool _taskStopped;

    /// <summary>結果を出して、利用者が閉じるのを待っている窓。</summary>
    private readonly List<EditProgressWindow> _finishedWindows = [];

    /// <summary>本体の窓が閉じたか（このあとは新しいタブ・窓を出さない）。</summary>
    private bool _ownerClosed;

    /// <summary>本体の窓がもう無いときに「中止」してから、止まるのを待つ長さ（止まらなくても、いつまでも残さない）。</summary>
    private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(10);

    private void WatchOwnerClosed()
    {
        Window? owner = null;
        AttachedToVisualTree += (_, _) =>
        {
            if (owner is not null || TopLevel.GetTopLevel(this) is not Window w) return;
            owner = w;
            w.Closed += (_, _) => OnOwnerClosed();
        };
    }

    private void OnOwnerClosed()
    {
        _ownerClosed = true;
        // 終了の処理が窓を順に閉じている途中でも来るので、それが済んでから閉じる
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var w in _finishedWindows.ToList()) w.CloseNow();
            _encodingSwitch.CancelAll();
            if (_searchTask is EditProgressWindow search && ReferenceEquals(_taskWindow, search))
            {
                _searchSession?.CancelSearch();
                OnTaskStopped(search);
                return;
            }
            if (_taskStopped && _taskWindow is { } running) OnTaskStopped(running);   // 中止が本体の窓より先に来ていた
        });
    }

    /// <summary>本体の窓が閉じたか。確認の窓の返事の直後でも正しく分かるように、閉じる処理が済むのを待ってから見る。</summary>
    private async Task<bool> OwnerClosedAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        return _ownerClosed;
    }

    /// <summary>
    /// 時間のかかる処理の進捗ダイアログを出す。progress は 0..1 と補足文言を返す。
    /// 戻り値はそのダイアログ（<see cref="EndTaskProgress(Control, string, Action)"/> に渡して終わらせる）。
    /// </summary>
    private Control BeginTaskProgress(string title, Func<(double Fraction, string Note)> progress, Action onCancel)
    {
        if (CurrentTask is { } before) EndTaskProgress(before, null);

        var ticker = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _taskTicker = ticker;
        _taskStopped = false;
        Control task;

        if (TopLevel.GetTopLevel(this) is Window owner)   // デスクトップ: 別ウィンドウ
        {
            var w = new EditProgressWindow(title);
            task = _taskWindow = w;
            w.Cancelled += onCancel;
            w.Cancelled += () => OnTaskStopped(w);
            // 前の（結果を出して残っていた）窓が後から閉じられても、いまの窓には触らない
            w.Closed += (_, _) =>
            {
                ticker.Stop();
                if (ReferenceEquals(_taskWindow, w)) _taskWindow = null;
            };
            w.Show();
            var size = owner.FrameSize ?? owner.ClientSize;
            w.Position = new Avalonia.PixelPoint(
                owner.Position.X + (int)((size.Width - w.Width) / 2),
                owner.Position.Y + (int)(size.Height / 4));
        }
        else                                              // ブラウザ(WASM): アプリ内オーバーレイ
        {
            var v = new TaskProgressView(title);
            task = _taskView = v;
            v.Cancelled += onCancel;
            var remove = ShowOverlay(v, preferredWidth: 460, centered: true);
            _taskOverlayRemove = remove;
            v.CloseRequested += remove;
        }

        ticker.Tick += (_, _) =>
        {
            if (!ReferenceEquals(CurrentTask, task)) { ticker.Stop(); return; }
            var (f, note) = progress();
            _taskWindow?.ReportFraction(f, note);
            _taskView?.ReportFraction(f, note);
        };
        ticker.Start();
        return task;
    }

    /// <summary>
    /// 進捗ダイアログに結果を出して残す（summary が null ならそのまま閉じる）。
    /// 結果と所要時間はユーザーが「閉じる」を押すまで読める。本体の窓がもう無ければ、残さずに閉じる。
    /// もう終わっている・別の処理のダイアログに替わっているなら、何もしない。
    /// </summary>
    /// <param name="onClosed">
    /// ダイアログが閉じたあとにやること。結果一覧のように、完了表示を隠してしまうものはここで出す
    /// （件数と所要時間を読んでから次が出る）。
    /// </param>
    private void EndTaskProgress(Control task, string? summary, Action? onClosed = null)
    {
        if (!ReferenceEquals(CurrentTask, task)) return;
        _taskTicker?.Stop();
        _taskTicker = null;

        if (_taskWindow is { } w)
        {
            // 中止・失敗でも「かかった時間」は残す価値がある（summary に理由が入る）
            OperationLog.Record(w.Title ?? "", w.Elapsed, summary);
            if (onClosed is not null) w.Closed += (_, _) => onClosed();
            _taskWindow = null;   // 以降はユーザーが閉じる
            if (summary is null) { w.CloseNow(); return; }
            w.Finish(summary);
            if (_ownerClosed) { w.CloseNow(); return; }
            _finishedWindows.Add(w);
            w.Closed += (_, _) => _finishedWindows.Remove(w);
            return;
        }

        if (_taskView is { } v)
        {
            OperationLog.Record(v.TitleText, v.Elapsed, summary);
            _taskView = null;     // 以降はユーザーが閉じる（CloseRequested で外れる）
            if (summary is null) { _taskOverlayRemove?.Invoke(); onClosed?.Invoke(); return; }
            if (onClosed is not null) v.CloseRequested += onClosed;
            v.Finish(summary);
        }
    }

    /// <summary>「中止」が来た。処理は自分の終わりで窓を閉じるが、止まらないまま本体の窓も無いなら、待ちすぎずに閉じる。</summary>
    private void OnTaskStopped(EditProgressWindow window)
    {
        if (!ReferenceEquals(_taskWindow, window)) return;
        _taskStopped = true;
        if (_ownerClosed) DispatcherTimer.RunOnce(() => EndTaskProgress(window, null), StopWait);
    }

    /// <summary>
    /// 検索が終わるのを見届ける。ふつうは SearchUpdated がダイアログを締める。
    /// 途中でほかのタブへ移った・タブを閉じた・検索を消したときは届かないので、ここで締める（結果一覧は出さない）。
    /// </summary>
    private async Task WatchSearchEndAsync(DocumentSession session, Control task, Task searching)
    {
        try { await searching; } catch (Exception) { /* 失敗でもダイアログは締める */ }
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);   // 完了の知らせが先に届くのを待つ
        if (!ReferenceEquals(CurrentTask, task)) return;
        _autoPopupPending = false;
        bool shown = session.ActiveSearch is not null && _vm?.Tabs.Any(t => ReferenceEquals(t.Session, session)) == true;
        EndTaskProgress(task, shown ? FoundText(session) : null);
    }

    private static string FoundText(DocumentSession s)
        => Ja ? $"{s.SearchHits.Count:N0} 件見つかりました" : $"Found {s.SearchHits.Count:N0} matches";
}
