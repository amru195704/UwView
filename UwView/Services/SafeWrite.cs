using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace UwView.Services;

/// <summary>
/// 利用者が選んだファイルへの書き出し。同じフォルダーの一時ファイルに書き、書き終えてから入れ替える。
/// 途中で失敗・中止したときは一時ファイルを消すので、切れたファイルは残らず、元から有ったファイルもそのまま。
/// 書いている間は <see cref="PendingWrites"/> に数え、本体の窓は書き終わるまで閉じるのを待つ。
/// 置き場所が分からない（ブラウザーなど）ときは、今までどおり直接書く。
/// </summary>
public static class SafeWrite
{
    public enum Outcome { Saved, Cancelled, Failed }

    public readonly record struct Result(Outcome Outcome, string? Error)
    {
        public bool Saved => Outcome == Outcome.Saved;
    }

    /// <summary>
    /// <paramref name="path"/> に書く（null なら <paramref name="open"/> で開いた所へ直接）。
    /// <paramref name="write"/> は渡した Stream に書く（閉じてもよい）。中止は OperationCanceledException で。
    /// </summary>
    public static async Task<Result> ToAsync(string? path, Func<Task<Stream>>? open, Func<Stream, Task> write)
    {
        using var writing = PendingWrites.Begin();
        string? temp = null;
        try
        {
            if (path is null)
            {
                if (open is null) throw new IOException("書き出し先がありません。");
                await using var direct = await open();
                await write(direct);
                return new Result(Outcome.Saved, null);
            }

            string target = RealTarget(path);
            string dir = Path.GetDirectoryName(target) is { Length: > 0 } d ? d : ".";
            temp = Path.Combine(dir, $".{Path.GetFileName(target)}.{Guid.NewGuid().ToString("N")[..8]}.uwtmp");
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous))
            {
                await write(stream);
                if (stream.CanWrite) await stream.FlushAsync();
            }
            KeepMode(target, temp);
            File.Move(temp, target, overwrite: true);
            temp = null;
            return new Result(Outcome.Saved, null);
        }
        catch (OperationCanceledException)
        {
            return new Result(Outcome.Cancelled, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ObjectDisposedException)
        {
            string reason = Message(e, path);
            PendingWrites.ReportFailure(reason);
            return new Result(Outcome.Failed, reason);
        }
        finally
        {
            if (temp is not null)
                try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>保存できなかった理由を出す（窓が無い・隠れているなら何もしない。記録は呼ぶ側で）。</summary>
    public static async Task ShowFailureAsync(Avalonia.Visual near, string? reason)
    {
        bool ja = Localization.Localizer.Instance.Culture.TwoLetterISOLanguageName == "ja";
        if (Avalonia.Controls.TopLevel.GetTopLevel(near) is not Avalonia.Controls.Window owner || !owner.IsVisible) return;
        await Views.ConfirmDialog.NoticeAsync(owner, ja ? "保存できませんでした" : "Could not save",
            (ja ? "ファイルを保存できませんでした。書きかけのファイルは残していません。\n\n"
                : "The file could not be saved. No partly written file was left.\n\n") + reason,
            ja ? "閉じる" : "Close");
    }

    /// <summary>利用者に見せる理由（ディスクがいっぱいなら、そう書く）。</summary>
    public static string Message(Exception e, string? path = null)
    {
        bool ja = Localization.Localizer.Instance.Culture.TwoLetterISOLanguageName == "ja";
        string where = path is null ? "" : (ja ? $"\n保存先: {path}" : $"\nDestination: {path}");
        // ENOSPC（28）・Windows の ERROR_DISK_FULL（112）・ERROR_HANDLE_DISK_FULL（39）。一時ファイルの名前は出さない
        int code = e.HResult & 0xFFFF;
        if (e is IOException && code is 28 or 112 or 39)
            return (ja ? "ディスクの空きが足りません。" : "Not enough disk space.") + where;
        if (e is UnauthorizedAccessException)
            return (ja ? "書く権限がありません。" : "No permission to write.") + where;
        return e.Message + where;
    }

    /// <summary>リンクなら、リンクの先を入れ替える（リンクそのものを普通のファイルに替えない）。</summary>
    private static string RealTarget(string path)
    {
        try
        {
            if (new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true) is { } real) return real.FullName;
        }
        catch (IOException) { }
        return Path.GetFullPath(path);
    }

    /// <summary>元から有ったファイルの読み書きの許可を引き継ぐ（mac・Linux）。</summary>
    private static void KeepMode(string target, string temp)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(target)) return;
        try { File.SetUnixFileMode(temp, File.GetUnixFileMode(target)); }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
