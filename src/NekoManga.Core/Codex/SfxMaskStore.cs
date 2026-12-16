using System.Security.Cryptography;
using System.Text.Json;

namespace NekoManga.Core.Codex;

/// <summary>한 그림의 가림</summary>
/// <param name="Fingerprint">확인한 때의 파일 지문 (SHA-256) — 파일이 바뀌면 안 씀</param>
/// <param name="Strokes">확인해 저장한 획</param>
/// <param name="Draft">고치던 획 (확인 전 저절로 저장된 것), 없으면 null</param>
public sealed record SfxMaskPage(string Fingerprint, IReadOnlyList<SfxMaskStroke> Strokes, IReadOnlyList<SfxMaskStroke>? Draft = null);

/// <summary>가림 프리셋 — 만든 쪽의 크기와 획 (다른 쪽에는 복사 규칙으로 맞춤)</summary>
/// <param name="Name">이름 (1~80자)</param>
public sealed record SfxMaskPreset(string Id, string Name, int Width, int Height, IReadOnlyList<SfxMaskStroke> Strokes);

/// <summary>가리기 창의 기억하는 선택 (Carrot redaction workspace preferences)</summary>
/// <param name="Tool">rectangle | brush | erase | select | pan</param>
/// <param name="Shape">붓 모양 round | square</param>
/// <param name="Size">붓 크기 (1~1000px)</param>
/// <param name="KeepZoom">쪽을 넘겨도 확대율 유지</param>
/// <param name="LetterShortcuts">글자 단축키 사용</param>
/// <param name="PreviousKey">이전 쪽 글쇠 (영문 한 글자)</param>
/// <param name="NextKey">다음 쪽 글쇠</param>
/// <param name="ThumbnailSize">쪽 목록 썸네일 크기 (100~260)</param>
public sealed record SfxMaskPrefs(string Tool = "rectangle", string Shape = SfxMask.Round, double Size = 40, bool KeepZoom = false,
    bool LetterShortcuts = true, string PreviousKey = "z", string NextKey = "x", int ThumbnailSize = 160)
{
    /// <summary>도구 글쇠라 쪽 넘김에 못 쓰는 글자</summary>
    public const string ToolKeys = "rbevhf";

    /// <summary>범위를 벗어난 값을 기본값·한도로 맞춤</summary>
    public SfxMaskPrefs Sane()
    {
        static bool Key(string? k) => k is { Length: 1 } && k[0] is >= 'a' and <= 'z' && !ToolKeys.Contains(k[0]);
        bool keys = Key(PreviousKey) && Key(NextKey) && PreviousKey != NextKey;
        return this with
        {
            Tool = Tool is "rectangle" or "brush" or "erase" or "select" or "pan" ? Tool : "rectangle",
            Shape = Shape == SfxMask.Square ? SfxMask.Square : SfxMask.Round,
            Size = double.IsFinite(Size) ? Math.Clamp(Size, 1, 1000) : 40,
            PreviousKey = keys ? PreviousKey : "z",
            NextKey = keys ? NextKey : "x",
            ThumbnailSize = Math.Clamp(ThumbnailSize, 100, 260),
        };
    }
}

/// <summary>보내기 전 가리기의 저장소 — 그림마다 확인한 가림·고치던 가림, 프리셋, 창의 선택 (설정 파일 곁의 sfx-masks.json)</summary>
/// <remarks>가림은 파일 지문이 같을 때만 다시 씀 (Carrot image-redactions.json). 한 스레드에서만 고치고, 저장은 임시 파일 뒤 바꿔치기</remarks>
public sealed class SfxMaskStore
{
    /// <summary>프리셋 수 한도</summary>
    public const int MaxPresets = 30;
    /// <summary>프리셋 이름 길이 한도</summary>
    public const int MaxPresetName = 80;

    /// <summary>그림 경로(전체 경로) → 가림</summary>
    public Dictionary<string, SfxMaskPage> Pages { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public List<SfxMaskPreset> Presets { get; init; } = [];
    public SfxMaskPrefs Prefs { get; set; } = new();

    /// <summary>저장소 파일의 자리 (설정 파일 곁 — 설정 사본으로 도는 시험은 사본 곁)</summary>
    public static string DefaultPath => AppSettings.SidePath("sfx-masks.json");

    /// <summary>저장소를 읽음</summary>
    /// <returns>저장소, 파일이 없으면 빈 것</returns>
    /// <exception cref="InvalidDataException">파일이 깨짐</exception>
    /// <exception cref="IOException">못 읽음</exception>
    public static SfxMaskStore Load(string path)
    {
        if (!File.Exists(path)) return new SfxMaskStore();
        try
        {
            var read = JsonSerializer.Deserialize<SfxMaskStore>(File.ReadAllText(path)) ?? throw new JsonException();
            var store = new SfxMaskStore { Prefs = (read.Prefs ?? new()).Sane() };
            foreach (var (file, page) in read.Pages ?? [])
                if (page is { Fingerprint: not null, Strokes: not null } && Whole(page.Strokes) && (page.Draft == null || Whole(page.Draft)))
                    store.Pages[file] = page;
            foreach (var p in read.Presets ?? [])
                if (p is { Id: not null, Name: not null, Strokes: not null } && Whole(p.Strokes) && store.Presets.Count < MaxPresets)
                    store.Presets.Add(p);
            return store;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(Loc.F($"가리기 저장 파일({Path.GetFileName(path)})이 깨졌다냥 — 지우면 빈 것으로 새로 짓는다냥."), ex);
        }
    }

    private static bool Whole(IReadOnlyList<SfxMaskStroke> strokes) =>
        strokes.Count <= SfxMask.MaxStrokes && strokes.All(s => s is { Shape: not null, Points: not null, Operation: not null } && s.Points.All(p => p != null));

    /// <summary>저장소를 씀 (임시 파일 뒤 바꿔치기)</summary>
    /// <exception cref="IOException">못 씀</exception>
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        ImgIo.WriteAllTextAtomic(path, JsonSerializer.Serialize(this));
    }

    /// <summary>파일의 지문 (SHA-256, 소문자 16진 64자)</summary>
    /// <exception cref="IOException">못 읽음</exception>
    public static string Fingerprint(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static string Key(string file) { try { return Path.GetFullPath(file); } catch { return file; } }

    /// <summary>그 그림에 쓸 가림 — 지문이 같을 때만</summary>
    /// <param name="draft">고치던 것이 있으면 그것을 (가리기 창), 아니면 확인한 것만</param>
    /// <returns>획들, 저장된 것이 없거나 파일이 바뀌었으면 빈 목록</returns>
    public IReadOnlyList<SfxMaskStroke> StrokesFor(string file, string fingerprint, bool draft)
    {
        if (!Pages.TryGetValue(Key(file), out var page) || !string.Equals(page.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase)) return [];
        return draft && page.Draft != null ? page.Draft : page.Strokes;
    }

    /// <summary>확인한 가림을 적음 (고치던 것은 지움)</summary>
    public void SetConfirmed(string file, string fingerprint, IReadOnlyList<SfxMaskStroke> strokes) =>
        Pages[Key(file)] = new SfxMaskPage(fingerprint, strokes);

    /// <summary>고치던 가림을 적음 — 확인한 가림은 그대로 (지문이 다른 옛 것은 버림)</summary>
    public void SetDraft(string file, string fingerprint, IReadOnlyList<SfxMaskStroke> strokes)
    {
        string key = Key(file);
        var confirmed = Pages.TryGetValue(key, out var old) && string.Equals(old.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase) ? old.Strokes : [];
        Pages[key] = new SfxMaskPage(fingerprint, confirmed, strokes);
    }

    /// <summary>고치던 가림을 버림 (확인한 가림은 그대로)</summary>
    public void DropDraft(string file)
    {
        string key = Key(file);
        if (Pages.TryGetValue(key, out var old) && old.Draft != null) Pages[key] = old with { Draft = null };
    }

    /// <summary>프리셋을 더함</summary>
    /// <returns>더한 프리셋, 이름이 비었거나 획이 없거나 30개가 찼으면 null</returns>
    public SfxMaskPreset? AddPreset(string name, int width, int height, IReadOnlyList<SfxMaskStroke> strokes)
    {
        name = name.Trim();
        if (name.Length is 0 or > MaxPresetName || strokes.Count == 0 || Presets.Count >= MaxPresets) return null;
        var preset = new SfxMaskPreset(Guid.NewGuid().ToString("N"), name, width, height, [.. strokes]);
        Presets.Add(preset);
        return preset;
    }
}
