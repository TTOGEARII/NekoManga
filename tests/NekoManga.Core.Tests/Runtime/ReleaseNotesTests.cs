using NekoManga.Core.Runtime;

namespace NekoManga.Core.Tests;

/// <summary>ReleaseNotes — 업데이트한 뒤 처음 켤 때 보일 릴리스 설명 고르기. 새 설치에 뜨거나, 본 것을 또 띄우거나, 건너뛴 버전을 빠뜨리면 안 됨</summary>
public class ReleaseNotesTests
{
    private static readonly Dictionary<Version, string> Notes = new()
    {
        [new Version(2, 0, 1)] = "### 바뀐 것\n- 가",
        [new Version(2, 1, 0)] = "### 바뀐 것\n- 나",
        [new Version(2, 1, 1)] = "### 바뀐 것\n- 다\n\n### 알아 둘 것\n- 라",
        [new Version(2, 2, 0)] = "### 바뀐 것\n- 마",
    };

    private static string[] Picked(string? seen, string current, bool existing = true) =>
        [.. ReleaseNotes.Since(seen, current, existing, Notes).Select(n => n.Version.ToString())];

    [Fact]
    public void Since_SkippedVersions_AreAllShown_NewestFirst() =>
        Assert.Equal(["2.2.0", "2.1.1"], Picked("2.1.0", "2.2.0"));

    [Fact]
    public void Since_AlreadySeenOrNewerThanTheApp_ShowsNothing()
    {
        Assert.Empty(Picked("2.2.0", "2.2.0"));
        Assert.Empty(Picked("2.2.0", "2.1.1"));   // 옛 판으로 되돌린 경우
    }

    [Fact]
    public void Since_SettingsFromBeforeTheMarkExisted_ShowsOnlyTheCurrentVersion() =>
        // 이 칸이 없던 판에서 올린 사용자: 어디까지 봤는지 모르니 지금 판의 것만
        Assert.Equal(["2.2.0"], Picked("", "2.2.0"));

    [Fact]
    public void Since_FreshInstall_ShowsNothing() =>
        Assert.Empty(Picked("", "2.2.0", existing: false));

    [Fact]
    public void Since_NoNoteForTheCurrentVersion_StillShowsTheSkippedOnes()
    {
        Assert.Equal(["2.1.1"], Picked("2.1.0", "2.1.5"));
        Assert.Empty(Picked("", "2.1.5"));        // 지금 판의 설명이 없으면 띄울 것이 없음
        Assert.Empty(Picked("2.1.0", "이상한 값"));
        Assert.Equal(["2.2.0"], Picked("이상한 값", "2.2.0"));
    }

    [Fact]
    public void Since_ManyVersionsBehind_IsCappedAtTheNewestFew()
    {
        var many = Enumerable.Range(0, 12).ToDictionary(i => new Version(3, i, 0), i => "- " + i);

        var picked = ReleaseNotes.Since("1.0.0", "3.11.0", true, many);

        Assert.Equal(ReleaseNotes.MaxVersions, picked.Count);
        Assert.Equal(new Version(3, 11, 0), picked[0].Version);
    }

    [Fact]
    public void Lines_TurnsTheMarkdownIntoPlainRows()
    {
        var lines = ReleaseNotes.Lines(ReleaseNotes.Since("2.1.0", "2.2.0", true, Notes));

        Assert.Equal(["■ v2.2.0 — 바뀐 것", "· 마", "■ v2.1.1 — 바뀐 것", "· 다", "■ v2.1.1 — 알아 둘 것", "· 라"], lines);
    }

    [Fact]
    public void All_HoldsTheNotesShippedInTheRepository()
    {
        // .github/release-notes의 파일이 어셈블리에 들어 있어야 설치본에서 읽힘
        Assert.True(ReleaseNotes.All.TryGetValue(new Version(2, 1, 1), out var note));
        Assert.StartsWith("### 바뀐 것", note);
        Assert.True(ReleaseNotes.All.Count >= 8);
    }
}
