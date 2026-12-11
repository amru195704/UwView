using System.Runtime.InteropServices;
using System.Text;
using UwView.Core.Cli;

namespace UwView.Core.Tests;

/// <summary>
/// 設定・ライセンスの小さなファイルを待たされずに読む（指示-20261209-01 の A-1）。
/// 設定の場所に名前付きパイプや終わりの無いデバイスが置かれていても、返らない・メモリが尽きる、にならないこと。
/// </summary>
public class SmallFileTests
{
    private static string NewDir()
    {
        string d = Path.Combine(Path.GetTempPath(), $"uv-smallfile-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(d);
        return d;
    }

    /// <summary>待たされたら試験を止めずに落とす（5 秒で返らなければ失敗）。</summary>
    private static T InTime<T>(Func<T> f)
    {
        var t = Task.Run(f);
        Assert.True(t.Wait(TimeSpan.FromSeconds(5)), "5 秒たっても返らない（待たされている）");
        return t.Result;
    }

    [DllImport("libc", EntryPoint = "mkfifo")]
    private static extern int mkfifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);

    [Fact]
    public void 通常のファイルは今までどおり読める()
    {
        string d = NewDir();
        string p = Path.Combine(d, "settings.json");
        File.WriteAllText(p, "{\"Language\":\"ja\"}\n");
        Assert.Equal("{\"Language\":\"ja\"}\n", SmallFile.TryReadText(p));
        Assert.Equal(File.ReadAllText(p), SmallFile.ReadText(p));
        Assert.True(SmallFile.CanRead(p));
        // BOM 付き（UTF-8・UTF-16）も File.ReadAllText と同じに読む
        File.WriteAllText(p, "あ\r\nい\n", new UTF8Encoding(true));
        Assert.Equal("あ\r\nい\n", SmallFile.TryReadText(p));
        Assert.Equal(["あ", "い"], SmallFile.ReadLines(p));
        File.WriteAllText(p, "う", Encoding.Unicode);
        Assert.Equal("う", SmallFile.TryReadText(p));
        // 空のファイルは空
        File.WriteAllText(p, "");
        Assert.Equal("", SmallFile.TryReadText(p));
        Assert.Empty(SmallFile.ReadLines(p));
    }

    [Fact]
    public void 無い_フォルダ_大きすぎる物は読まない()
    {
        string d = NewDir();
        Assert.Null(SmallFile.TryReadText(Path.Combine(d, "none.json")));
        Assert.Null(SmallFile.TryReadText(d));
        Assert.Null(SmallFile.TryReadText(null));
        Assert.Null(SmallFile.TryReadText(""));
        Assert.False(SmallFile.CanRead(d));
        Assert.Throws<IOException>(() => SmallFile.ReadText(d));
        Assert.Throws<IOException>(() => SmallFile.ReadLines(Path.Combine(d, "none.txt")));
        string big = Path.Combine(d, "big.json");
        File.WriteAllBytes(big, new byte[4097]);
        Assert.Null(SmallFile.TryReadBytes(big, maxBytes: 4096));
        Assert.Equal(4097, SmallFile.TryReadBytes(big, maxBytes: 4097)!.Length);
    }

    [Fact]
    public void 名前付きパイプは待たずに読めない扱いにする()
    {
        if (OperatingSystem.IsWindows()) return;
        string d = NewDir();
        string p = Path.Combine(d, "settings.json");
        Assert.Equal(0, mkfifo(p, 0x1A4 /* 0644 */));
        Assert.True(File.Exists(p));                       // File.Exists はパイプでも true（だから読む前の確かめに使えない）
        Assert.Null(InTime(() => SmallFile.TryReadText(p)));
        Assert.False(InTime(() => SmallFile.CanRead(p)));
        Assert.True(InTime(() => { try { SmallFile.ReadText(p); return false; } catch (IOException) { return true; } }));
        // 設定の読み口（uvf --version・uvg --version が通る所）も待たない
        Assert.Null(InTime(() => CliSettings.ReadStringFrom(p, "Language")));
        Assert.Equal(7, InTime(() => CliSettings.ReadIntFrom(p, "SearchMaxHits", 7)));
        Assert.False(InTime(() => CliSettings.ReadSupportStoppedFrom(p)));
        InTime(() => CliLanguage.IsJapaneseFromSettings(p));   // 値は OS の言語で決まる。返ることだけ見る
    }

    /// <summary>誤りの文は、画面が日本語なら日本語（口を入れないときは英語のまま。検査 -04 §10-6・指示-20261209-19）。</summary>
    [Fact]
    public void 誤りの文は画面の言語に合わせる()
    {
        string missing = Path.Combine(Path.GetTempPath(), "uv-smallfile-" + Guid.NewGuid().ToString("N"), "none.json");
        var before = SmallFile.Japanese;
        try
        {
            SmallFile.Japanese = null;
            Assert.Equal("Cannot read the file: " + missing, Assert.Throws<IOException>(() => SmallFile.ReadText(missing)).Message);
            SmallFile.Japanese = () => true;
            Assert.Equal("ファイルを読めません: " + missing, Assert.Throws<IOException>(() => SmallFile.ReadText(missing)).Message);
            Assert.Equal("ファイルを読めません: " + missing, Assert.Throws<IOException>(() => SmallFile.ReadLines(missing)).Message);
            SmallFile.Japanese = () => false;
            Assert.StartsWith("Cannot read the file: ", Assert.Throws<IOException>(() => SmallFile.ReadText(missing)).Message);
            SmallFile.Japanese = () => throw new InvalidOperationException();   // 言語を聞けない: 英語
            Assert.StartsWith("Cannot read the file: ", Assert.Throws<IOException>(() => SmallFile.ReadText(missing)).Message);

            if (!OperatingSystem.IsWindows() && !Environment.IsPrivilegedProcess)
            {
                string dir = Path.GetDirectoryName(missing)!;
                Directory.CreateDirectory(dir);
                string locked = Path.Combine(dir, "locked.json");
                File.WriteAllText(locked, "{}");
                File.SetUnixFileMode(locked, UnixFileMode.None);
                try
                {
                    SmallFile.Japanese = () => true;
                    Assert.Equal("ファイルはありますが読めないので、書き換えずにそのままにしました: " + locked,
                                 Assert.Throws<IOException>(() => SmallFile.ReadForUpdate(locked)).Message);
                    SmallFile.Japanese = null;
                    Assert.Equal("The file exists but cannot be read; it was left untouched: " + locked,
                                 Assert.Throws<IOException>(() => SmallFile.ReadForUpdate(locked)).Message);
                }
                finally { File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite); Directory.Delete(dir, true); }
            }
        }
        finally { SmallFile.Japanese = before; }
    }

    /// <summary>中身を読む前の見分け（フォルダの比較が使う。2026-12-09 検査 -04 の 8-2）。大きさは問わない・待たない。</summary>
    [Fact]
    public void 通常のファイルでない物を待たずに見分ける()
    {
        string d = NewDir();
        string file = Path.Combine(d, "a.txt");
        File.WriteAllText(file, "x");
        Assert.False(SmallFile.IsSpecialFile(file));
        Assert.False(SmallFile.IsSpecialFile(Path.Combine(d, "none")));      // 無い物は「通常でない」とは言わない
        Assert.False(SmallFile.IsSpecialFile(null));
        Assert.True(SmallFile.IsSpecialFile(d));                            // フォルダ
        if (OperatingSystem.IsWindows()) return;
        string fifo = Path.Combine(d, "data.pipe");
        Assert.Equal(0, mkfifo(fifo, 0x1A4));
        Assert.True(InTime(() => SmallFile.IsSpecialFile(fifo)));
        string zero = Path.Combine(d, "zero");
        File.CreateSymbolicLink(zero, "/dev/zero");
        Assert.True(InTime(() => SmallFile.IsSpecialFile(zero)));
        string link = Path.Combine(d, "link.txt");
        File.CreateSymbolicLink(link, file);
        Assert.False(SmallFile.IsSpecialFile(link));                         // 通常のファイルへのリンクは先を見る
        if (!Environment.IsPrivilegedProcess)
        {
            File.SetUnixFileMode(file, UnixFileMode.None);
            try { Assert.False(SmallFile.IsSpecialFile(file)); }             // 権限で開けない物も「通常でない」とは言わない
            finally { File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
        }
    }

    [Fact]
    public void 終わりの無いデバイスへのリンクでもメモリを使い果たさない()
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/dev/zero")) return;
        string d = NewDir();
        string p = Path.Combine(d, "settings.json");
        File.CreateSymbolicLink(p, "/dev/zero");
        // 通常のファイルでないので読まない（読み続けない）。書きもしない
        Assert.Null(InTime(() => SmallFile.TryReadText(p)));
        Assert.Equal(SmallFileState.Unreadable, InTime(() => SmallFile.StateOf(p)));
        Assert.Null(InTime(() => CliSettings.ReadStringFrom(p, "Language")));
        Assert.Equal(3, InTime(() => CliSettings.ReadIntFrom(p, "SearchMaxHits", 3)));
        Assert.False(InTime(() => CliSettings.WriteIntTo(p, "SearchMaxHits", 5)));
        Assert.NotNull(new FileInfo(p).LinkTarget);   // リンクのまま
    }

    // ── 書く: 「無い」と「あるが読めない」を分ける（指示-20261209-03 の A-1） ──

    /// <summary>root は権限に関係なく読めるので、権限で読めなくする試験は流さない。</summary>
    private static bool CanTestPermissions => !OperatingSystem.IsWindows() && !Environment.IsPrivilegedProcess;

    private const string Three = "{\"Language\":\"en\",\"Theme\":\"Dark\",\"SearchMaxHits\":123}";

    [Fact]
    public void 無い_読める_読めないを見分ける()
    {
        string d = NewDir();
        string p = Path.Combine(d, "settings.json");
        Assert.Equal(SmallFileState.Missing, SmallFile.StateOf(p));
        Assert.Null(SmallFile.ReadForUpdate(p));                    // 無ければ null（新しく作ってよい）
        File.WriteAllText(p, Three);
        Assert.Equal(SmallFileState.Readable, SmallFile.StateOf(p));
        Assert.Equal(Three, SmallFile.ReadForUpdate(p));
        Assert.Equal(SmallFileState.Unreadable, SmallFile.StateOf(d));              // フォルダ
        Assert.Throws<IOException>(() => SmallFile.ReadForUpdate(d));
        Assert.Equal(SmallFileState.Unreadable, SmallFile.StateOf(p, maxBytes: 4)); // 大きすぎる
        Assert.Throws<IOException>(() => SmallFile.ReadForUpdate(p, maxBytes: 4));
        Assert.Equal(SmallFileState.Missing, SmallFile.StateOf(null));
    }

    [Fact]
    public void 権限で読めない設定に書き戻しても元のまま()
    {
        if (!CanTestPermissions) return;
        string d = NewDir();
        string p = Path.Combine(d, "settings.json");
        File.WriteAllText(p, Three);
        File.SetUnixFileMode(p, UnixFileMode.None);
        try
        {
            Assert.Equal(SmallFileState.Unreadable, SmallFile.StateOf(p));
            Assert.False(CliSettings.WriteIntTo(p, "MaxThreads", 4));          // 保存できませんでした、になる
            Assert.Throws<IOException>(() => SmallFile.WriteText(p, "{}"));
            Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(p));
            Assert.Single(Directory.GetFileSystemEntries(d));                  // 途中のファイルを残さない
        }
        finally { File.SetUnixFileMode(p, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
        Assert.Equal(Three, File.ReadAllText(p));                              // 3 項目とも残っている
    }

    [Fact]
    public void 大きすぎる設定に書き戻しても元のまま()
    {
        string d = NewDir();
        string p = Path.Combine(d, "settings.json");
        // 上限（16 MiB）を超える、形の正しい設定
        string big = "{\"Language\":\"en\",\"Pad\":\"" + new string('x', SmallFile.DefaultMaxBytes) + "\"}";
        File.WriteAllText(p, big);
        long length = new FileInfo(p).Length;
        Assert.Equal(SmallFileState.Unreadable, SmallFile.StateOf(p));
        Assert.False(CliSettings.WriteIntTo(p, "MaxThreads", 4));
        Assert.Throws<IOException>(() => SmallFile.WriteText(p, "{}"));
        Assert.Equal(length, new FileInfo(p).Length);
        Assert.Single(Directory.GetFileSystemEntries(d));
        File.WriteAllText(p, "");
    }

    [Fact]
    public void 読める設定には今までどおり書き足す_無ければ作る()
    {
        string d = NewDir();
        string p = Path.Combine(d, "sub", "settings.json");
        Assert.True(CliSettings.WriteIntTo(p, "MaxThreads", 4));              // フォルダごと作る
        Assert.Equal(4, CliSettings.ReadIntFrom(p, "MaxThreads", 0));
        File.WriteAllText(p, Three);
        Assert.True(CliSettings.WriteIntTo(p, "MaxThreads", 4));
        Assert.Equal("en", CliSettings.ReadStringFrom(p, "Language"));        // ほかのキーは残る
        Assert.Equal("Dark", CliSettings.ReadStringFrom(p, "Theme"));
        Assert.Equal(123, CliSettings.ReadIntFrom(p, "SearchMaxHits", 0));
        Assert.Equal(4, CliSettings.ReadIntFrom(p, "MaxThreads", 0));
        // 壊れた JSON には今までどおり書かない（保存できませんでした、になる）
        File.WriteAllText(p, "{\"Language\":\"en");
        Assert.False(CliSettings.WriteIntTo(p, "MaxThreads", 4));
        Assert.Equal("{\"Language\":\"en", File.ReadAllText(p));
        Assert.Single(Directory.GetFileSystemEntries(Path.GetDirectoryName(p)!));
    }

    [Fact]
    public void 名前付きパイプには待たずに書かない()
    {
        if (OperatingSystem.IsWindows()) return;
        string d = NewDir();
        string p = Path.Combine(d, "settings.json");
        Assert.Equal(0, mkfifo(p, 0x1A4));
        Assert.Equal(SmallFileState.Unreadable, InTime(() => SmallFile.StateOf(p)));
        Assert.False(InTime(() => CliSettings.WriteIntTo(p, "SearchMaxHits", 5)));
        Assert.True(InTime(() => { try { SmallFile.WriteText(p, "x"); return false; } catch (IOException) { return true; } }));
        Assert.Single(Directory.GetFileSystemEntries(d));                      // パイプのまま・途中のファイルなし
    }

    // ── 書く: リンクは切らない・権限は保つ（指示-20261209-03 の A-2） ──

    [Fact]
    public void リンクの設定はリンクのまま_リンク先に書く()
    {
        if (OperatingSystem.IsWindows()) return;
        string d = NewDir();
        string real = Path.Combine(d, "dotfiles", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(real)!);
        File.WriteAllText(real, Three);
        File.SetUnixFileMode(real, UnixFileMode.UserRead | UnixFileMode.UserWrite);   // 600
        string link = Path.Combine(d, "settings.json");
        File.CreateSymbolicLink(link, real);

        SmallFile.WriteText(link, "{\"A\":1}");
        Assert.Equal(real, new FileInfo(link).LinkTarget);                     // リンクのまま
        Assert.Equal("{\"A\":1}", File.ReadAllText(real));                     // リンク先に書かれる
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(real));   // 600 のまま
        Assert.Single(Directory.GetFileSystemEntries(Path.GetDirectoryName(real)!));

        // 設定の書き足しも同じ（相対のリンク・リンクのリンクでも）
        string rel = Path.Combine(d, "rel.json");
        File.CreateSymbolicLink(rel, Path.Combine("dotfiles", "settings.json"));
        string chain = Path.Combine(d, "chain.json");
        File.CreateSymbolicLink(chain, rel);
        Assert.True(CliSettings.WriteIntTo(chain, "MaxThreads", 4));
        Assert.NotNull(new FileInfo(chain).LinkTarget);
        Assert.NotNull(new FileInfo(rel).LinkTarget);
        Assert.Equal(1, CliSettings.ReadIntFrom(real, "A", 0));
        Assert.Equal(4, CliSettings.ReadIntFrom(real, "MaxThreads", 0));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(real));
    }

    [Fact]
    public void 今ある権限は保ち_新しく作るときはOSの既定()
    {
        if (OperatingSystem.IsWindows()) return;
        string d = NewDir();
        string p = Path.Combine(d, "licenses.json");
        File.WriteAllText(p, "[]");
        foreach (var mode in new[] { UnixFileMode.UserRead | UnixFileMode.UserWrite,
                                     UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead,
                                     UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite })
        {
            File.SetUnixFileMode(p, mode);
            SmallFile.WriteText(p, "[1]");
            Assert.Equal(mode, File.GetUnixFileMode(p));
        }
        // 新しく作るとき: File.WriteAllText で作ったときと同じ権限（前の build と同じ）
        string viaDotnet = Path.Combine(d, "a.txt"), viaSmall = Path.Combine(d, "b.txt");
        File.WriteAllText(viaDotnet, "x");
        SmallFile.WriteText(viaSmall, "x");
        Assert.Equal(File.GetUnixFileMode(viaDotnet), File.GetUnixFileMode(viaSmall));
    }

    [Fact]
    public void 先の無いリンク_リンクの輪_書けない所へのリンクでも待たない_落ちない()
    {
        if (OperatingSystem.IsWindows()) return;
        string d = NewDir();
        // 先の無いリンク: 「無い」。書けばリンク先に作られ、リンクは残る（前の build と同じ）
        string target = Path.Combine(d, "later.json");
        string dangling = Path.Combine(d, "dangling.json");
        File.CreateSymbolicLink(dangling, target);
        Assert.Equal(SmallFileState.Missing, SmallFile.StateOf(dangling));
        Assert.Null(SmallFile.ReadForUpdate(dangling));
        Assert.True(InTime(() => CliSettings.WriteIntTo(dangling, "MaxThreads", 4)));
        Assert.Equal(target, new FileInfo(dangling).LinkTarget);
        Assert.Equal(4, CliSettings.ReadIntFrom(target, "MaxThreads", 0));

        // 先のフォルダも無いリンク: 書けないが、待たない・落ちない
        string nowhere = Path.Combine(d, "nowhere.json");
        File.CreateSymbolicLink(nowhere, Path.Combine(d, "no-such-dir", "x.json"));
        Assert.False(InTime(() => CliSettings.WriteIntTo(nowhere, "MaxThreads", 4)));
        Assert.NotNull(new FileInfo(nowhere).LinkTarget);

        // リンクの輪: 「あるが読めない」。読まない・書かない
        string a = Path.Combine(d, "loop-a.json"), b = Path.Combine(d, "loop-b.json");
        File.CreateSymbolicLink(a, b);
        File.CreateSymbolicLink(b, a);
        Assert.Null(InTime(() => SmallFile.TryReadText(a)));
        Assert.Equal(SmallFileState.Unreadable, InTime(() => SmallFile.StateOf(a)));
        Assert.False(InTime(() => CliSettings.WriteIntTo(a, "MaxThreads", 4)));
        Assert.True(InTime(() => { try { SmallFile.WriteText(a, "x"); return false; } catch (IOException) { return true; } }));
        Assert.NotNull(new FileInfo(a).LinkTarget);
        Assert.NotNull(new FileInfo(b).LinkTarget);

        if (!CanTestPermissions) return;
        // リンク先のフォルダに書けない（ファイルは書ける）: 別名を作れないので、今あるファイルに直接書く。リンクも中身のほかのキーも残る
        string ro = Path.Combine(d, "ro");
        Directory.CreateDirectory(ro);
        string inRo = Path.Combine(ro, "settings.json");
        File.WriteAllText(inRo, Three);
        string toRo = Path.Combine(d, "to-ro.json");
        File.CreateSymbolicLink(toRo, inRo);
        File.SetUnixFileMode(ro, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            Assert.True(InTime(() => CliSettings.WriteIntTo(toRo, "MaxThreads", 4)));
            Assert.Equal("en", CliSettings.ReadStringFrom(inRo, "Language"));
            Assert.Equal(4, CliSettings.ReadIntFrom(inRo, "MaxThreads", 0));
            Assert.Equal(inRo, new FileInfo(toRo).LinkTarget);
            // リンク先が読めない: 書かない・元のまま
            File.SetUnixFileMode(ro, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            string before = File.ReadAllText(inRo);
            File.SetUnixFileMode(inRo, UnixFileMode.None);
            Assert.False(InTime(() => CliSettings.WriteIntTo(toRo, "MaxThreads", 9)));
            File.SetUnixFileMode(inRo, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Assert.Equal(before, File.ReadAllText(inRo));
        }
        finally
        {
            File.SetUnixFileMode(ro, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if (File.Exists(inRo)) File.SetUnixFileMode(inRo, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    // ── 壊れた JSON は写して残してから書く（指示-20261210-32・外部からの指摘）──

    [Fact]
    public void 読めるが壊れたJSONは書く前にcorruptへ写して残す_元のバイトのまま()
    {
        string d = NewDir();
        string p = Path.Combine(d, "settings.json");
        byte[] bad = "{\"Language\":"u8.ToArray();
        File.WriteAllBytes(p, bad);
        string? got = null;
        void On(string a, string b) { if (a == p) got = b; }
        SmallFile.CorruptKept += On;
        try
        {
            string? kept = SmallFile.WriteJson(p, "{\"Language\":\"en\"}");
            Assert.NotNull(kept);
            Assert.Equal(kept, got);
            Assert.StartsWith(p + ".corrupt-", kept);
            Assert.Equal(bad, File.ReadAllBytes(kept!));                      // 元のバイトのまま
            Assert.Equal("{\"Language\":\"en\"}", File.ReadAllText(p));
            if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(kept!));
            // 次の保存（もう読める）では写さない
            Assert.Null(SmallFile.WriteJson(p, "{\"Language\":\"ja\"}"));
            Assert.Single(Directory.GetFiles(d, "settings.json.corrupt-*"));
            // 同じ秒にもう一度壊れても、前の写しを上書きしない
            File.WriteAllBytes(p, "x"u8.ToArray());
            string? k2 = SmallFile.WriteJson(p, "{}");
            File.WriteAllBytes(p, "y"u8.ToArray());
            string? k3 = SmallFile.WriteJson(p, "{}");
            Assert.Equal(3, new[] { kept, k2, k3 }.Distinct().Count());
            Assert.Equal("y", File.ReadAllText(k3!));
        }
        finally { SmallFile.CorruptKept -= On; }
    }

    [Fact]
    public void 正しいJSON_無いファイルでは写さない_読めないファイルには書かない()
    {
        string d = NewDir();
        string p = Path.Combine(d, "a.json");
        Assert.Null(SmallFile.WriteJson(p, "{\"a\":1}"));                     // 無い → 作る
        Assert.Null(SmallFile.WriteJson(p, "{\"a\":2}"));                     // 正しい → 写さない
        File.WriteAllText(p, "﻿// c\n{\"a\":3,}\n");
        Assert.Null(SmallFile.WriteJson(p, "{\"a\":4}"));                     // BOM・コメント・末尾のカンマは読める物とする
        Assert.Empty(Directory.GetFiles(d, "*.corrupt-*"));
        Assert.True(SmallFile.IsJson("[1,2]"u8));
        Assert.True(SmallFile.IsJson(" \"s\" \n"u8));
        Assert.False(SmallFile.IsJson(""u8));
        Assert.False(SmallFile.IsJson("   "u8));
        Assert.False(SmallFile.IsJson("{\"a\":"u8));
        Assert.False(SmallFile.IsJson("{} {}"u8));
        Assert.False(SmallFile.IsJson("{\"a\":1} x"u8));
        if (!OperatingSystem.IsWindows() && !Environment.IsPrivilegedProcess)
        {
            File.WriteAllText(p, "{\"a\":");
            File.SetUnixFileMode(p, UnixFileMode.None);
            try
            {
                Assert.Throws<IOException>(() => SmallFile.WriteJson(p, "{}"));   // 読めない物は今までどおり書かない
                Assert.Empty(Directory.GetFiles(d, "*.corrupt-*"));
            }
            finally { File.SetUnixFileMode(p, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
            Assert.Equal("{\"a\":", File.ReadAllText(p));
        }
    }

    [Fact]
    public void 読み込みに失敗した印のあるファイルは_JSONとして読めても写して残す_印は書けたら消える()
    {
        // 指示-20261211-10: 型の違う JSON（{"Language":1} など）は JSON としては読めるので、印が無いと写されなかった
        string d = NewDir();
        string p = Path.Combine(d, "settings.json");
        byte[] typed = "{\"Language\":1}"u8.ToArray();
        File.WriteAllBytes(p, typed);
        Assert.Null(SmallFile.WriteJson(p, "{}"));                                // 印なし → 写さない（今までどおり）
        File.WriteAllBytes(p, typed);
        SmallFile.MarkUnloadable(Path.Combine(d, ".", "settings.json"));          // 道の書き方が違っても同じ物
        Assert.True(SmallFile.IsMarkedUnloadable(p));
        string? kept = SmallFile.WriteJson(p, "{\"Language\":\"en\"}");
        Assert.NotNull(kept);
        Assert.Equal(typed, File.ReadAllBytes(kept!));
        Assert.False(SmallFile.IsMarkedUnloadable(p));
        Assert.Null(SmallFile.WriteJson(p, "{}"));                                // 印は消えた
        Assert.Single(Directory.GetFiles(d, "*.corrupt-*"));
        // keepAnyway でも同じ
        File.WriteAllBytes(p, "null"u8.ToArray());
        Assert.Equal("null", File.ReadAllText(SmallFile.WriteJson(p, "{}", keepAnyway: true)!));
        // 印があっても、無いファイルなら写す物は無い
        string q = Path.Combine(d, "none.json");
        SmallFile.MarkUnloadable(q);
        Assert.Null(SmallFile.WriteJson(q, "{}"));
        Assert.False(SmallFile.IsMarkedUnloadable(q));
    }

    [Fact]
    public void CLIの設定は形の違うJSONに書かない()
    {
        string d = NewDir();
        string p = Path.Combine(d, "settings.json");
        foreach (var s in new[] { "[1]", "null", "\"x\"" })
        {
            File.WriteAllText(p, s);
            Assert.False(UwView.Core.Cli.CliSettings.WriteIntTo(p, "A", 1));
            Assert.Equal(s, File.ReadAllText(p));
        }
        File.WriteAllText(p, "{\"Language\":1,\"B\":[2]}");
        Assert.True(UwView.Core.Cli.CliSettings.WriteIntTo(p, "A", 1));           // 型の違う値があっても、ほかのキーは残る
        Assert.Contains("\"B\"", File.ReadAllText(p));
    }
}
