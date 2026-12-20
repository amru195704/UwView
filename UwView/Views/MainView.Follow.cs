using System;
using System.Linq;
using Avalonia.Threading;
using UwView.Core;
using UwView.Services;
using UwView.ViewModels;

namespace UwView.Views;

/// <summary>
/// 開いているファイルが外で変わったとき（切り詰め・作り直し・ローテーション・削除）の帯と、
/// 末尾追従のときの自動の読み直し（v1.8.2 extFS E-0。決まりは <see cref="FileFollow"/>）。
/// </summary>
public partial class MainView
{
    private DispatcherTimer? _bannerTimer;

    private void AttachChangeBanner()
    {
        ChangeBannerReload.Click += (_, _) => ReloadActiveTab();
        ChangeBannerClose.Click += (_, _) => HideChangeBanner();
        // 設定を保存できなかったら帯で知らせる（前は黙っていた。検査 -04 §10-1）。画面が出ている間だけ受け取る
        //（静的なイベントなので、閉じた画面に届いて別のスレッドから触らないよう、外れたら外す）
        // 保存し直して書けたら、その帯を閉じる（検査 -20 B-2）
        AttachedToVisualTree += (_, _) => { AppSettings.SaveStateChanged -= OnSettingsSaveStateChanged; AppSettings.SaveStateChanged += OnSettingsSaveStateChanged; OnSettingsSaveStateChanged(); };
        DetachedFromVisualTree += (_, _) => AppSettings.SaveStateChanged -= OnSettingsSaveStateChanged;
    }

    /// <summary>今の帯が設定の保存の失敗の知らせか（保存できたときに、ほかの知らせ〔ファイルの変化〕の帯まで閉じないため）。</summary>
    private bool _bannerIsSaveFailure;

    private void OnSettingsSaveStateChanged() => Dispatcher.UIThread.Post(ShowSettingsSaveState);

    /// <summary>設定の保存の状態に合わせて、失敗の帯を出すか閉じる（UI スレッドで呼ぶ。試験からも呼ぶ）。</summary>
    internal void ShowSettingsSaveState()
    {
        if (AppSettings.LastSaveError is { } why)
        {
            ShowChangeBanner(L.Format("SettingsSaveFailed", AppSettings.FilePath, why), canReload: false, null);
            _bannerIsSaveFailure = true;
        }
        else if (AppSettings.TakeCorruptKept() is { } kept)
        {
            // 壊れていた設定は写して残した（指示-20261210-32）。どこに残したかを知らせる
            ShowChangeBanner(L.Format("SettingsCorruptKept", AppSettings.FilePath, kept), canReload: false, null);
            _bannerIsSaveFailure = false;
        }
        else if (_bannerIsSaveFailure && ChangeBanner.IsVisible)
            HideChangeBanner();
    }

    /// <summary>開いたタブのセッションで、1 秒ごとの見張りを始める（追従していなくても変化は見る）。</summary>
    private void WatchExternalChanges(DocumentSession session)
    {
        session.ExternalChangeDetected += OnExternalChangeDetected;
        session.GrowSearch = true;
        session.StartWatch();
    }

    private void OnExternalChangeDetected(object? sender, EventArgs e)
    {
        // 今見ているタブだけ動く。裏のタブは、表に出たときに同じ判断をする（SwitchActive → ApplyExternalChange）
        if (sender is DocumentSession session && ReferenceEquals(_vm?.ActiveTab?.Session, session))
            ApplyExternalChange(_vm.ActiveTab);
    }

    /// <summary>今のタブのセッションで起きた変化に合わせて、帯を出すか読み直す。</summary>
    private void ApplyExternalChange(DocumentTabViewModel? tab)
    {
        if (tab?.Session is not { } session || session.ExternalChange is FileChange.None)
        {
            HideChangeBanner();
            return;
        }
        var change = session.ExternalChange;
        switch (FileFollow.Decide(change, session.IsTailing))
        {
            case FileFollow.Step.Reload:
                var search = session.ActiveSearch;
                string path = session.FilePath;
                if (ReloadActiveTab(follow: true) is not { } fresh) { ShowChangeBanner(session); return; }
                string text = FileFollow.Reloaded(change, path);
                if (search is not null)
                {
                    // 同じ条件で新しいファイルを探し直し、続けて追記された分も足していく（v3.1.0）
                    _ = fresh.Session.StartSearchAsync(search);
                    text += (Ja ? "　" : "  ") + L["SearchedAgainAfterReload"];
                }
                ShowChangeBanner(text, canReload: false, FileFollow.ReloadedNoticeTime);
                break;
            case FileFollow.Step.Banner or FileFollow.Step.Wait:
                ShowChangeBanner(session);
                break;
            default:
                HideChangeBanner();
                break;
        }
    }

    private void ShowChangeBanner(DocumentSession session)
        => ShowChangeBanner(FileFollow.Notice(session.ExternalChange, session.FilePath, session.IsTailing),
                            FileFollow.CanReload(session.ExternalChange), null);

    private void ShowChangeBanner(string text, bool canReload, TimeSpan? hideAfter)
    {
        _bannerTimer?.Stop();
        _bannerIsSaveFailure = false;
        ChangeBannerText.Text = text;
        ChangeBannerReload.IsVisible = canReload;
        ChangeBanner.IsVisible = true;
        if (hideAfter is not { } after) return;
        _bannerTimer = new DispatcherTimer { Interval = after };
        _bannerTimer.Tick += (_, _) => HideChangeBanner();
        _bannerTimer.Start();
    }

    private void HideChangeBanner()
    {
        _bannerTimer?.Stop();
        _bannerTimer = null;
        _bannerIsSaveFailure = false;
        ChangeBanner.IsVisible = false;
    }

    /// <summary>試験用の口が読む、今の帯の文（出ていなければ空）。</summary>
    internal string ChangeBannerShown => ChangeBanner.IsVisible ? ChangeBannerText.Text ?? "" : "";
}
