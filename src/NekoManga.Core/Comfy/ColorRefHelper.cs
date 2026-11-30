using System.Text.RegularExpressions;

namespace NekoManga.Core.Comfy;

/// <summary>컬러 표지에서 캐릭터 색 태그를 뽑음 (채색 프롬프트용)</summary>
public static class ColorRefHelper
{
    private static readonly string[] ColorWords =
    [
        "red", "orange", "yellow", "green", "blue", "purple", "pink", "brown",
        "black", "white", "grey", "gray", "blonde", "silver", "aqua", "teal",
        "violet", "lavender", "gold", "platinum", "tan", "auburn", "turquoise",
        "magenta", "cyan", "scarlet", "crimson", "indigo", "peach", "mint",
        "olive", "navy", "maroon", "beige", "cream", "multicolored", "gradient",
        "dark skin", "pale skin", "dark-skinned",
        // 색 이름 없이 색을 뜻하는 태그 (빠지면 쪽마다 색 배치가 흔들림)
        "colored", "tanlines",
    ];

    // 색 단어가 있어도 캐릭터 색과 무관한 태그
    private static readonly string[] StopWords =
    [
        "background", "monochrome", "greyscale", "grayscale", "theme", "border",
        "outline", "text", "speech", "sclera", "blood",
        // colored에 같이 걸리는 화풍·그림자·화구("… (medium)") 태그
        "partially colored", "colored shadow", "(medium",
    ];

    // 색 낱말은 낱말 단위로만 찾음 (부분 문자열이면 standing의 tan 같은 게 걸림)
    // 글자·숫자가 아닌 것(공백·밑줄·붙임표)은 모두 낱말 경계
    private static readonly Regex WordRun = new(@"[\p{L}\p{N}]+");
    private static readonly string[] SpacedColorWords = ColorWords.Select(Spaced).ToArray();

    // IPAdapter_plus 로더가 모델 파일을 고르는 규칙과 같음 (끝의 $는 받다 만 .part 제외)
    private static readonly Regex PlusSdxlModel = new(@"plus.sdxl.vit.h\.(safetensors|bin)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex VitHClipVision = new(@"(ViT.H.14.*s32B.b79K|ipadapter.*sd15|sd1.?5.*model)\.(bin|safetensors)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly EnumerationOptions InFolder = new() { IgnoreInaccessible = true, AttributesToSkip = 0 };

    /// <summary>IPAdapter 정밀 매칭을 쓸 수 있는지</summary>
    /// <returns>커스텀 노드·SDXL 모델·CLIP 비전 모델이 다 있으면 true</returns>
    public static bool IpAdapterAvailable(AppSettings s)
    {
        var root = Path.Combine(s.ComfyRoot, "ComfyUI");
        var ipaDir = Path.Combine(root, "models", "ipadapter");
        var cvDir = Path.Combine(root, "models", "clip_vision");
        // 로더가 안 고르는 파일(plus-face, .part 등)만 있으면 채색이 중간에 실패 → 로더 규칙으로 판정
        return Directory.Exists(Path.Combine(root, "custom_nodes", "ComfyUI_IPAdapter_plus"))
            && LoaderFinds(ipaDir, PlusSdxlModel)
            && LoaderFinds(cvDir, VitHClipVision);
    }

    /// <summary>dir 아래에 상대 경로가 rule에 맞는 파일이 있는지</summary>
    /// <remarks>전체 경로로 보면 엔진 폴더 이름(ComfyUI-plus 등)이 걸려서 상대 경로로 봄</remarks>
    private static bool LoaderFinds(string dir, Regex rule) =>
        Directory.Exists(dir) && FilesBelow(dir).Any(f => rule.IsMatch(Path.GetRelativePath(dir, f)));

    /// <summary>dir 아래 모든 파일을 위쪽 폴더부터 나열 (열리지 않는 폴더는 건너뜀)</summary>
    /// <remarks>끊긴 NAS 링크에 RecurseSubdirectories가 IOException을 던져서 폴더별로 훑음</remarks>
    private static IEnumerable<string> FilesBelow(string dir)
    {
        var pending = new Queue<string>([dir]);
        while (pending.Count > 0)
        {
            var folder = pending.Dequeue();
            string[] files, folders;
            try
            {
                files = Directory.GetFiles(folder, "*", InFolder);
                folders = Directory.GetDirectories(folder, "*", InFolder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var file in files) yield return file;
            foreach (var sub in folders) pending.Enqueue(sub);
        }
    }

    /// <summary>WD14 출력에서 캐릭터 색 태그만 남김</summary>
    /// <param name="wd14Output">WD14 태그 (쉼표 구분)</param>
    /// <returns>색 태그 (쉼표 구분)</returns>
    public static string FilterColorTags(string wd14Output)
    {
        var picked = wd14Output.Split(',')
            .Select(t => t.Trim())
            .Where(t => t.Length > 0)
            .Where(HasColorWord)
            .Where(t => !StopWords.Any(sw => t.Contains(sw, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        return string.Join(", ", picked);
    }

    /// <summary>태그에 색 낱말이 있는지</summary>
    private static bool HasColorWord(string tag)
    {
        var words = Spaced(tag);
        return SpacedColorWords.Any(c => words.Contains(c, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>낱말만 공백으로 이음 ("dark-skinned_female" → " dark skinned female ")</summary>
    private static string Spaced(string s) => " " + string.Join(' ', WordRun.Matches(s).Select(m => m.Value)) + " ";

    /// <summary>표지를 ComfyUI WD14에 태워 색 태그를 뽑음 (엔진이 꺼져 있으면 켬)</summary>
    /// <returns>색 태그 (쉼표 구분)</returns>
    public static async Task<string> ExtractAsync(AppSettings settings, string imagePath,
        IProgress<string>? status = null, CancellationToken ct = default)
    {
        if (!File.Exists(imagePath))
            throw new FileNotFoundException(Loc.T("표지 이미지를 찾을 수 없다냥."), imagePath);

        await using var server = new ComfyServer(settings);
        await server.EnsureRunningAsync(status, ct);
        var client = new ComfyClient(server.BaseUrl);

        status?.Report(Loc.T("표지에서 색 태그 뽑는 중이다냥..."));
        var bytes = await File.ReadAllBytesAsync(imagePath, ct);
        // 매번 새 이름으로 올림 (올린 파일은 헬퍼가 치움, 안 치우면 input에 쌓임)
        // 그림 저장 없이 글만 받음 → 출력 접두사 없음
        var raw = await Pipeline.PipelineRunner.RunOneImageWorkflowAsync(client, settings.ComfyRoot, Path.Combine(settings.ComfyRoot, "ComfyUI", "output"),
            bytes, $"nm_ref_{Guid.NewGuid():N}.png", null, up => WorkflowBuilder.BuildTagExtract(settings, up), TimeSpan.FromMinutes(5),
            r => r.Texts.FirstOrDefault() ?? "", ct);
        return FilterColorTags(raw);
    }
}
