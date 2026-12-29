using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using NekoManga.Core;
using NekoManga.Core.Codex;
using NekoManga.Core.Pipeline;
using Brush = System.Windows.Media.Brush;
using Button = Wpf.Ui.Controls.Button;
using Control = System.Windows.Controls.Control;
using CheckBox = System.Windows.Controls.CheckBox;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Path = System.IO.Path;

namespace NekoManga.App;

/// <summary>가리기 창의 여러 장 작업과 물음 창 — 다른 쪽에 복사(이전 가림 가져오기·프리셋 적용도 같은 길), 프리셋, 단축키, 끝내기·작업 재개</summary>
public partial class SfxMaskWindow
{
    private readonly bool _storeBroken;

    // ── 작은 창 짓기 ──

    private TextBlock Line(string text, bool hint = false, double top = 0)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0), MaxWidth = 460 };
        t.SetResourceReference(TextBlock.ForegroundProperty, hint ? "NekoHint" : "NekoText");
        return t;
    }

    /// <summary>이 창 위에 뜨는 작은 물음 창 (본문 아래에 단추 줄)</summary>
    private Window Small(string title, UIElement body, params Button[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        foreach (var b in buttons)
        {
            b.Margin = new Thickness(8, 0, 0, 0);
            b.Padding = new Thickness(14, 6, 14, 6);
            row.Children.Add(b);
        }
        var bar = new Wpf.Ui.Controls.TitleBar { Title = title, ShowMinimize = false, ShowMaximize = false };
        DockPanel.SetDock(bar, Dock.Top);
        var w = new Wpf.Ui.Controls.FluentWindow
        {
            Title = title, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, MinWidth = 380, MinHeight = 0,   // 틀의 기본 최소 높이(320)면 아래가 빔
            ExtendsContentIntoTitleBar = true, WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.None,
            Content = new DockPanel { Children = { bar, new StackPanel { Margin = new Thickness(20, 8, 20, 20), Children = { body, row } } } },
        };
        w.SetResourceReference(BackgroundProperty, "NekoBg");
        // 창틀이 없어진 뒤에 크기를 다시 잼 (안 그러면 없어진 창틀 몫만큼 안 그려진 자리가 남음)
        w.SourceInitialized += (_, _) => w.Dispatcher.BeginInvoke(w.InvalidateMeasure, System.Windows.Threading.DispatcherPriority.Loaded);
        return w;
    }

    /// <summary>예·아니요 물음</summary>
    /// <returns>확인했으면 true</returns>
    private bool Ask(string title, string text, string okLabel)
    {
        var ok = new Button { Content = okLabel, Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, IsDefault = true };
        var no = new Button { Content = Loc.T("취소"), IsCancel = true };
        var w = Small(title, Line(text), ok, no);
        ok.Click += (_, _) => w.DialogResult = true;
        return w.ShowDialog() == true;
    }

    private void BtnMenu_Click(object sender, RoutedEventArgs e)
    {
        if (BtnMenu.ContextMenu is not { } menu) return;
        menu.PlacementTarget = BtnMenu;
        menu.IsOpen = true;
    }

    // ── 다른 쪽에 복사 ──

    private void BtnCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_cur is not { Loaded: true, Strokes.Count: > 0 } row || _busy) return;
        // 가림을 하나 골랐으면 그것만, 아니면 이 쪽 전체
        IReadOnlyList<SfxMaskStroke> source = _selected >= 0 && _selected < row.Strokes.Count ? [row.Strokes[_selected]] : row.Strokes;
        var targets = Targets().Where(r => r != row).ToList();
        if (targets.Count == 0) { TxtNote.Text = Loc.T("가림을 복사할 다른 쪽을 목록에서 골라 줘냥."); return; }
        CopyTo(source, row.W, row.H, targets);
    }

    private void MnuPrevious_Click(object sender, RoutedEventArgs e)
    {
        if (_cur is not { Loaded: true, Number: > 1 } row || _rows[row.Number - 2] is not { Loaded: true, Strokes.Count: > 0 } previous || _busy) return;
        CopyTo(previous.Strokes, previous.W, previous.H, [row]);
    }

    /// <summary>가림을 대상 쪽들에 복사하는 물음 창 — 크기 처리·기존 가림 교체를 고르고, 하나라도 못 받으면 아무 쪽도 안 바꿈</summary>
    private void CopyTo(IReadOnlyList<SfxMaskStroke> source, int sourceW, int sourceH, List<PageRow> targets)
    {
        int differ = targets.Count(t => t.Loaded && (t.W != sourceW || t.H != sourceH));
        var exact = new RadioButton { Content = Loc.T("같은 크기만"), IsChecked = true, Margin = new Thickness(0, 6, 16, 0) };
        var scaled = new RadioButton { Content = Loc.T("같은 비율로 맞춤"), Margin = new Thickness(0, 6, 0, 0) };
        var replace = new CheckBox { Content = Loc.T("기존 가림 교체"), Margin = new Thickness(0, 10, 0, 0) };
        foreach (var c in new Control[] { exact, scaled, replace }) c.SetResourceReference(ForegroundProperty, "NekoText");
        var problem = Line("", top: 10);
        problem.Foreground = (Brush)Accent;
        var body = new StackPanel();
        body.Children.Add(Line(Loc.F($"선택한 {targets.Count}장 · 가림 편집 {targets.Count(t => t.Strokes.Count > 0)}장")));
        if (differ > 0)
        {
            body.Children.Add(Line(Loc.F($"{differ}장의 크기가 다르다냥."), top: 10));
            body.Children.Add(Line(Loc.T("다른 크기 처리"), hint: true, top: 8));
            body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { exact, scaled } });
        }
        body.Children.Add(replace);
        body.Children.Add(problem);
        body.Children.Add(Line(Loc.T("적용한 뒤 자리를 확인해 줘냥. 여러 장이면 한꺼번에 되돌릴 수 있다냥."), hint: true, top: 10));
        var apply = new Button { Content = Loc.F($"{targets.Count}장에 적용"), Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, IsDefault = true };
        var cancel = new Button { Content = Loc.T("취소"), IsCancel = true };
        var w = Small(Loc.T("선택 범위에 가림 적용"), body, apply, cancel);

        // 고른 방식으로 쪽마다 합쳐 봄 (못 받는 쪽이 있으면 까닭)
        (List<IReadOnlyList<SfxMaskStroke>>? Merged, string? Why) Plan()
        {
            var merged = new List<IReadOnlyList<SfxMaskStroke>>();
            foreach (var t in targets)
            {
                if (!t.Loaded) return (null, Loc.T("아직 읽지 못한 쪽이 있다냥."));
                string? why = SfxMask.CopyProblem(sourceW, sourceH, source, t.W, t.H, scaled.IsChecked == true) switch
                {
                    "size" => Loc.T("크기가 다른 쪽이 있다냥 — '같은 비율로 맞춤'을 골라 줘냥."),
                    "aspect" => Loc.T("가로세로 비율이 다른 쪽에는 복사할 수 없다냥."),
                    "brush" => Loc.T("맞춘 붓이 쓸 수 있는 크기를 벗어난다냥."),
                    "dimensions" => Loc.T("쓸 수 없는 그림 크기다냥."),
                    _ => null,
                };
                if (why != null) return (null, why);
                try { merged.Add(SfxMask.Merged(t.Strokes, SfxMask.Scaled(source, sourceW, t.W, t.H), replace.IsChecked == true)); }
                catch (InvalidOperationException ex) { return (null, ex.Message); }
            }
            return (merged, null);
        }
        void Check()
        {
            var (_, why) = Plan();
            problem.Text = why ?? "";
            apply.IsEnabled = why == null;
        }
        exact.Checked += (_, _) => Check();
        scaled.Checked += (_, _) => Check();
        replace.Click += (_, _) => Check();
        apply.Click += (_, _) => w.DialogResult = true;
        Check();
        if (w.ShowDialog() != true || Plan().Merged is not { } plan) return;

        if (targets.Count == 1) Commit(targets[0], plan[0]);   // 한 쪽이면 그 쪽의 한 걸음
        else
        {
            // 여러 쪽은 한꺼번에 되돌릴 수 있게 앞의 것을 떠 둠
            _batchUndo = [.. targets.Select(t => (t, t.Strokes, t.Reviewed))];
            for (int i = 0; i < targets.Count; i++)
            {
                (targets[i].Strokes, targets[i].Reviewed, targets[i].Dirty) = (plan[i], false, true);
                RefreshRow(targets[i]);
            }
            ScheduleSave();
        }
        _selected = -1;
        RenderMask();
        if (FilterNow != "all") RebuildView();
        UpdateState();
    }

    private void BtnUndoBatch_Click(object sender, RoutedEventArgs e)
    {
        if (_batchUndo is not { } batch || _busy) return;
        EndDrag();
        foreach (var (row, before, _) in batch)
        {
            // 가림이 바뀐 쪽은 다시 미확인 (확인한 뒤의 가림과 달라짐)
            (row.Strokes, row.Reviewed, row.Dirty) = (before, row.Reviewed && row.Strokes.SequenceEqual(before), true);
            RefreshRow(row);
        }
        _batchUndo = null;
        _selected = -1;
        ScheduleSave();
        RenderMask();
        if (FilterNow != "all") RebuildView();
        UpdateState();
    }

    // ── 프리셋 ──

    private void MnuPresets_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var row = _cur is { Loaded: true } r ? r : null;
        IReadOnlyList<SfxMaskStroke> source = row == null ? [] : _selected >= 0 && _selected < row.Strokes.Count ? [row.Strokes[_selected]] : row.Strokes;
        var name = new TextBox { Width = 240, ToolTip = Loc.T("예: 위쪽 워터마크") };
        var save = new Button { Content = Loc.T("프리셋 저장"), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(12, 4, 12, 4) };
        var list = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        var close = new Button { Content = Loc.T("닫기"), IsCancel = true, IsDefault = true };
        var body = new StackPanel();
        body.Children.Add(Line(Loc.T("고른 가림을 저장한다냥. 고른 것이 없으면 이 쪽의 가림 전체를 저장한다냥. 30개까지다냥."), hint: true));
        body.Children.Add(Line(Loc.T("프리셋 이름"), top: 10));
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0), Children = { name, save } });
        body.Children.Add(Line(Loc.T("저장한 프리셋"), top: 14));
        body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var w = Small(Loc.T("가림 프리셋"), body, close);
        SfxMaskPreset? chosen = null;

        void Fill()
        {
            list.Children.Clear();
            if (_store.Presets.Count == 0) list.Children.Add(Line(Loc.T("저장한 프리셋이 없다냥."), hint: true));
            foreach (var p in _store.Presets.ToList())
            {
                var use = new Button { Content = Loc.T("프리셋 적용"), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(8, 0, 0, 0) };
                var drop = new Button { Content = Loc.T("프리셋 삭제"), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(6, 0, 0, 0) };
                use.Click += (_, _) => { chosen = p; w.DialogResult = true; };
                drop.Click += (_, _) =>
                {
                    // 한 번 더 눌러야 지움
                    if (drop.Tag == null) { (drop.Tag, drop.Content) = (true, Loc.T("이 프리셋 삭제 확인")); return; }
                    _store.Presets.Remove(p);
                    ScheduleSave();
                    Fill();
                };
                var label = Line(p.Name + " — " + Loc.F($"가림 {p.Strokes.Count}개"));
                label.Width = 220;
                label.VerticalAlignment = VerticalAlignment.Center;
                list.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0), Children = { label, use, drop } });
            }
            save.IsEnabled = source.Count > 0 && _store.Presets.Count < SfxMaskStore.MaxPresets && name.Text.Trim().Length is > 0 and <= SfxMaskStore.MaxPresetName;
        }
        name.TextChanged += (_, _) => Fill();
        save.Click += (_, _) =>
        {
            if (row == null || _store.AddPreset(name.Text, row.W, row.H, source) == null) return;
            name.Text = "";
            ScheduleSave();
            Fill();
        };
        Fill();
        // 적용은 복사와 같은 길 (고른 쪽들, 없으면 지금 쪽)
        if (w.ShowDialog() == true && chosen is { } preset && Targets() is { Count: > 0 } targets) CopyTo(preset.Strokes, preset.Width, preset.Height, targets);
    }

    // ── 단축키 ──

    private void MnuShortcuts_Click(object sender, RoutedEventArgs e)
    {
        var letters = new CheckBox { Content = Loc.T("글자 단축키 사용"), IsChecked = _prefs.LetterShortcuts };
        var keep = new CheckBox { Content = Loc.T("쪽을 넘겨도 확대율 유지"), IsChecked = _prefs.KeepZoom, Margin = new Thickness(0, 8, 0, 0) };
        var prev = new TextBox { Text = _prefs.PreviousKey, Width = 48, MaxLength = 1 };
        var next = new TextBox { Text = _prefs.NextKey, Width = 48, MaxLength = 1 };
        foreach (var c in new Control[] { letters, keep }) c.SetResourceReference(ForegroundProperty, "NekoText");
        var problem = Line("", top: 8);
        problem.Foreground = (Brush)Accent;
        var keys = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var prevLabel = Line(Loc.T("이전 쪽 글쇠"));
        var nextLabel = Line(Loc.T("다음 쪽 글쇠"));
        (prevLabel.VerticalAlignment, nextLabel.VerticalAlignment) = (VerticalAlignment.Center, VerticalAlignment.Center);
        (prev.Margin, nextLabel.Margin, next.Margin) = (new Thickness(8, 0, 16, 0), new Thickness(0), new Thickness(8, 0, 0, 0));
        foreach (var el in new UIElement[] { prevLabel, prev, nextLabel, next }) keys.Children.Add(el);
        var body = new StackPanel();
        body.Children.Add(letters);
        body.Children.Add(keys);
        body.Children.Add(keep);
        body.Children.Add(problem);
        body.Children.Add(Line(Loc.T("Enter — 지금 쪽을 확인하고 다음 미확인 쪽으로 (끝 쪽에서도 보내지는 않는다냥)\nR · B · E · V · H — 사각형 · 브러시 · 가림 지우개 · 선택 · 이동\nSpace + 끌기 — 화면 이동 · Ctrl + 휠 — 확대 · Ctrl+0 맞춤 · Ctrl+1 100%\nCtrl+Z · Ctrl+Y — 지금 쪽 실행 취소 · 다시 실행\n[ ] — 붓 크기 · Delete — 고른 가림 삭제\n글을 넣는 칸에서는 단축키가 안 먹는다냥."), hint: true, top: 12));
        var ok = new Button { Content = Loc.T("저장"), Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, IsDefault = true };
        var cancel = new Button { Content = Loc.T("취소"), IsCancel = true };
        var w = Small(Loc.T("단축키"), body, ok, cancel);
        ok.Click += (_, _) =>
        {
            var wanted = _prefs with { LetterShortcuts = letters.IsChecked == true, KeepZoom = keep.IsChecked == true, PreviousKey = prev.Text.Trim().ToLowerInvariant(), NextKey = next.Text.Trim().ToLowerInvariant() };
            // 쓸 수 없는 글쇠는 Sane이 기본값으로 되돌림 — 그러면 받지 않고 알림
            if (wanted.Sane() != wanted)
            {
                problem.Text = Loc.T("서로 다른 영문 한 글자를 써 줘냥. R · B · E · V · H · F는 도구가 쓴다냥.");
                return;
            }
            _prefs = wanted;
            ScheduleSave();
            w.DialogResult = true;
        };
        w.ShowDialog();
    }

    // ── 끝내기 ──

    private bool ChangedSinceOpen => _rows.Any(r => r.Loaded && !r.Strokes.SequenceEqual(r.AtOpen));

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void MnuSaveClose_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || (!_storeBroken && !Flush())) return;
        _closing = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _done || _closing) return;
        if (_busy) { e.Cancel = true; return; }
        EndDrag();
        _saveTimer.Stop();
        // 사전 편집에서 고친 것이 없으면 묻지 않음
        if (!_job && !ChangedSinceOpen) { if (!_storeBroken) Flush(); return; }
        var stay = new Button { Content = Loc.T("편집 계속"), IsCancel = true };
        var save = new Button { Content = Loc.T("저장 후 닫기"), Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, IsDefault = true };
        var discard = new Button { Content = Loc.T("변경 취소 후 닫기"), Visibility = ChangedSinceOpen ? Visibility.Visible : Visibility.Collapsed };
        var body = new StackPanel();
        body.Children.Add(Line(_job ? Loc.T("보내지 않고 끝낸다냥. 기다리던 작업은 취소된다냥.") : Loc.T("고친 가림을 저장하고 닫을까냥?")));
        body.Children.Add(Line(Loc.T("저장하면 다음에 열 때 지금 가림부터 이어서 고친다냥."), hint: true, top: 8));
        var w = Small(Loc.T("가리기 편집 종료"), body, stay, discard, save);
        string choice = "stay";
        save.Click += (_, _) => { choice = "save"; w.DialogResult = true; };
        discard.Click += (_, _) => { choice = "discard"; w.DialogResult = true; };
        w.ShowDialog();
        if (choice == "save" && (_storeBroken || Flush())) return;
        if (choice == "discard")
        {
            Revert();
            return;
        }
        e.Cancel = true;
        UpdateState();
    }

    /// <summary>이번에 고친 것을 버림 — 고치던 가림을 창을 연 때로 되돌려 씀</summary>
    private void Revert()
    {
        if (_storeBroken) return;
        try
        {
            foreach (var r in _rows.Where(r => r.Loaded))
            {
                if (r.AtOpen.SequenceEqual(r.ConfirmedAtOpen)) _store.DropDraft(r.Source);
                else _store.SetDraft(r.Source, r.Fingerprint!, r.AtOpen);
            }
            _store.Save(_storePath);
        }
        catch { /* 못 되돌려도 닫음 — 고치던 것이 남을 뿐 */ }
    }

    /// <summary>[작업 재개] — 원고가 그대로인지 다시 보고 가림을 확정해 넘김 / 사전 편집의 [저장 후 닫기]</summary>
    private async void BtnDone_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !BtnDone.IsEnabled) return;
        EndDrag();
        _saveTimer.Stop();
        _busy = true;
        UpdateState();
        try
        {
            var rows = _rows.Where(r => r.Loaded).ToList();
            // 확인한 뒤 바뀐 원고는 보내지 않음
            var changed = await Task.Run(() => rows.Where(r => !string.Equals(SfxMaskStore.Fingerprint(r.Source), r.Fingerprint, StringComparison.OrdinalIgnoreCase)).ToList());
            if (changed.Count > 0)
            {
                TxtNote.Text = Loc.F($"{Path.GetFileName(changed[0].Source)}: 확인한 뒤에 원고 그림이 바뀌었다냥 — 창을 닫고 다시 열어 줘냥.");
                return;
            }
            foreach (var r in rows) { _store.SetConfirmed(r.Source, r.Fingerprint!, r.Strokes); r.Dirty = false; }
            _store.Prefs = _prefs;
            if (!_storeBroken) _store.Save(_storePath);
            Approved = rows.ToDictionary(r => r.Source, r => new SfxApprovedMask(r.Fingerprint!, r.Strokes), StringComparer.OrdinalIgnoreCase);
            _done = true;
            DialogResult = true;
        }
        catch (Exception ex) { TxtNote.Text = Loc.T("가림을 저장하지 못했다냥: ") + ex.Message; }
        finally
        {
            _busy = false;
            if (!_done) UpdateState();
        }
    }
}
