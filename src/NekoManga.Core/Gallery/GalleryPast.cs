namespace NekoManga.Core.Gallery;

/// <summary>찾기 칸에서 다시 고를 수 있는 찾는 말 — 저장한 것(별표)과 최근에 찾은 것 (설정의 글 칸에 한 줄에 하나)</summary>
public static class GalleryPast
{
    /// <summary>기억하는 최근 찾는 말의 수와 저장할 수 있는 수</summary>
    public const int MostRecent = 12, MostSaved = 60;

    /// <summary>입력: 설정 / 반환: 보일 말들 — 저장한 것(저장한 차례) 뒤에 최근 것(새것부터, 저장한 것은 뺌)</summary>
    public static IReadOnlyList<(string Text, bool Saved)> Rows(AppSettings s)
    {
        var saved = Lines(s.GallerySaved);
        return [.. saved.Select(q => (q, true)), .. Lines(s.GalleryRecent).Except(saved).Select(q => (q, false))];
    }

    /// <summary>입력: 설정·찾은 말 (GalleryQuery.Text) / 기능: 최근의 맨 앞에 넣음 (빈 말은 안 넣음)</summary>
    public static void Searched(AppSettings s, string query)
    {
        if (query.Length > 0) s.GalleryRecent = string.Join("\n", Lines(s.GalleryRecent).Where(q => q != query).Prepend(query).Take(MostRecent));
    }

    /// <summary>입력: 설정·찾는 말 / 반환: 저장해 둔 말인지</summary>
    public static bool IsSaved(AppSettings s, string query) => Lines(s.GallerySaved).Contains(query);

    /// <summary>입력: 설정·찾는 말·저장할지 / 기능: 저장하거나 저장을 풂 (다 차면 먼저 저장한 것이 빠짐)</summary>
    public static void Save(AppSettings s, string query, bool on)
    {
        var saved = Lines(s.GallerySaved);
        if (query.Length == 0 || saved.Contains(query) == on) return;
        s.GallerySaved = string.Join("\n", on ? saved.Append(query).TakeLast(MostSaved) : saved.Where(q => q != query));
    }

    /// <summary>입력: 설정·찾는 말 / 기능: 저장한 것과 최근 것에서 뺌</summary>
    public static void Forget(AppSettings s, string query)
    {
        Save(s, query, on: false);
        s.GalleryRecent = string.Join("\n", Lines(s.GalleryRecent).Where(q => q != query));
    }

    /// <summary>입력: 설정 / 기능: 최근에 찾은 말을 다 지움 (저장한 것은 그대로)</summary>
    public static void ForgetRecent(AppSettings s) => s.GalleryRecent = "";

    /// <summary>입력: 설정의 글 / 반환: 줄들 (빈 줄과 겹치는 줄은 뺌)</summary>
    internal static IReadOnlyList<string> Lines(string text) => [.. (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct()];
}
