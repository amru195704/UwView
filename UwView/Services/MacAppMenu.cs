// mac のアプリ名のメニューの「隠す」「ほかを隠す」「すべてを表示」（NSApplication の hide: など）と、メニューバーの見出しの出し直し。
// Avalonia の既定の英語の項目を出さない代わりに、画面の言語に合わせた項目からこれを呼ぶ。mac 以外では何もしない。
using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Threading;
using System.Runtime.InteropServices;

namespace UwView.Services;

internal static class MacAppMenu
{
    private const string ObjC = "/usr/lib/libobjc.dylib";

    [DllImport(ObjC, EntryPoint = "objc_getClass")]
    private static extern IntPtr GetClass(string name);

    [DllImport(ObjC, EntryPoint = "sel_registerName")]
    private static extern IntPtr Selector(string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void Send(IntPtr receiver, IntPtr selector, IntPtr arg);

    public static void Hide() => Call("hide:");
    public static void HideOthers() => Call("hideOtherApplications:");
    public static void ShowAll() => Call("unhideAllApplications:");

    /// <summary>
    /// メニューバーの見出し（ファイル・編集・ヘルプ）を今の文言で出し直す。
    /// mac のメニューバーの見出しは、上の段の項目の下のメニュー（NSMenu）の題名で、Avalonia はそれを下のメニューを作るときに 1 回だけ入れる
    /// （IAvnMenuItem.Update の _subMenu.Initialize(exporter, item.Menu, item.Header)）。あとで Header を替えても項目の題名しか替わらず、
    /// 同じ項目を外してすぐ戻しても作った物が使い回されて替わらない。
    /// そこで上の段をいったん空にして Avalonia に下のメニューを捨てさせ（Update が RemoveAndDispose する）、そのあとで同じ項目を戻して
    /// 今の Header で作り直させる。項目は同じ物なので、{loc:Localize} の見出しや項目への参照はそのまま効く。
    /// Avalonia の作り直し（QueueReset＝Background で Post）のあとに戻すよう、戻すのも Background で Post する。文言を替えたあとで呼ぶ。mac 以外では何もしない。
    /// </summary>
    public static void RefreshMenuBar(NativeMenu? menu)
    {
        if (!OperatingSystem.IsMacOS() || menu is null || menu.Items.Count == 0 || !Pending.Add(menu)) return;
        var items = new List<NativeMenuItemBase>(menu.Items);
        menu.Items.Clear();
        Dispatcher.UIThread.Post(() =>
        {
            Pending.Remove(menu);
            if (menu.Items.Count == 0)
                foreach (var item in items) menu.Items.Add(item);
        }, DispatcherPriority.Background);
    }

    /// <summary>出し直しの途中（空にして、まだ戻していない）のメニュー。続けて呼ばれても 2 回目は何もしない。</summary>
    private static readonly HashSet<NativeMenu> Pending = new();

    private static void Call(string selector)
    {
        if (!OperatingSystem.IsMacOS()) return;
        try
        {
            IntPtr app = Send(GetClass("NSApplication"), Selector("sharedApplication"));
            if (app != IntPtr.Zero) Send(app, Selector(selector), IntPtr.Zero);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // 呼べなくても何もしない（メニューを押しても変わらないだけ）
        }
    }
}
