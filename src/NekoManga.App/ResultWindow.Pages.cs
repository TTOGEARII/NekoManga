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

// 페이지 읽기·이웃 장 미리 읽기·페이지 전환(LoadPage)·넘김 버튼
public partial class ResultWindow
{
    /// <summary>디스크에서 읽은 한 페이지 묶음 (결과물·사이드카·식자 전 원고·마스크)</summary>
    private sealed record PageData(Mat Img, LetterSidecar? Sidecar, Mat? Base,
        MaskSidecar? MaskSc = null, Mat? Mask = null, Mat? Pre = null, Mat? PreDisp = null, DiskStamp Stamp = default, string ViewPath = "", Mat? Retouch = null, bool RetouchUnreadable = false,
        Mat? Kinds = null,   // Kinds: 마스크의 종류 지도 (비치는 검열 조각을 가리는 데 씀 — 없을 수 있음)
        Mat? Patched = null, SfxOverlay? Sfx = null, string? SfxProblem = null,   // 효과음·글: 패치를 얹은 base·완료 블록, 기록·그림을 못 읽은 까닭 (없으면 null)
        RedrawnPage? Redrawn = null)   // 글자 지운 자리를 다시 그린 쪽의 그리기 전 그림 (없으면 null)
    {
        /// <summary>효과음·글 파일을 못 읽었는지</summary>
        public bool SfxUnreadable => SfxProblem != null;

        /// <summary>들고 있는 Mat을 전부 해제함</summary>
        public void Dispose() { Img.Dispose(); Base?.Dispose(); Mask?.Dispose(); Pre?.Dispose(); PreDisp?.Dispose(); Retouch?.Dispose(); Kinds?.Dispose(); Patched?.Dispose(); Sfx?.Dispose(); Redrawn?.Dispose(); }
    }

    /// <summary>원본 원고 경로 (--result 모드면 ViewPath)</summary>
    private static string SourceOf(PageRef r) => string.IsNullOrEmpty(r.Source) ? r.ViewPath : r.Source;

    /// <summary>검열이 없어 원본을 그대로 복사한 결과물 경로 (확장자는 Source 기준)</summary>
    private static string AsIsOf(PageRef r) => PipelineRunner.AsIsPathFor(r.OutPath, SourceOf(r));

    /// <summary>지금 보여 줄 파일 (결과물이 있으면 결과물, 없으면 보던 파일)</summary>
    /// <remarks>결과 이름은 원고 하나로 정해져서 그 자리의 결과물은 이 원고 것임. --result 모드(원본 모름)는 보던 파일 그대로</remarks>
    /// <returns>보여 줄 파일 경로</returns>
    private static string ResolveView(PageRef r)
    {
        if (string.IsNullOrEmpty(r.OutPath) || string.IsNullOrEmpty(r.Source)) return r.ViewPath;
        var p = PipelineRunner.ResolveResultPath(r.OutPath, SourceOf(r));   // 메인 창 ResolveViewPath와 같은 규칙 (Core 한 곳)
        if (!string.Equals(p, SourceOf(r), StringComparison.OrdinalIgnoreCase)) return p;
        return File.Exists(r.ViewPath) ? r.ViewPath : p;   // 결과물이 없음 → 보던 파일 (지워졌으면 원본)
    }

    /// <summary>페이지의 디스크 변경 도장 (Result = 결과물 파일만, All = 보던 파일·사이드카까지)</summary>
    /// <remarks>미리 읽은 이웃 장이 그 사이 바뀌면(검토 대기가 되거나 결과물이 생김) All이 달라져 다시 읽음
    /// 해시 대신 값을 이어 붙임 (32비트 해시는 충돌 가능). 기본값(빈 문자열) = 모름 → 다시 읽기</remarks>
    private readonly record struct DiskStamp(string Result, string All)
    {
        public bool IsEmpty => string.IsNullOrEmpty(All);
    }

    /// <summary>이 페이지 파일들의 디스크 도장을 찍음</summary>
    /// <returns>도장 (빈 자리표 페이지면 기본값)</returns>
    private static DiskStamp StampOf(PageRef r)
    {
        if (string.IsNullOrEmpty(r.OutPath)) return default;   // 빈 자리표(페이지 없음)라 사이드카 경로를 못 만듦
        // 파일 상태 문자열 — 수정 시각:크기; (없으면 -; 오류면 !;)
        static string Stat(string p)
        {
            try { var fi = new FileInfo(p); return fi.Exists ? $"{fi.LastWriteTimeUtc.Ticks}:{fi.Length};" : "-;"; }
            catch { return "!;"; }
        }
        var result = Stat(r.OutPath) + Stat(AsIsOf(r));
        var rest = Stat(r.ViewPath) + Stat(LetterSidecar.JsonPathFor(r.OutPath)) + Stat(LetterSidecar.BasePathFor(r.OutPath))
                 + Stat(MaskSidecar.JsonPathFor(r.OutPath)) + Stat(MaskSidecar.MaskPathFor(r.OutPath)) + Stat(MaskSidecar.PrePathFor(r.OutPath))
                 + Stat(RetouchSidecar.JsonPathFor(r.OutPath)) + Stat(RetouchSidecar.PngPathFor(r.OutPath))
                 + Stat(RedrawnPage.JsonPathFor(r.OutPath))
                 + Stat(SfxSidecar.JsonPathFor(r.OutPath)) + Stat(TextSidecar.JsonPathFor(r.OutPath));   // 효과음·글 그림은 기록보다 먼저 쓰여 기록만 봄
        return new DiskStamp(result, result + rest);
    }
    private readonly Dictionary<int, Task<PageData>> _prefetch = [];   // 이웃 페이지 미리 읽기 (번호 → 읽는 작업)
    private int _loadGen;   // LoadPage 호출 번호 (오래된 읽기 결과를 버리는 용도)

    private const int MaskDispMax = 1600;   // 마스크 표시용 축소본의 긴 변 최대(px)
    private static volatile string? _sfxFont;   // 글꼴로 그리는 효과음 블록의 글꼴 (창을 열 때의 식자 글꼴 설정)

    /// <summary>한 페이지를 디스크에서 읽음 (백그라운드에서 부름)</summary>
    /// <returns>결과물·사이드카·마스크 묶음 (그림을 못 읽으면 Img가 빔)</returns>
    private static PageData ReadPage(PageRef r)
    {
        var stamp = StampOf(r);   // 읽기 시작 때 찍음 — 읽는 중에 바뀐 건 다음 비교에서 잡힘
        var path = ResolveView(r);
        var img = File.Exists(path) ? ImgIo.Read(path, ImreadModes.Color) : new Mat();
        if (img.Empty() && !string.Equals(path, r.ViewPath, StringComparison.OrdinalIgnoreCase))
        {
            // 결과물을 못 읽음(쓰는 중·깨짐) → 보던 파일로. 빈 도장이라 다음 방문 때 다시 읽음
            img.Dispose(); path = r.ViewPath; stamp = default;
            img = File.Exists(path) ? ImgIo.Read(path, ImreadModes.Color) : new Mat();
        }
        if (img.Empty()) return new PageData(img, null, null, Stamp: stamp, ViewPath: path);
        var sc = LetterSidecar.Load(r.OutPath);                   // 번역을 돌린 페이지에만 있음
        // 사이드카는 이 원고 것만 씀 (다른 화 것이 섞이면 안 됨). 폴더를 옮긴 경우는 이름+길이/크기로 허용
        MaskSidecar? msc = MaskSidecar.Load(r.OutPath);   // 마스크 탭도 이걸 씀
        if (msc != null && !string.IsNullOrEmpty(r.Source) && !msc.MatchesSource(r.Source)) msc = null;
        (int, int)? dims = msc != null ? (msc.SrcW, msc.SrcH) : (img.Width, img.Height);
        if (sc != null && !string.IsNullOrEmpty(r.Source) && !sc.BelongsTo(r.Source, dims))
        {
            // 길이 기록이 없는 옛 사이드카 — 채색으로 크기가 달라졌을 수 있어 원고의 실제 크기로 한 번 더 봄
            (int, int)? srcDims = null;
            if (sc.SrcLen == 0 && msc == null)
                try { if (File.Exists(r.Source)) { using var si = ImgIo.Read(r.Source); if (!si.Empty()) srcDims = (si.Width, si.Height); } } catch { }
            if (srcDims == null || !sc.BelongsTo(r.Source, srcDims)) sc = null;
        }
        var b = sc != null ? ImgIo.Read(sc.BasePath) : null;
        if (b is { } bm && bm.Empty()) { bm.Dispose(); b = null; }
        // 손질 레이어는 이 원고의 것이고 크기가 같을 때만 씀
        Mat? retouch = null;
        bool retouchUnreadable = false;
        if (sc != null && b != null)
            try { retouch = RetouchSidecar.Load(r.OutPath, sc.Source, b.Width, b.Height); }
            catch (IOException) { retouchUnreadable = true; }   // 쥐여 있으면 빈 레이어로 덮지 않게 탭을 막음
        // 효과음: 손질 탭 바탕은 지운 조각을 얹은 그림, 생성 그림은 식자 뒤에 얹음
        Mat? patched = null;
        SfxOverlay? sfx = null;
        string? sfxProblem = null;
        if (sc != null && b != null)
            try
            {
                sfx = SfxOverlay.ForPage(r.OutPath, sc.Source, b, _sfxFont);
                if (sfx != null) { patched = b.Clone(); sfx.ApplyPatches(patched); }
            }
            catch (IOException ex) { sfx?.Dispose(); sfx = null; patched?.Dispose(); patched = null; sfxProblem = ex.Message; }   // 못 읽으면 효과음·글 없이 보이고 그 까닭을 알림

        // 마스크 사이드카는 검열 제거를 켜고 돌린 페이지에만 있음. 표시용 축소본도 미리 만듦
        Mat? mask = null, pre = null, preDisp = null, kinds = null;
        if (msc != null)
        {
            mask = MaskSidecar.LoadMask(r.OutPath);
            if (MaskSidecar.HasPre(r.OutPath)) pre = ImgIo.Read(MaskSidecar.PrePathFor(r.OutPath), ImreadModes.Color);
            if (pre is { } pm && pm.Empty()) { pm.Dispose(); pre = null; }
            if (mask != null && pre != null && mask.Size() != pre.Size()) { mask.Dispose(); mask = null; }
            if (mask == null || pre == null) { mask?.Dispose(); pre?.Dispose(); mask = pre = null; msc = null; }
            else
            {
                double ds = Math.Min(1.0, (double)MaskDispMax / Math.Max(pre.Width, pre.Height));
                preDisp = new Mat();
                Cv2.Resize(pre, preDisp, new Size((int)Math.Round(pre.Width * ds), (int)Math.Round(pre.Height * ds)), 0, 0, InterpolationFlags.Area);
                kinds = MaskSidecar.LoadKinds(r.OutPath);   // 점선·조각 묶음이 비치는 검열 조각을 2차와 같게 보게 (못 읽으면 null — 전처럼 봄)
            }
        }
        var redrawn = sc != null && b != null ? RedrawnPage.Load(r.OutPath, sc.BasePath, b) : null;
        return new PageData(img, sc, b, msc, mask, pre, preDisp, stamp, path, retouch, retouchUnreadable, kinds, patched, sfx, sfxProblem, redrawn);
    }

    /// <summary>페이지를 읽는 작업을 받음 (미리 읽어 둔 게 있으면 그것)</summary>
    private Task<PageData> FetchPage(int i) => FetchPage(i, out _);

    /// <summary>페이지를 읽는 작업을 받음 (미리 읽어 둔 것이었는지 알려 줌)</summary>
    /// <param name="cached">미리 읽어 둔 걸 돌려줬는지 (그때만 디스크 도장 비교가 의미 있음)</param>
    private Task<PageData> FetchPage(int i, out bool cached)
    {
        cached = _prefetch.TryGetValue(i, out var t);
        if (!cached)
        {
            var p = _refs[i];
            t = Task.Run(() => ReadPage(p)); _prefetch[i] = t;
        }
        return t!;
    }

    /// <summary>미리 읽어 둔 이 페이지를 버림 (디스크의 결과물·사이드카가 바뀐 뒤 다시 읽게)</summary>
    private void InvalidatePrefetch(int i)
    {
        if (_prefetch.Remove(i, out var t))
            t.ContinueWith(x => { if (x.Status == TaskStatus.RanToCompletion) x.Result.Dispose(); });
    }

    /// <summary>현재 페이지의 양옆을 미리 읽고 멀어진 건 버림 (넘길 때 디코딩을 안 기다리게)</summary>
    private void PrefetchNeighbors()
    {
        foreach (var k in _prefetch.Keys.Where(k => Math.Abs(k - _index) > 1).ToList())
        {
            var t = _prefetch[k]; _prefetch.Remove(k);
            t.ContinueWith(x => { if (x.Status == TaskStatus.RanToCompletion) x.Result.Dispose(); });
        }
        if (_index > 0) FetchPage(_index - 1);
        if (_index < _refs.Count - 1) FetchPage(_index + 1);
    }

    private bool _loading;   // 페이지 읽는 중 ([지우기] 적용을 막음 — 옛 _img를 지우는 사이 복원이 쓰면 안 됨)

    /// <summary>페이지를 전환함 (읽기는 백그라운드, 읽는 동안 넘김 버튼만 잠금)</summary>
    /// <param name="idx">열 페이지 번호</param>
    /// <param name="fit">true면 화면 맞춤으로 시작</param>
    private async void LoadPage(int idx, bool fit)
    {
        var statusAfter = _statusAfterLoad; _statusAfterLoad = null;   // 이 호출의 안내 — 일찍 끝나면(경합·취소) 버림, 다른 페이지로 새지 않게
        if (_busy) return;                 // 복원이 돌고 있으면 _img를 건드리지 않음
        if (!_loading) SettleMaskBeforeLeaving();   // 찍다 만 다각형은 닫고, 달라진 게 없으면 고친 것으로 안 침 (아래 안내가 맞게 먼저)
        bool maskEdited = _maskDirty && !_loading; int leaving = _index;
        // 작업이 도는 중이고 이 장이 아직 안 끝났으면 (대기·진행 중) 저장한 마스크 쓰임을 알려 줌
        bool leavingUnfinished = maskEdited && JobRunning && !IsWaitingPage && !_pageFinished;
        bool leavingPartial = maskEdited && !JobRunning && _isPartial?.Invoke(SourceOf(_refs[leaving])) == true;   // 검열 제거만 남은 장: 다음 [시작]이 이 마스크로 돎
        if (!ConfirmDiscard(autoSaveMask: true))
        {
            // 못 넘김 (마스크 저장 실패·확인 취소) — 콤보만 새 장을 가리키고 있으니 보던 장으로 되돌림
            if (CmbPages.SelectedIndex != _index) CmbPages.SelectedIndex = _index;
            return;
        }
        // 묻지 않고 저장했으니 저장했다고 알림 (넘어간 장의 상태 줄에 한 번)
        if (maskEdited && Math.Clamp(idx, 0, _refs.Count - 1) != leaving)
            statusAfter ??= _pendingPages.Contains(leaving) ? Loc.T("앞 장의 고친 마스크를 저장했다냥 (✎) — [고친 장 모두 다시 렌더링]으로 반영한다냥")
                          : leavingUnfinished ? Loc.T("앞 장의 고친 마스크를 저장했다냥 — 검열 제거가 아직이면 이 마스크로 돈다냥")
                          : leavingPartial ? Loc.T("앞 장의 고친 마스크를 저장했다냥 — [시작]으로 이어서 할 때 이 마스크로 돈다냥")
                                              : Loc.T("앞 장의 고친 마스크를 저장했다냥");
        StashRegenFields();                // 떠나는 페이지의 재생성 값을 기억
        int gen = ++_loadGen;

        idx = Math.Clamp(idx, 0, _refs.Count - 1);
        _index = idx;
        _loading = true;
        TxtFile.Text = System.IO.Path.GetFileName(_refs[idx].ViewPath);
        TxtFile.ToolTip = _refs[idx].ViewPath;
        TxtCount.Text = $"{idx + 1} / {_refs.Count}";
        BtnPrev.IsEnabled = BtnNext.IsEnabled = false;
        if (CmbPages.SelectedIndex != idx) CmbPages.SelectedIndex = idx;

        var task = FetchPage(idx, out bool cached);
        if (!task.IsCompleted) TxtStatus.Text = Loc.T("읽는 중이다냥...");
        PageData data; string? readError = null;
        try { data = await task; }
        catch (Exception ex) { data = new PageData(new Mat(), null, null); readError = ex.Message; }
        // 기다리는 사이 또 넘겼거나 창이 닫힘 — 결과는 _prefetch가 계속 소유하니 여기서 해제·제거 안 함
        // (지는 쪽이 이기는 쪽 키를 지우고 Mat을 해제하면 ObjectDisposedException으로 죽음)
        if (gen != _loadGen) return;
        // 도장 비교는 미리 읽어 둔 것에만 (방금 읽은 건 안 달라짐), stat이 많아 UI가 안 막히게 백그라운드에서
        DiskStamp? nowStamp = null;
        if (cached && readError == null) { var pr = _refs[idx]; nowStamp = await Task.Run(() => StampOf(pr)); if (gen != _loadGen) return; }
        if (nowStamp is { } now && (data.Stamp.IsEmpty || data.Stamp.All != now.All))
        {
            // 미리 읽은 뒤 디스크가 바뀜 (이웃 장이 '검토 대기'가 되거나 작업이 끝남) → 캐시를 버리고 다시 읽음
            // 이 시점엔 우리가 최신 LoadPage(gen 일치)라 _prefetch에서 뺀 결과는 우리만 쥠
            _prefetch.Remove(idx);
            data.Dispose();
            var pr2 = _refs[idx];
            var again = Task.Run(() => ReadPage(pr2));
            _prefetch[idx] = again;
            try { data = await again; }
            catch (Exception ex) { data = new PageData(new Mat(), null, null); readError = ex.Message; }
            if (gen != _loadGen) return;
        }
        _loading = false;
        _prefetch.Remove(idx);
        // 읽기에 실패한 경로(쓰는 중인 결과물 등)로는 안 갈아탐 — 보던 파일 유지
        if (!data.Img.Empty() && !string.IsNullOrEmpty(data.ViewPath) && !string.Equals(data.ViewPath, _refs[idx].ViewPath, StringComparison.OrdinalIgnoreCase))
        {
            // 창을 연 뒤 결과물이 생긴 장 → 보는 파일과 저장 대상을 결과물로 바꿈
            var src = SourceOf(_refs[idx]);
            SetViewPath(idx, data.ViewPath);
            // 메인 창은 아직 원본(대기·검토 대기·작업 중)인데 결과물을 보이는 경우: 어떤 결과물인지 알림
            if (_isDone?.Invoke(src) != true)
                statusAfter ??= JobRunning && _inJob?.Invoke(src) == true ? Loc.T("작업 중인 장이다냥 — 마지막으로 저장된 결과물을 보이고, 작업이 끝나면 새 결과물로 바뀐다냥")
                              : _isPartial?.Invoke(src) == true ? Loc.T("검열 제거만 된 결과물이다냥 — [시작]으로 이어서 하면 번역·식자까지 한다냥")
                              : Loc.T("지난 작업의 결과물이다냥 — 이 장을 다시 돌리면 새 결과물로 바뀐다냥");
        }
        else if (!data.Img.Empty() && _isPartial?.Invoke(SourceOf(_refs[idx])) == true)
            statusAfter ??= Loc.T("검열 제거만 된 결과물이다냥 — [시작]으로 이어서 하면 번역·식자까지 한다냥");   // 이미 결과물을 보던 장도 번역·식자가 남았음을 알림

        _img.Dispose();
        while (_undo.Count > 0) _undo.Pop().Dispose();
        _dirty = false;
        BtnSave.IsEnabled = false;
        BtnUndo.IsEnabled = false;
        InvalidateBitmap();
        ResetMaskState(data);
        _pageFinished = !data.Img.Empty() && PageFinished(idx);
        if (readError == null && !data.Img.Empty()) SyncEditedPage(idx, IsWaitingPage ? null : _maskSc);   // 방금 읽은 사이드카가 이 장의 최신 상태 (다시 렌더링 뒤엔 표시가 지워져 있음)

        _img = data.Img;
        BtnPrev.IsEnabled = _index > 0;
        BtnNext.IsEnabled = _index < _refs.Count - 1;
        PrefetchNeighbors();

        if (_img.Empty())
        {
            // 못 읽은 장은 앞 장의 식자 상태를 비움 (남기면 [고친 장 모두 다시 렌더링] 때 앞 장 블록이 쓰임)
            _sidecar = null; _letterBlocks = []; _letterCommon = 0; _letterDirty = false;
            ResetRetouch(); data.Retouch?.Dispose();
            DropSfx(); data.Patched?.Dispose(); data.Sfx?.Dispose();
            ShowRedrawn(null); data.Redrawn?.Dispose();
            _baseImg?.Dispose(); _baseImg = null;
            _letterPreview = false;
            DropLetterLive();
            EditLayer.Children.Clear();
            RefreshBlockCombo();
            RefreshSeedLockUi(); UpdateRegenHeader(_regenPerPage.ContainsKey(_index));   // 시드 고정 칸·머리글의 🔒도 앞 장 것이 안 남게 (이 가지는 LoadRegenFields까지 안 감)
            TxtStatus.Text = Loc.T("이미지를 읽지 못했다냥: ") + Path.GetFileName(_refs[_index].ViewPath) + (readError != null ? " — " + readError : "");
            ImgView.Source = null;
            Overlay.Children.Clear();
            return;
        }
        _sidecar = data.Sidecar;
        _letterBlocks = _sidecar?.Blocks.ToList() ?? [];
        _kept = new KeptTexts(_letterBlocks);
        _letterCommon = _sidecar?.CommonSize ?? 0;
        _letterDirty = false;
        ResetRetouch();   // base를 빌려 쓰므로 base보다 먼저 놓음
        DropSfx();        // 패치를 얹은 그림도 손질이 빌려 씀
        _baseImg?.Dispose();
        _baseImg = data.Base;
        (_patched, _sfx) = (data.Patched, data.Sfx);
        // 못 읽은 까닭(종류·파일·쥐임 여부)은 예외의 글 그대로
        if (data.SfxProblem is { } sfxProblem) statusAfter ??= Loc.F($"{sfxProblem} — 미리보기에서 효과음·제목이 빠지고 손질 탭을 막았다냥");
        // 저장된 손질은 바로 얹음 (식자 탭도 그 바탕에 식자함)
        if (data.Retouch != null)
        {
            try { if (_baseImg != null && _sidecar != null) _retouch = NewRetouch(data.Retouch); }
            catch (ArgumentException) { }   // 크기·채널이 안 맞으면 없는 셈
            if (_retouch == null) data.Retouch.Dispose();
        }
        _retouchUnreadable = data.RetouchUnreadable;
        ShowRedrawn(data.Redrawn);
        if (_retouchUnreadable) statusAfter ??= Loc.T("손질 파일을 다른 프로그램이 쥐고 있어 못 읽었다냥 — 손질 탭은 쪽을 다시 열면 쓸 수 있다냥");
        _letterPreview = false;
        DropLetterLive();   // 앞 장의 편집 화면 그림·고치던 풍선
        TabLetter.IsEnabled = _sidecar != null && _baseImg != null;
        TabRetouch.IsEnabled = TabLetter.IsEnabled && !_retouchUnreadable && !data.SfxUnreadable;   // 손질도 식자 정보·base가 있어야 함, 효과음·글 파일을 못 읽었으면 패치 없는 바탕을 재료로 쓰지 않게 막음
        if (!TabRetouch.IsEnabled && TabMode.SelectedItem == TabRetouch) TabMode.SelectedIndex = 0;
        if (!TabLetter.IsEnabled && TabMode.SelectedItem == TabLetter) TabMode.SelectedIndex = 0;   // 꺼진 식자 탭에 있으면 검열 지우기 탭으로
        TabDecensor.IsEnabled = _maskMat != null && _maskPre != null;   // ResetMaskState가 저장 마스크 없는 장에도 빈 마스크를 만듦 → 그림을 못 읽은 장만 꺼짐
        if (!TabDecensor.IsEnabled && TabMode.SelectedItem == TabDecensor) TabMode.SelectedIndex = 1;   // 꺼진 검열 지우기 탭에 있으면 식자 탭으로
        // 검토 대기 페이지(또는 마스크부터 열라는 요청)는 검열 지우기 탭의 마스크 보기로 시작
        if (TabDecensor.IsEnabled && (_startOnMask || IsWaitingPage)) { TabMode.SelectedItem = TabDecensor; RbViewMask.IsChecked = true; }
        else if (_startOnRetouch && TabRetouch.IsEnabled) TabMode.SelectedItem = TabRetouch;
        _startOnMask = _startOnRetouch = false;
        RefreshBlockCombo();
        UpdateMaskInfo();
        UpdateModeButtons();
        RefreshRegionPreview();

        if (fit) FitToWindow();
        Redraw();
        if (RegenMode) LoadRegenFields();   // 새 페이지의 재생성 값 (기억된 값 또는 설정값)
        TxtStatus.Text = statusAfter ?? (IsWaitingPage ? Loc.T("검토 대기 중이다냥 — 빨간 마스크를 고친 뒤 [검열 제거 시작]을 누르라냥")
                       : MaskMode ? (HasStoredMask ? Loc.T("빨간 마스크를 고친 뒤 [지우기] — 이 장만 검열 제거·식자를 다시 한다냥") : Loc.T("지울 곳을 칠한 뒤 [지우기] — 결과물에 바로 지운다냥"))
                       : Loc.T("결과 보기 — 칠하려면 [🎭 마스크 보기]다냥"));
    }

    /// <summary>LoadPage가 끝난 뒤 상태 줄에 둘 안내 (중간에 두면 끝의 기본 문구가 덮어씀)</summary>
    private string? _statusAfterLoad;

    /// <summary>이전 페이지로</summary>
    private void BtnPrev_Click(object sender, RoutedEventArgs e) => LoadPage(_index - 1, fit: true);
    /// <summary>다음 페이지로</summary>
    private void BtnNext_Click(object sender, RoutedEventArgs e) => LoadPage(_index + 1, fit: true);

    /// <summary>페이지 콤보에서 고른 페이지로 이동</summary>
    private void CmbPages_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || CmbPages.SelectedIndex < 0 || CmbPages.SelectedIndex == _index) return;
        LoadPage(CmbPages.SelectedIndex, fit: true);
    }
}
