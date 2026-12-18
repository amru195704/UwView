using System;
using Avalonia.Threading;

namespace UwView.Services;

/// <summary>
/// 利用者が選んだファイルへ書いている途中の数（検索結果の保存・選択範囲の保存・ブックマークの書き出しなど）。
/// 書いている途中に本体の窓を閉じると、プログラムが先に終わって途中で切れたファイルが残っていた。
/// 本体の窓は、ここが 0 になるまで閉じるのを待つ（<see cref="Views.MainWindow"/>）。
/// 書けなかったとき（ディスクがいっぱいなど）は <see cref="ReportFailure"/> で知らせ、本体の窓は閉じるのをやめる。
/// </summary>
public static class PendingWrites
{
    private static int _count;

    /// <summary>書いている途中の物があるか。</summary>
    public static bool Any => _count > 0;

    /// <summary>全部書き終わった（失敗・中止も含む）。画面のスレッドで届く。</summary>
    public static event Action? Finished;

    /// <summary>これまでに書けなかった回数（増えるだけ。閉じるのを待っている間に増えたかを見る）。</summary>
    public static int FailureCount { get; private set; }

    /// <summary>最後に書けなかった理由。</summary>
    public static string? LastFailure { get; private set; }

    /// <summary>書き始める。書き終えてファイルを閉じたあとに Dispose する（画面のスレッドで使う）。</summary>
    public static IDisposable Begin()
    {
        _count++;
        return new Scope();
    }

    /// <summary>書けなかった（中止は含まない）。理由は利用者に見せる文。</summary>
    public static void ReportFailure(string reason)
    {
        FailureCount++;
        LastFailure = reason;
    }

    private sealed class Scope : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (_done) return;
            _done = true;
            if (--_count == 0) Dispatcher.UIThread.Post(() => { if (!Any) Finished?.Invoke(); });
        }
    }
}
