using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using NekoManga.Core.Comfy;

namespace NekoManga.Core.Training;

/// <summary>반자동 자가 학습 (2026-10-20, 사용자 요청 "검토 재료로 감지가 계속 좋아지게"): 검토 창이 모은 재료(PipelineRunner.CorrectionsDir)로
/// ComfyUI의 python_embeded(torch+ultralytics 내장)에서 assets/training/selftrain.py를 돌려 감지 모델을 짧게 미세조정하고, 보류 페이지 전/후 수치를 받아
/// 사용자가 [적용]을 누를 때만 런타임 모델을 바꾼다(이전 모델은 백업 → [되돌리기]). 완전 자동 교체는 일부러 안 한다 — 재학습이 퇴행하는 일이 실측에서 잦았다.
///
/// 파일: &lt;DataDir&gt;\training\selftrain\{work\, candidate.onnx, candidate.pt, result.json, train.log, state.json}. 기준 가중치는 &lt;RuntimeRoot&gt;\models\censor_seg.pt(c11).
/// 학습이 끝나면 candidate.pt가 다음 학습의 시작점이 된다(적용했을 때만 — state.json의 basePt).</summary>
public sealed class SelfTrainer(AppSettings settings)
{
    private readonly ComfyServer.Ledger _ledger = ComfyServer.Ledger.App;
    private readonly Func<AppSettings, int>? _killPythons;   // 시험이 넣는 가짜 '죽이기' — null이면 진짜 엔진 끄기(EngineManager.Stop)

    /// <summary>시험용 — 가짜 장부와 가짜 '죽이기'로 '살아 있는 엔진을 쓰는 작업이 있으면 끄지 않고 학습을 시작하지 않는다'만 본다(실제 python을 건드리지 않게 둘 다 받는다).</summary>
    internal SelfTrainer(AppSettings s, ComfyServer.Ledger ledger, Func<AppSettings, int> killPythons) : this(s)
    {
        _ledger = ledger;
        _killPythons = killPythons;
    }

    public static string Dir => Path.Combine(AppSettings.DataDir, "training", "selftrain");
    public string RuntimeOnnx => Path.Combine(settings.RuntimeRoot, "models", Engine.CensorNet.ModelFile);
    public string RuntimePt => Path.Combine(settings.RuntimeRoot, "models", "censor_seg.pt");
    public string CandidateOnnx => Path.Combine(Dir, "candidate.onnx");
    public string CandidatePt => Path.Combine(Dir, "candidate.pt");
    public string BackupOnnx => Path.Combine(Dir, "previous.onnx");
    public string BackupPt => Path.Combine(Dir, "previous.pt");
    public string ResultPath => Path.Combine(Dir, "result.json");
    public string LogPath => Path.Combine(Dir, "train.log");
    public string PythonExe => Path.Combine(settings.ComfyRoot, "python_embeded", "python.exe");
    public string ScriptPath => Path.Combine(AppContext.BaseDirectory, "assets", "training", "selftrain.py");

    public sealed record Material(int Pages, int Changed, int Skipped, DateTime? Last);
    public sealed record Metrics(int Hits, int Total, long FpPx, int CleanPages, int CleanFired)
    {
        public string Text => Total == 0 && CleanPages == 0 ? Loc.T("보류 페이지 없음")
            : Loc.F($"적중 {Hits}/{Total} · 라벨 밖 발화 {FpPx:N0}px") + (CleanPages > 0 ? Loc.F($" · 깨끗 {CleanPages}쪽 중 발화 {CleanFired}") : "");
    }
    public sealed record Result(bool Ok, string? Error, int Pages, int TrainPages, int HoldoutPages, int Crops, Metrics? Before, Metrics? After, double Minutes);

    /// <summary>모인 재료 요약 — 설정 창 상태줄용.</summary>
    public static Material CountMaterial()
    {
        int pages = 0, changed = 0, skipped = 0; DateTime? last = null;
        var root = Pipeline.PipelineRunner.CorrectionsDir;
        if (!Directory.Exists(root)) return new(0, 0, 0, null);
        var seen = new HashSet<string>();
        foreach (var idx in Directory.EnumerateFiles(root, "index.jsonl", SearchOption.AllDirectories))
        {
            last = last == null ? File.GetLastWriteTime(idx) : (File.GetLastWriteTime(idx) > last ? File.GetLastWriteTime(idx) : last);
            foreach (var line in File.ReadLines(idx))
            {
                JsonNode? n; try { n = JsonNode.Parse(line); } catch { continue; }
                var src = n?["source"]?.GetValue<string>() ?? n?["stem"]?.GetValue<string>() ?? "";
                if (!seen.Add(src)) continue;
                pages++;
                if ((n?["changed_px"]?.GetValue<int>() ?? 0) > 0) changed++;
                if (n?["skip"]?.GetValue<bool>() == true) skipped++;
            }
        }
        return new(pages, changed, skipped, last);
    }

    public bool CanTrain(out string why)
    {
        if (!settings.ComfyAvailable || !File.Exists(PythonExe)) { why = Loc.T("학습은 ComfyUI에 딸린 파이썬으로 돈다냥 — 설정 → 구성요소에서 ComfyUI를 설치해 줘냥."); return false; }
        if (!File.Exists(RuntimePt) && !File.Exists(CandidatePt)) { why = Loc.F($"학습 기준 가중치가 없다냥: {RuntimePt}"); return false; }
        if (!File.Exists(ScriptPath)) { why = Loc.F($"학습 스크립트가 없다냥: {ScriptPath}"); return false; }
        var m = CountMaterial();
        if (m.Pages < settings.SelfTrainMinPages) { why = Loc.F($"재료가 {m.Pages}쪽이라 아직 부족하다냥 (최소 {settings.SelfTrainMinPages}쪽). 검토를 거친 페이지가 쌓이면 켜진다냥."); return false; }
        why = ""; return true;
    }

    public Result? LastResult()
    {
        if (!File.Exists(ResultPath)) return null;
        try
        {
            var n = JsonNode.Parse(File.ReadAllText(ResultPath))!;
            static Metrics? M(JsonNode? x) => x == null ? null : new(x["hits"]!.GetValue<int>(), x["total"]!.GetValue<int>(), x["fp_px"]!.GetValue<long>(),
                x["clean_pages"]?.GetValue<int>() ?? 0, x["clean_fired"]?.GetValue<int>() ?? 0);
            return new(n["ok"]?.GetValue<bool>() ?? false, ErrorText(n), n["pages"]?.GetValue<int>() ?? 0, n["train_pages"]?.GetValue<int>() ?? 0,
                n["holdout_pages"]?.GetValue<int>() ?? 0, n["crops"]?.GetValue<int>() ?? 0, M(n["before"]), M(n["after"]), n["minutes"]?.GetValue<double>() ?? 0);
        }
        catch { return null; }
    }

    // 쓰는 것은 진행 중인 본 작업, 닫은 결과 창에서 아직 돌고 있는 채색·검열 제거, 표지 색 뽑기다 — 결과 창과 설정 창은 둘 다 모달이라 같이 떠 있지 못하므로
    // '결과 창을 닫은 뒤'가 아니라 '작업이 끝난 뒤'라고 알린다
    private static string BusyText =>
        Loc.T("엔진을 쓰는 작업이 있어서 학습을 시작하지 않았다냥 — 학습은 엔진을 끄는데, 지금 끄면 그 작업이 실패한다냥. ") +
        Loc.T("작업이 끝난 뒤 다시 눌러 줘냥.");

    /// <summary>학습을 시작하면 이 앱의 작업이 쓰는 중인 채색 엔진을 끄게 되는가 — 그러면 사용자에게 보일 까닭, 아니면 null.
    /// 학습은 GPU를 비우려고 엔진을 끄는데(TrainAsync) 쓰는 중인 엔진을 끄면 그 작업이 도중에 연결 오류로 실패한다 — 그래서 쓰는 중이면 조용히 끄지 않고 학습을 시작하지 않는다.
    /// 엔진이 **살아 있을 때만** 그만둔다: 학습이 끄는 것은 살아 있는 엔진뿐이라, 꺼진 엔진을 작업이 아직 쥐고 있어도(끄기·충돌 뒤 그 작업이 끝나기 전) 끌 것이 없으니
    /// 예전(v1.8.2)처럼 시작한다. 엔진이 켜져만 있고 쓰는 작업이 없으면 예전처럼 끄고 시작한다.</summary>
    public async Task<string?> EngineBusyAsync() => _ledger.JobsUsing > 0 && await EngineAliveAsync() ? BusyText : null;

    // 엔진이 응답하는가(설정의 포트) — EngineManager.IsAliveAsync와 같은 것을 이 학습기의 장부로 묻는다
    private Task<bool> EngineAliveAsync() => new ComfyServer(settings, _ledger).IsAliveAsync();

    /// <summary>GPU를 비운다 — 엔진이 살아 있으면 끈다(꺼져 있으면 아무것도 하지 않는다). 살아 있는데 쓰는 작업이 있으면 끄지 않고 그만둔다:
    /// 부르는 쪽이 EngineBusyAsync를 이미 보았어도, 살아 있는지 묻는 사이에 작업이 엔진을 쥘 수 있어 끄기 바로 앞에서 다시 본다.</summary>
    internal async Task StopEngineAsync(IProgress<string>? status)
    {
        if (!await EngineAliveAsync()) return;
        if (_ledger.JobsUsing > 0) throw new InvalidOperationException(BusyText);
        status?.Report(Loc.T("GPU를 비우려고 엔진을 끄는 중이다냥..."));
        if (_killPythons == null) EngineManager.Stop(settings);
        else EngineManager.Stop(settings, _ledger, _killPythons);
    }

    /// <summary>학습을 돌린다 (수 분~수십 분). GPU를 비우려고 ComfyUI 엔진을 먼저 끈다 — 그 엔진을 쓰는 작업이 있으면 끄지 않고 그만둔다(EngineBusyAsync).
    /// 진행 줄("PROGRESS …")은 status로, 전체 출력은 train.log로.</summary>
    public async Task<Result> TrainAsync(IProgress<string>? status, CancellationToken ct)
    {
        if (await EngineBusyAsync() is { } busy) throw new InvalidOperationException(busy);   // 맨 먼저 — 아무것도 건드리기 전에
        if (!CanTrain(out var why)) throw new InvalidOperationException(why);
        // VRAM: 엔진이 모델을 들고 있으면 학습이 메모리 부족으로 죽는다 → 끄고 시작.
        // 지난 결과·후보를 지우기 전에 한다 — 살아 있는지 묻는 사이에 작업이 엔진을 쥐었으면 여기서 그만두는데, 그때 지난 결과가 이미 지워져 있지 않게
        await StopEngineAsync(status);
        Directory.CreateDirectory(Dir);
        var work = Path.Combine(Dir, "work"); Directory.CreateDirectory(work);
        // 시작 가중치는 지우기 전에 고름 (런타임의 것이 없으면 지난 후보를 떠 두고 씀 — 먼저 지우면 하나뿐인 가중치가 사라짐)
        var init = RuntimePt;
        if (!File.Exists(RuntimePt))
        {
            init = Path.Combine(work, "init.pt");
            File.Copy(CandidatePt, init, overwrite: true);
        }
        foreach (var f in new[] { ResultPath, CandidateOnnx, CandidatePt }) if (File.Exists(f)) File.Delete(f);
        var psi = new ProcessStartInfo(PythonExe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = work, StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var a in new[] { "-X", "utf8", ScriptPath, "--corrections", Pipeline.PipelineRunner.CorrectionsDir, "--work", work, "--init", init,
                     "--out-onnx", CandidateOnnx, "--epochs", settings.SelfTrainEpochs.ToString(), "--lr0", settings.SelfTrainLr.ToString(System.Globalization.CultureInfo.InvariantCulture),
                     "--freeze", settings.SelfTrainFreeze.ToString(), "--min-pages", settings.SelfTrainMinPages.ToString() })
            psi.ArgumentList.Add(a);
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        using var log = new StreamWriter(LogPath, false, System.Text.Encoding.UTF8) { AutoFlush = true };
        using var p = Process.Start(psi)!;
        var readOut = Task.Run(async () =>
        {
            string? line;
            while ((line = await p.StandardOutput.ReadLineAsync()) != null)
            {
                log.WriteLine(line);
                if (line.StartsWith("PROGRESS ")) status?.Report(ProgressText(line[9..]));
            }
        });
        var readErr = Task.Run(async () =>
        {
            string? line; int n = 0;
            while ((line = await p.StandardError.ReadLineAsync()) != null)
            {
                log.WriteLine(line);
                // ultralytics 진행바는 stderr로 온다 — 에폭 줄만 간추려 보여 준다
                if (++n % 20 == 0 && line.Contains('/') && line.Contains("it/s")) status?.Report(Loc.T("학습 중... ") + line.Trim()[..Math.Min(60, line.Trim().Length)]);
            }
        });
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
        await Task.WhenAll(readOut, readErr);
        var r = LastResult() ?? new Result(false, Loc.F($"결과 파일이 없다냥 (exit {p.ExitCode}) — {LogPath} 를 확인해 줘냥."), 0, 0, 0, 0, null, null, 0);
        return r;
    }

    /// <summary>학습 스크립트의 진행 줄("단계 값 … | 한국어 설명")을 지금 화면 언어의 글로. 스크립트(assets/training/selftrain.py)는 한국어로만 적으므로 그 글을 그대로 보이면
    /// 다른 언어의 화면에 한국어가 섞인다 — 단계와 값만 받아 여기서 짓는다. 전처럼 단계 이름을 앞에 두되 train은 뺀다. 값이 없는 옛 꼴·모르는 단계는 받은 글 그대로.</summary>
    internal static string ProgressText(string rest)
    {
        int bar = rest.IndexOf(" | ", StringComparison.Ordinal);
        var head = (bar >= 0 ? rest[..bar] : "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string stage = head.Length > 0 ? head[0] : "";
        string A(int i) => i + 1 < head.Length ? head[i + 1] : "?";
        string? text = stage switch
        {
            "scan" => Loc.F($"재료 {A(0)}쪽"),
            "split" => Loc.F($"학습 {A(0)}쪽 · 보류 {A(1)}쪽"),
            "data" => Loc.F($"크롭 {A(0)}장 · 라벨 {A(1)}개"),
            "train" => Loc.F($"미세조정 시작 ({A(0)}에폭, lr {A(1)}, freeze {A(2)})"),
            "export" => Loc.T("ONNX로 내보내는 중"),
            "eval" => Loc.F($"보류 {A(0)}쪽 전/후 비교"),
            "done" => Loc.F($"완료 {A(0)}분"),
            _ => null,
        };
        if (text == null) return (bar >= 0 ? stage + " " + rest[(bar + 3)..] : rest).Replace("train ", "").Trim();
        return stage == "train" ? text : stage + " " + text;
    }

    /// <summary>스크립트가 남긴 실패 까닭 — 아는 코드면 지금 화면 언어로 짓고, 코드가 없으면(옛 결과 파일) 스크립트의 글 그대로.</summary>
    internal static string? ErrorText(JsonNode result)
    {
        string A(int i) => result["args"] is JsonArray a && i < a.Count ? a[i]?.ToString() ?? "?" : "?";
        string? code = result["code"] is JsonValue v && v.TryGetValue<string>(out var c) ? c : null;   // 글이 아닌 값이면 모르는 코드로
        return code switch
        {
            "few_pages" => Loc.F($"재료가 {A(0)}쪽이라 아직 부족하다냥 (최소 {A(1)}쪽)"),
            "few_crops" => Loc.T("학습 크롭이 너무 적다냥 (마스크가 있는 페이지가 더 필요하다냥)"),
            "no_weights" => Loc.T("학습 결과 가중치가 없다냥 (로그를 확인해 줘냥)"),
            _ => result["error"]?.GetValue<string>(),
        };
    }

    /// <summary>후보 모델을 런타임에 적용한다 — 이전 모델은 previous.onnx/.pt로 보관해 되돌릴 수 있다. 후보 .pt는 다음 학습의 기준이 된다.</summary>
    public void Apply()
    {
        if (!File.Exists(CandidateOnnx)) throw new FileNotFoundException(Loc.T("적용할 후보 모델이 없다냥 — 먼저 학습을 돌려 줘냥."));
        File.Copy(RuntimeOnnx, BackupOnnx, overwrite: true);
        if (File.Exists(RuntimePt)) File.Copy(RuntimePt, BackupPt, overwrite: true);
        File.Copy(CandidateOnnx, RuntimeOnnx, overwrite: true);
        if (File.Exists(CandidatePt)) File.Copy(CandidatePt, RuntimePt, overwrite: true);
        File.WriteAllText(Path.Combine(Dir, "state.json"), JsonSerializer.Serialize(new { applied = DateTime.Now, onnx = CandidateOnnx }));
    }

    public bool CanRollback => File.Exists(BackupOnnx);

    public void Rollback()
    {
        if (!CanRollback) throw new FileNotFoundException(Loc.T("되돌릴 이전 모델이 없다냥."));
        File.Copy(BackupOnnx, RuntimeOnnx, overwrite: true);
        if (File.Exists(BackupPt)) File.Copy(BackupPt, RuntimePt, overwrite: true);
        File.Delete(BackupOnnx); if (File.Exists(BackupPt)) File.Delete(BackupPt);
    }
}
