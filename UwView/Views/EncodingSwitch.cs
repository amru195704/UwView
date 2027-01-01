using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using UwView.Core;
using UwView.Localization;
using UwView.ViewModels;

namespace UwView.Views;

/// <summary>
/// 文字コードの切り替えを、タブごとに受け持つ（進み具合・中止・選んでいた文字コードの戻し）。
///
/// 行の分け方が変わらない切り替えはその場で終わる。変わるとき（UTF-16 へ・UTF-16 から・LE と BE）は索引を作り直すので、
/// すぐに終わらなければ進み具合の窓を出し、「中止」で前の文字コードのまま残す（<see cref="DocumentSession.ChangeEncodingAsync"/>）。
/// </summary>
/// <param name="owner">本体の画面（窓を出す場所を決める）。</param>
/// <param name="overlay">窓を作れない環境（ブラウザー）で、進み具合を画面の中に出す方法。返り値は片付け方。</param>
public sealed class EncodingSwitch(Control owner, Func<Control, Action>? overlay = null)
{
    private static bool Ja => Localizer.Instance.Culture.TwoLetterISOLanguageName == "ja";

    /// <summary>窓を出すまで待つ時間（すぐ終わるファイルで、窓が一瞬だけ出て消えないように）。</summary>
    internal static TimeSpan ShowAfter { get; set; } = TimeSpan.FromMilliseconds(300);

    private readonly HashSet<DocumentSession> _running = [];

    /// <summary>
    /// 文字コードを替える。終わったら、このタブの文字コードの選択（<see cref="DocumentTabViewModel.SelectedEncoding"/>）を合わせる
    ///（中止したら前のまま）。続けて替えたときは、最後の切り替えだけが効く。
    /// </summary>
    public async Task<(DocumentSession.EncodingChange Outcome, SearchOptions? Search)> RunAsync(
        DocumentTabViewModel tab, EncodingChoice choice, Encoding encoding)
    {
        var session = tab.Session;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tab.PendingEncoding = choice;
        tab.EncodingChanging = done.Task;
        Action? hide = null;
        try
        {
            var result = await session.ChangeEncodingAsync(encoding, () => { _running.Add(session); hide = ShowProgress(session, encoding); });
            if (result.Outcome is DocumentSession.EncodingChange.Applied or DocumentSession.EncodingChange.Rebuilt)
                tab.SelectedEncoding = choice;
            return result;
        }
        finally
        {
            hide?.Invoke();
            if (ReferenceEquals(tab.EncodingChanging, done.Task))      // 後の切り替えに替わっていなければ
            {
                _running.Remove(session);
                tab.EncodingChanging = null;
                tab.PendingEncoding = null;
            }
            done.TrySetResult();
        }
    }

    /// <summary>そのタブの切り替えが終わるまで待つ（行を分け直している間に検索を始めたとき）。</summary>
    public static async Task WaitAsync(DocumentTabViewModel tab)
    {
        while (tab.EncodingChanging is { } running) await running;
    }

    /// <summary>行を分け直している間に検索を始めたときの知らせ。</summary>
    public static string SearchWaitsText => Ja
        ? "文字コードを替えています。終わったら検索します"
        : "Changing the encoding. The search will start when it is done";

    /// <summary>読めずに替えられなかったときの知らせ。</summary>
    public static string FailedText => Ja
        ? "ファイルを読めなかったので、文字コードを替えられませんでした"
        : "The encoding was not changed because the file could not be read";

    /// <summary>本体の窓を閉じたとき: 途中の分け直しをやめて、進み具合の窓を残さない。</summary>
    public void CancelAll()
    {
        foreach (var session in _running.ToList()) session.CancelEncodingChange();
    }

    /// <summary>すぐに終わらなければ、進み具合の窓を出す。返り値を呼ぶと片付ける。</summary>
    private Action ShowProgress(DocumentSession session, Encoding encoding)
    {
        string title = Ja ? $"文字コードを替えています: {session.DisplayName}" : $"Changing the encoding: {session.DisplayName}";
        string note = Ja ? $"{encoding.WebName} の改行で行を分け直しています" : $"Splitting the lines again as {encoding.WebName}";
        Action? close = null;
        Action<double>? report = null;
        var ticker = new DispatcherTimer { Interval = ShowAfter };
        ticker.Tick += (_, _) =>
        {
            if (close is null)
            {
                ticker.Interval = TimeSpan.FromMilliseconds(200);
                (close, report) = Open(title, note, session.CancelEncodingChange);
            }
            report?.Invoke(session.EncodingChangeProgress);
        };
        ticker.Start();
        return () => { ticker.Stop(); close?.Invoke(); };
    }

    private (Action? Close, Action<double>? Report) Open(string title, string note, Action cancel)
    {
        if (TopLevel.GetTopLevel(owner) is Window main)
        {
            var w = new EditProgressWindow(title);
            w.Cancelled += cancel;
            w.Show();
            var size = main.FrameSize ?? main.ClientSize;
            w.Position = new Avalonia.PixelPoint(
                main.Position.X + (int)((size.Width - w.Width) / 2),
                main.Position.Y + (int)(size.Height / 4));
            return (w.CloseNow, f => w.ReportFraction(f, note));
        }
        if (overlay is null) return (() => { }, null);
        var view = new TaskProgressView(title);
        view.Cancelled += cancel;
        var remove = overlay(view);
        return (() => { view.StopTicking(); remove(); }, f => view.ReportFraction(f, note));
    }
}
