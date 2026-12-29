using NekoManga.Core.Comfy;
using NekoManga.Core.Decensor;
using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary><see cref="PipelineRunner.TextRegenAsync"/>의 결과: 그린 창 수 / 전체 창 수 / 멈춘 까닭 (없으면 null). 사용자 취소는 예외로 올라감</summary>
internal readonly record struct TextRegenResult(int Drawn, int Total, string? Error);

// 글자 지운 자리 다시 그리기: LaMa로 지운 자리 중 바탕에 그림이 있는 곳만 ComfyUI SDXL로 다시 그림 (실패하면 그 쪽은 LaMa 결과)
// 검열 재생성과 코드·설정을 따로 둠 (영역·태그·2단계·시드 기록이 글자 자리엔 없음)
public partial class PipelineRunner
{
    /// <summary>프롬프트 하나를 기다리는 한도 (한 단계뿐이라 재생성보다 짧게). 시험이 줄여 씀</summary>
    internal TimeSpan TextRegenTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>그래프에 넣을 ControlNet 파일 이름 (<see cref="CheckTextRegenModels"/>가 설치된 이름으로 바꿨을 때만, 아니면 null = 설정대로)</summary>
    private string? _textRegenControlNet;

    /// <summary>대상 마스크의 창마다 SDXL로 그려 제 구멍과 그 둘레만 img에 붙임</summary>
    /// <remarks>창은 위에서 아래로 차례로 돎. 빈 조각이면 새 시드로 설정 횟수(TextRegenWhiteRetries)까지 다시 그려 나은 것을 고름.
    /// 창 하나가 첫 시도에서 실패하면 거기서 멈추고 그때까지 붙인 것은 둠 (서버가 죽었으면 창마다 한도까지 기다리므로), 까닭은 결과의 Error.
    /// 사용자 취소만 던짐. 올린 입력·출력은 어느 경우든 ComfyUI 폴더에서 치움</remarks>
    /// <param name="img">글자를 지운 그림 (BGR, 이 그림에 붙임)</param>
    /// <param name="regenMask">대상 마스크 (255 = 다시 그릴 자리)</param>
    /// <param name="pageIdx">쪽 번호 (올리는 파일 이름용)</param>
    /// <param name="blocks">번역 단계가 센 대상 블록 수 (진행 글에 보임)</param>
    /// <param name="touched">있으면 붙인 자리를 255로 적음 (8U, 그림 크기)</param>
    /// <returns>그린 창 수·전체 창 수·멈춘 까닭</returns>
    internal async Task<TextRegenResult> TextRegenAsync(ComfyClient client, string comfyOutputDir, Mat img, Mat regenMask, int pageIdx, CancellationToken ct, IProgress<string>? status = null,
        int blocks = 0, Mat? touched = null)
    {
        var windows = TextRegenPlan.WindowsFor(regenMask, img.Size(), settings.TextRegenCropSize);
        bool mono = !TextRegenPlan.IsColorPage(img);   // 붙이기 전에 잼 (붙인 조각 색이 판정에 안 섞이게)
        try
        {
            int retries = settings.TextRegenWhiteRetries;
            for (int k = 0; k < windows.Count; k++)
            {
                ct.ThrowIfCancellationRequested();
                var (w, hole) = (windows[k].Window, windows[k].Hole);
                int reach = TextRegenPasteReach(settings.TextRegenInpaintGrow, w.Scale);   // 그래프의 노이즈 마스크가 창에서 닿는 범위
                // 올릴 이름을 직접 지음 (서버는 overwrite=true라 그대로 씀, 답을 못 받고 끝나도 이 이름으로 치움)
                string upName = $"nm_textregen_{_tag}_{pageIdx}_{k}.png";
                // 블록 수도 같이 보임 (이 단계의 비용은 몇 블록을 SDXL로 보냈느냐)
                status?.Report(blocks > 0
                    ? Loc.F($"글자 자리 다시 그리는 중이다냥 (블록 {blocks}개 · 창 {k + 1}/{windows.Count})")
                    : Loc.F($"글자 자리 다시 그리는 중이다냥 ({k + 1}/{windows.Count})"));
                string? up = null;
                Mat? best = null; List<(double Hole, double Rim)> bestStats = [];
                try
                {
                    using (var crop = Scaled(img, w, InterpolationFlags.Area))
                    using (var cropHole = hole.Size() == crop.Size() ? hole.Clone() : hole.Resize(crop.Size(), 0, 0, InterpolationFlags.Nearest))
                        up = await client.UploadImageAsync(MosaicDetector.ToMaskedPng(crop, cropHole), upName, ct);
                    long first = settings.TextRegenSeed >= 0 ? settings.TextRegenSeed : Random.Shared.NextInt64(0, uint.MaxValue);
                    for (int attempt = 0; attempt <= retries; attempt++)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (attempt > 0) status?.Report(Loc.F($"글자 자리를 다시 그리는 중이다냥 ({k + 1}/{windows.Count}, 빈 조각 {TextRegenCheck.BlankCount(bestStats)}개 → 새 시드 {attempt}/{retries})"));
                        Mat back;
                        try { back = await RunTextRegenGraphAsync(client, comfyOutputDir, up, w, RegenWhiteCheck.RetrySeed(first, attempt), ct); }
                        catch (Exception ex) when (attempt > 0 && !ct.IsCancellationRequested)
                        {
                            // 다시 그리다 실패해도 첫 결과는 버리지 않음 (재생성과 같은 판단)
                            status?.Report(Loc.F($"글자 자리 다시 그리기를 멈췄다냥 ({k + 1}/{windows.Count}) — {ex.Message}"));
                            break;
                        }
                        List<(double Hole, double Rim)> stats;
                        try
                        {
                            using var before = new Mat(img, w.Window);   // 붙이기 전 그림에서 둘레를 잼
                            stats = retries > 0 ? TextRegenCheck.PieceStats(back, before, hole, reach) : [];
                        }
                        catch { back.Dispose(); throw; }
                        if (best == null || TextRegenCheck.IsBetter(stats, bestStats)) { best?.Dispose(); best = back; bestStats = stats; }
                        else back.Dispose();
                        if (TextRegenCheck.BlankCount(bestStats) == 0) break;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { best?.Dispose(); throw; }
                catch (Exception ex)
                {
                    best?.Dispose();
                    return new TextRegenResult(k, windows.Count, ex.Message);
                }
                finally { WorkFolders.RemoveComfyFiles(settings.ComfyRoot, null, null, up, upName); }
                using var bestOwner = best!;
                // 흑백 쪽에 SDXL이 색을 얹는 일이 있어 (연두색 얼룩) 붙이기 전에 밝기만 남김
                if (mono && bestOwner.Channels() == 3)
                {
                    using var gray = bestOwner.CvtColor(ColorConversionCodes.BGR2GRAY);
                    Cv2.CvtColor(gray, bestOwner, ColorConversionCodes.GRAY2BGR);
                }
                using var take = Grown(hole, reach);
                using var dst = new Mat(img, w.Window);
                bestOwner.CopyTo(dst, take);
                if (touched == null) continue;
                using var seen = new Mat(touched, w.Window);
                Cv2.BitwiseOr(seen, take, seen);
            }
            return new TextRegenResult(windows.Count, windows.Count, null);
        }
        finally { foreach (var w in windows) w.Dispose(); }
    }

    /// <summary>다시 그린 것을 붙이는 범위 (창의 px, 구멍 밖으로) = 그래프가 넓히는 폭 + 블러 (<see cref="WorkflowBuilder.TextRegenMaskBlur"/>)</summary>
    /// <remarks>넓힘·블러는 보낸 그림의 px라 창을 줄여 보냈으면 창에서는 그만큼 더 넓음. 창의 px로 grow + 2만 붙이면 띠의 바깥쪽이 잘려 딱딱한 가장자리가 남음</remarks>
    /// <param name="grow">그래프의 마스크 넓힘 (보낸 그림의 px)</param>
    /// <param name="scale">보낸 크기 ÷ 창 크기 (줄여 보냈으면 1 미만)</param>
    /// <returns>붙이는 범위 (창의 px)</returns>
    internal static int TextRegenPasteReach(int grow, double scale) => (int)Math.Ceiling((Math.Max(0, grow) + WorkflowBuilder.TextRegenMaskBlur) / Math.Clamp(scale, 0.05, 1.0));

    /// <summary>창을 잘라 보내는 크기로 맞춘 사본 (호출자가 해제)</summary>
    private static Mat Scaled(Mat src, RegenWindow w, InterpolationFlags how)
    {
        using var roi = new Mat(src, w.Window);
        var send = new Size(w.SendW, w.SendH);
        return roi.Size() == send ? roi.Clone() : roi.Resize(send, 0, 0, how);
    }

    /// <summary>글자 자리 그래프를 한 번 돌려 창 크기의 결과를 받음 (출력 파일은 읽은 뒤 바로 치움)</summary>
    /// <remarks>올린 입력은 호출부가 시도를 다 마친 뒤 치움</remarks>
    /// <param name="up">올린 입력 파일 이름</param>
    /// <param name="w">그릴 창</param>
    /// <returns>창 크기의 결과 그림, 결과가 없으면 던짐</returns>
    private async Task<Mat> RunTextRegenGraphAsync(ComfyClient client, string comfyOutputDir, string up, RegenWindow w, long seed, CancellationToken ct)
    {
        var outPrefix = NextOutputPrefix("textregenout");
        ComfyClient.ComfyResult? r = null;
        string? pid = null;
        Mat outImg;
        try
        {
            var graph = WorkflowBuilder.BuildTextRegen(settings, up, outPrefix, w.SendW, w.SendH, seed, _textRegenControlNet);
            pid = await client.QueuePromptAsync(graph, ct);
            r = await client.WaitAsync(pid, comfyOutputDir, TextRegenTimeout, ct);
            if (r.OutputFiles.Count == 0) throw new InvalidOperationException(Loc.T("글자 자리 다시 그리기의 결과 파일이 없다냥."));
            outImg = ImgIo.Read(r.OutputFiles[^1], ImreadModes.Color);
        }
        catch (Exception) when (pid != null && r == null && !ct.IsCancellationRequested)
        {
            // 기다리기만 그만두면 (시간 초과·연결 오류) 서버가 끝까지 돌아 출력 파일이 사용자의 ComfyUI 폴더에 남으므로 거둬 달라고 함
            // 사용자 취소는 WaitAsync가 이미 거뒀음. CancelPromptAsync는 던지지 않음
            await client.CancelPromptAsync(pid);
            throw;
        }
        finally { WorkFolders.RemoveComfyFiles(settings.ComfyRoot, r?.OutputFiles, outPrefix); }
        using var outImgOwner = outImg;
        if (outImg.Empty()) throw new InvalidDataException(Loc.T("글자 자리 다시 그리기의 결과를 읽지 못했다냥."));
        return outImg.Size() == w.Window.Size ? outImg.Clone() : outImg.Resize(w.Window.Size, 0, 0, InterpolationFlags.Lanczos4);
    }

    /// <summary>번역 걸음이 부르는 길: 지운 그림과 대상 마스크를 읽어 다시 그리고 같은 경로에 씀 (뒤 단계가 그 파일을 이어받음)</summary>
    /// <remarks>이 단계의 실패로 장을 실패시키지 않음: 못 읽음·크기 불일치·ComfyUI 오류 모두 LaMa 결과 그대로 두고 경고만. 사용자 취소만 던짐.
    /// 컬러 쪽은 건너뜀 (기본 프롬프트가 흑백용이라 컬러 표지에 회색 조각이 생김). 일부 창만 그리고 멈췄으면 그린 데까지는 씀</remarks>
    /// <param name="inpaintedPath">글자를 지운 그림 경로 (여기에 다시 씀)</param>
    /// <param name="blocks">대상 블록 수 (진행 글용)</param>
    /// <returns>그 장의 경고 글, 없으면 null</returns>
    internal async Task<string?> TextRegenFileAsync(ComfyClient client, string comfyOutputDir, string inpaintedPath, string maskPath, int pageIdx, CancellationToken ct, IProgress<string>? status = null,
        int blocks = 0)
    {
        if (_textRegenGaveUp) return null;   // 이어서 실패해 이 작업에선 그만둠 (알림은 그만둔 쪽에서 한 번 냄)
        try
        {
            // 없는 파일은 던지고 깨진 파일은 빈 Mat이라, 어느 쪽이든 이 단계만 건너뜀
            using var img = ReadOrEmpty(inpaintedPath, ImreadModes.Color);
            using var mask = ReadOrEmpty(maskPath, ImreadModes.Grayscale);
            if (img.Empty() || mask.Empty()) return Loc.T("글자 자리 다시 그리기를 건너뛴다냥 — 지운 그림이나 대상 마스크를 읽지 못했다냥");
            if (mask.Size() != img.Size()) return Loc.T("글자 자리 다시 그리기를 건너뛴다냥 — 대상 마스크의 크기가 그림과 다르다냥");
            if (Cv2.CountNonZero(mask) == 0) return null;
            // 건너뛴 까닭은 그 장의 끝 줄에 남김 (누렇게 바랜 흑백 스캔도 채도 때문에 여기로 오는데, 진행 줄에만 적으면 까닭이 안 보임)
            if (TextRegenPlan.IsColorPage(img)) return Loc.T("컬러 쪽이라 글자 자리 다시 그리기는 건너뛴다냥");
            using var before = img.Clone();
            using var touched = new Mat(img.Size(), MatType.CV_8UC1, Scalar.All(0));
            var r = await TextRegenAsync(client, comfyOutputDir, img, mask, pageIdx, ct, status, blocks, touched);
            // 그린 데까지 씀. 못 써도 (읽기 전용·디스크 가득) 지운 그림 그대로 가도록, 던지는 Write 대신 TryWrite
            bool saved = r.Drawn == 0 || ImgIo.TryWrite(inpaintedPath, img);
            if (saved) RedrawnSpots += r.Drawn;
            // 그리기 전 그림도 남겨 결과 창에서 자리마다 고르게 함 (못 남기면 고르기만 못 함)
            if (saved && r.Drawn > 0) RedrawnPage.Write(inpaintedPath, before, touched);
            if (r.Error != null) return TextRegenFailure(r, saved);
            _textRegenFailStreak = 0;
            return saved ? null : Loc.T("글자 자리를 다시 그린 그림을 쓰지 못했다냥 — LaMa 결과로 간다냥");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        // 그 밖의 예외 (잘못된 경로, OpenCV 메모리 부족)도 이 단계의 실패일 뿐, 밖으로 나가면 그 장이 실패함
        catch (Exception ex) { return TextRegenFailure(new TextRegenResult(0, 0, ex.Message), saved: false); }
    }

    /// <summary>이어서 이만큼 실패하면 이 작업의 남은 쪽은 글자 자리 다시 그리기를 안 함</summary>
    /// <remarks>프롬프트만 받고 끝내지 못하는 ComfyUI에서는 쪽마다 한도 (<see cref="TextRegenTimeout"/>)까지 기다려 작업이 기어감. 한 번 성공하면 다시 셈</remarks>
    internal const int TextRegenGiveUpAfter = 2;
    private int _textRegenFailStreak;
    private bool _textRegenGaveUp;

    /// <summary>실패한 쪽의 경고 글을 짓고 이어진 실패를 셈</summary>
    /// <remarks>일부 창만 그렸으면 어디까지 했는지 적음 (그린 것이 저장됐을 때만, 못 썼으면 파일은 LaMa 결과 그대로).
    /// 이어서 <see cref="TextRegenGiveUpAfter"/>번째면 그만둔다는 말을 뒤에 이음 (그 쪽도 창 몇 개는 그렸을 수 있어 그 사실이 묻히지 않게)</remarks>
    /// <param name="saved">그린 그림이 저장됐는지</param>
    /// <returns>경고 글</returns>
    private string TextRegenFailure(TextRegenResult r, bool saved)
    {
        string message = r.Drawn > 0 && saved
            ? Loc.F($"글자 자리 다시 그리기를 {r.Drawn}/{r.Total}창까지만 했다냥 — 나머지 자리는 LaMa 결과다냥: {r.Error}")
            : Loc.F($"글자 자리 다시 그리기 실패다냥 — LaMa 결과로 간다냥: {r.Error}");
        if (++_textRegenFailStreak < TextRegenGiveUpAfter) return message;   // 한도 전이면 경고만
        _textRegenGaveUp = true;
        return JoinWarning(message, Loc.F($"글자 자리 다시 그리기가 이어서 {TextRegenGiveUpAfter}번 실패해 이 작업의 남은 쪽은 하지 않는다냥"));
    }

    /// <summary>그림을 읽음 (IO·권한 오류로 못 읽으면 빈 Mat)</summary>
    private static Mat ReadOrEmpty(string path, ImreadModes mode)
    {
        try { return ImgIo.Read(path, mode); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new Mat(); }
    }

    /// <summary>글자용 SDXL 체크포인트·ControlNet 파일이 ComfyUI models 폴더에 있는지 먼저 봄</summary>
    /// <remarks>없으면 ComfyUI가 큐 단계에서 알아듣기 어려운 오류를 내므로 (<see cref="CheckRegenModels"/>와 같은 까닭).
    /// 글자용 칸이 비었으면 재생성의 모델을 봄 (<see cref="AppSettings.TextRegenCheckpointInUse"/>). ControlNet은 강도가 0이면 그래프에 없어 안 봄.
    /// promax 이름 대체 (설정은 사용자 워크플로의 이름, 파일은 설치기의 이름)는 재생성과 같되 이 러너만 기억함 (<see cref="_textRegenControlNet"/>):
    /// 글자용 칸에 적으면 (--run이 끝나며 설정을 저장함) '비움 = 재생성의 ControlNet을 따름'이 말없이 풀림</remarks>
    internal void CheckTextRegenModels()
    {
        var missing = MissingTextRegenModel(settings, out _textRegenControlNet);
        if (missing is not { } m) return;
        throw new FileNotFoundException(m.IsControlNet
            ? Loc.F($"글자 자리 다시 그리기의 ControlNet이 없다냥: {m.Path}\n설정 → 추가 기능 → 지운 자리 다시 그리기 → 고급 옵션의 ControlNet을 맞춰 줘냥.")
            : Loc.F($"글자 자리 다시 그리기의 체크포인트가 없다냥: {m.Path}\n설정 → 추가 기능 → 지운 자리 다시 그리기 → 고급 옵션의 체크포인트를 맞춰 줘냥."));
    }

    /// <summary>글자 자리 다시 그리기에 쓸 모델 파일 가운데 없는 것 (설정 창의 '지금 쓸 수 있는지'도 봄)</summary>
    /// <param name="standIn">설정의 promax 이름이 없어 대신 쓸 설치기의 promax 이름 (안 바꾸면 null)</param>
    /// <returns>없는 파일의 경로와 ControlNet인지, 다 있으면 null</returns>
    public static (string Path, bool IsControlNet)? MissingTextRegenModel(AppSettings s, out string? standIn)
    {
        standIn = null;
        var models = Path.Combine(s.ComfyRoot, "ComfyUI", "models");
        var ck = Path.Combine(models, "checkpoints", s.TextRegenCheckpointInUse);
        if (!File.Exists(ck)) return (ck, false);
        if (s.TextRegenCnStrength <= 0) return null;   // 강도 0이면 그래프에 ControlNet이 없음
        var cnDir = Path.Combine(models, "controlnet");
        var cn = Path.Combine(cnDir, s.TextRegenControlNetInUse);
        if (File.Exists(cn)) return null;
        if (!s.TextRegenControlNetInUse.Contains("promax", StringComparison.OrdinalIgnoreCase)
            || !File.Exists(Path.Combine(cnDir, s.ColorControlNet)) || !s.ColorControlNet.Contains("promax", StringComparison.OrdinalIgnoreCase)) return (cn, true);
        standIn = s.ColorControlNet;
        return null;
    }
}
