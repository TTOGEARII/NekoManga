using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NekoManga.Core;
using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;
// UseWindowsForms 때문에 Brush·MouseEventArgs 등이 WinForms와 겹침 → 별칭 유지해야 함
using WinPoint = System.Windows.Point;
using CvPoint = OpenCvSharp.Point;
using Size = OpenCvSharp.Size;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextRenderer = NekoManga.Core.Pipeline.TextRenderer;
using TextBox = System.Windows.Controls.TextBox;
using FontFamily = System.Windows.Media.FontFamily;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MessageBox = System.Windows.MessageBox;

namespace NekoManga.App;

// 식자 탭: 풍선 목록·글자 속성·선택 상자·제자리 글 고치기·새 글·되돌리기·다시 식자
public partial class ResultWindow
{
    private bool LetterMode => TabMode.SelectedItem == TabLetter;

    // 편집 화면: 식자 전 원고에 실제 식자한 그림(TextRenderer.Render)을 깔고 풍선마다 선택 상자를 띄움
    private Mat? _letterLive;                                     // 편집 화면에 깔린 그림 (글 고치는 중인 풍선 _editBlock만 뺌)
    private List<TextRenderer.BlockLayout> _liveLayouts = [];     // 그 그림의 풍선별 자리·크기
    private System.Drawing.RectangleF[] _liveTextRects = [];      // 그 그림의 풍선별 실제 글 자리 (선택 상자가 글에 붙음)
    private float[] _drawnSizes = [];                             // 풍선별 실제 글자 크기(px) — "자동" 칸에 표시
    private string[][] _drawnLines = [];                          // 풍선별 그려진 줄 — 번역 칸을 같은 줄로 보임
    private DrawnText _blockText = DrawnText.Plain("");           // 번역 칸에 보인 글 (칸의 글을 넣는 곳은 ShowText 하나)
    private int _blockTextOf = -1;                                // 그 글의 풍선 번호
    private bool _letterStale = true;                             // 블록·속성이 바뀌어 그림을 다시 그려야 함
    private int _editBlock = -1;                                  // 제자리에서 글을 고치는 중인 풍선 번호 (없으면 -1)
    private bool _rebuildingBoxes;   // 선택 상자를 다시 만드는 중 (그때 포커스를 잃는 건 무시)
    private System.Windows.Threading.DispatcherTimer? _letterTimer;

    // 되돌리기·다시 실행 스냅샷 (블록이 record라 목록만 복사), 쪽을 넘기면 비움
    // 식자 탭의 되돌리기는 이것부터 되돌리고, 다 되돌렸으면 결과 그림을 되돌림
    private readonly List<LetterStep> _letterUndo = [], _letterRedo = [];
    private string _undoKey = "";     // 마지막 편집 종류 (같은 칸을 이어 고치면 한 걸음으로 모음)
    private DateTime _undoAt;
    private bool _addingBlock;        // [새 글 넣기]를 누르고 그림에서 자리를 고르는 중
    private bool _selectAllOnEdit;    // 새 글은 텍스트박스가 뜨면 전체 선택 (바로 덮어쓰게)

    /// <summary>블록을 바꾸기 직전 상태를 되돌리기 목록에 쌓음</summary>
    /// <param name="key">편집 종류 (앞과 같고 1.2초 안이면 안 쌓고 모음)</param>
    /// <param name="swap">같이 바뀐 손질 (원문으로 되돌리기)</param>
    private void PushLetterUndo(string key = "", LayerSwap? swap = null)
    {
        var now = DateTime.UtcNow;
        if (key.Length > 0 && key == _undoKey && _letterUndo.Count > 0 && (now - _undoAt).TotalSeconds < 1.2) { _undoAt = now; return; }
        _letterUndo.Add(new([.. _letterBlocks], CmbBlocks.SelectedIndex, swap));
        if (_letterUndo.Count > 200) { _letterUndo[0].Swap?.Dispose(); _letterUndo.RemoveAt(0); }
        ClearSteps(_letterRedo);
        (_undoKey, _undoAt) = (key, now);
        UpdateLetterUndoUi();
    }

    /// <summary>식자 탭 편집을 한 걸음 되돌리거나 다시 함</summary>
    /// <param name="redo">true면 다시 실행</param>
    /// <returns>할 게 없으면 false</returns>
    private bool LetterUndo(bool redo)
    {
        var (from, to) = redo ? (_letterRedo, _letterUndo) : (_letterUndo, _letterRedo);
        if (from.Count == 0 || _sidecar == null) return false;
        _editBlock = -1; _addingBlock = false;
        var (blocks, selected, swap) = from[^1];
        to.Add(new([.. _letterBlocks], CmbBlocks.SelectedIndex, swap));
        from.RemoveAt(from.Count - 1);
        if (swap != null) SwapLayer(swap, redo);
        _letterBlocks = [.. blocks];
        _kept.Sync(_letterBlocks);   // 손질 탭에서 먼저 되돌린 걸음이 있으면 옛 목록의 표시가 레이어와 다름
        SyncRegionsAfterRestore(swap?.Region);   // 영역 다시 번역으로 넣은 글도 레이어에 맞춤
        _letterDirty = true;
        _undoKey = "";
        RefreshBlockCombo();
        if (_letterBlocks.Count > 0) SelectBlock(Math.Clamp(selected, 0, _letterBlocks.Count - 1));
        RefreshLetter();
        ShowBlockText(CmbBlocks.SelectedIndex, force: true);   // 칸에 커서가 있어도 되돌린 글의 줄로
        UpdateLetterUndoUi();
        TxtStatus.Text = redo ? Loc.T("다시 실행했다냥") : Loc.T("되돌렸다냥");
        return true;
    }

    /// <summary>되돌리기·다시 실행 버튼 상태를 맞춤 (식자 탭일 때만)</summary>
    private void UpdateLetterUndoUi()
    {
        if (!LetterMode) return;
        BtnUndo.IsEnabled = _letterUndo.Count > 0 || _undo.Count > 0;
        BtnRedo.IsEnabled = _letterRedo.Count > 0;
    }

    /// <summary>[↪ 다시 실행] — 식자 탭 편집을 다시 함</summary>
    private void BtnRedo_Click(object sender, RoutedEventArgs e)
    {
        if (RetouchMode) { RetouchUndo(redo: true); return; }
        if (!_busy && LetterMode && !_letterPreview) LetterUndo(redo: true);
    }

    /// <summary>식자 탭 단축키 처리 (텍스트박스 포커스 중에도 받음 — 창의 Preview 단계)</summary>
    /// <remarks>Ctrl+Z 되돌리기 · Ctrl+Y(Ctrl+Shift+Z) 다시 실행 · Esc 글 고치기/새 글 넣기 끝
    /// Ctrl+Enter 글 고치기 끝 · Delete 풍선 숨기기 (새 글은 삭제)</remarks>
    /// <returns>키를 처리했으면 true</returns>
    private bool LetterKey(KeyEventArgs e)
    {
        if (_busy || _loading || _sidecar == null) return false;
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control), shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var focus = Keyboard.FocusedElement as TextBox;
        bool pageBox = focus != null && focus.Name.StartsWith("TxtL", StringComparison.Ordinal);   // 페이지 기본 칸은 칸 자체 되돌리기에 맡김
        switch (e.Key)
        {
            case Key.Z when ctrl && !shift && !pageBox: return LetterUndo(redo: false);   // 쌓인 게 없으면 false → 결과 그림을 되돌림
            case Key.Y when ctrl && !pageBox:
            case Key.Z when ctrl && shift && !pageBox: LetterUndo(redo: true); return true;
            case Key.Escape when _addingBlock: CancelAddBlock(); return true;
            case Key.Escape when _pickingRegion: CancelRegionPick(); return true;
            case Key.Escape when _editBlock >= 0: EndLetterEdit(); return true;
            case Key.Enter when ctrl && _editBlock >= 0: EndLetterEdit(); return true;
            case Key.Delete when focus == null && CmbBlocks.SelectedIndex >= 0: BtnBlockHide_Click(this, e); return true;
        }
        return false;
    }

    // ── 새 글 넣기 ──
    /// <summary>[＋ 새 글 넣기] — 그림에서 자리를 고르는 모드로 들어감</summary>
    private void BtnBlockAdd_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _sidecar == null || _baseImg == null) return;
        if (_letterPreview) { _letterPreview = false; Redraw(); }
        EndLetterEdit();
        CancelRegionPick(quiet: true);
        _addingBlock = true;
        ImageHost.Cursor = Cursors.Cross;
        TxtStatus.Text = Loc.T("글을 넣을 곳을 클릭하라냥 — Esc로 취소");
    }

    /// <summary>새 글 넣기 모드를 취소함</summary>
    private void CancelAddBlock()
    {
        if (!_addingBlock) return;
        _addingBlock = false;
        ImageHost.Cursor = null;
        TxtStatus.Text = Loc.T("새 글 넣기를 취소했다냥");
    }

    /// <summary>그 자리에 새 글 상자를 넣고 바로 글을 적게 함 (쪽 폭 22% × 높이 9%로 시작)</summary>
    /// <param name="at">편집 화면 좌표</param>
    private void AddBlockAt(System.Windows.Point at)
    {
        _addingBlock = false;
        ImageHost.Cursor = null;
        if (_sidecar == null || _baseImg == null) return;
        var bs = LetterScaleNow(_sidecar, _baseImg);
        double w = _baseImg.Width * 0.22, h = _baseImg.Height * 0.09;
        double x = Math.Clamp(at.X / _scale - w / 2, 0, Math.Max(0, _baseImg.Width - w)), y = Math.Clamp(at.Y / _scale - h / 2, 0, Math.Max(0, _baseImg.Height - h));
        if (bs.CommitBox(default, new LetterBox(x, y, w, h)) is not { } r) return;
        LetterCommon();   // 넣기 전 블록으로 공통 크기를 고정 (새 글이 다른 풍선 크기를 안 바꾸게)
        PushLetterUndo();
        _letterBlocks.Add(new TextBlockInfo(r.X1, r.Y1, r.X2, r.Y2, "", Loc.T("새 글"), 20, false, "#000000", ManualRect: true, Added: true));
        _letterDirty = true;
        int i = _letterBlocks.Count - 1;
        RefreshBlockCombo();
        SelectBlock(i);
        _selectAllOnEdit = true;
        BeginLetterEdit(i);
        TxtStatus.Text = Loc.T("새 글을 넣었다냥 — 글을 적고 다른 곳을 클릭하라냥");
    }

    /// <summary>[줄 직접 나누기] — 켜면 지금 줄을 글에 박고, 끄면 줄바꿈을 지우고 자동으로 나눔</summary>
    private void ChkBManualLines_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingBlockUi || !IsLoaded || CmbBlocks.SelectedIndex < 0 || _sidecar == null || _baseImg == null) return;
        int i = CmbBlocks.SelectedIndex;
        var b = _letterBlocks[i];
        bool on = ChkBManualLines.IsChecked == true;
        if (on == b.ManualLines) return;
        string text;
        if (on)
        {
            var bs = LetterScaleNow(_sidecar, _baseImg);
            var lines = TextRenderer.DrawnLines(LetterBase!, _letterBlocks, bs.X, bs.Y, LetterStyle(), i, LetterCommon());
            text = lines.Length > 0 ? string.Join("\n", lines) : b.Translation;
        }
        else text = DrawnText.Joined(b.Translation, b.Machine);
        EndLetterEdit();
        SetBlock(i, b with { Translation = text, ManualLines = on });
        ShowBlockText(i, force: true);
        RefreshLetter();
        TxtStatus.Text = on ? Loc.T("줄을 지금 모습대로 붙들었다냥 — Enter로 줄을 나누라냥") : Loc.T("줄을 다시 자동으로 나눈다냥");
    }

    /// <summary>페이지 전체 기본이 바뀌면 편집 화면을 다시 그림</summary>
    private void LetterStyle_Changed(object? sender, EventArgs e)
    {
        UpdateSwatches();
        QueueLetterRefresh();
    }

    private double _letterCommon;   // 쪽 공통 글자 크기 (사이드카 CommonSize, 없으면 처음 그릴 때 구함), 0 = 없음

    /// <summary>쪽 공통 글자 크기를 한 번 구해 고정 (풍선 하나를 고쳐도 다른 풍선 크기가 안 바뀌게)</summary>
    /// <remarks>처음 부를 땐 블록이 고치기 전이라 값이 지금 결과물과 같음</remarks>
    /// <returns>공통 글자 크기 (못 구했으면 0)</returns>
    private double LetterCommon()
    {
        if (_letterCommon <= 0 && _sidecar != null && _baseImg != null)
        {
            var bs = LetterScaleNow(_sidecar, _baseImg);
            try { _letterCommon = TextRenderer.CommonSize(LetterBase!, _letterBlocks, bs.X, bs.Y, LetterStyle()); }
            catch { }   // 못 구하면 0 → 식자할 때마다 구함
        }
        return _letterCommon;
    }

    /// <summary>편집 화면에 깔 그림을 얻음 (바뀐 게 있으면 다시 식자)</summary>
    /// <returns>식자한 그림 (못 그리면 지난 그림이나 식자 전 원고)</returns>
    private Mat LetterShown()
    {
        if ((_letterStale || _letterLive == null) && _sidecar != null && _baseImg != null)
        {
            var bs = LetterScaleNow(_sidecar, _baseImg);   // 원본 → 결과 좌표 (축별, 최종 식자와 같은 비율)
            try
            {
                using var draw = LetterDrawBase();   // 효과음이 있으면 그 위에 그림 (풍선은 LetterBase로 잼)
                var live = TextRenderer.Render(LetterBase!, _letterBlocks, bs.X, bs.Y, LetterStyle(), out var sizes, out var layouts, out var textRects, out var lines, _editBlock, LetterCommon(), draw);
                _sfx?.ApplyLayers(live);   // 효과음 생성 그림은 대사 위
                _letterLive?.Dispose();
                (_letterLive, _drawnSizes, _drawnLines, _liveLayouts, _liveTextRects, _letterStale) = (live, sizes, lines, layouts, textRects, false);
            }
            catch (Exception ex) { TxtStatus.Text = Loc.T("식자 미리보기 실패: ") + ex.Message; }
        }
        return _letterLive ?? LetterBase!;
    }

    /// <summary>편집 화면을 지금 다시 그림 (그림 + 선택 상자)</summary>
    private void RefreshLetter()
    {
        _letterTimer?.Stop();
        _letterStale = true;
        if (!IsLoaded || !LetterMode || _baseImg == null || _loading) return;
        // 최종 미리보기를 보던 중에 고치면 편집 화면으로 돌아감
        if (_letterPreview) { _letterPreview = false; Redraw(); return; }
        ImgView.Source = ToBitmapCached(LetterShown());
        RebuildLetterBoxes();
    }

    /// <summary>편집 화면을 조금 뒤에 다시 그림 (숫자 칸을 치는 동안 매 글자마다 다시 식자 안 하게)</summary>
    private void QueueLetterRefresh()
    {
        _letterStale = true;
        if (!IsLoaded || !LetterMode) return;
        if (_letterTimer == null)
        {
            _letterTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            _letterTimer.Tick += (_, _) => RefreshLetter();
        }
        _letterTimer.Stop();
        _letterTimer.Start();
    }

    /// <summary>편집 화면의 그림과 상태를 버림 (쪽을 넘기거나 창을 닫을 때)</summary>
    private void DropLetterLive()
    {
        _letterTimer?.Stop();
        _letterLive?.Dispose(); _letterLive = null;
        _liveLayouts = []; _drawnSizes = []; _drawnLines = []; _liveTextRects = [];
        _letterStale = true; _editBlock = -1;
        ClearSteps(_letterUndo); ClearSteps(_letterRedo); _undoKey = "";
        ForgetLayerSinceSave();
        _addingBlock = false; _selectAllOnEdit = false;
        CancelRegionPick(quiet: true);
        ForgetRegions();
        if (BtnRedo != null) BtnRedo.IsEnabled = false;
    }

    /// <summary>풍선 목록 콤보를 다시 채우고 첫 풍선을 고름</summary>
    private void RefreshBlockCombo()
    {
        _syncingBlockUi = true;
        CmbBlocks.Items.Clear();
        for (int i = 0; i < _letterBlocks.Count; i++)
        {
            // 글자 수로 안 자름 (폭에서 잘리면 XAML ItemTemplate의 TextTrimming이 "…"을 붙이고, 온 글은 툴팁에)
            // 줄바꿈(\n, \r\n)·겹친 빈칸은 빈칸 하나로 — CR이 남으면 TextBlock이 줄을 바꿔 "…"이 둘째 줄에만 붙음
            var t = string.Join(" ", _letterBlocks[i].Translation.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            // ⚠ = 번역 확인할 줄, ↻ = 화 전체 검수가 고친 줄
            // 쪽을 열 때 만든 목록이라 글을 고쳐도 머리표는 다음에 열 때까지 남음
            CmbBlocks.Items.Add($"{i + 1}. {(!_letterBlocks[i].NeedsReview() ? "" : _letterBlocks[i].Review == ReviewMark.Revised ? "↻ " : "⚠ ")}{(_letterBlocks[i].KeptSource ? Loc.T("(원문) ") : _letterBlocks[i].Hidden ? Loc.T("(숨김) ") : "")}{(_letterBlocks[i].Sfx ? Loc.T("[효과음] ") : "")}{t}");
        }
        if (_letterBlocks.Count > 0) CmbBlocks.SelectedIndex = 0;
        ShowBlockText(0, force: true);
        if (_letterBlocks.Count > 0) LoadBlockStyleUi(_letterBlocks[0]);
        else ShowBlockSource(null);   // 블록 없는 장에 앞 장 원문이 안 남게 (글 칸 비우기와 짝)
        ShowSourceButton(_letterBlocks.Count > 0 ? _letterBlocks[0] : null);
        _syncingBlockUi = false;
    }

    /// <summary>풍선 콤보에서 고른 풍선으로 선택을 옮김</summary>
    private void CmbBlocks_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingBlockUi || CmbBlocks.SelectedIndex < 0) return;
        int i = CmbBlocks.SelectedIndex;
        if (_editBlock >= 0 && _editBlock != i) EndLetterEdit();
        SelectBlock(i);
        DrawShapes();
    }

    /// <summary>풍선 하나를 고름 (목록·글 칸·속성 칸을 채우고 선택 상자를 옮김, 그림은 안 다시 그림)</summary>
    /// <remarks>속성 칸을 안 채우면 앞 풍선 값이 남아, 칸 하나만 바꿔도 그 값들이 이 풍선에 통째로 적힘</remarks>
    private void SelectBlock(int i)
    {
        if (i < 0 || i >= _letterBlocks.Count || i >= CmbBlocks.Items.Count) return;
        bool was = _syncingBlockUi;
        _syncingBlockUi = true;
        CmbBlocks.SelectedIndex = i;
        var b = _letterBlocks[i];
        ShowBlockText(i, force: i != _blockTextOf);   // 고치던 풍선을 다시 누른 것이면 칸은 그대로
        LoadBlockStyleUi(b);
        BtnBlockHide.Content = b.Added ? Loc.T("이 글 삭제") : b.Hidden ? Loc.T("숨김 해제") : Loc.T("이 블록 숨기기");
        ShowSourceButton(b);
        ChkBManualLines.IsChecked = b.ManualLines;
        _syncingBlockUi = was;
        StyleBoxes();
    }

    /// <summary>고른 풍선의 번역을 글 칸에 보임 — 풍선에 그려진 줄대로 줄을 바꿔서 (사용자 결정: 칸의 줄 = 대사의 줄)</summary>
    /// <param name="i">풍선 번호 (없는 번호면 빈 칸)</param>
    /// <param name="force">false면 칸에서 글을 고치는 동안은 그대로 둠 (줄이 바뀌면 커서·한글 조합이 튐 — 칸에서 나갈 때 맞춤)</param>
    private void ShowBlockText(int i, bool force = false)
    {
        if (i < 0 || i >= _letterBlocks.Count) { ShowText(DrawnText.Plain(""), -1); return; }
        var b = _letterBlocks[i];
        if (!force && TxtBlockText.IsKeyboardFocusWithin && _blockTextOf == i && _blockText.Text == b.Translation) return;
        ShowText(DrawnText.Of(b, i < _drawnLines.Length ? _drawnLines[i] : []), i);
    }

    /// <summary>글 칸에 글을 넣음 (고친 것으로 안 셈, 같은 풍선이면 커서·고른 글은 같은 글자에)</summary>
    private void ShowText(DrawnText text, int of)
    {
        int At(int index) => of == _blockTextOf ? DrawnText.CaretIn(TxtBlockText.Text, index, text.Shown) : 0;
        int from = At(TxtBlockText.SelectionStart), to = At(TxtBlockText.SelectionStart + TxtBlockText.SelectionLength);
        (_blockText, _blockTextOf) = (text, of);
        if (TxtBlockText.Text == text.Shown) return;
        bool was = _syncingBlockUi;
        _syncingBlockUi = true;
        TxtBlockText.Text = text.Shown;
        TxtBlockText.Select(from, to - from);
        _syncingBlockUi = was;
    }

    /// <summary>글 칸에서 나가면 고치는 동안 달라진 줄을 풍선에 그려진 대로 맞춤 (아직 다시 안 그렸으면 그린 뒤에)</summary>
    private void TxtBlockText_Left(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!_loading && !_letterStale && _editBlock < 0) ShowBlockText(CmbBlocks.SelectedIndex);
    }

    /// <summary>숫자를 문화권과 무관한 문자열로 바꿈</summary>
    private static string Num(double v, string format) => v.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>색 칸의 글을 #RRGGBB로 정리함</summary>
    /// <param name="text">칸의 글 (앞의 #은 없어도 됨)</param>
    /// <param name="fallback">치는 중이라 아직 색이 아닐 때 돌려줄 값</param>
    /// <returns>#RRGGBB, 비었으면 빈 값 (= 페이지 설정)</returns>
    private static string HexOr(string text, string fallback)
    {
        var t = text.Trim();
        if (t.Length == 0) return "";
        if (!t.StartsWith('#')) t = "#" + t;
        return t.Length == 7 && t[1..].All(Uri.IsHexDigit) ? t.ToUpperInvariant() : fallback;
    }

    /// <summary>선택한 풍선의 속성·원문을 칸에 채움 (_syncingBlockUi 켜고 부름)</summary>
    private void LoadBlockStyleUi(TextBlockInfo b)
    {
        ShowBlockSource(b);
        ComboBoxItem? font = null;
        foreach (ComboBoxItem it in CmbBFont.Items)
            if (string.Equals((string?)it.Tag, b.FontFamily, StringComparison.OrdinalIgnoreCase)) { font = it; break; }
        if (font == null) CmbBFont.Items.Add(font = new ComboBoxItem { Content = b.FontFamily, Tag = b.FontFamily });   // 이 PC에 없는 글꼴이 적힌 사이드카 — 값은 지킴
        CmbBFont.SelectedItem = font;
        ChkBSizeAuto.IsChecked = b.SizePx <= 0;
        if (b.SizePx > 0) TxtBSize.Text = Num(b.SizePx, "0.#");
        foreach (ComboBoxItem it in CmbBAlign.Items)
            if ((string?)it.Tag == b.Align) { CmbBAlign.SelectedItem = it; break; }
        foreach (ComboBoxItem it in CmbBBold.Items)
            if ((string?)it.Tag == b.BoldOverride.ToString()) { CmbBBold.SelectedItem = it; break; }
        ChkBItalic.IsChecked = b.Italic;
        ChkBSfx.IsChecked = b.Sfx;
        // 0 = 페이지 기본 따름 → 빈 칸으로 표시
        TxtBLineSp.Text = b.LineSpacing <= 0 ? "" : Num(b.LineSpacing, "0.##");
        TxtBColor.Text = b.ColorOverride;
        ChkBOutAuto.IsChecked = b.OutlinePx < 0;
        if (b.OutlinePx >= 0) TxtBOut.Text = Num(b.OutlinePx, "0.##");
        TxtBOutColor.Text = b.OutlineColor;
        TxtBRot.Text = Num(b.RotationDeg, "0.#");
        ShowAutoValues(force: true);
        UpdateSwatches();
    }

    /// <summary>고른 풍선의 원문(OCR 글)을 번역 글 칸 위에 보여 줌 (번역을 고칠 때 원문을 보게)</summary>
    /// <param name="b">고른 풍선 (null이거나 원문이 없으면 칸을 접음)</param>
    private void ShowBlockSource(TextBlockInfo? b)
    {
        var src = b?.ShownSource() ?? "";
        TxtBlockSource.Text = src;
        PnlBlockSource.Visibility = src.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowBlockReview(b);
    }

    /// <summary>번역을 확인할 줄이면 까닭을 글 칸 위에 보여 줌 (다른 번역기로 메움·못 옮김)</summary>
    /// <remarks>글이 번역기가 낸 그대로일 때만 보임 (NeedsReview) — 고치면 사라지고 되돌리면 다시 나옴</remarks>
    /// <param name="b">고른 풍선 (null이면 숨김)</param>
    private void ShowBlockReview(TextBlockInfo? b)
    {
        bool show = b != null && b.NeedsReview();
        bool revised = show && b!.Review == ReviewMark.Revised;   // 검수가 고친 줄 (실패가 아니라 '바뀐 줄' — 전의 글을 보여 주고 되돌리게 함)
        TxtBlockReview.Text = !show ? ""
            : revised ? Loc.F($"↻ 화 전체 검수가 고친 줄이다냥 — 전의 글: {string.Join(" ", b!.Prior.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))}")
            : b!.Review == ReviewMark.Filled ? Loc.T("⚠ 고른 번역기가 못 옮겨 다른 번역기(Google)로 메운 줄이다냥 — 글을 확인해 줘냥")
            : Loc.T("⚠ 번역하지 못한 줄이다냥 — 글을 고쳐 줘냥");
        TxtBlockReview.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        BtnRestorePrior.Visibility = revised && b!.Prior.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>[전의 글로 되돌리기] — 화 전체 검수가 고치기 전의 글을 번역 칸에 다시 넣음</summary>
    /// <remarks>되돌린 글은 '내가 고친 글'이라 다음 검수·재번역이 안 건드림
    /// 검수 전에 '확인할 줄'이었으면 표시·번역기 글도 전으로 되돌림 (ChapterReview.Restore, ⚠가 다시 보임)</remarks>
    private void BtnRestorePrior_Click(object sender, RoutedEventArgs e)
    {
        int i = CmbBlocks.SelectedIndex;
        if (i < 0 || i >= _letterBlocks.Count || string.IsNullOrEmpty(_letterBlocks[i].Prior)) return;
        SetBlock(i, ChapterReview.Restore(_letterBlocks[i]), "text:" + i);
        ShowBlockText(i, force: true);
        AfterTextChange(i);
    }

    /// <summary>자동인 크기·외곽선 칸에 지금 그려진 값(px)을 적음 (그 숫자에서 고쳐 나가게)</summary>
    /// <param name="force">true면 치는 중인 칸도 덮어씀</param>
    private void ShowAutoValues(bool force = false)
    {
        int i = CmbBlocks.SelectedIndex;
        if (i < 0 || i >= _letterBlocks.Count || _baseImg == null) return;
        var b = _letterBlocks[i];
        float px = i < _drawnSizes.Length ? _drawnSizes[i] : 0;
        bool was = _syncingBlockUi;
        _syncingBlockUi = true;
        if (b.SizePx <= 0 && (force || !TxtBSize.IsKeyboardFocusWithin))
            TxtBSize.Text = px > 0 ? Num(px, "0.#") : "";
        if (b.OutlinePx < 0 && (force || !TxtBOut.IsKeyboardFocusWithin))
            TxtBOut.Text = px > 0 ? Num(TextRenderer.AutoOutlinePx(px, LetterStyle()), "0.#") : "";
        _syncingBlockUi = was;
    }

    /// <summary>"선택한 풍선" 칸이 바뀌면 그 풍선에 저장하고 편집 화면을 다시 그림</summary>
    private void BlockStyle_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingBlockUi || !IsLoaded || CmbBlocks.SelectedIndex < 0) return;
        int i = CmbBlocks.SelectedIndex;
        var b = _letterBlocks[i];

        // 크기·외곽선 칸에 직접 적으면 "자동"을 끄고 그 값으로 정함
        _syncingBlockUi = true;
        if (ReferenceEquals(sender, TxtBSize)) ChkBSizeAuto.IsChecked = false;
        if (ReferenceEquals(sender, TxtBOut)) ChkBOutAuto.IsChecked = false;
        _syncingBlockUi = false;

        // 숫자로 읽어 [min, max]로 제한, 못 읽으면 fb
        static double D(string t, double fb, double min, double max) =>
            double.TryParse(t.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
                ? Math.Clamp(v, min, max) : fb;

        bool sizeTouched = ReferenceEquals(sender, TxtBSize) || ReferenceEquals(sender, ChkBSizeAuto);
        SetBlock(i, b with
        {
            // 못 읽는 값(치는 중·빈 칸)이면 앞의 값 유지
            SizePx = ChkBSizeAuto.IsChecked == true ? 0 : D(TxtBSize.Text, b.SizePx, 4, 1000),
            StyleScale = sizeTouched ? 1.0 : b.StyleScale,   // 옛 "크기×" 배율은 크기를 만지면 풂 (자동은 풍선에 맞춘 크기 그대로)
            FontFamily = (CmbBFont.SelectedItem as ComboBoxItem)?.Tag as string ?? b.FontFamily,
            Align = (CmbBAlign.SelectedItem as ComboBoxItem)?.Tag as string ?? b.Align,
            BoldOverride = int.TryParse((CmbBBold.SelectedItem as ComboBoxItem)?.Tag as string, out var bo) ? bo : b.BoldOverride,
            Italic = ChkBItalic.IsChecked == true,
            Sfx = ChkBSfx.IsChecked == true,
            LineSpacing = string.IsNullOrWhiteSpace(TxtBLineSp.Text) ? 0 : D(TxtBLineSp.Text, b.LineSpacing, 0.6, 3.0),
            ColorOverride = HexOr(TxtBColor.Text, b.ColorOverride),
            OutlinePx = ChkBOutAuto.IsChecked == true ? -1 : D(TxtBOut.Text, b.OutlinePx, 0, 100),
            OutlineColor = HexOr(TxtBOutColor.Text, b.OutlineColor),
            RotationDeg = D(TxtBRot.Text, b.RotationDeg, -180, 180),
        }, "style:" + ((sender as FrameworkElement)?.Name ?? "") + ":" + i);
        UpdateSwatches();
        QueueLetterRefresh();
        TxtStatus.Text = Loc.T("풍선 속성을 바꿨다냥 — [다시 식자]로 반영하라냥");
    }

    /// <summary>[속성 초기화] — 이 풍선의 글자 속성을 자동·페이지 설정으로 되돌림 (글·자리·숨김은 그대로)</summary>
    private void BtnBlockReset_Click(object sender, RoutedEventArgs e)
    {
        int i = CmbBlocks.SelectedIndex;
        if (i < 0) return;
        SetBlock(i, _letterBlocks[i] with
        {
            SizePx = 0, StyleScale = 1.0, FontFamily = "", Align = "", BoldOverride = -1, Italic = false,
            LineSpacing = 0, ColorOverride = "", OutlinePx = -1, OutlineColor = "", RotationDeg = 0,
        });
        _syncingBlockUi = true;
        LoadBlockStyleUi(_letterBlocks[i]);
        _syncingBlockUi = false;
        RefreshLetter();
        TxtStatus.Text = Loc.T("풍선 속성을 자동·페이지 설정으로 되돌렸다냥");
    }

    /// <summary>숫자 칸에서 ↑↓ — Tag에 적힌 걸음만큼(Shift는 10배) 올리고 내림</summary>
    private void NumBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Up or Key.Down) || sender is not TextBox box) return;
        NudgeNumBox(box, e.Key == Key.Up ? 1 : -1);
        e.Handled = true;
    }

    /// <summary>숫자 칸 위의 휠 — ↑↓와 같음 (커서 없는 칸은 지나가다 값이 바뀌지 않게 무시)</summary>
    private void NumBox_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not TextBox { IsKeyboardFocusWithin: true } box) return;
        NudgeNumBox(box, e.Delta > 0 ? 1 : -1);
        e.Handled = true;
    }

    /// <summary>숫자 칸의 값을 Tag의 걸음만큼 올리거나 내림 (Shift는 10배)</summary>
    /// <param name="dir">1이면 올림, -1이면 내림</param>
    private static void NudgeNumBox(TextBox box, int dir)
    {
        if (!double.TryParse(box.Tag as string, NumberStyles.Float, CultureInfo.InvariantCulture, out var step)) return;
        if (!double.TryParse(box.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            v = step < 0.1 ? 1 : 0;   // 빈 줄간격 칸(= 페이지 설정)은 1에서 시작
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) step *= 10;
        v = Math.Round(v + dir * step, 2);
        box.Text = Num(v, "0.##");   // → TextChanged → BlockStyle_Changed가 범위를 맞춰 저장함
        box.CaretIndex = box.Text.Length;
    }

    /// <summary>색 조각을 누르면 색 고르기 창을 띄워 그 칸에 적음 (ColorSwatch, 설정 창과 공용)</summary>
    private void Swatch_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border { Tag: TextBox box }) ColorSwatch.Pick(this, box);
    }

    /// <summary>색 조각을 칸의 색으로 칠함 (빈 칸이나 색이 아닌 글이면 비움)</summary>
    private void UpdateSwatches()
    {
        foreach (var (sw, box) in new[] { (SwBColor, TxtBColor), (SwBOutColor, TxtBOutColor), (SwLColor, TxtLColor), (SwLOutColor, TxtLOutColor) })
            ColorSwatch.Paint(sw, box);
    }

    /// <summary>번역 글 칸을 고치면 블록에 저장하고 편집 화면에 반영함</summary>
    /// <remarks>글자만 고치면 줄은 자동으로 나뉘고, 칸에서 줄을 나누거나 합치면 그 줄이 블록에 박힘(ManualLines)</remarks>
    private void TxtBlockText_Changed(object sender, TextChangedEventArgs e)
    {
        if (_syncingBlockUi || CmbBlocks.SelectedIndex < 0) return;
        int i = CmbBlocks.SelectedIndex;
        var b = _letterBlocks[i];
        _blockText = _blockText.Typed(TxtBlockText.Text.Replace("\r\n", "\n"));
        bool byHand = b.ManualLines || _blockText.ByHand;
        SetBlock(i, b with { Translation = byHand ? _blockText.Shown : _blockText.Text, ManualLines = byHand }, "text:" + i);
        if (byHand != b.ManualLines)
        {
            _syncingBlockUi = true; ChkBManualLines.IsChecked = true; _syncingBlockUi = false;
            TxtStatus.Text = Loc.T("줄을 칸에서 나눈 대로 그린다냥 — [줄 직접 나누기]를 끄면 다시 자동으로 나눈다냥");
        }
        AfterTextChange(i);
    }

    /// <summary>풍선의 글이 바뀐 뒤: 확인할 줄의 까닭·칸의 스크롤을 맞추고 다시 식자함</summary>
    private void AfterTextChange(int i)
    {
        if (_letterPreview) TxtStatus.Text = Loc.T("편집 모드다냥 — 클릭해 고르고, 두 번 클릭하면 글을 고친다냥");   // 미리보기에서 고치면 편집 화면으로 돌아감 (RefreshLetter)
        ShowBlockReview(_letterBlocks[i]);   // 글을 고치면 '확인할 줄' 까닭이 사라짐
        // 칸이 높이 상한 없이 늘어나니 치는 자리를 바깥 ScrollViewer가 따라가게 함 (TextBox는 제 안만 스크롤)
        if (TxtBlockText.IsKeyboardFocusWithin)
            try { TxtBlockText.BringIntoView(TxtBlockText.GetRectFromCharacterIndex(TxtBlockText.CaretIndex)); } catch { }
        // 제자리 고치는 중이면 그 텍스트박스에 바로 반영 (Grid 안에 있음), 아니면 그림을 다시 그림
        if (_editBlock == i)
        {
            foreach (var child in EditLayer.Children)
                if (child is Grid host && host.Tag is int idx && idx == i)
                    foreach (var inner in host.Children)
                        if (inner is TextBox tb && tb.Text.Replace("\r\n", "\n") != TxtBlockText.Text.Replace("\r\n", "\n"))
                        { _syncingBlockUi = true; tb.Text = TxtBlockText.Text; _syncingBlockUi = false; }
        }
        else QueueLetterRefresh();
    }

    /// <summary>[이 블록 숨기기] ↔ [숨김 해제] — 지우지 않고 Hidden만 바꿈 (사이드카에도 남음)</summary>
    private void BtnBlockHide_Click(object sender, RoutedEventArgs e)
    {
        int i = CmbBlocks.SelectedIndex;
        if (i < 0 || i >= _letterBlocks.Count) return;
        if (_letterBlocks[i].Added) { RemoveBlock(i); return; }   // 새 글은 숨길 까닭이 없어 목록에서 뺌 (되돌리기로 되살림)
        // Delete 글쇠로도 옴 — 숨김만 풀면 되살린 원문 위에 번역이 겹쳐 그려짐
        if (_letterBlocks[i].KeptSource) { TxtStatus.Text = Loc.T("원문으로 되돌린 글이다냥 — [번역으로 되돌리기]로 바꿔 줘냥"); return; }
        bool hide = !_letterBlocks[i].Hidden;
        SetBlock(i, _letterBlocks[i] with { Hidden = hide });
        if (hide && _editBlock == i) _editBlock = -1;
        RefreshBlockCombo();
        SelectBlock(i);
        RefreshLetter();
        TxtStatus.Text = hide ? Loc.T("블록을 숨겼다냥 — [숨김 해제]로 되살린다냥") : Loc.T("블록을 다시 보인다냥");
    }

    /// <summary>새로 넣은 글을 목록에서 뺌</summary>
    private void RemoveBlock(int i)
    {
        if (i < 0 || i >= _letterBlocks.Count) return;
        if (_editBlock >= 0) _editBlock = -1;
        PushLetterUndo();
        RegionBlockRemoved(_letterBlocks[i]);
        _letterBlocks.RemoveAt(i);
        _letterDirty = true;
        RefreshBlockCombo();
        if (_letterBlocks.Count > 0) SelectBlock(Math.Min(i, _letterBlocks.Count - 1));
        RefreshLetter();
        TxtStatus.Text = Loc.T("새 글을 지웠다냥 — Ctrl+Z로 되살린다냥");
    }

    /// <summary>블록 하나를 바꿈 — 실제로 달라졌을 때만 '고친 것'으로 표시함 (_letterDirty)</summary>
    /// <remarks>화면을 맞추느라 같은 값을 다시 넣는 경우(텍스트박스 ↔ 글 칸 동기화)는 안 셈</remarks>
    /// <param name="undoKey">되돌리기에서 한 걸음으로 모을 편집 종류</param>
    private void SetBlock(int i, TextBlockInfo block, string undoKey = "")
    {
        if (_letterBlocks[i] == block) return;
        PushLetterUndo(undoKey);
        RegionBlockReplaced(_letterBlocks[i], block);
        _letterBlocks[i] = block;
        _letterDirty = true;
        _letterStale = true;
    }

    /// <summary>식자 탭의 편집을 사이드카 json에 씀 ([다시 식자]·[지우기] 직전, 고친 장을 떠날 때)</summary>
    /// <remarks>안 쓰면 다시 렌더링이 원래 블록으로 식자해 편집이 사라짐. 페이지 전역 스타일은 설정값이라 사이드카에 없음</remarks>
    /// <returns>썼거나 쓸 게 없으면 true, 실패(읽는 중·쓰기 오류)면 상태 줄에 까닭을 남기고 false</returns>
    private bool SaveLetterSidecar()
    {
        if (_sidecar == null) return true;
        if (_loading) return false;   // 화면 블록은 떠난 장 것, _index는 새 장 → 남의 사이드카에 안 씀
        try
        {
            _sidecar = _sidecar with { Blocks = [.. _letterBlocks], CommonSize = _letterCommon > 0 ? _letterCommon : _sidecar.CommonSize };
            _sidecar.Save(_refs[_index].OutPath);
            _letterDirty = false;
            ForgetLayerSinceSave();
            return true;
        }
        catch (Exception ex) { TxtStatus.Text = Loc.T("식자 편집 저장 실패다냥: ") + ex.Message; return false; }
    }

    /// <summary>식자 탭의 스타일 값들로 재식자 전용 설정을 만듦 (전역 설정은 안 건드림)</summary>
    /// <returns>재식자용 설정</returns>
    private AppSettings LetterStyle()
    {
        static string Hex(string t, string fb)
        {
            t = t.Trim();
            if (t.Length == 0) return fb;
            if (!t.StartsWith('#')) t = "#" + t;
            return t.Length == 7 && t[1..].All(Uri.IsHexDigit) ? t : fb;
        }
        return new AppSettings
        {
            LetterFontFamily = string.IsNullOrWhiteSpace(CmbLFont.Text) ? "Malgun Gothic" : CmbLFont.Text.Trim(),
            LetterBold = ChkLBold.IsChecked == true,
            LetterSizeScale = double.TryParse(TxtLSize.Text, out var sz) ? Math.Clamp(sz, 0.3, 3.0) : 1.0,
            LetterColorHex = AppSettings.IsAutoColor(TxtLColor.Text) ? AppSettings.LetterColorAuto : Hex(TxtLColor.Text, "#000000"),
            LetterOutlineScale = double.TryParse(TxtLOutScale.Text, out var os) ? Math.Clamp(os, 0, 4) : 1.0,
            LetterOutlineColorHex = Hex(TxtLOutColor.Text, "#FFFFFF"),
            // 페이지 기본 정렬·기울임·줄간격은 설정 전역을 따름 (블록별 지정이 우선)
            LetterAlign = App.Settings.LetterAlign,
            LetterItalic = App.Settings.LetterItalic,
            LetterLineSpacing = App.Settings.LetterLineSpacing,
            LetterWordSpacing = App.Settings.LetterWordSpacing,
            LetterAutoContrast = App.Settings.LetterAutoContrast,   // 빠지면 설정에서 꺼도 편집 화면·다시 식자는 켠 채로 그려짐
            // 원문 글자 따라가기(크기·굵기·명조)도 설정 전역을 따름 (빠지면 편집 화면만 새 기본값으로 그려져 결과와 달라짐)
            LetterSizeMode = App.Settings.LetterSizeMode,
            LetterAutoWeight = App.Settings.LetterAutoWeight,
            LetterAutoFamily = App.Settings.LetterAutoFamily,
            LetterSerifFamily = App.Settings.LetterSerifFamily,
        };
    }

    /// <summary>식자 전 원고에 현재 블록·스타일로 글자를 다시 그림</summary>
    /// <returns>그렸으면 true, 실패(원고 잠김 등)면 상태 줄에 까닭을 남기고 false</returns>
    private bool ApplyLettering()
    {
        if (_sidecar == null) return false;
        if (!SaveRetouchSidecar()) return false;   // 식자가 디스크의 손질 레이어를 얹으므로 먼저 씀
        var tmp = Path.Combine(Path.GetTempPath(), $"neko-relett-{Guid.NewGuid():N}.png");
        try
        {
            // 사이드카의 원본 크기로 환산 (원고를 옮기거나 지워도 편집 화면처럼 제자리에 그림)
            TextRenderer.RenderBlocks(_sidecar.BasePath, _sidecar.Source, _sidecar.SrcW, _sidecar.SrcH, _letterBlocks, tmp, LetterStyle(), LetterCommon());
            var rendered = ImgIo.Read(tmp);
            if (rendered.Empty()) { rendered.Dispose(); TxtStatus.Text = Loc.T("다시 식자에 실패했다냥"); return false; }
            _undo.Push(_img);
            _img = rendered;
            BtnUndo.IsEnabled = true;
            _dirty = true;
            BtnSave.IsEnabled = true;
            _letterPreview = true;   // 최종 렌더 결과를 보여 줌 (그림을 누르거나 고치면 편집으로)
            _letterTimer?.Stop();    // 고친 뒤 바로 눌렀을 때 밀린 다시 그리기가 미리보기를 닫지 않게
            _editBlock = -1; _letterStale = true;
            bool blocksSaved = SaveLetterSidecar();   // 고친 블록이 다음 다시 렌더링에도 쓰이게
            _letterDirty = false;    // 고친 글은 이제 _img에 들어 있음 (결과물에 쓰는 건 [저장]의 몫)
            _retouchDirty = false;   // 손질도 들어감
            RefreshManualMaskBase(); // 저장 마스크 없는 장의 마스크 보기 바탕도 새 결과물로
            Redraw();
            TxtStatus.Text = Loc.F($"최종 렌더링 미리보기 (블록 {_letterBlocks.Count}개)다냥 — [저장] 또는 그림 클릭으로 다시 편집")
                           + (blocksSaved ? "" : Loc.T(" · ⚠ 고친 글을 저장하지 못했다냥(다시 렌더링하면 옛 글로 돌아간다냥)"));
            return true;
        }
        catch (Exception ex) { TxtStatus.Text = Loc.T("다시 식자 실패다냥: ") + ex.Message; return false; }
        finally { try { File.Delete(tmp); } catch { } }
    }

    /// <summary>풍선 자리마다 선택 상자를 띄움 (글은 아래 깔린 그림 LetterShown이 보여 줌)</summary>
    /// <remarks>클릭 선택 · 끌기 옮기기 · 손잡이 늘리기·돌리기 · 두 번 클릭 제자리 글 고치기</remarks>
    private void RebuildLetterBoxes()
    {
        _rebuildingBoxes = true;
        try { EditLayer.Children.Clear(); }
        finally { _rebuildingBoxes = false; }
        if (_sidecar == null || _baseImg == null) return;

        var bs = LetterScaleNow(_sidecar, _baseImg);   // 원본 → 결과 좌표 (축별, 최종 식자와 같은 비율)
        var layouts = _liveLayouts;                    // 깔린 그림과 같은 계산 (풍선별 자리·글자 크기)
        int selected = CmbBlocks.SelectedIndex;

        for (int n = 0; n < _letterBlocks.Count && n < layouts.Count; n++)
        {
            int i = n;
            var b = _letterBlocks[i];
            if (b.Hidden) continue;   // 숨긴 블록은 상자도 없음 (PlanLayout도 Size 0을 줌)

            // 자리·크기는 렌더와 같은 값 (손으로 잡은 블록은 사각형을 안으로 들인 90% × 94%가 글 자리)
            var rect = layouts[i].Rect;
            double w = rect.Width * _scale, h = rect.Height * _scale;
            if (w < 8 || h < 8) continue;

            // 글 자리 컨테이너 — 바탕이 없어 빈 곳은 클릭을 안 받음 (글 상자와 손잡이만 받음)
            var host = new Grid { Width = w, Height = h, Tag = i };
            // placed = 상자가 놓인 자리(식자할 그림 좌표), 놓을 때마다 바뀜 — 누르기만 했는지 가리는 데 씀
            // 확대 배율·비율은 띄울 때 값을 쥐고 있다가 놓을 때 그대로 되돌림
            double zoom = _scale;
            LetterBox placed = default;
            void Commit() => placed = CommitBoxRect(host, placed, zoom, bs);
            // 돌린 글은 상자도 같이 돌려 보임 (가운데 기준, 식자와 같음)
            // Thumb 끌기 값은 돌아간 상자 기준이라 화면 방향으로 되돌려 씀
            var turn = new RotateTransform(b.RotationDeg);
            host.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
            host.RenderTransform = turn;
            (double X, double Y) ToCanvas(double dx, double dy)
            {
                double r = turn.Angle * Math.PI / 180, c = Math.Cos(r), s = Math.Sin(r);
                return (dx * c - dy * s, dx * s + dy * c);
            }

            // 글 상자 = 실제로 그린 글 + 여백 (글 자리 안의 화면 좌표), 글 고치는 중에는 글 자리 전체
            var ink = i != _editBlock && i < _liveTextRects.Length ? _liveTextRects[i] : rect;
            var tight = LetterScale.TextBoxIn(new LetterBox(rect.X, rect.Y, rect.Width, rect.Height), new LetterBox(ink.X, ink.Y, ink.Width, ink.Height), _scale);
            // 글 상자 테두리 (StyleBoxes가 칠함) — 글 자리 밖으로 넘쳐도 안 잘리게 오른쪽·아래 여백을 음수로
            var tightAt = new Thickness(tight.Left, tight.Top, -10000, -10000);
            host.Children.Add(new System.Windows.Shapes.Rectangle
            {
                IsHitTestVisible = false, SnapsToDevicePixels = true, Tag = i == _editBlock ? "edit" : "text",
                Width = tight.Width, Height = tight.Height, Margin = tightAt, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            });
            // 글 자리 테두리 (고른 풍선에만 옅은 점선으로 — 손잡이가 이 테두리를 늘림)
            if (i != _editBlock) host.Children.Add(new System.Windows.Shapes.Rectangle { IsHitTestVisible = false, SnapsToDevicePixels = true, Tag = "area" });
            // 마우스를 올리면 원문(OCR 글) 툴팁 — 풍선을 안 골라도 대사 확인. 원문 없는 글은 안 띄움
            if (b.ShownSource() is { Length: > 0 } srcTip)
                host.ToolTip = new System.Windows.Controls.TextBlock
                {
                    Text = srcTip, TextWrapping = TextWrapping.Wrap, MaxWidth = 360,
                    Language = System.Windows.Markup.XmlLanguage.GetLanguage("ja-JP"),   // 원문은 대개 일본어라 한자를 일본 글꼴 자형으로 (원문 칸과 같게)
                };

            if (i == _editBlock)
            {
                // 글 고치는 중인 풍선은 그림에서 빠지고(Render의 skip) 이 텍스트박스가 글을 보여 줌 (줄 나눔은 최종과 조금 다를 수 있음)
                float px = i < _drawnSizes.Length && _drawnSizes[i] > 0 ? _drawnSizes[i] : layouts[i].Size > 0 ? layouts[i].Size : 16;
                var style = LetterStyle();
                // 굵기·글꼴은 식자와 같은 판정으로 (원문 따라가기는 TextRenderer.WithSourceStyle이 풀어 줌)
                var shown = TextRenderer.WithSourceStyle(_letterBlocks, style)[i];
                bool bold = shown.BoldOverride switch { 0 => false, 1 => true, _ => style.LetterBold };
                // 식자와 같은 규칙: 블록별 지정 > 쪽 설정 (기본 검정, "auto"면 원문 색)
                var fg = !string.IsNullOrWhiteSpace(b.ColorOverride) ? ToMedia(b.ColorOverride, "#000000")
                    : AppSettings.IsAutoColor(style.LetterColorHex) ? ToMedia(b.FontColorHex, "#000000")
                    : ToMedia(style.LetterColorHex, "#000000");
                var alignName = string.IsNullOrEmpty(b.Align) ? style.LetterAlign : b.Align;
                // 텍스트박스엔 지금 그려진 줄을 그대로 띄움 (직접 나눈 블록은 적은 대로, 자동은 식자가 나눈 대로)
                // 여기서 글을 고치면 그 줄이 블록에 박힘(ManualLines)
                string editText = b.Translation;
                if (!b.ManualLines)
                    try { if (TextRenderer.DrawnLines(LetterBase!, _letterBlocks, bs.X, bs.Y, style, i, LetterCommon()) is { Length: > 0 } drawn) editText = string.Join("\n", drawn); }
                    catch { }
                var tb = new TextBox
                {
                    Text = editText,
                    TextWrapping = TextWrapping.NoWrap,
                    TextAlignment = alignName switch { "Left" => TextAlignment.Left, "Right" => TextAlignment.Right, _ => TextAlignment.Center },
                    VerticalContentAlignment = VerticalAlignment.Center,
                    AcceptsReturn = true,
                    FontFamily = new FontFamily(string.IsNullOrWhiteSpace(shown.FontFamily) ? style.LetterFontFamily : shown.FontFamily),
                    FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                    FontStyle = b.Italic || style.LetterItalic ? FontStyles.Italic : FontStyles.Normal,
                    FontSize = Math.Max(6, px * _scale),
                    Foreground = new SolidColorBrush(fg),
                    Style = null,   // 테마 틀을 안 씀 (어두운 테마에선 바탕이 짙은 회색이 돼 원고 위 글이 묻힘)
                    Background = new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)),
                    CaretBrush = new SolidColorBrush(fg),
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(0),
                    Cursor = Cursors.IBeam,
                    Tag = i,
                };
                tb.TextChanged += LetterBox_TextChanged;
                tb.PreviewKeyDown += (_, a) => { if (a.Key == Key.Escape) { a.Handled = true; EndLetterEdit(); } };
                // 다른 칸으로 커서가 가면 글 고치기를 끝냄 (상자를 다시 띄우느라 사라지는 건 끝이 아님)
                tb.LostKeyboardFocus += (_, _) =>
                {
                    if (_rebuildingBoxes) return;
                    Dispatcher.BeginInvoke(() => { if (_editBlock == i && !tb.IsKeyboardFocusWithin) EndLetterEdit(); });
                };
                host.Children.Add(tb);
                Dispatcher.BeginInvoke(() => { if (_editBlock == i && tb.IsVisible && !tb.IsKeyboardFocusWithin) { tb.Focus(); if (_selectAllOnEdit) { tb.SelectAll(); _selectAllOnEdit = false; } else tb.CaretIndex = tb.Text.Length; } },
                    System.Windows.Threading.DispatcherPriority.Input);
            }
            else
            {
                // 글 상자를 보이지 않는 Thumb이 덮어 끌기를 받음 (클릭 선택, 두 번 클릭 글 고치기) — 끌면 글 자리째 옮김
                var body = new System.Windows.Controls.Primitives.Thumb
                {
                    Template = InvisibleThumb, Cursor = Cursors.SizeAll, Tag = "body",
                    Width = tight.Width, Height = tight.Height, Margin = tightAt, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                };
                double movedX = 0, movedY = 0;
                bool moving = false;
                body.DragStarted += (_, _) => { movedX = movedY = 0; moving = false; };
                body.DragDelta += (_, a) =>
                {
                    movedX += a.HorizontalChange; movedY += a.VerticalChange;
                    if (!moving && Math.Abs(movedX) + Math.Abs(movedY) < 4) return;   // 클릭하다 조금 흔들린 건 옮기기가 아님
                    // 처음 움직일 때 쌓인 만큼 한꺼번에 옮김 (커서와 상자가 안 어긋나게)
                    var (dx, dy) = ToCanvas(moving ? a.HorizontalChange : movedX, moving ? a.VerticalChange : movedY);
                    moving = true;
                    Canvas.SetLeft(host, Canvas.GetLeft(host) + dx);
                    Canvas.SetTop(host, Canvas.GetTop(host) + dy);
                };
                body.DragCompleted += (_, _) => { if (moving) Commit(); moving = false; };
                host.Children.Add(body);
                // 터널링 단계에서 받음 (Thumb이 누름을 먹기 전에 선택·두 번 클릭을 봄)
                host.PreviewMouseLeftButtonDown += (_, a) =>
                {
                    if (_busy) { a.Handled = true; return; }
                    if (_spaceDown) { a.Handled = true; StartPan(a); return; }   // 손 도구 — 상자 위에서도 화면을 끎
                    if (_addingBlock) { a.Handled = true; AddBlockAt(a.GetPosition(EditLayer)); return; }   // 새 글 자리를 고르는 중 — 다른 풍선 위여도 그 자리에 넣음
                    if (_editBlock >= 0)
                    {
                        // 다른 풍선의 글 고치기를 끝냄 (상자들이 새로 떠서 이 상자는 사라짐)
                        a.Handled = true;
                        EndLetterEdit();
                        SelectBlock(i);
                        return;
                    }
                    SelectBlock(i);
                    if (a.ClickCount >= 2 && a.OriginalSource is DependencyObject src && IsInside(src, body)) { a.Handled = true; BeginLetterEdit(i); }
                };

                // 여덟 방향 손잡이 — 잡은 쪽만 움직이고 맞은편 변·모서리는 제자리 (돌린 상자에서도)
                foreach (var (hx, hy, tag, cursor) in BoxHandles)
                {
                    var grip = new System.Windows.Controls.Primitives.Thumb
                    {
                        Template = HandleThumb, Width = 11, Height = 11, Tag = tag, Cursor = cursor,
                        HorizontalAlignment = hx < 0 ? HorizontalAlignment.Left : hx > 0 ? HorizontalAlignment.Right : HorizontalAlignment.Center,
                        VerticalAlignment = hy < 0 ? VerticalAlignment.Top : hy > 0 ? VerticalAlignment.Bottom : VerticalAlignment.Center,
                        Margin = new Thickness(hx < 0 ? -6 : 0, hy < 0 ? -6 : 0, hx > 0 ? -6 : 0, hy > 0 ? -6 : 0),
                    };
                    grip.DragDelta += (_, a) =>
                    {
                        double w0 = host.Width, h0 = host.Height;
                        double w1 = Math.Max(24, w0 + hx * a.HorizontalChange), h1 = Math.Max(20, h0 + hy * a.VerticalChange);
                        var (cx, cy) = ToCanvas(hx * (w1 - w0) / 2, hy * (h1 - h0) / 2);   // 상자 가운데가 옮겨 갈 만큼 (화면 방향)
                        Canvas.SetLeft(host, Canvas.GetLeft(host) + cx - (w1 - w0) / 2);
                        Canvas.SetTop(host, Canvas.GetTop(host) + cy - (h1 - h0) / 2);
                        host.Width = w1; host.Height = h1;
                    };
                    grip.DragCompleted += (_, _) => Commit();
                    host.Children.Add(grip);
                }

                // 돌리기 손잡이 (위쪽 동그라미) — 상자 가운데를 축으로 돎. Shift는 15°씩, 0° 근처는 0°에 붙음
                host.Children.Add(new Border
                {
                    Width = 1.5, Height = 16, Background = Brushes.HotPink, IsHitTestVisible = false, Tag = "stem",
                    VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -17, 0, 0),
                });
                var spin = new System.Windows.Controls.Primitives.Thumb
                {
                    Template = RoundThumb, Width = 13, Height = 13, Tag = "rot", Cursor = Cursors.Hand,
                    VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -29, 0, 0),
                    ToolTip = Loc.T("끌어서 돌린다냥 (Shift: 15°씩)"),
                };
                double armX = 0, armY = 0;   // 상자 가운데에서 손잡이까지 (화면 방향)
                spin.DragStarted += (_, _) => (armX, armY) = ToCanvas(0, -(host.Height / 2 + 22));
                spin.DragDelta += (_, a) =>
                {
                    var (dx, dy) = ToCanvas(a.HorizontalChange, a.VerticalChange);
                    armX += dx; armY += dy;
                    double deg = Math.Atan2(armX, -armY) * 180 / Math.PI;   // 위가 0°, 시계 방향이 +
                    if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) deg = Math.Round(deg / 15) * 15;
                    else if (Math.Abs(deg) < 2) deg = 0;
                    turn.Angle = deg;
                };
                spin.DragCompleted += (_, _) =>
                {
                    if (i >= _letterBlocks.Count) return;
                    double deg = Math.Round(turn.Angle, 1);
                    if (Math.Abs(deg - _letterBlocks[i].RotationDeg) < 0.05) return;
                    SetBlock(i, _letterBlocks[i] with { RotationDeg = deg });
                    if (CmbBlocks.SelectedIndex == i) { _syncingBlockUi = true; TxtBRot.Text = Num(deg, "0.#"); _syncingBlockUi = false; }
                    TxtStatus.Text = Loc.T("글을 돌렸다냥 — [다시 식자]로 반영하라냥");
                    Dispatcher.BeginInvoke(RefreshLetter);
                };
                host.Children.Add(spin);
            }

            Canvas.SetLeft(host, rect.X * _scale);
            Canvas.SetTop(host, rect.Y * _scale);
            placed = BoxOf(host, zoom);
            EditLayer.Children.Add(host);
        }
        StyleBoxes();
        ShowAutoValues();
        if (_editBlock < 0) ShowBlockText(selected);   // 다시 식자해 줄이 달라졌으면 글 칸도 그 줄로
    }

    /// <summary>보이지 않는 몸통 Thumb의 틀 (투명 바탕, 클릭·끌기는 받음)</summary>
    private static readonly ControlTemplate InvisibleThumb = MakeInvisibleThumb();

    /// <summary>여덟 방향 손잡이 (가로 쪽, 세로 쪽, 이름, 커서)</summary>
    private static readonly (int X, int Y, string Tag, System.Windows.Input.Cursor Cursor)[] BoxHandles =
    [
        (-1, -1, "nw", Cursors.SizeNWSE), (0, -1, "n", Cursors.SizeNS), (1, -1, "ne", Cursors.SizeNESW),
        (-1, 0, "w", Cursors.SizeWE), (1, 0, "e", Cursors.SizeWE),
        (-1, 1, "sw", Cursors.SizeNESW), (0, 1, "s", Cursors.SizeNS), (1, 1, "size", Cursors.SizeNWSE),
    ];

    /// <summary>손잡이 틀 (흰 바탕에 분홍 테두리라 어두운·밝은 그림 어디서나 보임), 돌리기 손잡이는 동그라미</summary>
    private static readonly ControlTemplate HandleThumb = MakeHandleThumb(1.5), RoundThumb = MakeHandleThumb(7);

    /// <summary>손잡이 Thumb의 틀을 만듦</summary>
    /// <param name="radius">모서리 둥글기</param>
    /// <returns>봉인된 틀</returns>
    private static ControlTemplate MakeHandleThumb(double radius)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, Brushes.White);
        border.SetValue(Border.BorderBrushProperty, Brushes.HotPink);
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1.5));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        var template = new ControlTemplate(typeof(System.Windows.Controls.Primitives.Thumb)) { VisualTree = border };
        template.Seal();
        return template;
    }

    /// <summary>보이지 않는(투명 바탕) Thumb의 틀을 만듦</summary>
    /// <returns>봉인된 틀</returns>
    private static ControlTemplate MakeInvisibleThumb()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var template = new ControlTemplate(typeof(System.Windows.Controls.Primitives.Thumb)) { VisualTree = border };
        template.Seal();
        return template;
    }

    /// <summary>node가 ancestor 안에 있는지 (비주얼·논리 트리를 따라 올라가며 봄)</summary>
    private static bool IsInside(DependencyObject? node, DependencyObject ancestor)
    {
        for (; node != null; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (ReferenceEquals(node, ancestor)) return true;
        return false;
    }

    /// <summary>선택한 풍선의 상자만 또렷하게(분홍 테두리·손잡이), 나머지는 옅은 점선으로</summary>
    private void StyleBoxes()
    {
        int selected = CmbBlocks.SelectedIndex;
        foreach (var child in EditLayer.Children)
        {
            if (child is not Grid host || host.Tag is not int i) continue;
            bool on = i == selected;
            foreach (var inner in host.Children)
            {
                if (inner is System.Windows.Shapes.Rectangle { Tag: "area" } area)
                {
                    // 글 자리: 고른 풍선에만 옅은 점선
                    area.Stroke = Brushes.HotPink;
                    area.StrokeThickness = 1;
                    area.StrokeDashArray = new DoubleCollection { 5, 4 };
                    area.Opacity = 0.6;
                    area.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                }
                else if (inner is System.Windows.Shapes.Rectangle frame)
                {
                    // 글 상자: 고르면 분홍 실선, 아니면 옅은 점선
                    frame.Stroke = on ? Brushes.HotPink : Brushes.DeepSkyBlue;
                    frame.StrokeThickness = on ? 2 : 1;
                    frame.StrokeDashArray = on ? null : new DoubleCollection { 4, 3 };
                    frame.Opacity = on ? 1 : 0.55;
                }
                else if (inner is System.Windows.Controls.Primitives.Thumb { Tag: not "body" } grip)
                    grip.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                else if (inner is Border { Tag: "stem" } stem)
                    stem.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            }
            Canvas.SetZIndex(host, on ? 1 : 0);   // 겹친 상자에선 고른 것이 위 (손잡이를 잡을 수 있게)
        }
    }

    /// <summary>그 풍선의 글을 그 자리에서 고치기 시작함 (그림에서 그 풍선을 빼고 텍스트박스를 띄움)</summary>
    private void BeginLetterEdit(int i)
    {
        if (i < 0 || i >= _letterBlocks.Count || _letterBlocks[i].Hidden) return;
        _editBlock = i;
        RefreshLetter();
        TxtStatus.Text = Loc.T("글을 고치는 중이다냥 — Enter로 줄 나눔, 다른 곳 클릭이나 Esc로 끝");
    }

    /// <summary>제자리 글 고치기를 끝냄 (고친 글로 다시 식자한 그림을 보여 줌)</summary>
    private void EndLetterEdit()
    {
        if (_editBlock < 0) return;
        int i = _editBlock;
        _editBlock = -1;
        _selectAllOnEdit = false;
        // 아무것도 안 적은 새 글은 남기지 않음
        if (i < _letterBlocks.Count && _letterBlocks[i].Added && string.IsNullOrWhiteSpace(_letterBlocks[i].Translation)) { RemoveBlock(i); return; }
        RefreshLetter();
    }

    /// <summary>상자의 화면 좌표를 식자할 그림 좌표로 바꿈 (÷ 확대 배율)</summary>
    private static LetterBox BoxOf(Grid host, double zoom) =>
        new(Canvas.GetLeft(host) / zoom, Canvas.GetTop(host) / zoom, host.Width / zoom, host.Height / zoom);

    /// <summary>상자를 놓았을 때 옮기거나 늘렸으면 그 자리를 원본 좌표로 블록에 저장함</summary>
    /// <remarks>placed 그대로면 안 바꿈 (손잡이만 눌러도 DragCompleted가 옴). 저장하면 ManualRect가 켜져 자동 폭 넓히기를 건너뜀
    /// 저장 사각형은 상자 그대로가 아니라 상자가 '글 자리'가 되는 블록 (LetterScale.CommitBox)
    /// 비율은 띄울 때 값(shownWith)으로 되돌림 — 놓을 때 다시 구하면 원본이 잠겼던 상자가 쪽 밖 좌표로 저장돼 글이 빠짐</remarks>
    /// <param name="placed">상자를 띄운 자리나 지난번에 놓은 자리 (식자할 그림 좌표)</param>
    /// <param name="zoom">띄울 때의 확대 배율</param>
    /// <param name="shownWith">띄울 때 쓴 비율</param>
    /// <returns>상자가 지금 놓인 자리 (다음에 놓을 때의 기준)</returns>
    private LetterBox CommitBoxRect(Grid host, LetterBox placed, double zoom, LetterScale shownWith)
    {
        var now = BoxOf(host, zoom);
        if (host.Tag is not int i || i >= _letterBlocks.Count) return now;
        if (shownWith.CommitBox(placed, now) is not { } r) return placed;
        SetBlock(i, _letterBlocks[i] with { X1 = r.X1, Y1 = r.Y1, X2 = r.X2, Y2 = r.Y2, ManualRect = true });
        TxtStatus.Text = Loc.T("블록 자리·크기를 바꿨다냥 — [다시 식자]로 반영하라냥");
        // 놓은 자리에 다시 식자해 보임 — 지금은 손잡이 이벤트 안이라 상자 교체는 이벤트가 끝난 뒤로 미룸
        Dispatcher.BeginInvoke(RefreshLetter);
        return now;
    }

    // 같은 쪽(같은 사이드카·식자 전 원고)이면 지난 비율을 재사용 — 원본 크기가 0인 사이드카는 파일을 읽어야 해서 입력마다 구하면 느림
    // 쪽이 바뀌면 참조가 달라 저절로 다시 구함 (ToBitmapCached와 같은 방식)
    private (LetterSidecar Sidecar, Mat Base, LetterScale Scale)? _letterScale;

    /// <summary>원본 기준 블록 좌표 → 식자 전 원고 좌표의 축별 비율 (최종 식자와 같은 계산)</summary>
    /// <returns>축별 비율 (원본이 잠겨 못 구하면 1)</returns>
    private LetterScale LetterScaleNow(LetterSidecar sc, Mat baseImg)
    {
        if (_letterScale is { } c && ReferenceEquals(c.Sidecar, sc) && ReferenceEquals(c.Base, baseImg)) return c.Scale;
        LetterScale scale;
        // 원본이 잠겨 Resolve가 던지면 (최종 식자도 실패) 창이 안 죽게 비율 1로 띄우고 기억은 안 함
        // 그 상자는 놓을 때도 띄울 때 비율(1)로 되돌림 (RebuildLetterBoxes → CommitBoxRect)
        try { scale = LetterScale.Resolve(baseImg.Width, baseImg.Height, sc.SrcW, sc.SrcH, sc.Source); }
        catch { return LetterScale.One; }
        _letterScale = (sc, baseImg, scale);
        return scale;
    }

    /// <summary>제자리 텍스트박스를 고치면 블록에 저장하고 글 칸에도 반영함</summary>
    private void LetterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is not TextBox tb || tb.Tag is not int i || i >= _letterBlocks.Count) return;
        if (_syncingBlockUi) return;   // 글 칸에서 친 걸 받아 적는 중 — 블록은 글 칸 쪽이 이미 바꿈
        // 텍스트박스에 보이는 줄이 곧 식자되는 줄 — 여기서 고친 글은 줄을 직접 나눈 것으로 둠
        SetBlock(i, _letterBlocks[i] with { Translation = tb.Text.Replace("\r\n", "\n"), ManualLines = true }, "text:" + i);
        if (CmbBlocks.SelectedIndex == i)
        { ShowText(DrawnText.Plain(_letterBlocks[i].Translation), i); _syncingBlockUi = true; ChkBManualLines.IsChecked = true; _syncingBlockUi = false; }
    }

    /// <summary>#RRGGBB를 WPF 색으로 바꿈</summary>
    /// <param name="hex">#RRGGBB (비었으면 fallbackHex를 씀)</param>
    /// <returns>WPF 색 (못 읽으면 검정)</returns>
    private static Color ToMedia(string hex, string fallbackHex)
    {
        var h = string.IsNullOrWhiteSpace(hex) ? fallbackHex : hex;
        if (h.StartsWith('#') && h.Length == 7)
            try
            {
                return Color.FromRgb(Convert.ToByte(h[1..3], 16), Convert.ToByte(h[3..5], 16), Convert.ToByte(h[5..7], 16));
            }
            catch { }
        return Colors.Black;
    }
}
