using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using UwView.Controls;
using UwView.Core;
using UwView.Localization;

namespace UwView.Views;

/// <summary>
/// 本文の下の欄に、選んだ 1 行を全部、折り返して出す（v3.1.0）。JSON・XML なら字下げする（<see cref="LineFormatter"/>）。
/// 開いている間は、本文で押した行・検索などで飛んだ行に付いていく。読むだけで、ファイルは変えない。
/// 中身は本文と同じ部品（<see cref="TextView"/>）で描くので、16 MB の行でも見えている分しか描かない。
/// </summary>
public sealed class LinePane : DockPanel
{
    /// <summary>折り返しの幅を測れるようにした、欄の中の本文。</summary>
    internal sealed class PaneText : TextView
    {
        public int Cells => (int)((Bounds.Width - 12) / Math.Max(1, CellWidth));
    }

    internal readonly PaneText _view = new() { ShowLineNumbers = false };
    internal readonly TextBlock _info = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    internal readonly Button _copy = new() { Margin = new Thickness(6, 0, 0, 0), IsEnabled = false };
    private readonly Button _close = new() { Content = "×", Padding = new Thickness(8, 0), Margin = new Thickness(6, 0, 0, 0) };
    private readonly TextView _text;
    private readonly RowDefinition _splitRow = new(0, GridUnitType.Pixel), _paneRow = new(0, GridUnitType.Pixel);
    private readonly GridSplitter _splitter = new() { ResizeDirection = GridResizeDirection.Rows, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly DispatcherTimer _rewrap = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private double _height = 220;
    private CancellationTokenSource? _work;
    private DocumentSession? _from;
    private LineDocument? _doc;      // 文字コードを替えて行を分け直すと、同じタブでも別の物になる
    private long _offset = -1;
    private long? _followed;
    private string _shown = "";
    private int _cells;

    /// <summary>いま出している文（折り返す前。コピーされる物）。</summary>
    public string Shown => _shown;

    public static LinePane Attach(Grid grid, TextView text, ToggleButton toggle) => new(grid, text, toggle);

    private LinePane(Grid grid, TextView text, ToggleButton toggle)
    {
        _text = text;
        var l = Localizer.Instance;
        var bar = new DockPanel { Margin = new Thickness(8, 3) };
        SetDock(_close, Dock.Right);
        SetDock(_copy, Dock.Right);
        bar.Children.Add(_close);
        bar.Children.Add(_copy);
        bar.Children.Add(_info);
        SetDock(bar, Dock.Top);
        Children.Add(bar);
        var scroll = new ScrollBar { Orientation = Orientation.Vertical, AllowAutoHide = false, Width = 16 };
        SetDock(scroll, Dock.Right);
        Children.Add(scroll);
        Children.Add(_view);
        _view.AttachScrollBar(scroll);
        this[!BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Uv_F5F5F5");
        _info[!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Uv_Text");
        _splitter[!BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Uv_CCCCCC");

        int row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(_splitRow);
        grid.RowDefinitions.Add(_paneRow);
        Grid.SetRow(_splitter, row);
        Grid.SetRow(this, row + 1);
        Grid.SetColumnSpan(_splitter, Math.Max(1, grid.ColumnDefinitions.Count));
        Grid.SetColumnSpan(this, Math.Max(1, grid.ColumnDefinitions.Count));
        IsVisible = _splitter.IsVisible = false;
        grid.Children.Add(_splitter);
        grid.Children.Add(this);

        void Texts()
        {
            _copy.Content = l["LinePaneCopy"];
            ToolTip.SetTip(_copy, l["LinePaneCopyTip"]);
            ToolTip.SetTip(_close, l["LinePaneClose"]);
            if (IsVisible && _from is not null) _ = ShowAsync(_from, _offset);
        }
        l.PropertyChanged += (_, _) => Texts();
        Texts();

        _close.Click += (_, _) => toggle.IsChecked = false;
        _copy.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(_shown);
        };
        toggle.IsCheckedChanged += (_, _) => Open(toggle.IsChecked == true);
        text.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (IsVisible && e.InitialPressMouseButton == MouseButton.Left && _text.Session is { } s
                && _text.LineStartAt(e.GetPosition(_text)) is { } at) _ = ShowAsync(s, at);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        text.StateChanged += (_, _) => Follow();
        _rewrap.Tick += (_, _) => { _rewrap.Stop(); if (_view.Cells != _cells) _ = WrapAsync(_work?.Token ?? default); };
        void Rewrap() { if (IsVisible && _shown.Length > 0) { _rewrap.Stop(); _rewrap.Start(); } }
        _view.SizeChanged += (_, _) => Rewrap();
        AttachedToVisualTree += (_, _) => UwView.Services.ViewFont.Changed += Rewrap;   // 文字の大きさが変わったとき
        DetachedFromVisualTree += (_, _) => UwView.Services.ViewFont.Changed -= Rewrap;
    }

    private void Open(bool open)
    {
        if (open == IsVisible) return;
        if (!open && _paneRow.ActualHeight > 40) _height = _paneRow.ActualHeight;
        IsVisible = _splitter.IsVisible = open;
        _splitRow.Height = new GridLength(open ? 5 : 0);
        _paneRow.Height = new GridLength(open ? _height : 0);
        if (open) ShowCurrent();
        else Clear();
    }

    private void Clear()
    {
        _work?.Cancel();
        _from = null;
        _doc = null;
        _offset = -1;
        _shown = "";
        _info.Text = "";
        _copy.IsEnabled = false;
        Replace(null);
    }

    /// <summary>飛んだ行（検索の次へ・行番号・結果一覧）と、タブの切り替えに付いていく。</summary>
    private void Follow()
    {
        if (!IsVisible) return;
        if (!ReferenceEquals(_text.Session, _from) || !ReferenceEquals(_from?.Document, _doc)) { ShowCurrent(); return; }
        if (_text.EmphasizedOffset is { } at && at != _followed && _from is { } s)
        {
            _followed = at;
            _ = ShowAsync(s, at);
        }
    }

    /// <summary>選んでいる行 → 飛んだ先の行 → 画面の先頭の行。</summary>
    private void ShowCurrent()
    {
        if (_text.Session is not { } s) { Clear(); return; }
        _followed = _text.EmphasizedOffset;
        long at = _text.SelectedLines is { } lines && s.IsIndexed ? s.Document.LineStartOffset(lines.Top)
            : _text.EmphasizedOffsetIfVisible ?? _text.CurrentOffset;
        _ = ShowAsync(s, at);
    }

    /// <summary>その行を読んで、整形して出す。続けて別の行を選んだら、前のは捨てる。</summary>
    internal async Task ShowAsync(DocumentSession session, long offset)
    {
        _work?.Cancel();
        var work = _work = new CancellationTokenSource();
        var ct = work.Token;
        _from = session;
        _doc = session.Document;
        _offset = offset;
        var l = Localizer.Instance;
        _info.Text = l["LinePaneReading"];
        try
        {
            var doc = session.Document;
            var (line, number) = await Task.Run(async () =>
                (await doc.ReadWholeLineAsync(offset, LineFormatter.MaxBytes, ct), doc.IsIndexed ? doc.OffsetToLineIndex(offset) + 1 : 0), ct);
            if (line is not { } read)
            {
                Clear();
                _info.Text = l["LinePaneUnreadable"];
                return;
            }
            var (kind, text) = read.TooLong ? (LineFormatKind.Text, read.Text) : await Task.Run(() => LineFormatter.Format(read.Text, ct), ct);
            if (ct.IsCancellationRequested) return;
            _shown = text;
            await WrapAsync(ct);
            if (ct.IsCancellationRequested) return;
            string head = number > 0 ? l.Format("LinePaneLine", _text.LineLabel?.Invoke(number) ?? number.ToString("N0", l.Culture)) + "　" : "";
            _info.Text = head + l.Format("LinePaneChars", read.Text.Length.ToString("N0", l.Culture)) + "　"
                + (read.TooLong ? l.Format("LinePaneTooLong", LineFormatter.MaxBytes >> 20)
                    : l[kind switch { LineFormatKind.Json => "LinePaneJson", LineFormatKind.Xml => "LinePaneXml", _ => "LinePaneText" }]);
            _copy.IsEnabled = text.Length > 0;
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            if (!ct.IsCancellationRequested) _info.Text = l["LinePaneUnreadable"];
        }
    }

    private async Task WrapAsync(CancellationToken ct)
    {
        string text = _shown;
        int cells = _cells = _view.Bounds.Width > 0 ? _view.Cells : 100;   // まだ大きさが決まっていなければ、決まったときに折り返し直す
        try
        {
            byte[] rows = await Task.Run(() => LineFormatter.Wrap(text, cells, ct), ct);
            var session = await DocumentSession.CreateAsync("", new BytesSource(rows), ct);
            await session.BuildIndexAsync();
            if (ct.IsCancellationRequested) { await session.DisposeAsync(); return; }
            Replace(session);
        }
        catch (OperationCanceledException) { }
    }

    private void Replace(DocumentSession? session)
    {
        var old = _view.Session;
        _view.Session = session;
        _view.Refresh();
        if (old is not null) _ = old.DisposeAsync();
    }
}
