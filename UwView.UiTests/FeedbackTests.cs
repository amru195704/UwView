// 「改善提案」ボタンの共通の部品（Feedback.cs・FeedbackWindow.cs の流れ・CrashLog.cs との組み合わせ）の試験。
// Uw シリーズの画面のアプリで同じ物を使う。違うのは先頭の using・名前空間と、製品名（App）だけ。
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using UwView.Services;
using Xunit;

namespace UwView.UiTests;

[Collection("CrashLog")]
public class FeedbackTests
{
    private const string App = "UwView";
    private const string Page = "https://example.invalid/feedback/";   // 投稿ページの公開前の仮の値

    private static string NewFolder()
    {
        string d = Path.Combine(Path.GetTempPath(), "uw-feedback-" + Guid.NewGuid().ToString("N"), "設定 フォルダ");
        Directory.CreateDirectory(d);
        return d;
    }

    // 例外の文に、渡してはいけない語（パス・名前・住所・キーの形）を入れた作り物
    private static Exception Thrown()
    {
        try
        {
            try { throw new IOException("C:\\Users\\山田 太郎\\秘密の 図面.dxf を読めません ABCD-EFGH-JKMN-PQRS"); }
            catch (Exception e) { throw new InvalidOperationException("/Users/taro/仕事 フォルダ/顧客一覧.csv の 3 行目: 東京都千代田区", e); }
        }
        catch (Exception e) { return e; }
    }

    private static Exception Catch(Action a)
    {
        try { a(); } catch (Exception e) { return e; }
        throw new InvalidOperationException("投げなかった");
    }

    private static void Deep(int n) { if (n <= 0) throw new FormatException("深い所 山田"); Deep(n - 1); }

    /// <summary>CrashLog と同じ順で書く: crash.log に 1 件足し、続けて要約を書く。crash.log の道を返す。</summary>
    private static string Save(string dir, Exception? ex, string where = "画面のスレッド", string version = "3.1.2")
    {
        string log = Path.Combine(dir, "crash.log");
        if (Feedback.IsCrashWhere(where)) Feedback.ForgetSummary(log);
        File.AppendAllText(log, $"=== 2026-12-26 22:10:05.123 +09:00 {App} {version} (Darwin Arm64)\n場所: {where}\n{ex}\n\n");
        Feedback.SaveSummary(log, App, version, where, ex);
        return log;
    }

    private static string SummaryPath(string dir) => Path.Combine(dir, Feedback.SummaryFileName);

    // ── 端末番号 ─────────────────────────────────────────

    [Fact]
    public void 端末番号は製品名と読み違えにくい字の乱数で作り保存して使い続ける()
    {
        string dir = NewFolder();
        string id = Feedback.DeviceNumber(dir, App);
        Assert.Matches("^" + App + "-[23456789ABCDEFGHJKMNPQRSTUVWXYZ]{4}-[23456789ABCDEFGHJKMNPQRSTUVWXYZ]{4}$", id);
        Assert.DoesNotContain(id[(App.Length + 1)..], c => "0O1IL".Contains(c));
        Assert.Equal(id, Feedback.DeviceNumber(dir, App));
        Assert.Equal(id, File.ReadAllText(Path.Combine(dir, Feedback.IdFileName)).Trim());
        // 機械名・ユーザー名は入れない
        Assert.DoesNotContain(Environment.MachineName, id, StringComparison.OrdinalIgnoreCase);
        if (Environment.UserName.Length >= 3) Assert.DoesNotContain(Environment.UserName, id, StringComparison.OrdinalIgnoreCase);
        // 1,000 個作っても字は決まった物だけ
        for (int i = 0; i < 1000; i++) Assert.True(Feedback.IsDeviceNumber(App, Feedback.NewDeviceNumber(App)));
    }

    [Fact]
    public void 端末番号はライセンスのdevice_idと別でそこから計算しない()
    {
        // 同じ device-id（作り物）を置いた 2 つのフォルダで、違う番号になる（device-id から計算していれば同じになる）
        const string fakeDeviceId = "0123456789abcdef0123456789abcdef";
        string a = NewFolder(), b = NewFolder();
        File.WriteAllText(Path.Combine(a, "device-id"), fakeDeviceId);
        File.WriteAllText(Path.Combine(b, "device-id"), fakeDeviceId);
        string ia = Feedback.DeviceNumber(a, App), ib = Feedback.DeviceNumber(b, App);
        Assert.NotEqual(ia, ib);
        Assert.Equal(fakeDeviceId, File.ReadAllText(Path.Combine(a, "device-id")));   // device-id は書き換えない
        Assert.NotEqual("device-id", Feedback.IdFileName);
        foreach (string id in new[] { ia, ib })
            for (int i = 0; i + 4 <= fakeDeviceId.Length; i++)
                Assert.DoesNotContain(fakeDeviceId.Substring(i, 4), id, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void 端末番号を保存できなくても番号を返し形の違う保存は作り直す()
    {
        string dir = NewFolder();
        string blocked = Path.Combine(dir, "ファイル");
        File.WriteAllText(blocked, "x");   // フォルダの代わりにファイルがある → 保存できない
        Assert.True(Feedback.IsDeviceNumber(App, Feedback.DeviceNumber(blocked, App)));
        Assert.True(Feedback.IsDeviceNumber(App, Feedback.DeviceNumber(null, App)));
        File.WriteAllText(Path.Combine(dir, Feedback.IdFileName), "壊れた中身");
        string id = Feedback.DeviceNumber(dir, App);
        Assert.True(Feedback.IsDeviceNumber(App, id));
        Assert.Equal(id, File.ReadAllText(Path.Combine(dir, Feedback.IdFileName)).Trim());
    }

    /// <summary>アプリを起動し直したことにする（この起動の間に返した番号の控えを消す）。</summary>
    internal static void Restart()
        => ((System.Collections.IDictionary)typeof(Feedback).GetField("Given", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!).Clear();

    private static string IdOf(FeedbackContext c) => System.Text.RegularExpressions.Regex.Match(FeedbackFlow.Prepare(c).PlainUrl, "&id=([A-Za-z0-9-]+)").Groups[1].Value;

    [Fact]
    public void についてに出す1行は改善提案で渡す番号と同じ()
    {
        string dir = NewFolder();
        string file = Path.Combine(dir, Feedback.IdFileName);
        // 番号が無い → 作って保存する
        string line = Feedback.DeviceLine(dir, App, true);
        string id = File.ReadAllText(file).Trim();
        Assert.True(Feedback.IsDeviceNumber(App, id));
        Assert.Equal("端末番号: " + id, line);
        Assert.Equal("Device number: " + id, Feedback.DeviceLine(dir, App, false));
        var ctx = new FeedbackContext(App, "3.1.2", null, dir, null, true);
        Assert.Equal(id, IdOf(ctx));
        // 番号がある → 起動し直しても変えない。ファイルも書き換えない
        File.WriteAllText(file, "  " + id + "\r\n\r\n");
        Restart();
        Assert.Equal("端末番号: " + id, Feedback.DeviceLine(dir, App, true));
        Assert.Equal(id, IdOf(ctx));
        Assert.Equal("  " + id + "\r\n\r\n", File.ReadAllText(file));
        // 形が違う（空・別の製品・読み違えやすい字）→ 作り直して保存し、両方で同じ番号を使う
        foreach (string bad in new[] { "", "壊れた中身", "Other-2345-6789", App + "-0O1I-2345", App + "-2345-6789-ABCD" })
        {
            File.WriteAllText(file, bad);
            Restart();
            string made = Feedback.DeviceLine(dir, App, true)["端末番号: ".Length..];
            Assert.True(Feedback.IsDeviceNumber(App, made));
            Assert.Equal(made, File.ReadAllText(file).Trim());
            Assert.Equal(made, IdOf(ctx));
        }
    }

    [Fact]
    public void 端末番号を保存できない間も同じ起動では同じ番号で保存できるようになれば保存する()
    {
        string dir = NewFolder();
        string blocked = Path.Combine(dir, "ファイル");
        File.WriteAllText(blocked, "x");   // フォルダの代わりにファイルがある → 保存できない
        foreach (string? folder in new[] { blocked, null })
        {
            var ctx = new FeedbackContext(App, "3.1.2", null, folder, null, false);
            string id = Feedback.DeviceLine(folder, App, false)["Device number: ".Length..];
            Assert.True(Feedback.IsDeviceNumber(App, id));
            Assert.Equal(id, IdOf(ctx));
            Assert.Equal("端末番号: " + id, Feedback.DeviceLine(folder, App, true));
            // 先に「改善提案」を押しても同じ
            Restart();
            string first = IdOf(ctx);
            Assert.Equal("端末番号: " + first, Feedback.DeviceLine(folder, App, true));
        }
        // 後から保存できるようになった → 見せた番号を保存し、起動し直しても使う
        string shown = Feedback.DeviceNumber(blocked, App);
        File.Delete(blocked);
        Assert.Equal(shown, Feedback.DeviceNumber(blocked, App));
        Assert.Equal(shown, File.ReadAllText(Path.Combine(blocked, Feedback.IdFileName)).Trim());
        Restart();
        Assert.Equal(shown, Feedback.DeviceNumber(blocked, App));
        // 開いている間にファイルが消えても、見せた番号のまま保存し直す
        File.Delete(Path.Combine(blocked, Feedback.IdFileName));
        Assert.Equal(shown, Feedback.DeviceNumber(blocked, App));
        Assert.Equal(shown, File.ReadAllText(Path.Combine(blocked, Feedback.IdFileName)).Trim());
    }

    // ── 伏せる ──────────────────────────────────────────

    [Theory]
    [InlineData("at X() in /Users/taro/My Docs/a.cs", "taro")]
    [InlineData(@"開けない C:\Users\山田 太郎\仕事 用\図面.dxf", "山田")]
    [InlineData(@"\\server\share\秘密\a.txt", "秘密")]
    [InlineData("/home/hanako/データ/x y.csv", "hanako")]
    [InlineData("/Volumes/外付け/案件 A/b.txt", "案件")]
    [InlineData("~/Documents/x.txt", "Documents")]
    [InlineData("key UVG-ABCD-EFGH-JKMN-PQRS end", "ABCD")]
    [InlineData("token a1b2c3d4e5f6g7h8i9j0k1l2 end", "a1b2c3d4")]
    [InlineData("mail taro.yamada@example.co.jp end", "taro.yamada")]
    public void パス_キー_メールを伏せる(string input, string secret)
    {
        string m = Feedback.Mask(input);
        Assert.DoesNotContain(secret, m);
    }

    [Fact]
    public void ユーザー名を伏せ普通の名前は残す()
    {
        string user = Environment.UserName;
        if (user.Length < 2) return;
        string m = Feedback.Mask($"at Foo.{user}Bar() for {user} done");
        Assert.Contains("<user>", m);
        Assert.Contains($"Foo.{user}Bar()", m);   // 名前の一部としては替えない
        Assert.Equal("at System.IO.File.ReadAllText(String path)", Feedback.Mask("at System.IO.File.ReadAllText(String path)"));
    }

    // ── クラッシュの記録の要約 ──────────────────────────────────

    [Fact]
    public void 要約は例外の文を入れず型とスタックだけ()
    {
        string dir = NewFolder();
        string log = Save(dir, Thrown());
        var c = Feedback.PendingCrash(log);
        Assert.NotNull(c);
        foreach (var text in new[] { c!.Summary, c.Full })
        {
            Assert.Matches(@"^time: \d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} [+-]\d{2}:\d{2}\nversion: " + App + " 3.1.2\nwhere: UIThread\ntype: System.InvalidOperationException\ninner: System.IO.IOException\n", text);
            Assert.Contains("at " + typeof(FeedbackTests).FullName + ".Thrown() in FeedbackTests.cs:line ", text);
            Assert.Contains("--- System.IO.IOException", text);
            foreach (var secret in new[] { "読めません", "顧客一覧", "千代田区", "秘密", "山田", "taro", "仕事", "ABCD-EFGH", "/Users/", "C:\\", "Darwin" })
                Assert.DoesNotContain(secret, text);
        }
        // 要約のファイルにも例外の文を書かない
        string json = File.ReadAllText(SummaryPath(dir));
        foreach (var secret in new[] { "読めません", "顧客一覧", "山田", "taro", "/Users/" }) Assert.DoesNotContain(secret, json);
    }

    [Fact]
    public void スタックの行は決まった形だけを通しファイルはファイル名だけにする()
    {
        Assert.Equal("at Foo.Bar() in Foo.cs:line 42", Feedback.CleanFrame("   at Foo.Bar() in /Users/taro/src/私の フォルダ/Foo.cs:line 42"));
        Assert.Equal("at Baz.Q(String, Int32&) in x.cs:line 7", Feedback.CleanFrame("at Baz.Q(String, Int32&) in C:\\Users\\山田 太郎\\src\\x.cs:line 7"));
        Assert.Equal("at A.B`1.<M>b__0_0(List`1 items, Int32[] n)", Feedback.CleanFrame("at A.B`1.<M>b__0_0(List`1 items, Int32[] n)"));
        Assert.Equal("at System.Linq.Enumerable.Select[TSource,TResult](IEnumerable`1 source)", Feedback.CleanFrame("   at System.Linq.Enumerable.Select[TSource,TResult](IEnumerable`1 source)"));
        Assert.Equal("at Foo.Bar()", Feedback.CleanFrame("at Foo.Bar() in /x/顧客一覧.cs:line 1"));   // 決まりに合わないファイル名は付けない
        foreach (var bad in new[] { "at 14:00 顧客 山田 太郎 さんの請求書を開いた時", "at 太郎 secret)", "---> Customer: John Smith", "=== 2026-12-26 10:00:00 +09:00 顧客",
                                    "at Foo.Bar(String path = /Users/taro)", "SecretType: hidden", "at Foo.山田()", "", null })
            Assert.Null(Feedback.CleanFrame(bad));
    }

    // 例外の文の 2 行目以後が「at 」「---> 」「=== 」で始まるときなど、文が要約に紛れ込みやすい形

    private sealed class LeakyException : Exception
    {
        public LeakyException() : base("x\nat 顧客 山田 太郎()") { }
        public override string StackTrace => "   at 顧客.山田 太郎()\n   at Ok.M() in /Users/taro/a.cs:line 3";
        public override string ToString() => "LeakyException: 顧客 山田 太郎\n" + StackTrace;
    }

    [Theory]
    [InlineData("例1")]   // 文の 2 行目が at で始まる
    [InlineData("例2")]   // 内側の例外の文の 2 行目が ---> で始まる
    [InlineData("例3")]   // 文の中に crash.log の見出しの形
    [InlineData("例4")]   // AggregateException の 1 行目と内側の例外
    [InlineData("例5")]   // StackTrace・ToString を書き換えた例外
    public void 例外の文の語は1つも渡らない(string which)
    {
        Exception ex = which switch
        {
            "例1" => Catch(() => throw new InvalidOperationException("読めません\nat 14:00 顧客 山田 太郎 さんの請求書を開いた時")),
            "例2" => Catch(() => throw new InvalidOperationException("x", Catch(() => throw new ArgumentException("x\n---> Customer: John Smith")))),
            "例3" => Catch(() => throw new InvalidOperationException("\n=== 2026-12-26 10:00:00 +09:00 顧客 山田太郎 (x\n場所: 契約\nSecretType: hidden")),
            "例4" => Catch(() => throw new AggregateException("(山田\nat 太郎 secret)", Catch(() => throw new IOException("顧客 John Smith")), Catch(() => throw new FormatException("\nat 契約()")))),
            _ => Catch(() => throw new LeakyException()),
        };
        string dir = NewFolder();
        string log = Save(dir, ex);
        var c = Feedback.PendingCrash(log);
        Assert.NotNull(c);
        var u = Feedback.BuildUrl(Page, App, "3.1.2", "macOS", App + "-7K3F-92QD", c!.Summary);
        string passed = Uri.UnescapeDataString(u.Url[(u.Url.IndexOf("&crash=", StringComparison.Ordinal) + 7)..]);
        foreach (var text in new[] { c.Summary, c.Full, passed, File.ReadAllText(SummaryPath(dir)) })
            foreach (var bad in new[] { "山田", "太郎", "顧客", "請求書", "14:00", "John", "Smith", "Customer", "SecretType", "hidden", "契約", "secret", "読めません", "/Users/" })
                Assert.DoesNotContain(bad, text);
        Assert.Contains("version: " + App + " 3.1.2\n", c.Summary);   // 文の中の見出しの形に替わらない
        Assert.Contains("type: " + ex.GetType().FullName!.Split('[')[0] + "\n", c.Summary);
        if (which == "例4")
        {
            Assert.Contains("inner: System.IO.IOException", c.Summary);   // AggregateException は InnerExceptions も型だけ
            Assert.Contains("inner: System.FormatException", c.Summary);
        }
    }

    [Fact]
    public void 要約のファイルが書き換えられても決まった形に合わない物は捨てる()
    {
        string dir = NewFolder();
        string log = Save(dir, Thrown());
        string path = SummaryPath(dir);
        string good = File.ReadAllText(path);
        void Put(string json) => File.WriteAllText(path, json);
        var node = System.Text.Json.Nodes.JsonNode.Parse(good)!;

        // スタックの行に文を入れる → その行だけ捨てる
        var n1 = node.DeepClone();
        n1["Stacks"]![0]!["Frames"]!.AsArray().Insert(0, "at 14:00 顧客 山田 太郎 さん");
        n1["Stacks"]![0]!["Frames"]!.AsArray().Insert(0, "at Foo.Bar() in /Users/taro/顧客.cs:line 1");
        Put(n1.ToJsonString());
        var c1 = Feedback.PendingCrash(log)!;
        Assert.DoesNotContain("顧客", c1.Full);
        Assert.DoesNotContain("山田", c1.Full);
        Assert.Contains("type: System.InvalidOperationException", c1.Summary);

        // 内側の型に文を入れる → その型だけ捨てる
        var n2 = node.DeepClone();
        n2["Inner"]!.AsArray().Add("Customer: John Smith");
        n2["Stacks"]!.AsArray().Add(new System.Text.Json.Nodes.JsonObject { ["Type"] = "顧客 山田", ["Frames"] = new System.Text.Json.Nodes.JsonArray("at A.B()") });
        Put(n2.ToJsonString());
        var c2 = Feedback.PendingCrash(log)!;
        Assert.DoesNotContain("John", c2.Full);
        Assert.DoesNotContain("顧客", c2.Full);

        // 場所・版の形が違う → Other・決まりの字だけ
        var n3 = node.DeepClone();
        n3["Where"] = "顧客 山田";
        n3["Version"] = "3.1.2 顧客 山田";
        Put(n3.ToJsonString());
        var c3 = Feedback.PendingCrash(log)!;
        Assert.Contains("where: Other\n", c3.Summary);
        Assert.DoesNotContain("山田", c3.Summary);

        // 外側の型・時刻・製品名・印の形が違う → 要約を出さない
        foreach (var (key, value) in new[] { ("Type", "顧客 山田"), ("Time", "昨日 山田"), ("App", "顧客 山田"), ("Mark", "abc"), ("Format", "1") })
        {
            var n = node.DeepClone();
            n[key] = key == "Format" ? System.Text.Json.Nodes.JsonValue.Create(1) : System.Text.Json.Nodes.JsonValue.Create(value);
            Put(n.ToJsonString());
            Assert.Null(Feedback.PendingCrash(log));
        }
        // 壊れた JSON・空・別の物
        foreach (var bad in new[] { "", "{", "[]", "null", "{\"Format\":1}", new string('x', 300_000) })
        {
            Put(bad);
            Assert.Null(Feedback.PendingCrash(log));
        }
        Put(good);
        Assert.NotNull(Feedback.PendingCrash(log));
    }

    [Fact]
    public void 前の版の記録だけなら渡さない()
    {
        string dir = NewFolder();
        string log = Path.Combine(dir, "crash.log");
        File.WriteAllText(log, $"=== 2026-12-25 10:00:00.000 +09:00 {App} 3.1.1 (Darwin Arm64)\n場所: 画面のスレッド\n{Thrown()}\n\n");
        Assert.Null(Feedback.PendingCrash(log));   // 要約のファイルが無い
    }

    [Fact]
    public void 要約が書けないときも投げず一時ファイルを残さない()
    {
        if (OperatingSystem.IsWindows()) return;   // フォルダを読むだけにする試し方は mac・Linux だけ
        string dir = NewFolder();
        string log = Save(dir, Thrown());
        var mode = File.GetUnixFileMode(dir);
        File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            Feedback.ForgetSummary(log);                                                          // 投げない
            Feedback.SaveSummary(log, App, "3.1.2", "画面のスレッド", new FormatException("顧客"));   // 投げない
            // 消せない・書けないときは前の要約が残る（それも本当のクラッシュ。窓に時刻が出る）
            Assert.Contains("type: System.InvalidOperationException", Feedback.PendingCrash(log)!.Summary);
        }
        finally { File.SetUnixFileMode(dir, mode); }
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }

    [Fact]
    public void 要約は一時ファイルに書いてから置き換える()
    {
        string dir = NewFolder();
        Save(dir, Thrown());
        string first = File.ReadAllText(SummaryPath(dir));
        string log = Save(dir, new FormatException("次"), "画面の起動・実行中");
        Assert.NotEqual(first, File.ReadAllText(SummaryPath(dir)));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        var c = Feedback.PendingCrash(log)!;
        Assert.Contains("where: Run\ntype: System.FormatException", c.Summary);   // 新しい 1 件だけ
        Assert.DoesNotContain("InvalidOperationException", c.Full);
    }

    // ── 投稿ページの決まり（合わない値はページが捨てる） ─────────────────────

    private const string IdRule = "^" + App + "-[2-9A-HJKMNP-Z]{4}-[2-9A-HJKMNP-Z]{4}$";
    private const string VerRule = @"^[0-9][A-Za-z0-9 .()+_-]{0,39}$";
    private const string OsRule = @"^[A-Za-z][A-Za-z0-9 .,;:()/+_-]{0,79}$";
    private const string WhereRule = @"^[A-Za-z0-9._-]{1,40}$";

    [Fact]
    public void 渡す値はページの決まりに合う()
    {
        string dir = NewFolder();
        Assert.Matches(IdRule, Feedback.DeviceNumber(dir, App));
        for (int i = 0; i < 1000; i++) Assert.Matches(IdRule, Feedback.NewDeviceNumber(App));
        Assert.Matches(OsRule, Feedback.OsText());
        Assert.Matches(VerRule, Feedback.VersionText("3.1.2", "26.12.26.10"));
        Assert.Matches(VerRule, Feedback.VersionText("3.1.2", null));
        // 決まりに無い字・長すぎる値は整える
        Assert.Equal("3.1.2 26.12.26.10", Feedback.CleanVer("3.1.2（ビルド 26.12.26.10）"));
        Assert.Matches(VerRule, Feedback.CleanVer("3.1.2+abcdef0123456789abcdef0123456789abcdef0123456789"));
        Assert.Equal("0", Feedback.CleanVer("版なし"));
        Assert.Matches(OsRule, Feedback.CleanOs("Linux 6.8.0-49-generic #49-Ubuntu SMP PREEMPT_DYNAMIC 日本語 " + new string('x', 200)));
        Assert.Matches(OsRule, Feedback.CleanOs("10.0.26100"));
        Assert.Matches(OsRule, Feedback.CleanOs("ｍａｃＯＳ"));
        // 受け止めた場所は英数字の短い名前
        foreach (var w in new[] { "AppDomain.UnhandledException（このあと落ちる）", "AppDomain.UnhandledException", "TaskScheduler.UnobservedTaskException",
                                  "画面のスレッド（終了の処理）", "画面のスレッド", "終了の処理", "終了の処理（設定の保存）", "画面の起動・実行中",
                                  "起動時のライセンスの確かめ直し", "LicenseStore.ReplaceIfPresent", "知らない場所" })
            Assert.Matches(WhereRule, Feedback.WhereName(w));
        Assert.Equal("UIThread", Feedback.WhereName("画面のスレッド"));
        Assert.Equal("AppDomain-fatal", Feedback.WhereName("AppDomain.UnhandledException（このあと落ちる）"));
        Assert.Equal("Other", Feedback.WhereName("知らない場所"));
        // crash は 4,000 字まで（URL の長さを大きくしても）
        string longCrash = "time: 2026-12-26 12:00:00 +09:00\nversion: " + App + " 3.1.2\nwhere: UIThread\ntype: System.FormatException"
                         + string.Concat(Enumerable.Range(1, 2000).Select(i => $"\nat N.C.M{i}()"));
        var u = Feedback.BuildUrl(Page, App, "3.1.2", "macOS", App + "-7K3F-92QD", longCrash, maxLength: 100_000);
        Assert.NotNull(u.CrashIncluded);
        Assert.True(u.CrashIncluded!.Length <= Feedback.MaxCrashLength, $"長さ {u.CrashIncluded.Length}");
    }

    [Fact]
    public void crashにファイルのパスと例外の文とユーザー名が入らない()
    {
        string user = Environment.UserName.Length >= 3 ? Environment.UserName : "hanako";
        var ex = Catch(() =>
        {
            try { throw new FileNotFoundException($"/Users/{user}/顧客一覧.csv が見つかりません（{user}@example.com）", $"/Users/{user}/顧客一覧.csv"); }
            catch (Exception e) { throw new InvalidOperationException($"C:\\Users\\{user}\\図面 1.dxf の 3 行目: 東京都千代田区 {user}\nat /home/{user}/x y/Baz.cs", e); }
        });
        string dir = NewFolder();
        string log = Save(dir, ex);
        var c = Feedback.PendingCrash(log)!;
        var u = Feedback.BuildUrl(Page, App, "3.1.2", "macOS", App + "-7K3F-92QD", c.Summary);
        string passed = Uri.UnescapeDataString(u.Url[(u.Url.IndexOf("&crash=", StringComparison.Ordinal) + 7)..]);
        foreach (var text in new[] { c.Summary, c.Full, passed })
        {
            Assert.DoesNotContain(user, text, StringComparison.OrdinalIgnoreCase);
            foreach (var bad in new[] { "/Users/", "/home/", "C:\\", "顧客一覧", "図面", "千代田区", "見つかりません", "example.com", "Baz.cs", "x y" })
                Assert.DoesNotContain(bad, text);
            Assert.Contains("type: System.InvalidOperationException", text);
            Assert.Contains("inner: System.IO.FileNotFoundException", text);
        }
    }

    [Fact]
    public void 版に空白や日本語のある製品も決まりの形にする()
    {
        string dir = NewFolder();
        string log = Save(dir, Thrown(), version: "3.1.2（ビルド 26.12.26.10）");
        var c = Feedback.PendingCrash(log)!;
        Assert.Contains("version: " + App + " 3.1.2 26.12.26.10\n", c.Summary);
    }

    [Fact]
    public void 要約は新しい1件だけでスタックは上の方だけ()
    {
        string dir = NewFolder();
        Save(dir, new FormatException("古い"), "終了の処理");
        string log = Save(dir, Catch(() => Deep(60)), "画面の起動・実行中");
        var c = Feedback.PendingCrash(log)!;
        Assert.Contains("where: Run\ntype: System.FormatException", c.Summary);
        Assert.True(c.Summary.Split('\n').Count(l => l.StartsWith("at ")) <= Feedback.MaxFrames);
        Assert.True(c.Full.Split('\n').Count(l => l.StartsWith("at ")) > Feedback.MaxFrames);   // コピーは切らない（残す上限は 40 行）
        Assert.True(c.Full.Split('\n').Count(l => l.StartsWith("at ")) <= Feedback.MaxStoredFrames);
    }

    [Fact]
    public void 記録が無い_空_壊れているときは窓を出さない()
    {
        string dir = NewFolder();
        string path = Path.Combine(dir, "crash.log");
        Assert.Null(Feedback.PendingCrash(path));
        Assert.Null(Feedback.PendingCrash(null));
        File.WriteAllText(path, "");
        Assert.Null(Feedback.PendingCrash(path));
        File.WriteAllBytes(SummaryPath(dir), Enumerable.Range(0, 5000).Select(i => (byte)(i * 37 % 256)).ToArray());
        Assert.Null(Feedback.PendingCrash(path));
    }

    [Fact]
    public void 一MBを超えて回した記録でも新しい要約を読む()
    {
        string dir = NewFolder();
        string path = Path.Combine(dir, "crash.log");
        File.WriteAllText(path, new string('x', 1_200_000));
        File.Move(path, path + ".1");   // CrashLog は 1 MB を超えたら回す
        string log = Save(dir, Thrown());
        var c = Feedback.PendingCrash(log);
        Assert.NotNull(c);
        Assert.Contains("type: System.InvalidOperationException", c!.Summary);
    }

    [Fact]
    public void ページに渡した記録は次から出さず新しい記録はまた出す()
    {
        string dir = NewFolder();
        string path = Save(dir, Thrown());
        var c = Feedback.PendingCrash(path)!;
        Feedback.MarkPassed(path, c);
        Assert.Null(Feedback.PendingCrash(path));
        Save(dir, new FormatException("次"));
        Assert.NotNull(Feedback.PendingCrash(path));
    }

    // ── URL ─────────────────────────────────────────────

    [Fact]
    public void URLは井桁の後ろに値を付け符号化して長さに収める()
    {
        string os = Feedback.OsText();
        var plain = Feedback.BuildUrl(Page, App, "3.1.2 (build 26.12.26.10)", os, App + "-7K3F-92QD", null);
        Assert.StartsWith(Page + "#app=" + App + "&ver=3.1.2%20%28build%2026.12.26.10%29&os=", plain.Url);
        Assert.DoesNotContain("?", plain.Url);
        Assert.Null(plain.CrashIncluded);

        // 値の中の & = # は符号化する
        var odd = Feedback.BuildUrl(Page, App, "1&x=2#y", os, "id", "time: a&b=c#d\nversion: v\nwhere: w\ntype: T");
        Assert.Single(odd.Url.Split('#').Skip(1));
        Assert.Equal(5, odd.Url.Split('#')[1].Split('&').Length);

        // 長いスタックは下から切り、見出しの 4 行は残す
        string full = "time: 2026-12-26 12:00:00 +09:00\nversion: " + App + " 3.1.2\nwhere: UIThread\ntype: System.FormatException"
                    + string.Concat(Enumerable.Range(1, 400).Select(i => $"\nat Namespace.VeryLongTypeName{i}.Method{i}(String, Int32)"));
        var c = new FeedbackCrash(full, full, "0123456789abcdef");
        var u = Feedback.BuildUrl(Page, App, "3.1.2 (build 26.12.26.10)", os, App + "-7K3F-92QD", c.Full);
        Assert.True(u.Url.Length <= Feedback.MaxUrlLength, $"長さ {u.Url.Length}");
        Assert.NotNull(u.CrashIncluded);
        Assert.StartsWith("time: ", u.CrashIncluded);
        Assert.Contains("\ntype: ", u.CrashIncluded);
        string got = Uri.UnescapeDataString(u.Url[(u.Url.IndexOf("&crash=", StringComparison.Ordinal) + 7)..]);
        Assert.Equal(u.CrashIncluded, got);   // 窓で見せる文と URL に入れた文が同じ

        // 見出しだけでも収まらなければ crash を付けない
        var tiny = Feedback.BuildUrl(Page, App, "3.1.2", os, "id", c.Summary, maxLength: 150);
        Assert.Null(tiny.CrashIncluded);
        Assert.DoesNotContain("crash=", tiny.Url);
    }

    // ── 押したときの流れ ─────────────────────────────────────

    private static FeedbackContext Ctx(string dir, string? crashLog, bool ja = true)
        => new(App, "3.1.2", "26.12.26.10", dir, crashLog, ja) { };

    [Fact]
    public void 記録が無ければ窓を出さずにページを開く()
    {
        string dir = NewFolder();
        string? opened = null;
        bool asked = false;
        FeedbackFlow.ChooseForTest = _ => { asked = true; return FeedbackChoice.Cancel; };
        try
        {
            FeedbackFlow.RunAsync(null, Ctx(dir, Path.Combine(dir, "logs", "crash.log")), u => opened = u).GetAwaiter().GetResult();
        }
        finally { FeedbackFlow.ChooseForTest = null; }
        Assert.False(asked);
        Assert.NotNull(opened);
        Assert.StartsWith(Feedback.PageJa + "#app=" + App + "&", opened);
        Assert.DoesNotContain("crash=", opened);
        Assert.Contains("&id=" + Feedback.DeviceNumber(dir, App), opened);
    }

    [Theory]
    [InlineData(2, true, true)]    // FeedbackChoice.OpenWithCrash
    [InlineData(1, true, false)]   // FeedbackChoice.Open
    [InlineData(0, false, false)]  // FeedbackChoice.Cancel
    public void 記録があれば選んだとおりに開き渡したときだけ次から出さない(int choiceNo, bool opens, bool withCrash)
    {
        var choice = (FeedbackChoice)choiceNo;
        string dir = NewFolder();
        string log = Path.Combine(dir, "logs", "crash.log");
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        Save(Path.GetDirectoryName(log)!, Thrown());
        string? opened = null;
        FeedbackPlan? shown = null;
        FeedbackFlow.ChooseForTest = p => { shown = p; return choice; };
        try
        {
            FeedbackFlow.RunAsync(null, Ctx(dir, log, ja: false), u => opened = u).GetAwaiter().GetResult();
        }
        finally { FeedbackFlow.ChooseForTest = null; }
        Assert.NotNull(shown);
        Assert.Equal(opens, opened is not null);
        if (opened is not null)
        {
            Assert.StartsWith(Feedback.PageEn + "#", opened);
            Assert.Equal(withCrash, opened.Contains("&crash="));
            if (withCrash) Assert.Equal(shown!.WithCrash!.Url, opened);
        }
        Assert.Equal(withCrash, Feedback.PendingCrash(log) is null);
    }

    [Fact]
    public void CrashLogが書くと要約もできる()
    {
        string dir = NewFolder();
        string logs = Path.Combine(dir, "logs");
        CrashLog.Install(logs, App, "3.1.2");
        CrashLog.Write("画面のスレッド", Thrown());
        var c = Feedback.PendingCrash(CrashLog.FilePath);
        Assert.NotNull(c);
        Assert.Contains("version: " + App + " 3.1.2", c!.Summary);
        Assert.Contains("type: System.InvalidOperationException", c.Summary);
        Assert.Contains("inner: System.IO.IOException", c.Summary);
        Assert.DoesNotContain("顧客一覧", c.Summary);
        Assert.DoesNotContain("山田", c.Summary);
        Assert.True(File.Exists(Path.Combine(logs, Feedback.SummaryFileName)));
        Assert.Contains("where: UIThread", c.Summary);
    }

    // 落ちない記録（記録して先へ進む物・終了の処理の中の物）は要約にしない
    private static readonly string[] NotCrash =
        { "起動時のライセンスの確かめ直し", "LicenseStore.ReplaceIfPresent", "終了の処理（設定の保存）", "TaskScheduler.UnobservedTaskException", "終了の処理",
          "画面のスレッド（終了の処理）", "AppDomain.UnhandledException" };

    [Fact]
    public void 落ちる所の記録だけを要約にする()
    {
        foreach (var w in new[] { "AppDomain.UnhandledException（このあと落ちる）", "画面のスレッド", "画面の起動・実行中" })
            Assert.True(Feedback.IsCrashWhere(w), w);
        foreach (var w in NotCrash) Assert.False(Feedback.IsCrashWhere(w), w);
    }

    [Fact]
    public void 落ちない記録だけなら窓を出さない()
    {
        string dir = NewFolder();
        string logs = Path.Combine(dir, "logs");
        CrashLog.Install(logs, App, "3.1.2");
        foreach (var w in NotCrash) CrashLog.Write(w, Thrown());
        Assert.True(File.Exists(CrashLog.FilePath));   // crash.log には書く
        Assert.False(File.Exists(Path.Combine(logs, Feedback.SummaryFileName)));
        Assert.Null(Feedback.PendingCrash(CrashLog.FilePath));
    }

    [Fact]
    public void クラッシュの後に落ちない記録を書いてもクラッシュの要約を渡せる()
    {
        string dir = NewFolder();
        string logs = Path.Combine(dir, "logs");
        CrashLog.Install(logs, App, "3.1.2");
        CrashLog.Write("AppDomain.UnhandledException（このあと落ちる）", Catch(() => Deep(3)));
        foreach (var w in NotCrash) CrashLog.Write(w, Thrown());
        var c = Feedback.PendingCrash(CrashLog.FilePath);
        Assert.NotNull(c);
        Assert.Contains("where: AppDomain-fatal\ntype: System.FormatException", c!.Summary);
        Assert.DoesNotContain("InvalidOperationException", c.Full);
        // 次の落ちる記録が来れば、新しい方に替わる
        CrashLog.Write("画面のスレッド", Thrown());
        var c2 = Feedback.PendingCrash(CrashLog.FilePath)!;
        Assert.Contains("where: UIThread\ntype: System.InvalidOperationException", c2.Summary);
        // 渡した後は出ない（落ちない記録が続いても）
        Feedback.MarkPassed(CrashLog.FilePath, c2);
        CrashLog.Write("終了の処理", Thrown());
        Assert.Null(Feedback.PendingCrash(CrashLog.FilePath));
    }

    [Fact]
    public void crash_logが伸びた_回った後も渡せ_両方とも無ければ窓を出さない()
    {
        string dir = NewFolder();
        string log = Save(dir, Thrown());
        File.AppendAllText(log, new string('x', 1_100_000));   // 落ちない記録で伸びた
        Assert.NotNull(Feedback.PendingCrash(log));
        File.Move(log, log + ".1", overwrite: true);            // CrashLog は 1 MB を超えたら回す
        File.WriteAllText(log, "=== 2026-12-27 00:10:00.000 +09:00 x\n場所: 終了の処理\nSystem.FormatException: 顧客\n\n");
        Assert.NotNull(Feedback.PendingCrash(log));
        File.Delete(log);                                       // 回した方だけ残る
        Assert.NotNull(Feedback.PendingCrash(log));
        File.WriteAllText(log, "");
        File.Delete(log + ".1");                                 // 今の方だけ残る
        Assert.NotNull(Feedback.PendingCrash(log));
        File.Delete(log);                                       // 両方とも消した
        Assert.True(File.Exists(SummaryPath(dir)));
        Assert.Null(Feedback.PendingCrash(log));
    }

    [Fact]
    public void 例外の文に偽の見出しがあっても本物のクラッシュを渡せる()
    {
        string dir = NewFolder();
        string logs = Path.Combine(dir, "logs");
        CrashLog.Install(logs, App, "3.1.2");
        var ex = Catch(() => throw new InvalidOperationException("x\n=== 2026-12-26 10:00:00.000 +09:00 顧客 山田\n場所: 画面のスレッド\nSecretType: hidden\n\n"));
        CrashLog.Write("画面の起動・実行中", ex);
        CrashLog.Write("起動時のライセンスの確かめ直し", new FormatException("=== 偽\n場所: 画面のスレッド\n"));
        var c = Feedback.PendingCrash(CrashLog.FilePath);
        Assert.NotNull(c);
        Assert.Contains("where: Run\ntype: System.InvalidOperationException", c!.Summary);
        foreach (var bad in new[] { "顧客", "山田", "SecretType", "hidden", "偽" }) Assert.DoesNotContain(bad, c.Full);
    }
}
