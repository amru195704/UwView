using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using UwView.Controls;
using UwView.Core;
using UwView.Views;

namespace UwView.UiTests;

/// <summary>1 行を全部見る欄（v3.1.0）。</summary>
public class LinePaneTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"uwview-pane-{Guid.NewGuid():N}.log");
    public void Dispose() { try { File.Delete(_path); } catch (IOException) { } GC.SuppressFinalize(this); }

    [AvaloniaFact]
    public async Task 押した行が下の欄に整形されて出て_ファイルは変わらない()
    {
        string longText = string.Concat(Enumerable.Range(0, 5000).Select(i => $"{i} 本文 "));
        string content = "{\"a\":[1,2]}\n" + longText + "\n{\"壊れた\":\n" + string.Concat(Enumerable.Range(0, 50).Select(i => $"line {i}\n")) + "<a><b>x</b></a>\n";
        File.WriteAllText(_path, content);
        var (w, v, vm) = UiHarness.OpenMainWindow();
        try
        {
            UiHarness.OpenFile(_path);
            await UiHarness.WaitUntil(() => vm.Tabs.Count == 1, "タブが開く");
            await UiHarness.WaitIndexed(vm.Tabs[0].Session);
            var pane = v.GetLogicalDescendants().OfType<LinePane>().Single();
            var text = UiHarness.Find<TextView>(v, "TextView");
            var toggle = UiHarness.Find<ToggleButton>(v, "LinePaneToggle");
            Assert.False(pane.IsVisible);
            double before = text.Bounds.Height;

            toggle.IsChecked = true;                          // 何も選んでいなければ、画面の先頭の行
            await UiHarness.WaitUntil(() => pane._copy.IsEnabled, "出る");
            Assert.Equal("{\n  \"a\": [\n    1,\n    2\n  ]\n}", pane.Shown);
            Assert.Contains("JSON", pane._info.Text);
            UiHarness.Find<Grid>(v, "BodyGrid").UpdateLayout();
            Assert.True(text.Bounds.Height < before - 100);

            void Press(int row)
            {
                var at = text.TranslatePoint(new Point(120, 4 + (row + 0.5) * (text.Bounds.Height - 8) / Math.Floor((text.Bounds.Height - 8) / 18)), w)!.Value;
                for (double y = 0; y < text.Bounds.Height; y++)      // 行の高さは字体で違うので、その行に当たる所を探す
                    if (text.LineStartAt(new Point(120, y)) == vm.Tabs[0].Session.Document.LineStartOffset(row)) { at = text.TranslatePoint(new Point(120, y + 2), w)!.Value; break; }
                w.MouseDown(at, MouseButton.Left);
                w.MouseUp(at, MouseButton.Left);
            }
            Press(1);
            await UiHarness.WaitUntil(() => pane.Shown == longText, "長い行が全部出る");
            await UiHarness.WaitUntil(() => pane._view.Session?.Document.TotalLines > 100, "折り返す");
            var rows = pane._view.Session!.Document;
            Assert.Equal(longText, string.Concat(Enumerable.Range(0, (int)rows.TotalLines!).Select(i => rows.GetLine(i))));
            Press(2);
            await UiHarness.WaitUntil(() => pane.Shown == "{\"壊れた\":", "壊れた JSON は元のまま");

            text.JumpToLineCentered(53);                      // 飛んだ行に付いていく
            await UiHarness.WaitUntil(() => pane.Shown == "<a>\n  <b>x</b>\n</a>", "XML");

            toggle.IsChecked = false;
            Assert.False(pane.IsVisible);
            Assert.Null(pane._view.Session);
            UiHarness.Find<Grid>(v, "BodyGrid").UpdateLayout();
            Assert.Equal(before, text.Bounds.Height);
            Assert.Equal(content, File.ReadAllText(_path));
        }
        finally { w.Close(); }
    }

    [AvaloniaFact]
    public async Task 上限を超える行は知らせて先頭だけを出す()
    {
        using (var f = new StreamWriter(_path)) { for (int i = 0; i < 18; i++) f.Write(new string((char)('a' + i), 1 << 20)); f.Write("\nnext\n"); }
        var (w, v, vm) = UiHarness.OpenMainWindow();
        try
        {
            UiHarness.OpenFile(_path);
            await UiHarness.WaitUntil(() => vm.Tabs.Count == 1, "タブが開く");
            await UiHarness.WaitIndexed(vm.Tabs[0].Session);
            UiHarness.Find<ToggleButton>(v, "LinePaneToggle").IsChecked = true;
            var pane = v.GetLogicalDescendants().OfType<LinePane>().Single();
            await UiHarness.WaitUntil(() => pane._copy.IsEnabled, "出る");
            Assert.Equal(LineFormatter.MaxBytes, pane.Shown.Length);
            Assert.Contains("16 MB", pane._info.Text);
        }
        finally { w.Close(); }
    }
}
