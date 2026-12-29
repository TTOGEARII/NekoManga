using NekoManga.Core.Gallery;

namespace NekoManga.Core.Tests;

/// <summary>갤러리 시험의 도우미 — 가짜 사이트에 이은 어댑터</summary>
internal static class GalleryTestHelpers
{
    /// <summary>입력: 번호·다 받았는지·번역됐는지 / 반환: 받는 폴더에 있는 세 쪽짜리 작품</summary>
    public static GalleryHeld Held(int id, bool complete, bool translated = false) =>
        new(id, @"X:\got", "foo", complete, complete ? 3 : 1, ["01.webp", "02.webp", "03.webp"], translated, "", "japanese", false, "");

    /// <summary>입력: 가짜 사이트 / 반환: 그 사이트를 읽는 어댑터 (다시 하기 전에 쉬지 않음)</summary>
    public static GallerySite Site(FakeGallerySite fake) => new(FakeGallerySite.Site, FakeGallerySite.Data)
    {
        SendOverride = fake.SendAsync,
        Wait = (_, ct) => { ct.ThrowIfCancellationRequested(); return Task.CompletedTask; },
    };

    /// <summary>입력: 지은 태그·라틴 낱말·조각 / 반환: 이 흐름에서만 그 낱말로 거르게 한 것 (Dispose하면 앞의 목록으로)</summary>
    /// <remarks>진짜 목록의 낱말은 시험에 적지 않음 — 거르는 길은 지은 낱말로 봄</remarks>
    public static IDisposable Banned(string[]? tags = null, string[]? words = null, string[]? pieces = null)
    {
        var was = GalleryBan.Override;
        GalleryBan.Override = new GalleryBan(Hashes(tags), Hashes(words), Hashes(pieces));
        return new Undo(() => GalleryBan.Override = was);

        static ulong[] Hashes(string[]? texts) => [.. (texts ?? []).Select(GalleryBan.Hash)];
    }

    private sealed class Undo(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }
}
