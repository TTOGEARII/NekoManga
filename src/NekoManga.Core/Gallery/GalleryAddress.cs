namespace NekoManga.Core.Gallery;

/// <summary>갤러리 사이트의 주소 다루기 — 앱에는 주소가 안 들어 있고 사용자가 설정에 넣은 것만 씀 (사용자 결정)</summary>
public static class GalleryAddress
{
    /// <summary>입력: 사용자가 넣은 주소 (붙여 넣은 전체 주소도 됨) / 반환: 호스트 이름만 (작은 글자), 못 쓰는 글이면 빈 글</summary>
    public static string Host(string? typed)
    {
        string text = (typed ?? "").Trim();
        // 앞의 https:// 나 // 를 뗌
        int slashes = text.IndexOf("//", StringComparison.Ordinal);
        if (slashes >= 0) text = text[(slashes + 2)..];
        // 길·물음·조각을 자르고, 계정과 포트를 뗌
        int end = text.IndexOfAny(['/', '\\', '?', '#']);
        if (end >= 0) text = text[..end];
        text = text[(text.LastIndexOf('@') + 1)..];
        int port = text.IndexOf(':');
        if (port >= 0) text = text[..port];
        text = text.TrimEnd('.').ToLowerInvariant();
        // 마디가 둘 이상인 호스트 이름만 (IP 주소·빈칸 든 글은 아님)
        return text.Contains('.') && Uri.CheckHostName(text) == UriHostNameType.Dns ? text : "";
    }

    /// <summary>입력: 자료 주소 (호스트 이름) / 반환: 그림이 오는 도메인 (자료 주소에서 첫 마디를 뗀 것 — 뗄 마디가 없으면 그대로)</summary>
    public static string ImageDomain(string dataHost)
    {
        int dot = dataHost.IndexOf('.');
        return dot >= 0 && dataHost.IndexOf('.', dot + 1) >= 0 ? dataHost[(dot + 1)..] : dataHost;
    }
}
