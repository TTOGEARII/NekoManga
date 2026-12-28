using System.Security.Cryptography;

namespace NekoManga.Core.Runtime;

/// <summary>작가 폴더의 언어 읽기에 드는 모델 (글자 감지 + Hayai OCR 넷) — 있는지 보고, NekoOrganize가 받아 둔 같은 파일을 가져옴</summary>
/// <remarks>Hayai는 글자 읽기 엔진으로 고른 사람만 받는 선택 구성요소라 이 기능이 따로 챙김 (준비 창의 '필요'는 안 바꿈)</remarks>
public static class ReadingModels
{
    /// <summary>언어 읽기에 드는 구성요소</summary>
    public static IReadOnlyList<Component> Needed { get; } =
    [
        ComponentCatalog.ModelCtd, ComponentCatalog.ModelHayaiPrefill, ComponentCatalog.ModelHayaiDecode,
        ComponentCatalog.ModelHayaiPos, ComponentCatalog.ModelHayaiTokenizer,
    ];

    /// <summary>NekoOrganize가 모델을 받아 두는 폴더</summary>
    public static string NekoOrganizeModels =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NekoOrganize", "models");   // loc:none

    /// <summary>입력: 설정 / 반환: 아직 없는 구성요소 (Needed 차례)</summary>
    public static IReadOnlyList<Component> Missing(AppSettings s)
    {
        var installer = new ComponentInstaller(s);
        return [.. Needed.Where(c => !installer.IsInstalled(c))];
    }

    /// <summary>입력: 구성요소들 / 반환: 내려받을 바이트 합</summary>
    public static long Bytes(IEnumerable<Component> parts) => parts.Sum(c => c.ApproxBytes);

    /// <summary>없는 모델을 NekoOrganize의 모델 폴더에서 가져옴 (해시가 같은 파일만)</summary>
    /// <param name="sourceDir">가져올 폴더, null이면 NekoOrganize의 모델 폴더</param>
    /// <returns>복사한 파일 수</returns>
    public static int CopyFromNekoOrganize(AppSettings s, string? sourceDir = null)
    {
        var installer = new ComponentInstaller(s);
        return CopyFrom(Missing(s), sourceDir ?? NekoOrganizeModels, c => installer.Resolve(c.Target));
    }

    /// <summary>구성요소의 파일을 다른 폴더에서 복사함 — 이름이 같고 SHA-256이 카탈로그와 같을 때만</summary>
    /// <param name="parts">가져올 구성요소</param>
    /// <param name="sourceDir">파일이 있을 폴더 (파일 이름은 Target의 이름)</param>
    /// <param name="resolve">구성요소 → 설치 자리</param>
    /// <returns>복사한 파일 수 (해시를 모르는 것·해시가 다른 것·이미 있는 것·못 읽은 것은 건너뜀)</returns>
    internal static int CopyFrom(IEnumerable<Component> parts, string sourceDir, Func<Component, string> resolve)
    {
        int copied = 0;
        foreach (var part in parts)
        {
            var source = Path.Combine(sourceDir, Path.GetFileName(part.Target));
            var target = resolve(part);
            try
            {
                // 없거나 이미 깔린 것은 건너뜀 (덮지 않음)
                if (!File.Exists(source) || File.Exists(target)) continue;
                // 해시가 카탈로그와 같을 때만 (해시를 모르는 구성요소는 같은 파일인지 확인할 길이 없어 안 가져옴)
                if (!string.Equals(HashOf(source), part.Sha256, StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                ImgIo.CopyAtomic(source, target);
                copied++;
            }
            // 못 읽거나 못 쓰면 그 파일만 건너뜀 (내려받기로 넘어감)
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return copied;
    }

    /// <summary>입력: 설정 / 반환: 내장 AI를 CPU로만 돌리는 사본 (받은 설정은 안 바꿈)</summary>
    public static AppSettings CpuSettings(AppSettings s)
    {
        var copy = s.ShallowClone();
        copy.OnnxGpu = "Off";   // loc:none
        return copy;
    }

    /// <summary>입력: 파일 / 반환: SHA-256 (16진)</summary>
    private static string HashOf(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
