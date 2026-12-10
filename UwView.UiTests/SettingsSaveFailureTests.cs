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
}
