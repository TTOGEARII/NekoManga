namespace NekoManga.Core.Gallery;

/// <summary>목록에서 고른 작품들로 할 수 있는 일 — 단추에 적을 수이자 줄에 넣을 것</summary>
/// <param name="Works">받거나 번역할 것이 있는 작품들 (고른 차례)</param>
/// <param name="Receive">새로 받을 작품들 (아직 다 안 받았고 받는 중도 아님)</param>
/// <param name="Translate">번역할 작품들 (번역할 수 있는 언어이고 아직 번역도 안 됐고 시키지도 않음)</param>
public sealed record GalleryPicks(IReadOnlyList<GalleryInfo> Works, IReadOnlyList<GalleryInfo> Receive, IReadOnlyList<GalleryInfo> Translate)
{
    /// <summary>한 번에 이보다 많이 받으려 하면 창이 한 번 물음</summary>
    public const int AskOver = 20;

    /// <summary>번역까지 시켜도 받기만 할 작품들 (번역할 수 없는 언어)</summary>
    public IReadOnlyList<GalleryInfo> OnlyReceive { get; } = [.. Receive.Except(Translate)];

    /// <summary>새로 받을 쪽 수</summary>
    public int Pages => Receive.Sum(w => w.Pages.Count);

    /// <summary>입력: 고른 작품들·설정·줄의 작품과 받아 둔 작품을 아는 일 / 반환: 할 수 있는 일</summary>
    public static GalleryPicks Of(IEnumerable<GalleryInfo> chosen, AppSettings settings, Func<int, GalleryJob?> jobOf, Func<int, GalleryHeld?> heldOf)
    {
        List<GalleryInfo> works = [], receive = [], translate = [];
        foreach (var info in chosen.Where(i => i.Refusal == GalleryRefusal.None))
        {
            var job = jobOf(info.Id);
            var held = heldOf(info.Id);
            bool active = job is { Active: true }, here = held is { Complete: true };
            bool get = !active && !here;
            bool turn = GalleryLine.WhyNotTranslate(info.Language, settings) == null && !(active && job!.Translate) && !(here && held!.Translated);
            if (get) receive.Add(info);
            if (turn) translate.Add(info);
            if (get || turn) works.Add(info);
        }
        return new GalleryPicks(works, receive, translate);
    }
}
