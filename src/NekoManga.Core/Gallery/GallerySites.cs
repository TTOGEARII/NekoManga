namespace NekoManga.Core.Gallery;

/// <summary>설정에서 고르는 갤러리 사이트 하나</summary>
/// <param name="Name">고르는 칸에 보이는 이름</param>
/// <param name="Site">사이트 주소 (호스트 이름)</param>
/// <param name="Data">자료 주소 (호스트 이름)</param>
public sealed record GallerySitePreset(string Name, string Site, string Data);

/// <summary>고를 수 있는 갤러리 사이트의 목록 — 사이트를 더하려면 줄 하나를 더함. 목록에 없는 주소는 설정의 '직접 입력' (사용자 결정)</summary>
public static class GallerySites
{
    /// <summary>첫 줄이 기본값</summary>
    public static IReadOnlyList<GallerySitePreset> All { get; } =
    [
        new("hitomi.la", "hitomi.la", "ltn.gold-usergeneratedcontent.net"),   // loc:none
    ];

    /// <summary>입력: 주소 둘 (호스트 이름) / 반환: 둘 다 같은 목록의 사이트, 없으면 null (직접 넣은 주소)</summary>
    public static GallerySitePreset? Find(string site, string data) => All.FirstOrDefault(p => p.Site == site && p.Data == data);
}
