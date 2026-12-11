using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using UwView.Services;

namespace UwView.UiTests;

/// <summary>
/// 設定を保存できないとき、黙らずに画面の帯で知らせる（検査 -04 §10-1・指示-20261209-19）。
/// 変えた値はこの起動の間は残る。保存できるようになれば知らせは消える（次の保存で LastSaveError が空に戻る）。
/// 本物の設定には触れない（UiHarness の試験用フォルダ）。
/// </summary>
public class SettingsSaveFailureTests
{
    [AvaloniaFact]
    public async Task 設定を保存できなければ帯で知らせ_値はこの起動の間残る()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess) return;
        var (w, view, _) = UiHarness.OpenMainWindow();
        string path = AppSettings.FilePath;
        var mode = File.GetUnixFileMode(path);
        try
        {
            var settings = AppSettingsRef.Current;
            settings.SearchMaxHits = 12345;
            File.SetUnixFileMode(path, UnixFileMode.None);          // あるが読めない設定（書けば元の設定を失うので書かない）
            await Task.Run(settings.Save);                          // 画面のスレッドでない所から保存しても落ちない
            Dispatcher.UIThread.RunJobs();

            Assert.NotNull(AppSettings.LastSaveError);
            Assert.Contains("設定を保存できませんでした", view.ChangeBannerShown);
            Assert.Contains(path, view.ChangeBannerShown);
            Assert.Equal(12345, AppSettingsRef.Current.SearchMaxHits);   // 変えた値は残る

            File.SetUnixFileMode(path, mode);
            settings.Save();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(AppSettings.LastSaveError);                 // 保存できれば失敗の印は消える
            Assert.Equal("", view.ChangeBannerShown);               // 帯も閉じる（検査 -20 B-2）
            Assert.Contains("12345", File.ReadAllText(path));
        }
        finally
        {
            File.SetUnixFileMode(path, mode);
            w.Close();
        }

        // 閉じた画面には届かない（別のスレッドから閉じた画面を触って落ちない）
        File.SetUnixFileMode(path, UnixFileMode.None);
        try
        {
            await Task.Run(AppSettingsRef.Current.Save);
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(AppSettings.LastSaveError);
        }
        finally
        {
            File.SetUnixFileMode(path, mode);
            AppSettingsRef.Current.Save();
        }
    }

    [AvaloniaFact]
    public async Task 英語の画面では英語で知らせる()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess) return;
        var (w, view, _) = UiHarness.OpenMainWindow();
        UwView.Localization.Localizer.Instance.SetLanguage("en");
        string path = AppSettings.FilePath;
        var mode = File.GetUnixFileMode(path);
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.None);
            await Task.Run(AppSettingsRef.Current.Save);
            Dispatcher.UIThread.RunJobs();
            Assert.StartsWith("Could not save the settings", view.ChangeBannerShown);
            Assert.DoesNotContain("..", view.ChangeBannerShown);    // 理由の終わりの「.」と句点が重ならない（検査 -20 の気づき 1）
        }
        finally
        {
            File.SetUnixFileMode(path, mode);
            UwView.Localization.Localizer.Instance.SetLanguage("ja");
            AppSettingsRef.Current.Save();
            w.Close();
        }
    }

    [AvaloniaFact]
    public void 壊れた設定は既定で上書きせず_写して残し_帯で知らせる()
    {
        // 外部からの指摘・指示-20261210-32: settings.json が JSON として壊れていると既定で動き、次の保存で既定が元を上書きして履歴などが消えた
        var (w, view, _) = UiHarness.OpenMainWindow();
        string path = AppSettings.FilePath;
        string dir = Path.GetDirectoryName(path)!;
        AppSettingsRef.Current.Save();
        string orig = File.ReadAllText(path);
        string[] Kept() => Directory.GetFiles(dir, "settings.json.corrupt-*");
        foreach (var f in Kept()) File.Delete(f);
        byte[] bad = "{\"Language\":"u8.ToArray();
        try
        {
            UwView.Localization.Localizer.Instance.SetLanguage("ja");
            File.WriteAllBytes(path, bad);
            var loaded = AppSettings.Load();                       // 読めないので既定
            loaded.Save();                                         // 起動のときの保存と同じ
            Assert.NotNull(AppSettings.LastCorruptKept);
            view.ShowSettingsSaveState();                          // この画面で受け取る（知らせは 1 回だけなので、ほかの試験が残した画面に取られないように）
            Dispatcher.UIThread.RunJobs();
            var kept = Assert.Single(Kept());
            Assert.Equal(bad, File.ReadAllBytes(kept));            // 元のバイトが残る
            Assert.True(UwView.Core.SmallFile.IsJson(File.ReadAllBytes(path)));
            Assert.Contains("設定ファイルが壊れていて", view.ChangeBannerShown);
            Assert.Contains(kept, view.ChangeBannerShown);
            Assert.Null(AppSettings.LastCorruptKept);              // 知らせは 1 回
            loaded.Save();
            Dispatcher.UIThread.RunJobs();
            Assert.Single(Kept());                                 // もう読めるので写さない
        }
        finally
        {
            File.WriteAllText(path, orig);
            foreach (var f in Kept()) File.Delete(f);
            w.Close();
        }
    }

    [AvaloniaFact]
    public void 型の違う設定とnullも既定で上書きせず_写して残す()
    {
        // 指示-20261211-10（GeoApl開発課の気づき）: JSON としては読めるが設定として読めない物は、前の直しでは写さずに上書きした
        var (w, view, _) = UiHarness.OpenMainWindow();
        string path = AppSettings.FilePath;
        string dir = Path.GetDirectoryName(path)!;
        AppSettingsRef.Current.Save();
        string orig = File.ReadAllText(path);
        string[] Kept() => Directory.GetFiles(dir, "settings.json.corrupt-*");
        foreach (var f in Kept()) File.Delete(f);
        try
        {
            int n = 0;
            foreach (var text in new[] { "{\"SearchMaxHits\":\"abc\"}", "null", "[1,2]", "{\"Language\":1}" })
            {
                byte[] bad = System.Text.Encoding.UTF8.GetBytes(text);
                File.WriteAllBytes(path, bad);
                var loaded = AppSettings.Load();
                loaded.Save();
                n++;
                var kept = Kept();
                Assert.Equal(n, kept.Length);
                Assert.Contains(kept, k => File.ReadAllBytes(k).AsSpan().SequenceEqual(bad));
                Assert.False(UwView.Core.SmallFile.IsMarkedUnloadable(path));
                loaded.Save();
                Assert.Equal(n, Kept().Length);                    // 2 回目は写さない
                AppSettings.TakeCorruptKept();
                System.Threading.Thread.Sleep(1100);               // 名前の秒を変える（同じ秒でも -2 が付くが、並びを分かりやすく）
            }
        }
        finally
        {
            File.WriteAllText(path, orig);
            foreach (var f in Kept()) File.Delete(f);
            AppSettings.TakeCorruptKept();
            w.Close();
        }
    }
}
