using System;
using System.Collections.Generic;
using System.IO;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using UwView.Core;
using UwView.Services;
using UwView.ViewModels;

namespace UwView.Views;

/// <summary>キー操作・ブックマークを残す・読み直し（実装指示書_klogg比較の追加機能 §4・§6）。</summary>
public partial class MainView
{
    private void AttachShortcuts()
    {
        ShortcutKeys.Attach(this, RunShortcut, () => ShortcutKeys.FocusInTextBox(this));
        JumpBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            OnJumpClick(this, new Avalonia.Interactivity.RoutedEventArgs());
            e.Handled = true;
        };
        App.RequestExportBookmarks = ExportBookmarks;
    }

    internal bool RunShortcut(ShortcutAction action)
    {
        switch (action)
        {
            case ShortcutAction.FocusSearch:
                FocusAndSelectAll(SearchBox.IsVisible ? SearchBox : SearchBoxPlain);
                return true;
            case ShortcutAction.FocusJump:
                FocusAndSelectAll(JumpBox);
                return true;
            case ShortcutAction.NextHit: GoToHit(next: true); return true;
            case ShortcutAction.PrevHit: GoToHit(next: false); return true;
            case ShortcutAction.ToggleBookmark: ToggleBookmarkHere(); return true;
            case ShortcutAction.NextBookmark: GoToBookmark(next: true); return true;
            case ShortcutAction.PrevBookmark: GoToBookmark(next: false); return true;
            case ShortcutAction.ToggleTail:
                if (!TailToggle.IsVisible || !TailToggle.IsEnabled) return false;
                TailToggle.IsChecked = TailToggle.IsChecked != true;
                return true;
            case ShortcutAction.Reload: ReloadActiveTab(); return true;
            case ShortcutAction.OpenCommandLine: OpenCommandLine(); return true;
            case ShortcutAction.LeaveInput:
                if (SearchBox.IsDropDownOpen) return false;   // 候補の一覧を閉じるのが先
                TextView.Focus();
                return true;
            default: return RunMoreShortcut(action);
        }
    }

    private void FocusAndSelectAll(Control box)
    {
        box.Focus();
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox text) text.SelectAll();
    }

    private void ToggleBookmarkHere()
    {
        if (_vm?.ActiveTab is not { } t) return;
        // 本文で行の範囲を選んでいたら、選んだ行に全部付ける（全部に付いていれば全部外す。v1.8.2 extFS E-2）
        if (TextView.SelectedLines is { } range && t.Session.Index is not null)
        {
            long count = range.Bottom - range.Top + 1;
            if (count > MaxRangeBookmarks)
            {
                SetTransientStatus(L.Format("BookmarkRangeTooMany", N(MaxRangeBookmarks)));
                return;
            }
            var doc = t.Session.Document;
            var starts = new List<long>((int)count);
            long at = doc.LineStartOffset(range.Top);
            for (long i = 0; i < count && at < doc.Length; i++, at = doc.NextLineStart(at)) starts.Add(at);
            t.Session.ToggleBookmarks(starts);
        }
        else t.Session.ToggleBookmark(TextView.CurrentOffset);
        TextView.Refresh();
        Minimap.InvalidateVisual();
    }

    /// <summary>範囲でまとめて付けられる行数（行のコピーの上限と同じ）。</summary>
    private const long MaxRangeBookmarks = 100_000;

    /// <summary>ブックマークが一覧の Delete などで変わったら、本文とミニマップの印を描き直す。</summary>
    private void OnBookmarksChanged(object? sender, EventArgs e)
    {
        TextView.Refresh();
        Minimap.InvalidateVisual();
    }

    /// <summary>前回のブックマークを戻し、以後の変化を覚える（開いたタブごと）。</summary>
    private void AttachBookmarkMemory(DocumentSession session)
    {
        if (BookmarkMemory.Attach(UwView.App.Settings, session) == BookmarkMemory.Result.Changed)
            SetTransientStatus(L.Format("BookmarksNotRestored", Path.GetFileName(session.FilePath)));
    }

    /// <summary>
    /// 今のタブのファイルを開き直す（F5）。同じ位置・同じタブの並びに戻す。ブックマークは覚えている分が戻る。
    /// 複数ファイルの結果のタブは組が崩れるので読み直さない。
    /// </summary>
    /// <param name="follow">末尾追従のまま読み直す（外で切り詰められた等。末尾へ移り、追従を続ける。v1.8.2 extFS E-0）。</param>
    internal DocumentTabViewModel? ReloadActiveTab(bool follow = false)
    {
        if (_vm?.ActiveTab is not { } tab) return null;
        string path = tab.FilePath;
        if (string.IsNullOrEmpty(path) || _multiGroup?.Contains(tab) == true)
        {
            SetTransientStatus(L["ReloadNotAvailable"]);
            return null;
        }
        // Word・Excel・PDF から取り出した文字のタブは、元のファイルから取り出し直す（取り出した文字を開き直しても古いまま）
        if (Services.OfficeTextCache.OriginalOf(path) is { } original && File.Exists(original))
        {
            _ = ReopenOfficeAsync(tab, original);
            return null;
        }
        if (!File.Exists(path))
        {
            SetTransientStatus(L.Format("FileMissing", Path.GetFileName(path)));
            return null;
        }
        long top = TopOffsetOf(tab.Session);
        int index = _vm.Tabs.IndexOf(tab);
        if (OpenPath(path) is not { } fresh) return null;
        _vm.Tabs.Move(_vm.Tabs.IndexOf(fresh), index);
        if (!follow) RestorePosition(fresh, new Services.OpenDoc { Path = path, LastTopOffset = top });
        _vm.RequestClose(tab);
        _vm.ActiveTab = fresh;
        if (follow)
        {
            fresh.Session.StartTail();
            _suppressToggleApply = true;
            TailToggle.IsChecked = true;
            _suppressToggleApply = false;
            TextView.GoToEnd();
        }
        SetTransientStatus(L["Reloaded"]);
        return fresh;
    }

    private async void ExportBookmarks()
    {
        if (_vm?.ActiveTab?.Session is not { } session) return;
        if (session.Bookmarks.Count == 0) { SetTransientStatus(L["BookmarksNone"]); return; }
        if (!session.Document.IsIndexed) { SetTransientStatus(L["BookmarksWaitIndex"]); return; }
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L["ExportBookmarksMenu"],
            SuggestedFileName = BookmarkMemory.ExportFileName(session),
            DefaultExtension = "txt",
        });
        if (file is null) return;
        // 一時ファイルに書いてから入れ替える。書き終わるまで、本体の窓は閉じるのを待つ
        int? count = null;
        var result = await SafeWrite.ToAsync(file.TryGetLocalPath(), file.OpenWriteAsync,
            async stream => count = await BookmarkMemory.ExportAsync(session, stream));
        if (result.Saved && count is { } n) SetTransientStatus(L.Format("BookmarksExported", N(n)));
        else if (result.Outcome == SafeWrite.Outcome.Failed) await SafeWrite.ShowFailureAsync(this, result.Error);
    }
}
