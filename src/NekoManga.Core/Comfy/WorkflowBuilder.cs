using System.Text.Json.Nodes;

namespace NekoManga.Core.Comfy;

/// <summary>ComfyUI API 포맷 워크플로 생성기 (채색·재생성·태그 추출)</summary>
/// <remarks>자동채색 레시피는 kone.gg "만화 자동채색" 원본 설정을 따름
/// (SDXL WAI-illustrious + ControlNet union lineart/scribble 2단 + WD14 태그 + 선화 luminosity 합성)</remarks>
public static class WorkflowBuilder
{
    /// <summary>흑백 원고 1장을 자동채색하는 워크플로를 만듦 (입력 그림은 글자가 지워진 상태를 권장)</summary>
    /// <param name="uploadedName">서버에 올린 원고 파일 이름</param>
    /// <param name="refImageName">서버에 올린 표지 파일 이름 (있으면 IPAdapter로 색·스타일을 맞춤)</param>
    /// <returns>API 포맷 워크플로</returns>
    public static JsonObject BuildAutoColor(AppSettings s, string uploadedName, string filenamePrefix,
        string? refImageName = null)
    {
        long seed = s.ColorSeed >= 0 ? s.ColorSeed : Random.Shared.NextInt64(0, uint.MaxValue);
        var manual = string.Join(", ",
            new[] { s.ColorBaseTags, s.ColorRefTags, s.ColorManualTags }
            .Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim().TrimEnd(',')));

        var p = new JsonObject
        {
            ["1"] = Node("LoadImage", new() { ["image"] = uploadedName }),
            ["3"] = Node("ImageScaleToTotalPixels", new()
            {
                ["image"] = Link("1", 0),
                ["upscale_method"] = "lanczos",
                ["megapixels"] = s.ColorMegapixels,
                ["resolution_steps"] = 8,
            }),
            ["4"] = Node("CheckpointLoaderSimple", new() { ["ckpt_name"] = s.ColorCheckpoint }),
            ["5"] = Node("WD14Tagger|pysssss", new()
            {
                ["image"] = Link("3", 0),
                ["model"] = s.ColorTaggerModel,
                ["threshold"] = s.ColorTaggerThreshold,
                ["character_threshold"] = 0.90,
                ["replace_underscore"] = true,
                ["trailing_comma"] = false,
                ["exclude_tags"] = s.ColorExcludeTags,
            }),
            ["6"] = Node("StringFunction|pysssss", new()
            {
                ["action"] = "append",
                ["tidy_tags"] = "yes",
                ["text_a"] = manual,
                ["text_b"] = Link("5", 0),
                ["text_c"] = "",
            }),
            ["7"] = Node("ShowText|pysssss", new() { ["text"] = Link("6", 0) }),
            ["8"] = Node("CLIPTextEncode", new() { ["clip"] = Link("4", 1), ["text"] = Link("6", 0) }),
            ["9"] = Node("CLIPTextEncode", new() { ["clip"] = Link("4", 1), ["text"] = s.ColorNegative }),
            ["10"] = Node("ControlNetLoader", new() { ["control_net_name"] = s.ColorControlNet }),
            ["11"] = Node("SetUnionControlNetType", new() { ["control_net"] = Link("10", 0), ["type"] = "canny/lineart/anime_lineart/mlsd" }),
            ["12"] = Node("Manga2Anime_LineArt_Preprocessor", new() { ["image"] = Link("3", 0), ["resolution"] = s.PreprocResolution }),
            ["13"] = Node("ControlNetApplyAdvanced", new()
            {
                ["positive"] = Link("8", 0), ["negative"] = Link("9", 0),
                ["control_net"] = Link("11", 0), ["image"] = Link("12", 0),
                ["strength"] = s.CnLineartStrength, ["start_percent"] = 0.0, ["end_percent"] = s.CnLineartEnd, ["vae"] = Link("4", 2),
            }),
            ["14"] = Node("SetUnionControlNetType", new() { ["control_net"] = Link("10", 0), ["type"] = "hed/pidi/scribble/ted" }),
            ["15"] = Node("Scribble_XDoG_Preprocessor", new() { ["image"] = Link("3", 0), ["threshold"] = s.ScribbleXdogThreshold, ["resolution"] = s.PreprocResolution }),
            ["16"] = Node("ControlNetApplyAdvanced", new()
            {
                ["positive"] = Link("13", 0), ["negative"] = Link("13", 1),
                ["control_net"] = Link("14", 0), ["image"] = Link("15", 0),
                ["strength"] = s.CnScribbleStrength, ["start_percent"] = s.CnScribbleStart, ["end_percent"] = 1.0, ["vae"] = Link("4", 2),
            }),
            ["17"] = Node("VAEEncode", new() { ["pixels"] = Link("3", 0), ["vae"] = Link("4", 2) }),
            ["18"] = Node("KSampler", new()
            {
                ["model"] = refImageName != null ? Link("32", 0) : Link("4", 0),
                ["positive"] = Link("16", 0), ["negative"] = Link("16", 1),
                ["latent_image"] = Link("17", 0),
                ["seed"] = seed, ["steps"] = s.ColorSteps, ["cfg"] = s.ColorCfg,
                ["sampler_name"] = s.ColorSampler, ["scheduler"] = s.ColorScheduler,
                ["denoise"] = s.ColorDenoise,
            }),
            ["19"] = Node("VAEDecode", new() { ["samples"] = Link("18", 0), ["vae"] = Link("4", 2) }),
        };

        // 표지 정밀 매칭 (IPAdapter): 표지의 색·스타일을 모델에 직접 넣어 태그보다 정확함
        // 모델·노드가 없으면 호출부가 refImageName을 안 줌
        if (refImageName != null)
        {
            p["30"] = Node("LoadImage", new() { ["image"] = refImageName });
            p["31"] = Node("IPAdapterUnifiedLoader", new()
            {
                ["model"] = Link("4", 0),
                ["preset"] = "PLUS (high strength)",
            });
            p["32"] = Node("IPAdapter", new()
            {
                ["model"] = Link("31", 0), ["ipadapter"] = Link("31", 1),
                ["image"] = Link("30", 0),
                ["weight"] = Math.Clamp(s.ColorRefStrength, 0.0, 1.5),
                ["start_at"] = 0.0, ["end_at"] = s.IpaEndAt,
                ["weight_type"] = "standard",
            });
        }

        string finalImage;
        if (s.ColorLineartOpacity > 0)
        {
            // 원본 선화를 luminosity로 얹어 채색이 선을 뭉개지 않게 함
            p["20"] = Node("LayerUtility: ImageBlend V2", new()
            {
                ["background_image"] = Link("19", 0),
                ["layer_image"] = Link("3", 0),
                ["invert_mask"] = true,
                ["blend_mode"] = "luminosity",
                ["opacity"] = s.ColorLineartOpacity,
            });
            finalImage = "20";
        }
        else finalImage = "19";

        p["21"] = Node("SaveImage", new() { ["images"] = Link(finalImage, 0), ["filename_prefix"] = filenamePrefix });
        return p;
    }

    // (강력 검열제거 BuildStrongDecensor·LoRA 헬퍼는 2026-10-19에, 엔진 LaMa BuildLamaDecensor(LayerUtility: LaMa 한 노드)는 2026-11-12 사용자 선택으로 폐기. git 이력 참조.)

    /// <summary>재생성 v3 (2026-11-12) — 영역 하나를 자른 그림에 SDXL 두 단계, LaMa 없음. 호출자가 영역마다 창을 잘라(RegenCrop) 두 PNG를 올린다:
    /// <paramref name="imgUpload"/>(알파 = 넓힌 부위 영역) · <paramref name="eraseUpload"/>(같은 그림, 알파 = 검열 조각만).
    /// 1단계: 조각을 노이즈 마스크(MaskGrow RegenInpaintGrow/2)로 디노이즈 1.0 인페인트 — 선화 ControlNet 입력은 원고 선화에서 조각 자리를 검게 비운 것(막대 테두리를 선으로 읽지 않게).
    /// 2단계: 1단계 합성 결과에서 선화를 다시 뽑고, 영역(MaskGrow 0/4)을 노이즈 마스크로 RegenDenoise로 다듬어 주변과 잇는다. 합성은 엣지·코어 마스크(사용자 레시피 값).
    /// LaMa로 메운 흐릿한 덩어리에서 출발하던 v2가 "주변과 무관한 그림"을 내던 것을 사용자 결정으로 바꿨다("SDXL 때는 LaMa를 안 쓰는 게 좋지 않아?").
    /// 코어 노드 + 설치된 LayerStyle(MaskGrow)·controlnet_aux(AIO_Preprocessor)만 쓴다. w·h는 보내는 그림 크기(EmptyImage).
    /// <paramref name="seed"/>: 1단계 시드(2단계는 +1). 러너가 영역마다 정해 넘긴다 — 고정한 장의 시드이거나, 뽑은 시드를 사이드카에 적어 두려고(PipelineRunner.RegenSeedFor).
    /// 안 넘기면 설정의 시드, 그것이 -1이면 여기서 뽑는다(그래프 덤프·시험).
    /// <paramref name="areaUpload"/>·<paramref name="areaTags"/>: 자리별 태그(2026-11-15, RegenSexAreas) — 남녀 조각이 한 그림에 같이 있을 때 자리마다 다른 부위 태그를 넣는다.
    /// areaUpload는 자리 마스크를 R·G·B 채널에 실은 PNG, areaTags는 그 순서의 태그(둘이나 셋). 자리마다 CLIPTextEncode(기본 프롬프트 + 그 태그) → ConditioningSetMask(자리)로 묶어
    /// ConditioningCombine으로 합친 것이 두 단계의 양성 프롬프트가 된다(<paramref name="bodyTags"/>는 쓰지 않는다). 전부 ComfyUI 코어 노드다.
    /// 자리를 안 넘기거나 둘 미만이면 전과 똑같은 그래프 — 한쪽 성별뿐인 영역의 결과는 이 기능과 상관없다.</summary>
    public static JsonObject BuildRegenCrop(AppSettings s, string imgUpload, string? eraseUpload, string filenamePrefix, string bodyTags, int w, int h, long? seed = null,
        string? areaUpload = null, IReadOnlyList<string>? areaTags = null, bool stage1 = true, double? denoise = null)
    {
        // stage1 = false: 비치는 덧칠을 걷어 낸 영역 — 새로 그릴 것이 없어 1단계(조각 인페인트) 없이 입력 그림에서 바로 다듬음. denoise = 2단계 세기(null이면 설정값)
        if (stage1 && eraseUpload == null) throw new ArgumentNullException(nameof(eraseUpload));
        long first = seed ?? (s.RegenSeed >= 0 ? s.RegenSeed : Random.Shared.NextInt64(0, uint.MaxValue));
        static string Prompt(string basePrompt, string tags) => string.Join(", ", new[] { basePrompt, tags }
            .Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim().TrimEnd(',')));
        var positive = Prompt(s.RegenPrompt, bodyTags);
        bool byArea = areaUpload != null && areaTags is { Count: >= 2 };
        if (byArea && areaTags!.Count > NekoManga.Core.Decensor.RegenSexAreas.Channels.Length)
            throw new ArgumentException(Loc.T("자리별 태그는 셋까지다냥(마스크를 R·G·B 채널에 싣는다)."), nameof(areaTags));
        var p = new JsonObject
        {
            ["1"] = Node("LoadImage", new() { ["image"] = imgUpload }),      // 그림 + 알파 = 영역
            ["2"] = Node("CheckpointLoaderSimple", new() { ["ckpt_name"] = s.RegenCheckpoint }),
        };
        if (stage1) p["21"] = Node("LoadImage", new() { ["image"] = eraseUpload });   // 알파 = 검열 조각
        // 제목(_meta.title): API JSON으로 내보내 커스텀 워크플로로 쓸 때 규약(CustomWorkflow.PickNode)이 그림 노드를 앱 입력으로 고르게
        p["1"]!["_meta"] = new JsonObject { ["title"] = "NekoManga 입력 (알파 = 다시 그릴 영역)" };   // loc:none
        if (stage1) p["21"]!["_meta"] = new JsonObject { ["title"] = "지우기 마스크 (알파 = 검열 조각)" };   // loc:none
        // 마스크: 지우기(1단계 노이즈), 영역 부드럽게(2단계 노이즈), 엣지·코어(합성)
        if (stage1) p["5"] = Node("LayerMask: MaskGrow", new() { ["mask"] = Link("21", 1), ["invert_mask"] = false, ["grow"] = s.RegenInpaintGrow, ["blur"] = 2 });
        p["23"] = Node("LayerMask: MaskGrow", new() { ["mask"] = Link("1", 1), ["invert_mask"] = false, ["grow"] = 0, ["blur"] = 4 });
        p["6"] = Node("LayerMask: MaskGrow", new() { ["mask"] = Link("1", 1), ["invert_mask"] = false, ["grow"] = s.RegenEdgeGrow, ["blur"] = s.RegenEdgeBlur });
        p["7"] = Node("LayerMask: MaskGrow", new() { ["mask"] = Link("1", 1), ["invert_mask"] = false, ["grow"] = s.RegenCoreGrow, ["blur"] = s.RegenCoreBlur });
        // 프롬프트·ControlNet
        string pos = "10";
        if (!byArea) p["10"] = Node("CLIPTextEncode", new() { ["clip"] = Link("2", 1), ["text"] = positive });
        else
        {
            // 자리별 태그: 자리 i의 프롬프트를 그 자리에만 — ComfyUI는 자리 프롬프트마다 모델을 돌려 결과를 마스크 가중 평균으로 섞는다(자리들이 그림을 다 덮어야 한다 — RegenSexAreas가 그렇게 나눈다).
            // set_cond_area "default": 자리의 상자만 잘라 그리지 않고 그림 전체를 보고 그린 뒤 자리만 쓴다. 부정 프롬프트는 전처럼 그림 전체에 하나
            p["40"] = Node("LoadImage", new() { ["image"] = areaUpload! });
            p["40"]!["_meta"] = new JsonObject { ["title"] = "자리별 태그 마스크 (R·G·B = 태그가 다른 자리)" };   // loc:none
            for (int i = 0; i < areaTags!.Count; i++)
            {
                p[$"{41 + i}"] = Node("ImageToMask", new() { ["image"] = Link("40", 0), ["channel"] = NekoManga.Core.Decensor.RegenSexAreas.Channels[i] });
                p[$"{44 + i}"] = Node("CLIPTextEncode", new() { ["clip"] = Link("2", 1), ["text"] = Prompt(s.RegenPrompt, areaTags[i]) });
                p[$"{47 + i}"] = Node("ConditioningSetMask", new() { ["conditioning"] = Link($"{44 + i}", 0), ["mask"] = Link($"{41 + i}", 0), ["strength"] = 1.0, ["set_cond_area"] = "default" });
            }
            p["50"] = Node("ConditioningCombine", new() { ["conditioning_1"] = Link("47", 0), ["conditioning_2"] = Link("48", 0) });
            pos = "50";
            if (areaTags.Count == 3)
            {
                p["51"] = Node("ConditioningCombine", new() { ["conditioning_1"] = Link("50", 0), ["conditioning_2"] = Link("49", 0) });
                pos = "51";
            }
        }
        p["11"] = Node("CLIPTextEncode", new() { ["clip"] = Link("2", 1), ["text"] = s.RegenNegative });
        p["12"] = Node("ControlNetLoader", new() { ["control_net_name"] = s.RegenControlNet });
        string cn = "12";
        bool union = s.RegenControlNet.Contains("union", StringComparison.OrdinalIgnoreCase) || s.RegenControlNet.Contains("promax", StringComparison.OrdinalIgnoreCase);
        if (union)
        {
            p["13"] = Node("SetUnionControlNetType", new() { ["control_net"] = Link("12", 0), ["type"] = "canny/lineart/anime_lineart/mlsd" });
            cn = "13";
        }
        JsonObject CnApply(string imageNode, string cnNode, double strength) => Node("ControlNetApplyAdvanced", new()
        {
            ["positive"] = Link(pos, 0), ["negative"] = Link("11", 0),
            ["control_net"] = Link(cnNode, 0), ["image"] = Link(imageNode, 0),
            ["strength"] = strength, ["start_percent"] = 0.0, ["end_percent"] = s.RegenCnEnd, ["vae"] = Link("2", 2),
        });
        JsonObject Sampler(string condNode, string latentNode, long sd, double denoise) => Node("KSampler", new()
        {
            ["model"] = Link("2", 0), ["positive"] = Link(condNode, 0), ["negative"] = Link(condNode, 1), ["latent_image"] = Link(latentNode, 0),
            ["seed"] = sd, ["steps"] = s.RegenSteps, ["cfg"] = s.RegenCfg,
            ["sampler_name"] = s.RegenSampler, ["scheduler"] = s.RegenScheduler, ["denoise"] = denoise,
        });
        // ── 1단계: 조각 인페인트 (디노이즈 1.0) ──
        // 제어 그림은 조각 자리를 검게 비운 것. 기본(Lineart)은 원고 선화에 검게 칠한 것을 선화 종류로 — 조각 자리를 "선 없음"으로 밀어
        // 맞닿은 남녀 부위에서 막대 밑 부위가 평평하게 지워지는 보고(2026-11-12)가 있어 강도만 따로(RegenInpaintCnStrength) 둔다.
        // 'Repaint'(union promax repaint 종류에 원고 그대로)는 그 보고에 시도했으나 사용자 실측으로 검게 뭉개져(검은 선 많은 원고일수록) 실험용 선택지로만 남긴다
        bool repaint = union && s.RegenInpaintControl == "Repaint";
        // 강도 0(기본, 2026-11-19)이면 ControlNetApplyAdvanced는 조건을 그대로 돌려주지만 ComfyUI는 입력 노드(선화 전처리 9·검은 그림 24·합성 25)를 전부 실행한다 —
        // 영역마다 몇 초를 버린다(28~46영역인 장도 있다). 그래서 체인을 만들지 않고 1단계 샘플러에 프롬프트를 바로 잇는다. 결과는 같다(강도 0 = 조건 불변, 검수 2026-11-19)
        bool stage1Cn = stage1 && s.RegenInpaintCnStrength > 0;
        if (stage1Cn)
        {
            p["24"] = Node("EmptyImage", new() { ["width"] = w, ["height"] = h, ["batch_size"] = 1, ["color"] = 0 });
            if (repaint)
            {
                p["34"] = Node("SetUnionControlNetType", new() { ["control_net"] = Link("12", 0), ["type"] = "repaint" });
                p["25"] = Node("ImageCompositeMasked", new() { ["destination"] = Link("1", 0), ["source"] = Link("24", 0), ["mask"] = Link("5", 0), ["x"] = 0, ["y"] = 0, ["resize_source"] = true });
                p["14"] = CnApply("25", "34", s.RegenInpaintCnStrength);
            }
            else
            {
                p["9"] = Node("AIO_Preprocessor", new() { ["image"] = Link("1", 0), ["preprocessor"] = "Manga2Anime_LineArt_Preprocessor", ["resolution"] = s.RegenPreprocResolution });
                p["25"] = Node("ImageCompositeMasked", new() { ["destination"] = Link("9", 0), ["source"] = Link("24", 0), ["mask"] = Link("5", 0), ["x"] = 0, ["y"] = 0, ["resize_source"] = true });
                p["14"] = CnApply("25", cn, s.RegenInpaintCnStrength);
            }
        }
        string src = "1";   // 2단계가 다듬는 그림: 1단계 결과 — 1단계가 없으면(비치는 영역) 입력 그림 그대로
        if (stage1)
        {
            p["15"] = Node("VAEEncode", new() { ["pixels"] = Link("1", 0), ["vae"] = Link("2", 2) });
            p["26"] = Node("SetLatentNoiseMask", new() { ["samples"] = Link("15", 0), ["mask"] = Link("5", 0) });
            p["16"] = Sampler("14", "26", first, 1.0);
            if (!stage1Cn)   // ControlNet 없이 프롬프트를 바로(노드 14가 없다)
            {
                var in16 = (JsonObject)p["16"]!["inputs"]!;
                in16["positive"] = Link(pos, 0); in16["negative"] = Link("11", 0);
            }
            p["17"] = Node("VAEDecode", new() { ["samples"] = Link("16", 0), ["vae"] = Link("2", 2) });
            p["27"] = Node("ImageCompositeMasked", new() { ["destination"] = Link("1", 0), ["source"] = Link("17", 0), ["mask"] = Link("5", 0), ["x"] = 0, ["y"] = 0, ["resize_source"] = false });
            src = "27";
        }
        // ── 2단계: 영역 다듬기 (디노이즈 설정값) ──
        p["28"] = Node("AIO_Preprocessor", new() { ["image"] = Link(src, 0), ["preprocessor"] = "Manga2Anime_LineArt_Preprocessor", ["resolution"] = s.RegenPreprocResolution });
        p["29"] = CnApply("28", cn, s.RegenCnStrength);
        p["30"] = Node("VAEEncode", new() { ["pixels"] = Link(src, 0), ["vae"] = Link("2", 2) });
        p["31"] = Node("SetLatentNoiseMask", new() { ["samples"] = Link("30", 0), ["mask"] = Link("23", 0) });
        p["32"] = Sampler("29", "31", first + 1, denoise ?? s.RegenDenoise);
        p["33"] = Node("VAEDecode", new() { ["samples"] = Link("32", 0), ["vae"] = Link("2", 2) });
        // 합성: 1단계 결과 위에 2단계 결과를 엣지(부드럽게) → 코어로
        p["18"] = Node("ImageCompositeMasked", new() { ["destination"] = Link(src, 0), ["source"] = Link("33", 0), ["mask"] = Link("6", 0), ["x"] = 0, ["y"] = 0, ["resize_source"] = false });
        p["19"] = Node("ImageCompositeMasked", new() { ["destination"] = Link("18", 0), ["source"] = Link("33", 0), ["mask"] = Link("7", 0), ["x"] = 0, ["y"] = 0, ["resize_source"] = false });
        p["20"] = Node("SaveImage", new() { ["images"] = Link("19", 0), ["filename_prefix"] = filenamePrefix });
        return p;
    }

    /// <summary>글자 자리 그래프가 넓힌 구멍 마스크에 거는 블러 (보낸 그림의 px)</summary>
    /// <remarks>러너가 다시 그린 것을 붙이는 범위를 여기에 맞춤 (PipelineRunner.TextRegenPasteReach)</remarks>
    internal const int TextRegenMaskBlur = 2;

    /// <summary>글자 지운 자리 인페인트(TextRegen) 워크플로를 만듦 (바탕에 그림이 있는 곳을 SDXL로 다시 그림)</summary>
    /// <param name="imgUpload">창을 잘라 올린 PNG (그림 + 알파 = 구멍)</param>
    /// <param name="w">올린 그림의 너비 (ControlNet 그림에서 구멍을 검게 비울 때 씀)</param>
    /// <param name="h">올린 그림의 높이</param>
    /// <param name="seed">러너가 창마다 넘기는 시드 (안 주면 설정의 시드, 그것이 -1이면 여기서 뽑음)</param>
    /// <param name="controlNetFile">러너가 설치된 이름으로 바꿔 잡은 ControlNet 파일 (없으면 설정 값)</param>
    /// <returns>API 포맷 워크플로</returns>
    /// <remarks><see cref="BuildRegenCrop"/>의 1단계(구멍 인페인트, 디노이즈 1.0)와 같은 구조 (노드 번호도 같게)
    /// 설정은 검열 재생성과 따로 글자용 TextRegen*로 둠 (사용자 결정)
    /// 부위 태그·2단계(영역 다듬기) 없음: 대사 옆 얼굴·머리카락은 안 건드리고 구멍만 바꿈
    /// ControlNet 강도가 0이면 체인을 안 만듦 (전처리 노드가 헛돌지 않게)
    /// 'Repaint'는 union 계열 ControlNet에서만, 아니면 Lineart</remarks>
    public static JsonObject BuildTextRegen(AppSettings s, string imgUpload, string filenamePrefix, int w, int h, long? seed = null, string? controlNetFile = null)
    {
        long sd = seed ?? (s.TextRegenSeed >= 0 ? s.TextRegenSeed : Random.Shared.NextInt64(0, uint.MaxValue));
        string controlNet = controlNetFile ?? s.TextRegenControlNetInUse;   // 러너가 설치된 이름으로 바꿔 잡았으면 그것 (설정은 그대로)
        var p = new JsonObject
        {
            ["1"] = Node("LoadImage", new() { ["image"] = imgUpload }),   // 그림 + 알파 = 구멍
            ["2"] = Node("CheckpointLoaderSimple", new() { ["ckpt_name"] = s.TextRegenCheckpointInUse }),
        };
        p["1"]!["_meta"] = new JsonObject { ["title"] = "NekoManga 입력 (알파 = 글자 지운 자리)" };   // loc:none
        p["5"] = Node("LayerMask: MaskGrow", new() { ["mask"] = Link("1", 1), ["invert_mask"] = false, ["grow"] = s.TextRegenInpaintGrow, ["blur"] = TextRegenMaskBlur });
        p["10"] = Node("CLIPTextEncode", new() { ["clip"] = Link("2", 1), ["text"] = s.TextRegenPrompt });
        p["11"] = Node("CLIPTextEncode", new() { ["clip"] = Link("2", 1), ["text"] = s.TextRegenNegative });
        bool useCn = s.TextRegenCnStrength > 0;
        if (useCn)
        {
            bool union = controlNet.Contains("union", StringComparison.OrdinalIgnoreCase) || controlNet.Contains("promax", StringComparison.OrdinalIgnoreCase);
            // 인페인트 전용 ControlNet(NoobAI Inpainting)은 안 둠: 구멍을 통째로 맡기면 글자·효과음 모양을 다시 그려 냄
            // 다듬는 쪽에서도 선화보다 나은 게 없었음
            bool repaint = union && s.TextRegenControl == "Repaint";
            p["12"] = Node("ControlNetLoader", new() { ["control_net_name"] = controlNet });
            p["24"] = Node("EmptyImage", new() { ["width"] = w, ["height"] = h, ["batch_size"] = 1, ["color"] = 0 });
            string cn = "12", controlBase;
            if (repaint)
            {
                p["34"] = Node("SetUnionControlNetType", new() { ["control_net"] = Link("12", 0), ["type"] = "repaint" });
                cn = "34"; controlBase = "1";   // 구멍을 검게 비운 원고 그대로
            }
            else
            {
                if (union)
                {
                    p["13"] = Node("SetUnionControlNetType", new() { ["control_net"] = Link("12", 0), ["type"] = "canny/lineart/anime_lineart/mlsd" });
                    cn = "13";
                }
                p["9"] = Node("AIO_Preprocessor", new() { ["image"] = Link("1", 0), ["preprocessor"] = "Manga2Anime_LineArt_Preprocessor", ["resolution"] = s.TextRegenPreprocResolution });
                controlBase = "9";              // 선화에서 구멍을 검게 비움 ("선 없음"), 둘레의 선이 구멍 가장자리까지 안내함
            }
            p["25"] = Node("ImageCompositeMasked", new() { ["destination"] = Link(controlBase, 0), ["source"] = Link("24", 0), ["mask"] = Link("5", 0), ["x"] = 0, ["y"] = 0, ["resize_source"] = true });
            p["14"] = Node("ControlNetApplyAdvanced", new()
            {
                ["positive"] = Link("10", 0), ["negative"] = Link("11", 0),
                ["control_net"] = Link(cn, 0), ["image"] = Link("25", 0),
                ["strength"] = s.TextRegenCnStrength, ["start_percent"] = 0.0, ["end_percent"] = s.TextRegenCnEnd, ["vae"] = Link("2", 2),
            });
        }
        p["15"] = Node("VAEEncode", new() { ["pixels"] = Link("1", 0), ["vae"] = Link("2", 2) });
        p["26"] = Node("SetLatentNoiseMask", new() { ["samples"] = Link("15", 0), ["mask"] = Link("5", 0) });
        p["16"] = Node("KSampler", new()
        {
            ["model"] = Link("2", 0),
            ["positive"] = useCn ? Link("14", 0) : Link("10", 0), ["negative"] = useCn ? Link("14", 1) : Link("11", 0),
            ["latent_image"] = Link("26", 0),
            ["seed"] = sd, ["steps"] = s.TextRegenSteps, ["cfg"] = s.TextRegenCfg,
            ["sampler_name"] = s.TextRegenSampler, ["scheduler"] = s.TextRegenScheduler, ["denoise"] = s.TextRegenDenoise,
        });
        p["17"] = Node("VAEDecode", new() { ["samples"] = Link("16", 0), ["vae"] = Link("2", 2) });
        // 원본 위에 구멍(넓힌 마스크)만 합성 (러너도 붙일 때 같은 범위만 받음)
        p["27"] = Node("ImageCompositeMasked", new() { ["destination"] = Link("1", 0), ["source"] = Link("17", 0), ["mask"] = Link("5", 0), ["x"] = 0, ["y"] = 0, ["resize_source"] = false });
        p["20"] = Node("SaveImage", new() { ["images"] = Link("27", 0), ["filename_prefix"] = filenamePrefix });
        return p;
    }

    /// <summary>표지(참고 일러스트)에서 WD14 태그만 뽑는 워크플로를 만듦 (ShowText로 결과를 받음)</summary>
    /// <param name="uploadedName">서버에 올린 표지 파일 이름</param>
    /// <returns>API 포맷 워크플로</returns>
    public static JsonObject BuildTagExtract(AppSettings s, string uploadedName) => new()
    {
        ["1"] = Node("LoadImage", new() { ["image"] = uploadedName }),
        ["2"] = Node("WD14Tagger|pysssss", new()
        {
            ["image"] = Link("1", 0),
            ["model"] = s.ColorTaggerModel,
            ["threshold"] = Math.Min(0.3, s.ColorTaggerThreshold),  // 색 태그는 놓치지 않게 낮게
            ["character_threshold"] = 0.90,
            ["replace_underscore"] = true,
            ["trailing_comma"] = false,
            ["exclude_tags"] = "",
        }),
        ["3"] = Node("ShowText|pysssss", new() { ["text"] = Link("2", 0) }),
    };

    /// <summary>워크플로 노드 하나를 만듦</summary>
    private static JsonObject Node(string classType, JsonObject inputs) =>
        new() { ["class_type"] = classType, ["inputs"] = inputs };

    /// <summary>다른 노드의 출력을 잇는 연결 [노드 id, 출력 번호]를 만듦</summary>
    private static JsonArray Link(string nodeId, int output) => new(nodeId, output);
}
