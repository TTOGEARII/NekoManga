using System.IO;
using Velopack;

namespace NekoManga.App;

/// <summary>프로세스 진입점 (진단·UI 확인용 실행 인자 처리, 없으면 앱 시작)</summary>
public static class Program
{
    /// <summary>진단 인자(--run·--selftest 등)면 창 없이 돌고 끝내고, 아니면 App을 띄움</summary>
    /// <param name="args">실행 인자</param>
    [STAThread]
    public static void Main(string[] args)
    {
        // Velopack 설치/업데이트 훅: 앱 시작 최우선으로 실행해야 함
        // 바로가기는 패커의 --shortcuts Desktop,StartMenuRoot 설정으로 자동 생성됨
        VelopackApp.Build().Run();

        // 끝날 때 NekoManga가 띄운 ComfyUI를 끔 (ComfyServer.AppExiting)
        // 사용자가 따로 띄운 것, 다른 NekoManga가 떠 있을 때는 그대로 둠
        // Exit이 아니라 ProcessExit에 거는 이유: ApplyUpdatesAndRestart는 Environment.Exit로 끝나고, 작업 중에 닫으면 정리 전에 끝남
        // 끄기를 기다리지 않아 종료는 안 늦어짐. '떠 있다' 표지도 여기서 올림 (AppRunning)
        NekoManga.Core.Comfy.ComfyServer.AppRunning();
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { NekoManga.Core.Comfy.ComfyServer.AppExiting(); }
            catch { }
            // 하던 Codex 일이 있으면 stdin을 닫고 잠깐 기다린 뒤 끔 (codex.exe가 남지 않게)
            try { NekoManga.Core.Codex.CodexServer.AppExiting(); }
            catch { }
        };

        if (args.Contains("--demo-splash"))
        {
            // 업데이트 적용 스플래시를 10초간 미리 봄 (UI 작업용)
            UpdateService.ShowApplySplashDemo();
            Thread.Sleep(11000);
            return;
        }

        // 전체 파이프라인을 창 없이 돌림 (E2E 시험용): NekoManga.exe [--title-auto] --run <이미지…>
        // 지금 settings.json 그대로 돌리고 단계별 진행을 <첫이미지>.runlog.txt에 남김
        // --title-auto: 제목 자동 후보를 글 기록에 남김 (앱은 작업 시작 때 로그인을 보고 켬) — 파일 목록은 `--`에서 끝나니 --run 앞이나 파일들 뒤에 둠
        var runIdx = Array.IndexOf(args, "--run");
        if (runIdx >= 0 && runIdx + 1 < args.Length)
        {
            var files = args.Skip(runIdx + 1).TakeWhile(a => !a.StartsWith("--")).ToList();
            var s = NekoManga.Core.AppSettings.Load();
            // 제목 자동 후보 기록을 켬
            if (args.Contains("--title-auto")) s.TitleAutoOn = true;
            var log = new StreamWriter(files[0] + ".runlog.txt", false, System.Text.Encoding.UTF8) { AutoFlush = true };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var progress = new Progress<NekoManga.Core.Pipeline.PageProgress>(p =>
                log.WriteLine($"[{sw.Elapsed:mm\\:ss}] {Path.GetFileName(p.File)} | {p.Stage}" + (p.Error != null ? $" | ERR: {p.Error}" : "")));
            try
            {
                using var runner = new NekoManga.Core.Pipeline.PipelineRunner(s);
                runner.RunAsync(files, progress, CancellationToken.None).GetAwaiter().GetResult();
                log.WriteLine($"[{sw.Elapsed:mm\\:ss}] RUN OK");
            }
            catch (Exception ex) { log.WriteLine($"[{sw.Elapsed:mm\\:ss}] RUN FAIL: {ex}"); }
            log.Dispose();
            return;
        }

        // Codex 진단 (효과음 Carrot 방식 C2) — 창 없음·설정 저장 없음, 결과는 JSON 한 줄(UTF-8)로 표준 출력에
        //   --codex-status [--install]          설치(없으면 --install로 받음) → 띄우기 → account/read → model/list (메일 주소는 안 찍음)
        //   --codex-sfx <그림> <x,y,w,h[,점수]>[;…]  0~1000 상자마다 효과음 번역 턴 — 보낸 크롭만 <그림>.FX001.crop.png로 남김 (표시한 쪽 그림은 안 남김)
        //   늘 NEKO_CODEX_HOME(빈 시험 폴더 — 진짜 계정은 사용자가 허락한 자리만)·NEKO_SETTINGS 사본·NEKO_COMFY_STATE와 함께
        if (args.Contains("--codex-status"))
        {
            PrintLine(CodexStatusAsync(NekoManga.Core.AppSettings.Load(), args.Contains("--install")).GetAwaiter().GetResult());
            return;
        }
        //   --codex-sfx-images <그림> <x,y,w,h>[;…]  Codex 없이 보낼 그림 둘만 지어 원고 곁에 남김 (<그림>.FX001.crop.png·.page.png)
        var imgIdx = Array.IndexOf(args, "--codex-sfx-images");
        if (imgIdx >= 0 && imgIdx + 2 < args.Length)
        {
            using var page = NekoManga.Core.ImgIo.Read(args[imgIdx + 1]);
            int n = 0;
            foreach (var b in args[imgIdx + 2].Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var v = b.Split(',').Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                var set = NekoManga.Core.Codex.SfxCodexImages.Build(page, new NekoManga.Core.Pipeline.SfxBox(v[0], v[1], v[2], v[3]));
                string id = $"FX{++n:000}";
                File.WriteAllBytes($"{args[imgIdx + 1]}.{id}.crop.png", set.CropPng);
                File.WriteAllBytes($"{args[imgIdx + 1]}.{id}.page.png", set.PagePng);
            }
            return;
        }
        //   --sfx-erase <그림> <x,y,w,h>   내장 지우개(글자 감지 + LaMa)로 그 상자(0~1000) 안의 글자를 메워 상자 둘레 조각을 <그림>.erased.png로 남김 (창 없음·설정 저장 없음)
        var eraseIdx = Array.IndexOf(args, "--sfx-erase");
        if (eraseIdx >= 0 && eraseIdx + 2 < args.Length)
        {
            var v = args[eraseIdx + 2].Split(',').Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            using var page = NekoManga.Core.ImgIo.Read(args[eraseIdx + 1], OpenCvSharp.ImreadModes.Color);
            using var eraser = new NekoManga.Core.Pipeline.SfxOnnxEraser(NekoManga.Core.AppSettings.Load());
            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var text = eraser.FindText(page);
            long findMs = sw.ElapsedMilliseconds;
            int x1 = Math.Max(0, (int)(v[0] * page.Width / 1000) - 8), y1 = Math.Max(0, (int)(v[1] * page.Height / 1000) - 8);
            int x2 = Math.Min(page.Width, (int)((v[0] + v[2]) * page.Width / 1000) + 8), y2 = Math.Min(page.Height, (int)((v[1] + v[3]) * page.Height / 1000) + 8);
            var at = new OpenCvSharp.Rect(x1, y1, x2 - x1, y2 - y1);
            using var mask = new OpenCvSharp.Mat(page.Size(), OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(0));
            using (var part = new OpenCvSharp.Mat(text, at).Clone())
            using (var grow = OpenCvSharp.Cv2.GetStructuringElement(OpenCvSharp.MorphShapes.Ellipse, new OpenCvSharp.Size(3, 3)))
            using (var slot = new OpenCvSharp.Mat(mask, at))
            {
                OpenCvSharp.Cv2.Dilate(part, part, grow, iterations: 2);
                part.CopyTo(slot);
            }
            int textPixels = OpenCvSharp.Cv2.CountNonZero(mask);
            using var erased = page.Clone();
            sw.Restart();
            eraser.Fill(erased, mask);
            using var crop = new OpenCvSharp.Mat(erased, at);
            NekoManga.Core.ImgIo.Write(args[eraseIdx + 1] + ".erased.png", crop);
            using var before = new OpenCvSharp.Mat(page, at);
            NekoManga.Core.ImgIo.Write(args[eraseIdx + 1] + ".before.png", before);
            File.WriteAllText(args[eraseIdx + 1] + ".erase.json", System.Text.Json.JsonSerializer.Serialize(new { textPixels, findMs, fillMs = sw.ElapsedMilliseconds, rect = new[] { at.X, at.Y, at.Width, at.Height } }));
            return;
        }
        //   --region-tr <결과.png> <x,y,w,h>[;x,y,w,h…]   결과 창의 [영역 다시 번역]을 창 없이 진짜 엔진으로 — 상자마다 같은 식자 전 원고에서 따로 돌려
        //   <결과>.regiontr.txt에 결과·읽은 글 길이·번역 길이·알파 픽셀 수·조각 자리·상자 안 어두운/밝은 픽셀(조각 전/후)·걸린 ms를 적음 (원고 글은 안 적음, 창 없음·설정 저장 없음)
        var regionIdx = Array.IndexOf(args, "--region-tr");
        if (regionIdx >= 0 && regionIdx + 2 < args.Length)
        {
            string outPath = args[regionIdx + 1];
            var lines = new List<string>();
            var sc = NekoManga.Core.Pipeline.LetterSidecar.Load(outPath);
            if (sc == null) { File.WriteAllText(outPath + ".regiontr.txt", "no lettering sidecar\n"); return; }
            using var view = NekoManga.Core.ImgIo.Read(sc.BasePath, OpenCvSharp.ImreadModes.Color);
            var scale = NekoManga.Core.Pipeline.LetterScale.Resolve(view.Width, view.Height, sc.SrcW, sc.SrcH, sc.Source);
            using var runner = new NekoManga.Core.Pipeline.PipelineRunner(NekoManga.Core.AppSettings.Load());
            // 상자 안 어두운(<100)·밝은(>155) 픽셀 수
            (int Dark, int Bright) Ink(OpenCvSharp.Mat img, OpenCvSharp.Rect r)
            {
                using var part = new OpenCvSharp.Mat(img, r);
                using var gray = new OpenCvSharp.Mat();
                OpenCvSharp.Cv2.CvtColor(part, gray, OpenCvSharp.ColorConversionCodes.BGR2GRAY);
                using var dark = new OpenCvSharp.Mat();
                using var bright = new OpenCvSharp.Mat();
                OpenCvSharp.Cv2.Threshold(gray, dark, 99, 255, OpenCvSharp.ThresholdTypes.BinaryInv);
                OpenCvSharp.Cv2.Threshold(gray, bright, 155, 255, OpenCvSharp.ThresholdTypes.Binary);
                return (OpenCvSharp.Cv2.CountNonZero(dark), OpenCvSharp.Cv2.CountNonZero(bright));
            }
            foreach (var spec in args[regionIdx + 2].Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var v = spec.Split(',').Select(int.Parse).ToArray();
                var box = new OpenCvSharp.Rect(v[0], v[1], v[2], v[3]);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    using var r = runner.TranslateRegionAsync(view, box, sc.Blocks, scale, null, CancellationToken.None).GetAwaiter().GetResult();
                    long ms = sw.ElapsedMilliseconds;
                    int alpha = r.Alpha != null ? OpenCvSharp.Cv2.CountNonZero(r.Alpha) : 0;
                    using var after = view.Clone();
                    if (r.Patch != null && r.Alpha != null)
                        using (var slot = new OpenCvSharp.Mat(after, r.Area)) r.Patch.CopyTo(slot, r.Alpha);
                    var inBox = box & new OpenCvSharp.Rect(0, 0, view.Width, view.Height);
                    var (d0, b0) = Ink(view, inBox);
                    var (d1, b1) = Ink(after, inBox);
                    var b = r.Block;
                    using (var crop = new OpenCvSharp.Mat(after, inBox)) NekoManga.Core.ImgIo.Write($"{outPath}.regiontr.{lines.Count + 1}.png", crop);   // 그 상자만 (조각을 얹은 뒤)
                    // 넣을 블록 (창이 식자 정보 끝에 붙이는 것 — 식자 확인용)
                    if (b != null) File.WriteAllText($"{outPath}.regiontr.{lines.Count + 1}.json", System.Text.Json.JsonSerializer.Serialize(b));
                    lines.Add($"box={spec} outcome={r.Outcome} read={r.Read.Length} translation={b?.Translation.Length ?? 0} alpha={alpha} area={r.Area.X},{r.Area.Y},{r.Area.Width},{r.Area.Height}"
                        + $" block={(b == null ? "-" : $"{b.X1},{b.Y1},{b.X2},{b.Y2}")} color={b?.FontColorHex ?? "-"} srcEm={b?.SrcEm ?? 0} dark={d0}->{d1} bright={b0}->{b1} ms={ms}");
                }
                catch (Exception ex) { lines.Add($"box={spec} error={ex.GetType().Name}: {ex.Message} ms={sw.ElapsedMilliseconds}"); }
            }
            File.WriteAllLines(outPath + ".regiontr.txt", lines);
            return;
        }
        //   --sfx-run <최대 수> [--erase] <원고…>   번역이 끝난 쪽들의 대기 효과음을 진짜 Codex로 번역 (효과음 창 없이 — 쪽마다 앞에서부터 넷까지, 모두 합쳐 최대 수까지)
        //   → <첫 원고>.sfxrun.json(끝 상태·경고·블록) + 블록마다 결과물의 그 자리 조각 <원고>.<블록 id>.result.png (창 없음·설정 저장 없음)
        var sfxRunIdx = Array.IndexOf(args, "--sfx-run");
        if (sfxRunIdx >= 0 && sfxRunIdx + 2 < args.Length)
        {
            int limit = int.Parse(args[sfxRunIdx + 1]);
            bool erase = args.Contains("--erase");
            var files = args.Skip(sfxRunIdx + 2).Where(a => !a.StartsWith("--")).ToList();
            var s = NekoManga.Core.AppSettings.Load();
            var pages = files.Select((f, i) => new NekoManga.Core.Pipeline.SfxPageRef(NekoManga.Core.Pipeline.PipelineRunner.OutputPathFor(s, f), f, i)).ToList();
            var draft = NekoManga.Core.Pipeline.SfxReviewDraft.Build(pages);
            int pending = draft.CandidateCount, taken = 0;
            for (int p = 0; p < draft.Pages.Count; p++)
            {
                int onPage = 0;
                foreach (var b in draft.Pages[p].Boxes.ToList())
                    if (onPage < 4 && taken < limit) { onPage++; taken++; }
                    else draft.Toggle(p, b.RegionId);
            }
            var commit = draft.Commit();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var outcome = new NekoManga.Core.Pipeline.SfxTranslateRun().RunAsync(s, pages, commit, new NekoManga.Core.Pipeline.SfxRunOptions(erase, Image: args.Contains("--image"), CodexErase: args.Contains("--codex-erase")), null, CancellationToken.None).GetAwaiter().GetResult();
            var blocks = new List<object>();
            foreach (var pg in pages)
            {
                var record = NekoManga.Core.Pipeline.SfxSidecar.Load(pg.OutPath, pg.Source);
                if (record == null || !File.Exists(pg.OutPath)) continue;
                using var result = NekoManga.Core.ImgIo.Read(pg.OutPath, OpenCvSharp.ImreadModes.Color);
                foreach (var b in record.Blocks)
                {
                    blocks.Add(new { page = Path.GetFileName(pg.Source), b.Id, b.SourceText, b.Translation, b.Verdict, b.Confidence, b.Direction, erased = record.ErasePatches.Any(e => e.Id == b.Id) });
                    int x1 = Math.Max(0, (int)(b.Box.X * result.Width / 1000) - 16), y1 = Math.Max(0, (int)(b.Box.Y * result.Height / 1000) - 16);
                    int x2 = Math.Min(result.Width, (int)((b.Box.X + b.Box.W) * result.Width / 1000) + 16), y2 = Math.Min(result.Height, (int)((b.Box.Y + b.Box.H) * result.Height / 1000) + 16);
                    if (x2 <= x1 || y2 <= y1) continue;
                    using var crop = new OpenCvSharp.Mat(result, new OpenCvSharp.Rect(x1, y1, x2 - x1, y2 - y1));
                    NekoManga.Core.ImgIo.Write($"{pg.Source}.{b.Id}.result.png", crop);
                }
            }
            File.WriteAllText(files[0] + ".sfxrun.json", System.Text.Json.JsonSerializer.Serialize(new
            {
                state = outcome.State.ToString(), outcome.Translated, outcome.Drawn, outcome.Remaining, outcome.Error, outcome.Warnings, pending, sent = commit.Selected.Sum(p => p.Targets.Count),
                seconds = sw.Elapsed.TotalSeconds, blocks,
            }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            return;
        }
        //   --text-run <최대 수> <원고…>   번역이 끝난 쪽들의 자동 제목 후보를 진짜 Codex로 번역·그림 (작업 끝 제목 걸음 그대로, 창 없이 — 보낼 것 앞에서부터 최대 수까지)
        //   → <첫 원고>.textrun.json(끝 상태·경고·보낸 것·끝난 블록)·진행 줄 .textrun.log + 블록마다 결과물의 그 자리 조각 <원고>.<블록 id>.result.png (창 없음·설정 저장 없음)
        //   자동 후보는 먼저 `--title-auto --run`으로 글 기록에 남겨 둠. 보낼 것이 없으면 실행 없이, 실행이 던져도 JSON은 씀 (진짜 계정 — 먼저 묻기)
        //   --ids <파일 이름:후보 id,…>를 주면 자동 후보 대신 그 후보를 🔊 창에서 보내듯 보냄 (거절된 것도, 끝난 것은 다시 보내기)
        //   --translation <글|@파일>을 같이 주면 그 후보들에 번역을 손으로 넣은 것으로 보냄 (ChatGPT 번역을 건너뜀 — 안 주면 글 기록에 적어 둔 번역)
        //   --no-erase를 주면 원문 지우기 없이 그림만 (그림 지시문을 볼 때 — 지우기 요청을 아낌. 미리 보기가 아님: 안 지운 원문 위에 그림이 들어가고 끝난 것으로 적히니 사본에서만)
        var textRunIdx = Array.IndexOf(args, "--text-run");
        if (textRunIdx >= 0 && textRunIdx + 2 < args.Length)
        {
            int limit = int.Parse(args[textRunIdx + 1]);
            int idsIdx = Array.IndexOf(args, "--ids");
            var ids = idsIdx >= 0 && idsIdx + 1 < args.Length
                ? args[idsIdx + 1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
            int typedIdx = Array.IndexOf(args, "--translation");
            string? typed = typedIdx < 0 || typedIdx + 1 >= args.Length ? null : args[typedIdx + 1].StartsWith('@') ? File.ReadAllText(args[typedIdx + 1][1..]) : args[typedIdx + 1];
            // 같은 쪽을 두 번 넘겨도 한 번만 (같은 제목을 두 번 보내지 않게) — --ids·--translation의 값은 파일이 아님
            var files = args.Skip(textRunIdx + 2).Where((a, i) => !a.StartsWith("--") && textRunIdx + 2 + i != idsIdx + 1 && (typedIdx < 0 || textRunIdx + 2 + i != typedIdx + 1))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var s = NekoManga.Core.AppSettings.Load();
            var pages = files.Select((f, i) => new NekoManga.Core.Pipeline.SfxPageRef(NekoManga.Core.Pipeline.PipelineRunner.OutputPathFor(s, f), f, i)).ToList();
            IReadOnlyList<NekoManga.Core.Pipeline.TextSend> pending;
            if (ids == null) pending = NekoManga.Core.Pipeline.TextSendRun.AutoSends(pages);
            else
            {
                // 창처럼: 고른 후보를 자동 아님으로, 끝난 것은 다시 보내기로 (대사 상자는 안 넘김 — 제목·끝난 후보는 늘 보임)
                var picked = new List<NekoManga.Core.Pipeline.TextSend>();
                foreach (var pg in pages)
                {
                    var record = NekoManga.Core.Pipeline.TextSidecar.Load(pg.OutPath, pg.Source);
                    if (record == null) continue;
                    foreach (var c in NekoManga.Core.Pipeline.TextPending.Of(record, []))
                        if (ids.Contains($"{Path.GetFileName(pg.Source)}:{c.RegionId}"))
                            picked.Add(new NekoManga.Core.Pipeline.TextSend(pg, c.RegionId, c.Kind, c.Box, c.RecognizedText, false, c.Done, typed ?? c.UserTranslation));
                }
                pending = picked;
            }
            var sends = pending.Take(limit).ToList();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            // 진행 줄은 <첫 원고>.textrun.log에 바로 씀 (멈춘 실행도 남게)
            var log = new StreamWriter(files[0] + ".textrun.log", false, System.Text.Encoding.UTF8) { AutoFlush = true };
            void Line(string text)
            {
                lock (log)
                    try { log.WriteLine($"[{sw.Elapsed:mm\\:ss}] {text}"); }
                    catch (ObjectDisposedException) { }   // 다 쓴 뒤에 늦게 온 진행 줄은 버림
            }
            Line($"pages={pages.Count} pendingAuto={pending.Count} sending={sends.Count}");
            NekoManga.Core.Pipeline.TextRunOutcome? outcome = null;
            string? thrown = null;
            // 보낼 것이 없으면 실행하지 않음
            if (sends.Count > 0)
            {
                try
                {
                    var masks = NekoManga.Core.Pipeline.TextSendRun.StoreMasks(s, sends.Select(x => x.Page.Source).Distinct(StringComparer.OrdinalIgnoreCase));
                    outcome = new NekoManga.Core.Pipeline.TextSendRun().RunAsync(s, pages, sends, NekoManga.Core.Pipeline.TextRunOptions.From(s, image: true, eraseSource: !args.Contains("--no-erase"), masks),
                        new Progress<string>(Line), CancellationToken.None).GetAwaiter().GetResult();
                }
                catch (Exception ex) { thrown = ex.GetType().Name + ": " + ex.Message; }   // 던져도 보고는 씀
            }
            double seconds = sw.Elapsed.TotalSeconds;
            Line(outcome is { } o ? $"done={o.Done} refused={o.Refused} failed={o.Failed} stopped={o.Stopped} error={o.Error ?? "-"}" : thrown != null ? "thrown: " + thrown : "nothing sent");
            var results = new List<object>();
            // 끝난 블록을 글 기록에서 읽어 적고 결과물의 그 자리 조각을 남김
            foreach (var pg in pages)
            {
                string name = Path.GetFileName(pg.Source);
                try
                {
                    var record = NekoManga.Core.Pipeline.TextSidecar.Load(pg.OutPath, pg.Source);
                    // 끝난 블록이나 결과물이 없는 쪽은 적을 것이 없음
                    if (record == null || record.Blocks.Count == 0 || !File.Exists(pg.OutPath)) continue;
                    // 종류만 찾으므로 대사 상자는 안 넘김
                    var candidates = NekoManga.Core.Pipeline.TextPending.Of(record, []);
                    // 그림 파일 이름은 효과음 기록과 같은 꼴 (SfxFiles는 Core의 internal이라 여기서 지음)
                    string neko = Path.Combine(Path.GetDirectoryName(pg.OutPath)!, ".neko"), stem = Path.GetFileNameWithoutExtension(pg.OutPath);
                    // 결과물은 따로 읽음 — 못 읽어도 블록은 적음
                    OpenCvSharp.Mat? result = null;
                    try { result = NekoManga.Core.ImgIo.Read(pg.OutPath, OpenCvSharp.ImreadModes.Color); }
                    catch (Exception ex) { results.Add(new { page = name, error = "result image: " + ex.GetType().Name + ": " + ex.Message }); }
                    using (result)
                        foreach (var b in record.Blocks)
                        {
                            string layer = $"{stem}.text-layer-{b.Id}.png", erase = $"{stem}.text-erase-{b.Id}.png", cropPath = $"{pg.Source}.{b.Id}.result.png";
                            // 블록부터 적고 조각은 써진 때만 이름을 채움
                            var entry = new Dictionary<string, object?>
                            {
                                ["page"] = name, ["Id"] = b.Id, ["RegionId"] = b.RegionId, ["Kind"] = candidates.FirstOrDefault(c => c.RegionId == b.RegionId)?.Kind, ["Box"] = b.Box,
                                ["SourceText"] = b.SourceText, ["Translation"] = b.Translation, ["erased"] = record.ErasePatches.Any(e => e.Id == b.Id),
                                ["layerPng"] = File.Exists(Path.Combine(neko, layer)) ? layer : null, ["erasePng"] = File.Exists(Path.Combine(neko, erase)) ? erase : null, ["crop"] = null,
                            };
                            results.Add(entry);
                            // 결과물을 못 읽었으면 조각은 안 남김
                            if (result == null || result.Empty()) continue;
                            // 조각은 원문 상자로 자름 — 넓힌 캔버스의 그릴 상자는 글 밖의 그림까지 넓게 덮음
                            var at = b.SourceBox ?? b.Box;
                            int x1 = Math.Max(0, (int)(at.X * result.Width / 1000) - 16), y1 = Math.Max(0, (int)(at.Y * result.Height / 1000) - 16);
                            int x2 = Math.Min(result.Width, (int)((at.X + at.W) * result.Width / 1000) + 16), y2 = Math.Min(result.Height, (int)((at.Y + at.H) * result.Height / 1000) + 16);
                            // 상자가 비면 조각은 안 남김
                            if (x2 <= x1 || y2 <= y1) continue;
                            using var crop = new OpenCvSharp.Mat(result, new OpenCvSharp.Rect(x1, y1, x2 - x1, y2 - y1));
                            if (NekoManga.Core.ImgIo.TryWrite(cropPath, crop)) entry["crop"] = Path.GetFileName(cropPath);
                        }
                }
                catch (Exception ex) { results.Add(new { page = name, error = ex.GetType().Name + ": " + ex.Message }); }   // 한 쪽을 못 읽어도 나머지 쪽은 적음
            }
            File.WriteAllText(files[0] + ".textrun.json", System.Text.Json.JsonSerializer.Serialize(new
            {
                ran = sends.Count > 0, Done = outcome?.Done ?? 0, Refused = outcome?.Refused ?? 0, Failed = outcome?.Failed ?? 0, Stopped = outcome?.Stopped ?? false,
                Error = outcome?.Error, Warnings = outcome?.Warnings ?? Array.Empty<string>(), exception = thrown,
                pendingAuto = pending.Count, sent = sends.Count,
                sends = sends.Select(x => new { page = Path.GetFileName(x.Page.Source), x.RegionId, x.Kind, x.Box, x.RecognizedText }),
                seconds, results,
            }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            Line("TEXT RUN OK");
            lock (log) log.Dispose();
            return;
        }
        //   --text-readback <레이어.png> <후보 id> <번역 | @번역이 든 UTF-8 파일>   그린 레이어 하나를 진짜 Codex로 다시 읽혀 번역과 글자 수를 견줌 — 세로로 긴 그림은 세로쓰기로 (사용량이 듦 — 먼저 묻기)
        //   → <레이어>.readback.sent.png(읽힌 그림)·.readback.json(받은 답·읽힌 글·같은지)
        var readbackIdx = Array.IndexOf(args, "--text-readback");
        if (readbackIdx >= 0 && readbackIdx + 3 < args.Length)
        {
            var s = NekoManga.Core.AppSettings.Load();
            string file = args[readbackIdx + 1], id = args[readbackIdx + 2], expected = args[readbackIdx + 3];
            // 셸이 한글 인자를 깨뜨릴 수 있어 파일로도 받음
            if (expected.StartsWith('@')) expected = File.ReadAllText(expected[1..], System.Text.Encoding.UTF8).Trim();
            var report = new Dictionary<string, object?> { ["regionId"] = id, ["expected"] = expected };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                byte[] layer = File.ReadAllBytes(file);
                // 세로로 긴 그림은 세로쓰기로 읽힘
                bool vertical;
                using (var shape = OpenCvSharp.Cv2.ImDecode(layer, OpenCvSharp.ImreadModes.Unchanged)) vertical = shape.Height > shape.Width;
                report["vertical"] = vertical;
                var probe = new NekoManga.Core.Pipeline.TextSendRun().ReadBackOneAsync(s, layer, id, expected, vertical, CancellationToken.None).GetAwaiter().GetResult();
                File.WriteAllBytes(file + ".readback.sent.png", probe.Sent);
                report["ok"] = true; report["answer"] = probe.Answer; report["read"] = probe.Read; report["matches"] = probe.Matches;
            }
            catch (Exception ex) { report["ok"] = false; report["error"] = ex.GetType().Name + ": " + ex.Message; }
            report["seconds"] = sw.Elapsed.TotalSeconds;
            File.WriteAllText(file + ".readback.json", System.Text.Json.JsonSerializer.Serialize(report, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            return;
        }
        //   --sfx-image <safe|carrot> <원고> <x,y,w,h (0~1000)> <원문> <번역>   진짜 Codex 그림 도구로 효과음 그림 하나 (사용량이 듦 — 먼저 묻기)
        //   → <원고>.sfximg.src.png(보낸 조각)·.raw.png(받은 그림)·.keyed.png(바탕 걷은 것)·.json
        var sfxImgIdx = Array.IndexOf(args, "--sfx-image");
        if (sfxImgIdx >= 0 && sfxImgIdx + 5 < args.Length)
        {
            var s = NekoManga.Core.AppSettings.Load();
            var mode = args[sfxImgIdx + 1] == "carrot" ? NekoManga.Core.Codex.CodexImageMode.Carrot : NekoManga.Core.Codex.CodexImageMode.Safe;
            string file = args[sfxImgIdx + 2];
            var n = args[sfxImgIdx + 3].Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var report = new Dictionary<string, object?> { ["mode"] = mode.ToString(), ["model"] = s.SfxCodexModel };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var page = NekoManga.Core.ImgIo.Read(file, OpenCvSharp.ImreadModes.Color);
                var one = NekoManga.Core.Pipeline.SfxImageRun.DrawOneAsync(s, page, new NekoManga.Core.Pipeline.SfxBox(n[0], n[1], n[2], n[3]), "FX001", args[sfxImgIdx + 4], args[sfxImgIdx + 5], mode,
                    (name, bytes) => File.WriteAllBytes($"{file}.sfximg.{name}.png", bytes), CancellationToken.None).GetAwaiter().GetResult();
                report["ok"] = true; report["render"] = one.ToString();
            }
            catch (Exception ex) { report["ok"] = false; report["error"] = ex.GetType().Name + ": " + ex.Message; }
            report["seconds"] = sw.Elapsed.TotalSeconds;
            File.WriteAllText(file + ".sfximg.json", System.Text.Json.JsonSerializer.Serialize(report, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            return;
        }

        var sfxIdx = Array.IndexOf(args, "--codex-sfx");
        if (sfxIdx >= 0 && sfxIdx + 2 < args.Length)
        {
            PrintLine(CodexSfxAsync(NekoManga.Core.AppSettings.Load(), args[sfxIdx + 1], args[sfxIdx + 2]).GetAwaiter().GetResult());
            return;
        }

        // 전체 검열제거 경로 테스트: --dctest <모드:Basic|ComfyRegen|ComfyCustom> <이미지...>
        //   → <이미지>.dc_<모드>.png (AI 감지 + 선택한 복원까지 실제 파이프라인 경로로)
        var dcIdx = Array.IndexOf(args, "--dctest");
        if (dcIdx >= 0 && dcIdx + 2 < args.Length)
        {
            var mode = args[dcIdx + 1];
            var st = NekoManga.Core.AppSettings.Load();
            using var runner0 = new NekoManga.Core.Pipeline.PipelineRunner(st);
            foreach (var p in args.Skip(dcIdx + 2).Where(File.Exists))
            {
                using var im = NekoManga.Core.ImgIo.Read(p);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                using var mk = runner0.DetectCensorMask(im, null, out var kind, out var kindsMap, veilGroup: Path.GetDirectoryName(Path.GetFullPath(p)));
                using var kindsDispose = kindsMap;
                if (mk == null) { Console.WriteLine($"{Path.GetFileName(p)}: 검열 없음 ({kind})"); continue; }
                int px = OpenCvSharp.Cv2.CountNonZero(mk);
                // 최종 마스크(검출+보강+grow)를 빨강으로 덮어 저장 — 어떤 막대가 빠졌는지 눈으로 본다
                using (var ov = im.Clone())
                {
                    ov.SetTo(new OpenCvSharp.Scalar(0, 0, 255), mk);
                    NekoManga.Core.ImgIo.Write(Path.ChangeExtension(p, null) + ".mask.png", ov);
                }
                var prog = new Progress<string>(m => Console.WriteLine("   " + m));
                try
                {
                    runner0.ManualDecensorAsync(im, mk, mode, prog, CancellationToken.None, kinds: kindsMap).GetAwaiter().GetResult();
                    NekoManga.Core.ImgIo.Write(Path.ChangeExtension(p, null) + $".dc_{mode}.png", im);
                    Console.WriteLine($"{Path.GetFileName(p)}: {kind} {px}px, {mode} 복원 {sw.ElapsedMilliseconds}ms");
                }
                catch (Exception ex) { Console.WriteLine($"FAIL {Path.GetFileName(p)}: {ex.Message}"); }   // 옛 모드명(Strong 등)도 죽지 않고 FAIL
            }
            return;
        }

        // 마스크를 직접 주고 복원만: --dcmask <Basic|ComfyRegen|ComfyCustom> <이미지> <마스크.png> [<이미지> <마스크.png> …]
        //   → <이미지>.dcm_<모드>.png — 회귀 하네스(D:\NekoManga-train\bench\dc_batch.py)용: 감지를 건너뛰고 합성 마스크로
        //   복원 경로만 검증한다 (--dctest는 감지를 거쳐 가장자리·타원 같은 합성 마스크를 못 쓴다).
        //   stdout: "RESULT <파일> mask=<px>px <모드> <ms>ms -> <출력>" 또는 "FAIL <파일>: <이유>" (exit code는 0)
        var dmIdx = Array.IndexOf(args, "--dcmask");
        if (dmIdx >= 0 && dmIdx + 3 < args.Length)
        {
            var mode = args[dmIdx + 1];
            var st = NekoManga.Core.AppSettings.Load();
            using var runner1 = new NekoManga.Core.Pipeline.PipelineRunner(st);
            var rest = args.Skip(dmIdx + 2).TakeWhile(a => !a.StartsWith("--")).ToList();
            for (int k = 0; k + 1 < rest.Count; k += 2)
            {
                var (p, mp) = (rest[k], rest[k + 1]);
                if (!File.Exists(p) || !File.Exists(mp)) { Console.WriteLine($"FAIL {Path.GetFileName(p)}: 파일 없음 ({mp})"); continue; }
                using var im = NekoManga.Core.ImgIo.Read(p);
                using var mk = NekoManga.Core.ImgIo.Read(mp, OpenCvSharp.ImreadModes.Grayscale);
                if (im.Empty() || mk.Empty() || mk.Size() != im.Size())
                { Console.WriteLine($"FAIL {Path.GetFileName(p)}: 디코드 실패 또는 마스크 크기 불일치"); continue; }
                OpenCvSharp.Cv2.Threshold(mk, mk, 127, 255, OpenCvSharp.ThresholdTypes.Binary);
                int px = OpenCvSharp.Cv2.CountNonZero(mk);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var prog = new Progress<string>(m => Console.WriteLine("   " + m));
                try
                {
                    runner1.ManualDecensorAsync(im, mk, mode, prog, CancellationToken.None).GetAwaiter().GetResult();
                    var outP = Path.ChangeExtension(p, null) + $".dcm_{mode}.png";
                    NekoManga.Core.ImgIo.Write(outP, im);
                    Console.WriteLine($"RESULT {Path.GetFileName(p)} mask={px}px {mode} {sw.ElapsedMilliseconds}ms -> {outP}");
                }
                catch (Exception ex) { Console.WriteLine($"FAIL {Path.GetFileName(p)}: {ex.Message}"); }
            }
            return;
        }

        // (--loracheck는 2026-10-19 폐기 — SDXL+LoRA 재생성 경로 삭제. git 이력 c4adc65 참조.)

        // 부위 감지 모델 단독 (재생성·커스텀의 '부위 통째 다시 그리기'용, 2026-11-12): --bodytest [--conf 0.12] <이미지...>
        //   → <이미지>.bodyparts.txt (줄마다 "cls conf x y w h", penis/pussy만) + bodytest.log. 파이썬 평가(scratchpad censor_model/eval_detector.py)와 수치 대조용 — 그림은 안 그린다
        var bpIdx = Array.IndexOf(args, "--bodytest");
        if (bpIdx >= 0)
        {
            var settingsB = NekoManga.Core.AppSettings.Load();
            using var envB = new NekoManga.Core.Engine.OnnxEnv(settingsB);
            var detB = new NekoManga.Core.Engine.BodyPartDetector(envB);
            if (!detB.IsReady) { Console.WriteLine("부위 감지 모델(models/bodyparts.onnx)이 없어요 — 설정 → 구성요소에서 설치해 주세요."); return; }
            float confB = (float)settingsB.RegenRegionConf;
            var cfB = Array.IndexOf(args, "--conf");
            if (cfB >= 0 && cfB + 1 < args.Length) float.TryParse(args[cfB + 1], System.Globalization.CultureInfo.InvariantCulture, out confB);
            foreach (var p in args.Skip(bpIdx + 1).Where(File.Exists))
            {
                using var imB = NekoManga.Core.ImgIo.Read(p);
                if (imB.Empty()) { Console.WriteLine($"FAIL {Path.GetFileName(p)}: 이미지를 읽지 못했어요"); continue; }
                var swB = System.Diagnostics.Stopwatch.StartNew();
                if (Environment.GetEnvironmentVariable("NEKO_BODY_DUMP") == "1")
                {
                    // 전처리 대조용: letterbox 입력(RGB 0~1)을 8비트 BGR PNG로 — 파이썬 평가의 letterbox와 픽셀 차이를 재는 데 쓴다 (사람이 보지 않는다)
                    var (lb, _, _, _) = NekoManga.Core.Engine.BodyPartDetector.Letterbox(imB);
                    using (lb) { using var u8 = new OpenCvSharp.Mat(); lb.ConvertTo(u8, OpenCvSharp.MatType.CV_8UC3, 255); using var bgr8 = new OpenCvSharp.Mat(); OpenCvSharp.Cv2.CvtColor(u8, bgr8, OpenCvSharp.ColorConversionCodes.RGB2BGR); NekoManga.Core.ImgIo.Write(Path.ChangeExtension(p, null) + ".lb.png", bgr8); }
                }
                var parts = detB.Detect(imB, confB);
                var ic = System.Globalization.CultureInfo.InvariantCulture;
                File.WriteAllLines(Path.ChangeExtension(p, null) + ".bodyparts.txt",
                    parts.Select(d => string.Join(' ', d.Cls, d.Conf.ToString("F4", ic), d.Box.X, d.Box.Y, d.Box.Width, d.Box.Height)));
                File.AppendAllLines(Path.Combine(Path.GetDirectoryName(p)!, "bodytest.log"),
                    new[] { $"{Path.GetFileName(p)} [conf≥{confB:F2}]: penis {parts.Count(d => d.Cls == NekoManga.Core.Engine.BodyPartDetector.ClsPenis)} pussy {parts.Count(d => d.Cls == NekoManga.Core.Engine.BodyPartDetector.ClsPussy)} ({swB.ElapsedMilliseconds}ms)" });
            }
            return;
        }

        // 비치는 덧칠 찾기 단독 (2026-12-03): --seethrough [--conf 0.12] <이미지...>
        //   부위 감지 상자(임계 이상의 penis·pussy)를 씨앗으로 SeeThrough.Find → seethrough.log(쪽마다 덧칠 수·세기·꼭대기, 덧칠마다 잰 값) — 그림은 안 씀
        //   NEKO_SEETHROUGH_DUMP=1이면 <이미지>.veil.png(마스크)도. 앞쪽들에서 잰 꼭대기의 가운데값을 다음 쪽에 넘김(셋부터 — 러너는 폴더마다, 여기는 넘긴 쪽 전체를 한 묶음으로)
        var veilIdx = Array.IndexOf(args, "--seethrough");
        if (veilIdx >= 0)
        {
            var settingsS = NekoManga.Core.AppSettings.Load();
            using var envS = new NekoManga.Core.Engine.OnnxEnv(settingsS);
            var detS = new NekoManga.Core.Engine.BodyPartDetector(envS);
            float confS = (float)settingsS.RegenRegionConf;
            var cfS = Array.IndexOf(args, "--conf");
            if (cfS >= 0 && cfS + 1 < args.Length) float.TryParse(args[cfS + 1], System.Globalization.CultureInfo.InvariantCulture, out confS);
            bool dumpS = Environment.GetEnvironmentVariable("NEKO_SEETHROUGH_DUMP") == "1";
            var icS = System.Globalization.CultureInfo.InvariantCulture;
            var topsS = new List<int>();
            foreach (var p in args.Skip(veilIdx + 1).Where(File.Exists))
            {
                using var imS = NekoManga.Core.ImgIo.Read(p);
                if (imS.Empty()) { Console.WriteLine($"FAIL {Path.GetFileName(p)}: 이미지를 읽지 못했어요"); continue; }
                var seedsS = detS.IsReady
                    ? detS.Detect(imS, confS).Where(d => d.Cls is NekoManga.Core.Engine.BodyPartDetector.ClsPenis or NekoManga.Core.Engine.BodyPartDetector.ClsPussy).Select(d => d.Box).ToList()
                    : new List<OpenCvSharp.Rect>();
                int? priorS = topsS.Count >= 3 ? topsS.OrderBy(t => t).ElementAt(topsS.Count / 2) : null;   // 러너와 같게: 확인된 쪽이 셋부터
                var swS = System.Diagnostics.Stopwatch.StartNew();
                using var foundS = NekoManga.Core.Decensor.SeeThrough.Find(imS, seedsS, priorS);
                long msS = swS.ElapsedMilliseconds;
                var linesS = new List<string> { string.Create(icS, $"{Path.GetFileName(p)}: seeds {seedsS.Count} veils {foundS?.Items.Count ?? 0} k {foundS?.K ?? 0:F3} top {foundS?.Top ?? 0} area {foundS?.Items.Sum(v => v.Area) ?? 0} prior {priorS?.ToString() ?? "-"} ({msS}ms)") };
                if (foundS != null)
                {
                    topsS.Add(foundS.Top);
                    foreach (var v in foundS.Items)
                        linesS.Add(string.Create(icS, $"  box {v.Box.X} {v.Box.Y} {v.Box.Width} {v.Box.Height} area {v.Area} k {v.K:F3} lined {v.Lined:F2} flat {v.Flat:F3} step {v.StepBefore:F0}->{v.StepAfter:F0} cells {v.Cells} whites {v.WhiteCells}"));
                    if (dumpS) NekoManga.Core.ImgIo.Write(p + ".veil.png", foundS.Mask);
                }
                File.AppendAllLines(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(p))!, "seethrough.log"), linesS);
            }
            return;
        }

        // AI 검열 모델 단독 테스트: --censortest <이미지...> → <이미지>.censor.png(오버레이) + censortest.log
        var ctIdx = Array.IndexOf(args, "--censortest");
        if (ctIdx >= 0)
        {
            var settingsC = NekoManga.Core.AppSettings.Load();
            using var envC = new NekoManga.Core.Engine.OnnxEnv(settingsC);
            var netC = new NekoManga.Core.Engine.CensorNet(envC);
            // 선택: --conf <값> 으로 검출 임계를 바꿔 잠재 신호를 본다 (기본 0.45)
            float confC = 0.45f;
            var cfI = Array.IndexOf(args, "--conf");
            if (cfI >= 0 && cfI + 1 < args.Length) float.TryParse(args[cfI + 1], System.Globalization.CultureInfo.InvariantCulture, out confC);
            foreach (var p in args.Skip(ctIdx + 1).Where(File.Exists))
            {
                using var imC = NekoManga.Core.ImgIo.Read(p);
                var swC = System.Diagnostics.Stopwatch.StartNew();
                var (wM, bM, mM, dets) = netC.Detect(imC, confC);
                using (wM) using (bM) using (mM)
                {
                    imC.SetTo(new OpenCvSharp.Scalar(0, 0, 255), wM);
                    imC.SetTo(new OpenCvSharp.Scalar(255, 0, 0), bM);
                    imC.SetTo(new OpenCvSharp.Scalar(0, 200, 0), mM);
                    var detLines = dets.OrderByDescending(d => d.Conf).Take(12)
                        .Select(d => $"    cls{d.Cls} conf{d.Conf:F2} {d.Box.Width}x{d.Box.Height}@({d.Box.X},{d.Box.Y})");
                    File.AppendAllLines(Path.Combine(Path.GetDirectoryName(p)!, "censortest.log"),
                        new[] { $"{Path.GetFileName(p)} [conf≥{confC:F2}]: 흰 {dets.Count(d => d.Cls == 0)} 검 {dets.Count(d => d.Cls == 1)} 모자이크 {dets.Count(d => d.Cls == 2)} ({swC.ElapsedMilliseconds}ms)" }.Concat(detLines));
                }
                NekoManga.Core.ImgIo.Write(Path.ChangeExtension(p, null) + ".censor.png", imC);
            }
            return;
        }

        // Aletheia 감지기 단독 (원본 detector.py 대조용 — 팽창·색조 필터·기존 흰선 보완 없이 인스턴스 그대로):
        //   --aletheiatest <이미지...> → <이미지>.ale.bar.png / .ale.mosaic.png(255=검출) + aletheiatest.log(인스턴스별 cls·score·상자 y1 x1 y2 x2)
        var atIdx = Array.IndexOf(args, "--aletheiatest");
        if (atIdx >= 0)
        {
            var stA = NekoManga.Core.AppSettings.Load();
            using var envA = new NekoManga.Core.Engine.OnnxEnv(stA);
            var detA = new NekoManga.Core.Engine.AletheiaDetector(envA);
            foreach (var p in args.Skip(atIdx + 1).Where(File.Exists))
            {
                using var imA = NekoManga.Core.ImgIo.Read(p);
                var swA = System.Diagnostics.Stopwatch.StartNew();
                var insts = detA.Detect(imA);
                long ms = swA.ElapsedMilliseconds;
                using var barA = new OpenCvSharp.Mat(imA.Rows, imA.Cols, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.Black);
                using var mosA = new OpenCvSharp.Mat(imA.Rows, imA.Cols, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.Black);
                var lines = new List<string> { $"{Path.GetFileName(p)}: {imA.Cols}x{imA.Rows} bar {insts.Count(i => i.Cls == 1)} mosaic {insts.Count(i => i.Cls == 2)} ({ms}ms)" };
                foreach (var inst in insts)
                {
                    using (var roi = new OpenCvSharp.Mat(inst.Cls == 1 ? barA : mosA, inst.Box))
                        OpenCvSharp.Cv2.BitwiseOr(roi, inst.Mask, roi);
                    lines.Add(FormattableString.Invariant($"  cls{inst.Cls} score{inst.Score:F6} box {inst.Box.Y} {inst.Box.X} {inst.Box.Bottom} {inst.Box.Right}"));
                    inst.Dispose();
                }
                NekoManga.Core.ImgIo.Write(p + ".ale.bar.png", barA);
                NekoManga.Core.ImgIo.Write(p + ".ale.mosaic.png", mosA);
                File.AppendAllLines(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(p))!, "aletheiatest.log"), lines);
            }
            return;
        }

        // Aletheia 복원기 단독 (원본 decensor(ori, ori, is_mosaic, repair_mask=…) 대조용): --aletheiarepair <bar|mosaic> <이미지> <마스크.png> [...]
        //   → <이미지>.ale_<모드>.png, stdout "RESULT <파일> <성분 수> <ms>ms" 또는 "FAIL <파일>: <이유>"
        var arIdx = Array.IndexOf(args, "--aletheiarepair");
        if (arIdx >= 0 && arIdx + 3 < args.Length)
        {
            bool mosaicMode = args[arIdx + 1] == "mosaic";
            var stR = NekoManga.Core.AppSettings.Load();
            using var envR = new NekoManga.Core.Engine.OnnxEnv(stR);
            var inpR = new NekoManga.Core.Engine.AletheiaInpainter(envR);
            var restR = args.Skip(arIdx + 2).TakeWhile(a => !a.StartsWith("--")).ToList();
            for (int k = 0; k + 1 < restR.Count; k += 2)
            {
                var (p, mp) = (restR[k], restR[k + 1]);
                try
                {
                    using var im = NekoManga.Core.ImgIo.Read(p);
                    using var mk = NekoManga.Core.ImgIo.Read(mp, OpenCvSharp.ImreadModes.Grayscale);
                    OpenCvSharp.Cv2.Threshold(mk, mk, 127, 255, OpenCvSharp.ThresholdTypes.Binary);
                    var swR = System.Diagnostics.Stopwatch.StartNew();
                    int regions = inpR.Repair(im, mk, mosaicMode);
                    NekoManga.Core.ImgIo.Write(p + $".ale_{(mosaicMode ? "mosaic" : "bar")}.png", im);
                    Console.WriteLine($"RESULT {Path.GetFileName(p)} {regions} {swR.ElapsedMilliseconds}ms");
                }
                catch (Exception ex) { Console.WriteLine($"FAIL {Path.GetFileName(p)}: {ex.Message}"); }
            }
            return;
        }

        // 검열 마스크만 빠르게 (복원 없음): --masktest <이미지...> → <이미지>.mask.png + masktest.log
        var mtIdx = Array.IndexOf(args, "--masktest");
        if (mtIdx >= 0)
        {
            var stM = NekoManga.Core.AppSettings.Load();
            using var runnerM = new NekoManga.Core.Pipeline.PipelineRunner(stM);
            foreach (var p in args.Skip(mtIdx + 1).Where(File.Exists))
            {
                using var im = NekoManga.Core.ImgIo.Read(p);
                var swM = System.Diagnostics.Stopwatch.StartNew();
                // NEKO_MASKTEST_CTD=1 이면 파이프라인처럼 글자 감지 블록으로 말풍선 필터까지 돌린다 (기본은 꺼짐 — 기존 측정치와 비교 가능하게)
                using var mk = runnerM.DetectCensorMask(im, null, out var kind,
                    autoBubbles: Environment.GetEnvironmentVariable("NEKO_MASKTEST_CTD") == "1",
                    veilGroup: Path.GetDirectoryName(Path.GetFullPath(p)));   // 비치는 덧칠의 앞서 잰 세기는 폴더마다(앱과 같게)
                int px = mk == null ? 0 : OpenCvSharp.Cv2.CountNonZero(mk);
                File.AppendAllLines(Path.Combine(Path.GetDirectoryName(p)!, "masktest.log"),
                    [$"{Path.GetFileName(p)}: {px}px | {kind} ({swM.ElapsedMilliseconds}ms)"]);
                if (mk != null)
                {
                    // 이진 마스크(정답 대조용) + 사람이 보는 빨강 오버레이, 둘 다 남긴다
                    NekoManga.Core.ImgIo.Write(Path.ChangeExtension(p, null) + ".maskbin.png", mk);
                    im.SetTo(new OpenCvSharp.Scalar(0, 0, 255), mk);
                    NekoManga.Core.ImgIo.Write(Path.ChangeExtension(p, null) + ".mask.png", im);
                }
            }
            return;
        }

        // 색(채도) 검열 검출 테스트: --colortest <이미지...> → <이미지>.colormask.png(오버레이) + colortest.log
        var colIdx = Array.IndexOf(args, "--colortest");
        if (colIdx >= 0)
        {
            foreach (var p in args.Skip(colIdx + 1).Where(File.Exists))
            {
                using var im1 = NekoManga.Core.ImgIo.Read(p);
                var sw1 = System.Diagnostics.Stopwatch.StartNew();
                using var mk = NekoManga.Core.Decensor.ColorCensorDetector.BuildMask(
                    im1, null, grow: 0, out var satFrac, out var comps);
                int px1 = mk == null ? 0 : OpenCvSharp.Cv2.CountNonZero(mk);
                File.AppendAllLines(Path.Combine(Path.GetDirectoryName(p)!, "colortest.log"),
                    [$"{Path.GetFileName(p)}: {px1}px comps={comps} satFrac={satFrac:F4} ({sw1.ElapsedMilliseconds}ms)"]);
                if (mk != null)
                {
                    im1.SetTo(new OpenCvSharp.Scalar(0, 0, 255), mk);
                    NekoManga.Core.ImgIo.Write(Path.ChangeExtension(p, null) + ".colormask.png", im1);
                }
            }
            return;
        }

        // 흰 막대 마스크 단독 테스트: --bartest <이미지...> → <이미지>.barmask.png + bartest.log
        var btIdx = Array.IndexOf(args, "--bartest");
        if (btIdx >= 0)
        {
            foreach (var p in args.Skip(btIdx + 1).Where(File.Exists))
            {
                using var im1 = NekoManga.Core.ImgIo.Read(p);
                var sw1 = System.Diagnostics.Stopwatch.StartNew();
                using var mk = NekoManga.Core.Decensor.MosaicDetector.BuildBarMask(
                    im1, white: true, black: false, minAspect: 1.8, minAreaPx: 350, grow: 0);
                int px1 = mk == null ? 0 : OpenCvSharp.Cv2.CountNonZero(mk);
                File.AppendAllLines(Path.Combine(Path.GetDirectoryName(p)!, "bartest.log"),
                    [$"{Path.GetFileName(p)}: {px1}px ({sw1.ElapsedMilliseconds}ms)"]);
                if (mk != null) NekoManga.Core.ImgIo.Write(Path.ChangeExtension(p, null) + ".barmask.png", mk);
            }
            return;
        }

        // 기본 LaMa 수동 복원 테스트: --lamatest <이미지> <x> <y> <w> <h> → <이미지>.lama.png
        var ltIdx = Array.IndexOf(args, "--lamatest");
        if (ltIdx >= 0 && ltIdx + 5 < args.Length)
        {
            var settings0 = NekoManga.Core.AppSettings.Load();
            using var env0 = new NekoManga.Core.Engine.OnnxEnv(settings0);
            var lama = new NekoManga.Core.Engine.LamaInpainter(env0);
            using var im0 = NekoManga.Core.ImgIo.Read(args[ltIdx + 1]);
            using var m0 = new OpenCvSharp.Mat(im0.Rows, im0.Cols, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.Black);
            var r0 = new OpenCvSharp.Rect(int.Parse(args[ltIdx + 2]), int.Parse(args[ltIdx + 3]),
                int.Parse(args[ltIdx + 4]), int.Parse(args[ltIdx + 5]));
            OpenCvSharp.Cv2.Rectangle(m0, r0, OpenCvSharp.Scalar.White, -1);
            OpenCvSharp.Cv2.Dilate(m0, m0, OpenCvSharp.Cv2.GetStructuringElement(OpenCvSharp.MorphShapes.Ellipse, new OpenCvSharp.Size(13, 13)));
            lama.Inpaint(im0, m0);
            NekoManga.Core.ImgIo.Write(Path.ChangeExtension(args[ltIdx + 1], null) + ".lama.png", im0);
            return;
        }

        // 흰 스트립 검출 단독 테스트: NekoManga.exe --striptest <이미지...> → <이미지>.strips.png + 콘솔
        var stIdx = Array.IndexOf(args, "--striptest");
        if (stIdx >= 0)
        {
            foreach (var p in args.Skip(stIdx + 1).Where(File.Exists))
            {
                using var img = NekoManga.Core.ImgIo.Read(p);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var strips = NekoManga.Core.Decensor.WhiteStripDetector.Detect(img);
                var lines = new List<string> { $"{Path.GetFileName(p)}: strips={strips.Count} ({sw.ElapsedMilliseconds}ms)" };
                foreach (var st in strips)
                {
                    lines.Add($"  c=({st.Center.X:F0},{st.Center.Y:F0}) {st.Size.Width:F0}x{st.Size.Height:F0} ang={st.AngleDeg:F1}");
                    var rr = new OpenCvSharp.RotatedRect(st.Center, st.Size, st.AngleDeg);
                    OpenCvSharp.Cv2.Polylines(img, new[] { rr.Points().Select(q => new OpenCvSharp.Point((int)q.X, (int)q.Y)) }, true, OpenCvSharp.Scalar.Red, 8);
                }
                NekoManga.Core.ImgIo.Write(Path.ChangeExtension(p, null) + ".strips.png", img);
                File.AppendAllLines(Path.Combine(Path.GetDirectoryName(p)!, "striptest.log"), lines);
            }
            return;
        }

        // 로고 아이콘 재생성 (디자인 변경 시): NekoManga.exe --render-logo <출력.ico>
        var logoIdx = Array.IndexOf(args, "--render-logo");
        if (logoIdx >= 0 && logoIdx + 1 < args.Length)
        {
            LogoArt.WriteIco(args[logoIdx + 1]);
            return;
        }

        // 설치·업데이트 스플래시 프레임 재생성: NekoManga.exe --gen-splash <출력폴더> → tools/make-splash-gif.py로 GIF 조립
        var splashIdx = Array.IndexOf(args, "--gen-splash");
        if (splashIdx >= 0 && splashIdx + 1 < args.Length)
        {
            SplashArt.WriteFrames(args[splashIdx + 1]);
            return;
        }

        // 워크플로 덤프 (원본 ComfyUI 셋팅과 대조 검증용): NekoManga.exe --dumpwf <출력.json>
        var dumpIdx = Array.IndexOf(args, "--dumpwf");
        if (dumpIdx >= 0 && dumpIdx + 1 < args.Length)
        {
            var s = NekoManga.Core.AppSettings.Load();
            var all = new System.Text.Json.Nodes.JsonObject
            {
                ["autocolor"] = NekoManga.Core.Comfy.WorkflowBuilder.BuildAutoColor(s, "IN.png", "OUT"),
                ["autocolor_with_ref"] = NekoManga.Core.Comfy.WorkflowBuilder.BuildAutoColor(s, "IN.png", "OUT", "REF.png"),
                ["regen_decensor"] = NekoManga.Core.Comfy.WorkflowBuilder.BuildRegenCrop(s, "IN.png", "ERASE.png", "OUT", NekoManga.Core.Decensor.RegenTags.For(NekoManga.Core.Decensor.RegenKind.Both, false, s), 1024, 1024),
                ["text_regen"] = NekoManga.Core.Comfy.WorkflowBuilder.BuildTextRegen(s, "IN.png", "OUT", 1024, 1024),
                ["tag_extract"] = NekoManga.Core.Comfy.WorkflowBuilder.BuildTagExtract(s, "IN.png"),
            };
            File.WriteAllText(args[dumpIdx + 1], all.ToJsonString(
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            return;
        }

        // 식자만 다시 (번역 없음): NekoManga.exe --reletter <결과.png> <출력.png>
        //   <결과.png> 옆 .neko 폴더의 사이드카(식자 전 원고 + 번역 블록)로 지금 설정·코드대로 다시 식자함 (번역은 안 돌림)
        var reIdx = Array.IndexOf(args, "--reletter");
        if (reIdx >= 0 && reIdx + 2 < args.Length)
        {
            var sc = NekoManga.Core.Pipeline.LetterSidecar.Load(args[reIdx + 1]);
            if (sc == null) { File.WriteAllText(args[reIdx + 2] + ".txt", "사이드카가 없어요"); return; }
            // 원고를 옮기거나 지웠으면 사이드카에 적어 둔 원본 크기로 환산함 (비율 1이면 글이 엉뚱한 자리에 감)
            NekoManga.Core.Pipeline.TextRenderer.RenderBlocks(sc.BasePath, sc.Source, sc.SrcW, sc.SrcH, sc.Blocks, args[reIdx + 2], NekoManga.Core.AppSettings.Load(), sc.CommonSize);
            return;
        }

        // 커스텀 워크플로 변환·점검만 (실행 없음): NekoManga.exe --wfcheck <워크플로.json>
        //   → <워크플로>.api.json(변환 결과) + <워크플로>.wfcheck.txt(OK 또는 문제 목록), 엔진이 켜져 있어야 함
        var wfIdx = Array.IndexOf(args, "--wfcheck");
        if (wfIdx >= 0 && wfIdx + 1 < args.Length)
        {
            var path = args[wfIdx + 1];
            var s = NekoManga.Core.AppSettings.Load();
            string report;
            try
            {
                var raw = NekoManga.Core.Comfy.CustomWorkflow.Load(path);
                var client = new NekoManga.Core.Comfy.ComfyClient($"http://127.0.0.1:{s.ComfyPort}");
                var info = client.GetObjectInfoAsync(CancellationToken.None).GetAwaiter().GetResult();
                bool screen = NekoManga.Core.Comfy.WorkflowConverter.IsUiFormat(raw);
                if (screen)
                {
                    // 점검에서 걸려도 변환 결과는 남겨 둠
                    var converted = NekoManga.Core.Comfy.WorkflowConverter.ToApi(raw, info);
                    File.WriteAllText(path + ".api.json", converted.ToJsonString(new System.Text.Json.JsonSerializerOptions
                    {
                        WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                    }));
                }
                NekoManga.Core.Comfy.CustomWorkflow.Resolve(raw, info);
                report = "OK (" + (screen ? "화면 저장 포맷 → 변환됨" : "API 포맷") + ")";
            }
            catch (Exception ex) { report = ex.GetType().Name + ": " + ex.Message; }
            File.WriteAllText(path + ".wfcheck.txt", report);
            return;
        }

        // 표지 색 태그 추출 확인용: NekoManga.exe --colorref <이미지> → <이미지>.colorref.txt
        var colorrefIdx = Array.IndexOf(args, "--colorref");
        if (colorrefIdx >= 0 && colorrefIdx + 1 < args.Length)
        {
            var img = args[colorrefIdx + 1];
            var s = NekoManga.Core.AppSettings.Load();
            var tags = NekoManga.Core.Comfy.ColorRefHelper.ExtractAsync(s, img).GetAwaiter().GetResult();
            File.WriteAllText(img + ".colorref.txt", tags);
            return;
        }

        // 내장 엔진 자가진단 (감지→OCR→번역→글자 지움을 창 없이 돌려 결과 파일을 남김)
        // 사용: NekoManga.exe --selftest <이미지경로>  (결과: <이미지>.selftest.* + selftest.log)
        var selftestIdx = Array.IndexOf(args, "--selftest");
        if (selftestIdx >= 0 && selftestIdx + 1 < args.Length)
        {
            SelfTest.Run(args[selftestIdx + 1]);
            return;
        }

        // UI 확인용 진입점 (시작할 때 설정을 다시 저장하니 NEKO_SETTINGS 사본으로 띄울 것)
        //   --result <이미지…>     결과 보기 창만 띄움 (여러 장이면 창 안에서 넘겨 봄)
        //   --demo-files <폴더>    메인 창 목록에 그 폴더의 이미지를 미리 올려 둠
        //   --review <이미지…>     검열 감지만 돌리고 검토 창(MaskReviewWindow)을 띄운다 (검토 흐름 UI 확인용, 제거는 안 함)
        var resultIdx = Array.IndexOf(args, "--result");
        var filesIdx = Array.IndexOf(args, "--demo-files");
        var reviewIdx = Array.IndexOf(args, "--review");
        var app = new App
        {
            ReviewImages = reviewIdx >= 0 ? args.Skip(reviewIdx + 1).TakeWhile(a => !a.StartsWith("--")).ToList() : null,
            DemoSettings = args.Contains("--demo-settings"),
            DemoSetup = args.Contains("--demo-setup"),
            DemoNotes = args.Contains("--demo-notes"),
            ResultImages = resultIdx >= 0 ? args.Skip(resultIdx + 1).TakeWhile(a => !a.StartsWith("--")).ToList() : null,
            PreloadDir = filesIdx >= 0 && filesIdx + 1 < args.Length ? args[filesIdx + 1] : null,
        };
        app.InitializeComponent();
        app.Run();
    }

    private static readonly System.Text.Json.JsonSerializerOptions DiagJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>표준 출력에 UTF-8로 한 줄 (창 앱이라 콘솔 코드 페이지를 안 탐)</summary>
    private static void PrintLine(string text)
    {
        using var w = new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false));
        w.WriteLine(text);
    }

    private static System.Text.Json.Nodes.JsonArray Strings(IEnumerable<string?> items) => new(items.Select(i => (System.Text.Json.Nodes.JsonNode?)i).ToArray());

    /// <summary>--codex-status: 입력 설정·받을지 / 반환: 설치·계정·모델 목록 JSON (실패는 error 칸)</summary>
    private static async Task<string> CodexStatusAsync(NekoManga.Core.AppSettings s, bool install)
    {
        var o = new System.Text.Json.Nodes.JsonObject();
        try
        {
            var home = NekoManga.Core.Codex.CodexLaunch.Home();
            o["home"] = home ?? "(없음 — 시험 실행 안전망)";
            var exe = NekoManga.Core.Codex.CodexCli.FindExe(s.RuntimeRoot);
            if (exe == null && install)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                exe = await NekoManga.Core.Codex.CodexCli.InstallAsync(s.RuntimeRoot, new Progress<NekoManga.Core.Runtime.InstallProgress>(), CancellationToken.None);
                o["installSeconds"] = Math.Round(sw.Elapsed.TotalSeconds, 1);
            }
            o["installed"] = exe != null;
            o["exe"] = exe;
            if (exe == null || home == null) return o.ToJsonString(DiagJson);
            var version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
            await using var server = await NekoManga.Core.Codex.CodexServer.StartAsync(new(home, exe, version), CancellationToken.None);
            var wait = TimeSpan.FromSeconds(30);
            var read = await server.Rpc.RequestAsync("account/read", new System.Text.Json.Nodes.JsonObject { ["refreshToken"] = false }, wait, CancellationToken.None);
            o["requiresOpenaiAuth"] = read.TryGetProperty("requiresOpenaiAuth", out var r) && r.ValueKind == System.Text.Json.JsonValueKind.True;
            if (read.TryGetProperty("account", out var a) && a.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                o["accountType"] = a.TryGetProperty("type", out var t) ? t.ToString() : null;
                o["plan"] = a.TryGetProperty("planType", out var pt) ? pt.ToString() : null;
            }
            else o["accountType"] = null;
            try
            {
                var list = await server.Rpc.RequestAsync("model/list", new System.Text.Json.Nodes.JsonObject { ["limit"] = 100, ["includeHidden"] = false }, wait, CancellationToken.None);
                o["models"] = Strings(list.TryGetProperty("data", out var d) && d.ValueKind == System.Text.Json.JsonValueKind.Array
                    ? d.EnumerateArray().Select(m => m.TryGetProperty("id", out var id) ? id.ToString() : null) : []);
            }
            catch (NekoManga.Core.Codex.CodexException ex) { o["modelListError"] = ex.Message; }
        }
        catch (Exception ex) { o["error"] = ex.GetType().Name + ": " + ex.Message; }
        return o.ToJsonString(DiagJson);
    }

    /// <summary>--codex-sfx: 입력 설정·원고·상자들("x,y,w,h[,점수];…" 0~1000) / 반환: 번역 결과 JSON (보낸 크롭은 원고 곁에)</summary>
    private static async Task<string> CodexSfxAsync(NekoManga.Core.AppSettings s, string image, string boxes)
    {
        var o = new System.Text.Json.Nodes.JsonObject();
        try
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var targets = boxes.Split(';', StringSplitOptions.RemoveEmptyEntries).Select((b, i) =>
            {
                var v = b.Split(',').Select(x => double.Parse(x, inv)).ToArray();
                return new NekoManga.Core.Codex.SfxCodexTarget($"FX{i + 1:000}", new NekoManga.Core.Pipeline.SfxBox(v[0], v[1], v[2], v[3]), v.Length > 4 ? v[4] : 1, null);
            }).ToList();
            using (var mat = NekoManga.Core.ImgIo.Read(image))
                foreach (var t in targets) File.WriteAllBytes($"{image}.{t.RegionId}.crop.png", NekoManga.Core.Codex.SfxCodexImages.Build(mat, t.Box).CropPng);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await using var session = await NekoManga.Core.Codex.SfxCodexSession.StartAsync(s, CancellationToken.None);
            o["startSeconds"] = Math.Round(sw.Elapsed.TotalSeconds, 1);
            o["startWarnings"] = Strings(session.StartWarnings);
            var page = new NekoManga.Core.Codex.SfxCodexPage(image, Path.GetFileName(image), 0, NekoManga.Core.Codex.SfxCodexContext.From(s, [image], 0, _ => null));
            sw.Restart();
            var res = await session.TranslatePageAsync(page, targets, CancellationToken.None);
            o["seconds"] = Math.Round(sw.Elapsed.TotalSeconds, 1);
            o["items"] = new System.Text.Json.Nodes.JsonArray(res.Items.Select(i => (System.Text.Json.Nodes.JsonNode?)new System.Text.Json.Nodes.JsonObject
            {
                ["id"] = i.RegionId, ["verdict"] = i.Verdict, ["source"] = i.ConfirmedSource, ["translation"] = i.Translation, ["confidence"] = i.Confidence,
            }).ToArray());
            o["warnings"] = Strings(res.Warnings);
            o["pending"] = Strings(res.PendingIds);
        }
        catch (Exception ex) { o["error"] = ex.GetType().Name + ": " + ex.Message; }
        return o.ToJsonString(DiagJson);
    }
}
