using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using UwView.Core;
using UwView.Localization;
using UwView.Services;

namespace UwView.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        // 試験用ビルドは題名にも呼び名を出す（並べて置いたとき取り違えないため。9.22修正）
        Title = AppEdition.TitleFor(Title ?? "UwView(uvf)");
        // macOS はシステムメニューバー（NativeMenu）を使うのでウィンドウ内メニューは隠す。
        WinMenu.IsVisible = !OperatingSystem.IsMacOS();
        _menuBarLang = Localizer.Instance.Culture.TwoLetterISOLanguageName;
        Localizer.Instance.PropertyChanged += OnLanguageChanged;
    }

    /// <summary>メニューバーの見出しを最後に出したときの言語（同じ言語なら入れ直さない）。</summary>
    private string _menuBarLang;

    /// <summary>
    /// mac のメニューバーの見出し（ファイル・ヘルプ）は、Header を替えただけでは描き直されない。言語が替わったら上の段を入れ直す。
    /// {loc:Localize} の見出しが替わったあとにするため、画面の仕事のあとに回す。
    /// </summary>
    private void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        string lang = Localizer.Instance.Culture.TwoLetterISOLanguageName;
        if (lang == _menuBarLang) return;
        _menuBarLang = lang;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => MacAppMenu.RefreshMenuBar(NativeMenu.GetMenu(this)),
                                                    Avalonia.Threading.DispatcherPriority.Background);
    }

    protected override void OnClosed(EventArgs e)
    {
        Localizer.Instance.PropertyChanged -= OnLanguageChanged;
        base.OnClosed(e);
    }

    /// <summary>
    /// ウィンドウを閉じる時（× ボタン・Cmd+Q・OS シャットダウン）に、
    /// 現在のタブ構成と表示位置を保存する。ShutdownRequested だけでは
    /// × で閉じた場合に発火しないことがあるため、ここでも確実に保存する。
    /// </summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        App.RequestSaveSession?.Invoke();   // LastSession（位置含む）を更新
        App.Settings.Save();                // JSON へ確定保存
        base.OnClosing(e);
        if (e.Cancel || !PendingWrites.Any) return;

        // ファイルへ書いている途中: 書き終えてから閉じる（先に閉じると、途中で切れたファイルが残る）。
        // 窓は出したままにするので、待ちきれなければ保存のほうを中止できる
        e.Cancel = true;
        _quitAfterWrites |= e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown;
        if (DataContext is ViewModels.MainViewModel vm)
            vm.Notice = Localizer.Instance.Culture.TwoLetterISOLanguageName == "ja"
                ? "ファイルに保存しています。終わったら閉じます…" : "Saving a file. The window will close when it is done…";
        if (_waitingForWrites) return;
        _waitingForWrites = true;
        _failuresBeforeWait = PendingWrites.FailureCount;
        PendingWrites.Finished += CloseAfterWrites;
    }

    private bool _waitingForWrites, _quitAfterWrites;
    private int _failuresBeforeWait;

    private void CloseAfterWrites()
    {
        PendingWrites.Finished -= CloseAfterWrites;
        _waitingForWrites = false;
        if (PendingWrites.FailureCount != _failuresBeforeWait)
        {
            // 書けなかった（ディスクがいっぱいなど）: 閉じずに理由を出す。保存し直すか、そのまま閉じるかは利用者が決める
            _quitAfterWrites = false;
            if (DataContext is ViewModels.MainViewModel failed)
                failed.Notice = (Localizer.Instance.Culture.TwoLetterISOLanguageName == "ja"
                    ? "保存できなかったので、閉じるのをやめました: " : "The file could not be saved, so the window was not closed: ")
                    + PendingWrites.LastFailure;
            return;
        }
        if (_quitAfterWrites && Avalonia.Application.Current?.ApplicationLifetime
                is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            desktop.TryShutdown();
        else Close();
    }

    // ── macOS: NativeMenu.Menu(File/Help) のハンドラ（EventArgs）────
    private void OnMenuOpen(object? s, EventArgs e) => App.RequestOpenFile?.Invoke();
    private void OnMenuCommandLine(object? s, EventArgs e) => App.RequestCommandLine?.Invoke();
    private void OnMenuExportBookmarks(object? s, EventArgs e) => App.RequestExportBookmarks?.Invoke();
    private void OnMenuClose(object? s, EventArgs e) => App.RequestCloseTab?.Invoke();
    private void OnMenuCloseAll(object? s, EventArgs e) => App.RequestCloseAll?.Invoke();
    private void OnMenuHowTo(object? s, EventArgs e) => App.OpenExternal(SiteLinks.HelpLink);
    private void OnMenuNews(object? s, EventArgs e) => App.OpenExternal(SiteLinks.OfficialLink);
    private void OnMenuSupport(object? s, EventArgs e) => App.OpenExternal(SiteLinks.SupportLink);
    private void OnMenuFeedback(object? s, EventArgs e) => App.OpenFeedback(this);
    private void OnMenuGitHubUwView(object? s, EventArgs e) => App.OpenExternal(SiteLinks.GitHubRepoLink);
    private void OnMenuGitHubProfile(object? s, EventArgs e) => App.OpenExternal(SiteLinks.GitHubProfileLink);
    private void OnMenuCliCommand(object? s, EventArgs e) => _ = CliCommandDialog.RunAsync(this, "uvf");

    // ── Windows/Linux: ウィンドウ内 Menu のハンドラ（RoutedEventArgs）────
    private void OnWinOpen(object? s, RoutedEventArgs e) => App.RequestOpenFile?.Invoke();
    private void OnWinCommandLine(object? s, RoutedEventArgs e) => App.RequestCommandLine?.Invoke();
    private void OnWinExportBookmarks(object? s, RoutedEventArgs e) => App.RequestExportBookmarks?.Invoke();
    private void OnWinClose(object? s, RoutedEventArgs e) => App.RequestCloseTab?.Invoke();
    private void OnWinCloseAll(object? s, RoutedEventArgs e) => App.RequestCloseAll?.Invoke();
    private void OnWinHowTo(object? s, RoutedEventArgs e) => App.OpenExternal(SiteLinks.HelpLink);
    private void OnWinSettings(object? s, RoutedEventArgs e) => PreferencesWindow.Open(this);
    private void OnWinNews(object? s, RoutedEventArgs e) => App.OpenExternal(SiteLinks.OfficialLink);
    private void OnWinSupport(object? s, RoutedEventArgs e) => App.OpenExternal(SiteLinks.SupportLink);
    private void OnWinFeedback(object? s, RoutedEventArgs e) => App.OpenFeedback(this);
    private void OnWinGitHubUwView(object? s, RoutedEventArgs e) => App.OpenExternal(SiteLinks.GitHubRepoLink);
    private void OnWinGitHubProfile(object? s, RoutedEventArgs e) => App.OpenExternal(SiteLinks.GitHubProfileLink);
    private void OnWinCliCommand(object? s, RoutedEventArgs e) => _ = CliCommandDialog.RunAsync(this, "uvf");
    private void OnWinAbout(object? s, RoutedEventArgs e) => App.ShowAbout();
}
