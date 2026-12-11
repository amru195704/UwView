using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace UwView.Core;

/// <summary>その場所に何があるか（読む・書く前の見分け）。</summary>
public enum SmallFileState
{
    /// <summary>何も無い（リンクで、その先が無いときも含む）。書けば新しく作られる。</summary>
    Missing,
    /// <summary>通常のファイルで、上限以内で、読める。</summary>
    Readable,
    /// <summary>何かはあるが読めない（権限・大きすぎる・フォルダ・名前付きパイプ・デバイス・ほかのプログラムが独占・リンクの輪）。</summary>
    Unreadable,
}

/// <summary>
/// 設定・ライセンスなどの小さなファイルを、待たされずに読み、中身を失わずに書く。
/// <para>
/// 読む: <c>File.ReadAllText</c> は、その場所が名前付きパイプだと書き手が現れるまで返らず、
/// <c>/dev/zero</c> のような終わりの無いデバイスだとメモリが尽きるまで読み続ける。
/// ここでは、開くときに待たず、通常のファイルと分かった物だけを、長さの分だけ（上限まで）読む。
/// </para>
/// <para>
/// 書く: 「無い」と「あるが読めない」を分ける。あるが読めない物には書かない（<see cref="IOException"/>）。
/// 読めないまま書き戻すと、そこにあった設定・ライセンスの記録を黙って失うため。
/// リンクは切らず（リンク先の実体を置き換える）、今あるファイルの権限は保つ。
/// </para>
/// </summary>
public static class SmallFile
{
    /// <summary>読む上限（既定）。これより大きい物は設定・ライセンスではないものとして読まない（書きもしない）。</summary>
    public const int DefaultMaxBytes = 16 << 20;

    // ── 読む ──

    /// <summary>中身を返す。無い・通常のファイルでない・大きすぎる・読めないときは null（待たない・例外にしない）。</summary>
    public static byte[]? TryReadBytes(string? path, int maxBytes = DefaultMaxBytes)
    {
        if (string.IsNullOrEmpty(path)) return null;
        try
        {
            using var stream = OpenRegular(path, maxBytes);
            if (stream is null) return null;
            var bytes = new byte[(int)stream.Length];
            int done = 0;
            while (done < bytes.Length)
            {
                int n = stream.Read(bytes, done, bytes.Length - done);
                if (n <= 0) break;
                done += n;
            }
            return done == bytes.Length ? bytes : bytes[..done];
        }
        catch (Exception e) when (IsFileFailure(e))
        {
            return null;
        }
    }

    /// <summary>文字として返す（先頭の BOM で UTF-8・UTF-16・UTF-32 を見分ける。<c>File.ReadAllText</c> と同じ）。読めなければ null。</summary>
    public static string? TryReadText(string? path, int maxBytes = DefaultMaxBytes)
    {
        var bytes = TryReadBytes(path, maxBytes);
        if (bytes is null) return null;
        using var reader = new StreamReader(new MemoryStream(bytes, writable: false), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>行に分けて返す（<c>File.ReadAllLines</c> と同じ分け方）。読めなければ null。</summary>
    public static string[]? TryReadLines(string? path, int maxBytes = DefaultMaxBytes)
    {
        var text = TryReadText(path, maxBytes);
        if (text is null) return null;
        var lines = new List<string>();
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line) lines.Add(line);
        return [.. lines];
    }

    /// <summary>
    /// 誤りの文を日本語にするか（画面が今の言語を返す口を入れる。null か偽なら英語＝CLI など今までどおり）。
    /// この部品は言語の仕組みを持たないので、画面（Localizer・Loc）が起動のときに入れる
    /// （前は英語だけで、日本語の画面にも英語の文が出ていた。検査 -04 §10-6・指示-20261209-19）。
    /// </summary>
    public static Func<bool>? Japanese { get; set; }

    private static bool Ja
    {
        get
        {
            try { return Japanese?.Invoke() == true; }
            catch (Exception) { return false; }   // 言語を聞けない: 英語のまま
        }
    }

    /// <summary>
    /// 知らせの文に埋める理由（例外の文の終わりの「.」「。」と空白を落とす）。知らせの文は理由の後に自分で句点を置くので、
    /// そのままだと "…is denied.. Your changes…" のように重なる（検査 -20 の気づき 1）。
    /// </summary>
    public static string Reason(Exception e) => e.Message.TrimEnd().TrimEnd('.', '。').TrimEnd();

    private static string CannotReadMessage(string path)
        => (Ja ? "ファイルを読めません: " : "Cannot read the file: ") + path;

    private static string LeftUntouchedMessage(string path)
        => (Ja ? "ファイルはありますが読めないので、書き換えずにそのままにしました: " : "The file exists but cannot be read; it was left untouched: ") + path;

    /// <summary>文字として返す。読めなければ <see cref="IOException"/>（<c>File.ReadAllText</c> の置き換え用）。</summary>
    public static string ReadText(string path, int maxBytes = DefaultMaxBytes)
        => TryReadText(path, maxBytes) ?? throw new IOException(CannotReadMessage(path));

    /// <summary>行に分けて返す。読めなければ <see cref="IOException"/>（<c>File.ReadAllLines</c>・<c>File.ReadLines</c> の置き換え用）。</summary>
    public static string[] ReadLines(string path, int maxBytes = DefaultMaxBytes)
        => TryReadLines(path, maxBytes) ?? throw new IOException(CannotReadMessage(path));

    /// <summary>
    /// 通常のファイルとして読めるか（ある・パイプやフォルダでない・上限以内）。
    /// <c>File.Exists</c> は名前付きパイプでも true を返すので、読む前の確かめにはこちらを使う。
    /// 読んで書き戻す所では使わない（「無い」と「あるが読めない」を分けられない）。そこは <see cref="ReadForUpdate"/>。
    /// </summary>
    public static bool CanRead(string? path, int maxBytes = DefaultMaxBytes) => StateOf(path, maxBytes) == SmallFileState.Readable;

    /// <summary>
    /// 通常のファイルでない物（名前付きパイプ・デバイス・フォルダ。リンクは先を見る）か。中身を読む前の見分け（待たない・例外にしない・大きさは問わない）。
    /// そういう物をふつうに開くと、名前付きパイプは書き手が現れるまで返らず、<c>/dev/zero</c> は終わりが無い。
    /// 開けない物（無い・権限が無い）は、通常でないとは言わない（false。呼び手のふつうの読みが理由を返す）。
    /// </summary>
    public static bool IsSpecialFile(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        try
        {
            if (Directory.Exists(path)) return true;
            using var handle = OpenWithoutWaiting(path);
            if (handle is null || handle.IsInvalid) return false;
            if (IsRegular(handle) is { } regular) return !regular;
            // OS に種類を聞けない: 位置を動かせない物（パイプ・端末）か、デバイスの置き場所の下
            using var stream = new FileStream(handle, FileAccess.Read, bufferSize: 1);
            return !stream.CanSeek || LooksLikeDevice(path);
        }
        catch (Exception e) when (IsFileFailure(e))
        {
            return false;
        }
    }

    /// <summary>その場所に何があるか（中身は読まない。待たない・例外にしない）。</summary>
    public static SmallFileState StateOf(string? path, int maxBytes = DefaultMaxBytes)
    {
        if (string.IsNullOrEmpty(path)) return SmallFileState.Missing;
        try
        {
            using var stream = OpenRegular(path, maxBytes);
            if (stream is not null) return SmallFileState.Readable;
        }
        catch (Exception e) when (IsFileFailure(e)) { }
        return EntryExists(path) ? SmallFileState.Unreadable : SmallFileState.Missing;
    }

    /// <summary>
    /// 読んで書き戻す所の読み方。無ければ null（新しく作ってよい）。
    /// あるが読めないなら <see cref="IOException"/>（書き戻すと、そこにある中身を失うので、呼び手は書かずに失敗にする）。
    /// </summary>
    public static string? ReadForUpdate(string path, int maxBytes = DefaultMaxBytes)
    {
        if (TryReadText(path, maxBytes) is { } text) return text;
        if (StateOf(path, maxBytes) == SmallFileState.Missing) return null;
        throw new IOException(LeftUntouchedMessage(path));
    }

    // ── 書く ──

    /// <summary>
    /// JSON の設定・記録を書く（<see cref="WriteText"/> と同じ書き方）。今あるファイルが読めるが JSON として壊れているときは、
    /// 書く前に同じフォルダの <c>&lt;名前&gt;.corrupt-&lt;日時&gt;</c> へ写して残す（元のバイトのまま）。写した道を返す（写さなければ null）。
    /// <para>
    /// 前は、壊れた設定を読めずに既定で動き、次の保存で既定が元のファイルを上書きして、履歴・お気に入り・キー割り当てなどが黙って消えた
    /// （外部からの指摘・指示-20261210-32）。読めない物（権限など）は今までどおり書かない。全部の Uw の製品がこの書き方にそろえる。
    /// </para>
    /// </summary>
    /// <para>
    /// JSON としては読めるが中身が読めなかった物（型が違う・<c>null</c>・形が違う）も残すように、読み込みに失敗したら
    /// <see cref="MarkUnloadable"/> を呼んでおく（または <paramref name="keepAnyway"/> を true に）。印のあるファイルは、JSON として読めても写して残す
    /// （GeoApl開発課の UwGCnv -33 の気づき・指示-20261211-10）。印は書けたら消える。
    /// </para>
    public static string? WriteJson(string path, string json, int maxBytes = DefaultMaxBytes, bool keepAnyway = false)
    {
        string key = UnloadableKey(path);
        bool marked = s_unloadable.ContainsKey(key);
        string? kept = KeepIfNotJson(path, maxBytes, keepAnyway || marked);
        WriteText(path, json, maxBytes);
        if (marked) s_unloadable.TryRemove(key, out _);
        if (kept is not null) CorruptKept?.Invoke(path, kept);
        return kept;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> s_unloadable = new(
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private static string UnloadableKey(string path)
    {
        try { return FinalTarget(Path.GetFullPath(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return Path.GetFullPath(path); }
    }

    /// <summary>
    /// このファイルは読み込みに失敗した（JSON として読めるが型が違う・null・形が違うなど）と覚える。次の <see cref="WriteJson"/> は、
    /// JSON として読めても元のバイトを <c>.corrupt-&lt;日時&gt;</c> に写してから書く。読み込みに成功したら <see cref="ClearUnloadable"/>。
    /// </summary>
    public static void MarkUnloadable(string path) => s_unloadable[UnloadableKey(path)] = 0;

    /// <summary><see cref="MarkUnloadable"/> の印を消す（読み直して読めたとき）。</summary>
    public static void ClearUnloadable(string path) => s_unloadable.TryRemove(UnloadableKey(path), out _);

    /// <summary><see cref="MarkUnloadable"/> の印があるか（試験用）。</summary>
    public static bool IsMarkedUnloadable(string path) => s_unloadable.ContainsKey(UnloadableKey(path));

    /// <summary>壊れた JSON を写して残したときに呼ぶ（元の道・写した道）。画面が知らせを出す。呼ぶスレッドは決まらない。</summary>
    public static event Action<string, string>? CorruptKept;

    /// <summary>今あるファイルが読めるが JSON として壊れていれば、<c>.corrupt-&lt;日時&gt;</c> へ写して、その道を返す。</summary>
    /// <remarks><paramref name="evenIfJson"/> が true なら、JSON として読めても写す（読み込みに失敗した物）。</remarks>
    public static string? KeepIfNotJson(string path, int maxBytes = DefaultMaxBytes, bool evenIfJson = false)
    {
        string real = FinalTarget(path);
        if (StateOf(real, maxBytes) != SmallFileState.Readable) return null;
        var bytes = TryReadBytes(real, maxBytes);
        if (bytes is null || (!evenIfJson && IsJson(bytes))) return null;
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        string dest = real + ".corrupt-" + stamp;
        for (int n = 2; File.Exists(dest) || Directory.Exists(dest); n++) dest = real + ".corrupt-" + stamp + "-" + n;
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;   // 中身は設定・記録なので本人だけ
        using (var stream = new FileStream(dest, options)) { stream.Write(bytes); stream.Flush(true); }
        return dest;
    }

    /// <summary>JSON として読めるか（空・空白だけは読めない物とする。BOM は許す）。</summary>
    public static bool IsJson(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) bytes = bytes[3..];
        try
        {
            var reader = new System.Text.Json.Utf8JsonReader(bytes, new System.Text.Json.JsonReaderOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (!reader.Read()) return false;
            reader.Skip();
            while (reader.Read()) { }
            return reader.BytesConsumed == bytes.Length || bytes[(int)reader.BytesConsumed..].Trim(" \t\r\n"u8).IsEmpty;
        }
        catch (System.Text.Json.JsonException) { return false; }
    }

    /// <summary>
    /// 書き切ってから置き換える（UTF-8・BOM なし）。途中で落ちても元の中身を壊さない。
    /// <list type="bullet">
    ///   <item>その場所にある物が読めない（権限・大きすぎる・パイプ・デバイス・フォルダなど）なら、書かずに <see cref="IOException"/>。</item>
    ///   <item>リンクなら、リンクは残して、リンク先の実体を置き換える。リンクの輪は <see cref="IOException"/>。</item>
    ///   <item>今あるファイルの権限（600 など）は、新しい中身にも引き継ぐ。新しく作るときは OS の既定（<c>File.WriteAllText</c> と同じ）。</item>
    ///   <item>フォルダに別名のファイルを作れないとき（フォルダは書けないがファイルは書ける）は、今あるファイルに直接書く。</item>
    /// </list>
    /// 失敗は <c>File.WriteAllText</c> と同じ種類の例外（<see cref="IOException"/>・<see cref="UnauthorizedAccessException"/>）で知らせる。
    /// </summary>
    public static void WriteText(string path, string text, int maxBytes = DefaultMaxBytes)
    {
        string real = FinalTarget(path);
        var state = StateOf(real, maxBytes);
        if (state == SmallFileState.Unreadable)
            throw new IOException(LeftUntouchedMessage(path));

        UnixFileMode? keep = null;
        if (state == SmallFileState.Readable && !OperatingSystem.IsWindows())
        {
            try { keep = File.GetUnixFileMode(real); }
            catch (Exception e) when (IsFileFailure(e)) { }
        }

        var bytes = new UTF8Encoding(false).GetBytes(text);
        string tmp = real + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        bool created = false;
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            // 中身を書く前から、今ある権限より広くしない（umask でさらに狭まることはある。下で正確に合わせる）
            if (keep is { } mode) options.UnixCreateMode = mode;
            using var stream = new FileStream(tmp, options);
            created = true;
            if (keep is { } exact) File.SetUnixFileMode(stream.SafeFileHandle, exact);
            stream.Write(bytes);
            stream.Flush();
        }
        catch (Exception e) when (!created && state == SmallFileState.Readable && e is UnauthorizedAccessException or IOException)
        {
            // 別名のファイルを作れない（フォルダに書けない）: 今あるファイルに直接書く。
            // 通常のファイルと分かっているので待たされない。リンク・権限はそのまま残る。
            File.WriteAllBytes(real, bytes);
            return;
        }
        catch
        {
            if (created) DeleteQuietly(tmp);
            throw;
        }
        try { File.Move(tmp, real, overwrite: true); }
        catch
        {
            DeleteQuietly(tmp);
            throw;
        }
    }

    private static void DeleteQuietly(string tmp)
    {
        try { if (File.Exists(tmp)) File.Delete(tmp); }
        catch (Exception e) when (IsFileFailure(e)) { }
    }

    /// <summary>リンクをたどった先（リンクでなければそのまま）。先が無いリンクは、その先の場所（書けばそこに作られる）。輪は <see cref="IOException"/>。</summary>
    private static string FinalTarget(string path)
    {
        var info = new FileInfo(path);
        if (info.LinkTarget is null) return path;
        var target = File.ResolveLinkTarget(path, returnFinalTarget: true);
        return target is null ? path : target.FullName;
    }

    /// <summary>その場所に何かあるか（リンクは先を見る。先が無いリンクは「無い」。輪・たどれないリンクは「ある」）。</summary>
    private static bool EntryExists(string path)
    {
        try
        {
            // リンクは先に見る（File.Exists は、先の無いリンクでも true を返す）
            if (new FileInfo(path).LinkTarget is null) return File.Exists(path) || Directory.Exists(path);
            var target = File.ResolveLinkTarget(path, returnFinalTarget: true);
            return target is null || File.Exists(target.FullName) || Directory.Exists(target.FullName);
        }
        catch (Exception e) when (IsFileFailure(e))
        {
            return true;   // リンクの輪など: 何かはあるが、たどれない
        }
    }

    private static bool IsFileFailure(Exception e)
        => e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.Security.SecurityException;

    // ── 開く ──

    /// <summary>通常のファイルで上限以内なら、読み取りで開いた物。そうでなければ null。</summary>
    private static FileStream? OpenRegular(string path, int maxBytes)
    {
        if (Directory.Exists(path)) return null;
        var handle = OpenWithoutWaiting(path);
        if (handle is null) return null;
        FileStream? stream = null;
        try
        {
            if (handle.IsInvalid) return null;
            stream = new FileStream(handle, FileAccess.Read, bufferSize: 1);
            if (!stream.CanSeek) return null;                                // パイプ・端末など
            if (!(IsRegular(handle) ?? !LooksLikeDevice(path))) return null; // デバイス（/dev/zero など）
            long length = stream.Length;
            if (length < 0 || length > maxBytes) return null;
            var result = stream;
            stream = null;
            handle = null;
            return result;
        }
        finally
        {
            stream?.Dispose();
            handle?.Dispose();
        }
    }

    /// <summary>
    /// 読み取りで開く。Mac・Linux では待たない指定（O_NONBLOCK）を付けるので、名前付きパイプでも書き手を待たない。
    /// 通常のファイルには、この指定は効かない（ふつうに読める）。開けなければ null。
    /// </summary>
    private static SafeFileHandle? OpenWithoutWaiting(string path)
    {
        // O_RDONLY | O_NONBLOCK | O_NOCTTY | O_CLOEXEC。値は OS で違うので、値を確かめた OS だけで使う
        int flags = OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() ? 0x0004 | 0x20000 | 0x1000000
                  : OperatingSystem.IsLinux() || OperatingSystem.IsAndroid() ? 0x0800 | 0x0100 | 0x80000
                  : -1;
        if (flags >= 0)
        {
            try
            {
                int fd = open(path, flags);
                return fd < 0 ? null : new SafeFileHandle((IntPtr)fd, ownsHandle: true);
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
                // libc が呼べない環境: 下のふつうの開き方へ（位置を動かせない物は、開いた後で読まない）
            }
        }
        return File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    /// <summary>開いた物が通常のファイルか。OS に聞けなければ null（呼び手は場所の名前で見分ける）。</summary>
    private static unsafe bool? IsRegular(SafeFileHandle handle)
    {
        const int TypeMask = 0xF000, RegularFile = 0x8000;   // S_IFMT・S_IFREG
        bool held = false;
        try
        {
            handle.DangerousAddRef(ref held);
            int fd = (int)handle.DangerousGetHandle();
            byte* st = stackalloc byte[512];
            new Span<byte>(st, 512).Clear();
            if (OperatingSystem.IsLinux() || OperatingSystem.IsAndroid())
            {
                // statx: どの CPU でも同じ並びの構造体（mode は 28 バイト目）
                if (!NativeLibrary.TryLoad("libc.so.6", out IntPtr libc) && !NativeLibrary.TryLoad("libc", out libc)) return null;
                if (!NativeLibrary.TryGetExport(libc, "statx", out IntPtr statx)) return null;
                byte empty = 0;
                const int AtEmptyPath = 0x1000;
                const uint StatxType = 0x1;
                var call = (delegate* unmanaged<int, byte*, int, uint, byte*, int>)statx;
                if (call(fd, &empty, AtEmptyPath, StatxType, st) != 0) return null;
                if ((*(uint*)st & StatxType) == 0) return null;
                return (*(ushort*)(st + 28) & TypeMask) == RegularFile;
            }
            if (OperatingSystem.IsMacOS() || OperatingSystem.IsIOS())
            {
                // fstat（64 ビットの inode の版）: st_dev 4 バイトの次が st_mode（2 バイト）。Intel は別名の関数
                int rc = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? fstat_inode64(fd, st) : fstat(fd, st);
                if (rc != 0) return null;
                return (*(ushort*)(st + 4) & TypeMask) == RegularFile;
            }
            return null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or ObjectDisposedException)
        {
            return null;
        }
        finally
        {
            if (held) handle.DangerousRelease();
        }
    }

    /// <summary>OS に種類を聞けないときの見分け: デバイスの置き場所の下か。</summary>
    private static bool LooksLikeDevice(string path)
    {
        if (OperatingSystem.IsWindows()) return false;
        try
        {
            string full = FinalTarget(Path.GetFullPath(path));
            return full.StartsWith("/dev/", StringComparison.Ordinal) || full.StartsWith("/proc/", StringComparison.Ordinal)
                || full.StartsWith("/sys/", StringComparison.Ordinal);
        }
        catch (Exception e) when (IsFileFailure(e)) { return true; }
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "fstat")]
    private static extern unsafe int fstat(int fd, byte* buf);

    [DllImport("libc", EntryPoint = "fstat$INODE64")]
    private static extern unsafe int fstat_inode64(int fd, byte* buf);
}
