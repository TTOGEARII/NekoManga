using System.Security.Cryptography;
using System.Text.Json;
using NekoManga.Core.Library;
using static NekoManga.Core.Tests.LibraryTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>NekoResults — NekoManga 결과 폴더(…_neko)를 읽어 원본을 찾고 번역이 끝났는지 가림. 임시 폴더 안의 작은 가짜 쪽 파일과 owner json만 다루고, 쪽 지문은 시험이 대신 줌(그림은 열지 않음).
/// 끝났다고 잘못 보면 덜 번역된 판이 완료로 오르고, 원본을 잘못 짚으면 남의 결과가 짝이 됨.</summary>
public class NekoResultsTests
{
    private static readonly string[] SourcePages = ["001.webp", "002.webp", "003.webp"];                 // MakeBook이 쓰는 길이는 10·11·12
    private static readonly string[] ResultPages = ["001_webp.png", "002_webp.png", "003_webp.webp"];     // webp 원본은 png로 다시 그리거나(001·002), 손대지 않고 복사(003)

    /// <summary>원본 작품 lib\book(쪽 3장)과 묶음 폴더 안의 결과 lib\번역완료\book_neko(쪽 3장, owner 아직 없음)를 만듦.</summary>
    private static (string Source, string Result) Fixture(TempDir t) =>
        (MakeBook(t.At("lib", "book"), SourcePages), MakeBook(t.At("lib", "번역완료", "book_neko"), ResultPages));

    /// <summary>결과 쪽의 owner(.neko\쪽 이름.owner)를 NekoManga가 쓰는 꼴(JsonSerializer 기본 설정)로 씀. 폴더·확장자는 디스크의 실제 이름 그대로 적음.</summary>
    private static void Own(string result, string resultPage, string sourceFile, long srcLen, string? srcHash = null)
    {
        var dir = Path.Combine(result, ".neko");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, Path.GetFileNameWithoutExtension(resultPage) + ".owner"),
            JsonSerializer.Serialize(new { Source = sourceFile, SrcLen = srcLen, SrcHash = srcHash }));
    }

    /// <summary>결과 쪽마다 같은 번호의 원본 쪽을 가리키는 owner를 씀 (경로·길이가 원본 그대로).</summary>
    private static void OwnAll(string result, string source)
    {
        for (int i = 0; i < SourcePages.Length; i++)
            Own(result, ResultPages[i], Path.Combine(source, SourcePages[i]), 10 + i);
    }

    // ── Read — 원본 찾기와 끝남 판정 ──

    [Fact]
    public void Read_EveryPageHasAMatchingOwner_IsFinished()
    {
        using var t = new TempDir();
        var (source, result) = Fixture(t);
        OwnAll(result, source);

        var r = NekoResults.Read(result, _ => "");

        Assert.Equal(NekoState.Finished, r.State);
        Assert.Equal(source, r.SourcePath, ignoreCase: true);
        Assert.Equal(result, r.Path);
        Assert.Equal("book", r.SourceName);
    }

    [Fact]
    public void Read_OnePageWithoutResult_IsInProgress()
    {
        // 원본 3쪽에 결과 2쪽 — 원본은 찾았으니 NoSource가 아니라 번역 중
        using var t = new TempDir();
        var source = MakeBook(t.At("lib", "book"), SourcePages);
        var result = MakeBook(t.At("lib", "번역완료", "book_neko"), "001_webp.png", "002_webp.png");
        Own(result, "001_webp.png", Path.Combine(source, "001.webp"), 10);
        Own(result, "002_webp.png", Path.Combine(source, "002.webp"), 11);

        var r = NekoResults.Read(result, _ => "");

        Assert.Equal(NekoState.InProgress, r.State);
        Assert.Equal(source, r.SourcePath, ignoreCase: true);
    }

    [Fact]
    public void Read_OwnerSizeDiffers_ThatPageDoesNotCount()
    {
        // 3번 쪽 owner가 옛 폴더의 같은 이름을 가리킴 (경로가 같으면 길이를 안 보니 경로를 다르게 함)
        using var t = new TempDir();
        var (source, result) = Fixture(t);
        var old = t.At("lib", "old");   // 없는 폴더
        Own(result, ResultPages[0], Path.Combine(source, "001.webp"), 10);
        Own(result, ResultPages[1], Path.Combine(source, "002.webp"), 11);
        Own(result, ResultPages[2], Path.Combine(old, "003.webp"), 12);   // 이름·길이가 맞음
        Assert.Equal(NekoState.Finished, NekoResults.Read(result, _ => "").State);   // 대조: 길이만 다르게 하면 아래가 갈림

        Own(result, ResultPages[2], Path.Combine(old, "003.webp"), 13);   // 길이가 다름

        var r = NekoResults.Read(result, _ => "");
        Assert.Equal(NekoState.InProgress, r.State);
        Assert.Equal(source, r.SourcePath, ignoreCase: true);
    }

    [Fact]
    public void Read_OwnerHashDiffers_ThatPageDoesNotCount()
    {
        using var t = new TempDir();
        var (source, result) = Fixture(t);
        var old = t.At("lib", "old");   // 없는 폴더
        Own(result, ResultPages[0], Path.Combine(source, "001.webp"), 10);
        Own(result, ResultPages[1], Path.Combine(source, "002.webp"), 11);
        Own(result, ResultPages[2], Path.Combine(old, "003.webp"), 12, "80AB166D2AFCD4C7C0D6CF07CEBC72EC");   // 이름·길이가 맞고 지문이 적혀 있음
        var asked = new List<string>();
        var now = "80ab166d2afcd4c7c0d6cf07cebc72ec";   // 지금 낸 지문 (같은 값이 소문자로)
        string HashNow(string file) { asked.Add(file); return now; }

        Assert.Equal(NekoState.Finished, NekoResults.Read(result, HashNow).State);   // 대조: 같은 지문이면 (대소문자 무시) 짝
        Assert.Equal(Path.Combine(source, "003.webp"), Assert.Single(asked), ignoreCase: true);   // 경로가 같은 쪽 둘은 읽지 않고 이 쪽만 지문을 냄

        now = "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF";   // 다른 지문

        var r = NekoResults.Read(result, HashNow);
        Assert.Equal(NekoState.InProgress, r.State);
        Assert.Equal(source, r.SourcePath, ignoreCase: true);
    }

    [Fact]
    public void Read_OwnersPointNowhere_AndNotInsideTheSource_IsNoSource()
    {
        // owner가 가리키는 폴더는 없고 결과는 묶음 폴더(쪽이 없음) 안에 있음 — 이름이 같은 작품 lib\book이 있어도 이름으로 찾지 않음
        using var t = new TempDir();
        var (_, result) = Fixture(t);
        var gone = t.At("lib", "gone");
        OwnAll(result, gone);

        var r = NekoResults.Read(result, _ => "");

        Assert.Equal(NekoState.NoSource, r.State);
        Assert.Null(r.SourcePath);
        Assert.Equal("book", r.SourceName);   // 결과 폴더 이름에서 _neko를 뗀 것
    }

    [Fact]
    public void Read_SourceRenamed_ButResultSitsInsideIt_UsesTheParent()
    {
        // NekoManga 기본 자리(<작품>\<작품>_neko)에서 작품 폴더 이름을 바꿈 — owner의 옛 경로는 없고, 부모에 같은 이름·길이의 쪽이 있음
        using var t = new TempDir();
        var source = MakeBook(t.At("lib", "새 이름"), SourcePages);
        var result = MakeBook(Path.Combine(source, "새 이름_neko"), ResultPages);
        var old = t.At("lib", "옛 이름");
        OwnAll(result, old);

        var r = NekoResults.Read(result, _ => "");

        Assert.Equal(NekoState.Finished, r.State);
        Assert.Equal(source, r.SourcePath, ignoreCase: true);
        Assert.Equal("새 이름", r.SourceName);
    }

    [Theory]
    [InlineData(null)]           // owner 파일이 없음
    [InlineData("not json")]     // owner가 깨짐
    public void Read_OwnerMissingOrBroken_ThatPageDoesNotCount(string? text)
    {
        // 못 읽은 owner는 그 쪽만 짝이 없는 것으로 치고, 읽는 일은 계속 감
        using var t = new TempDir();
        var (source, result) = Fixture(t);
        OwnAll(result, source);
        var file = Path.Combine(result, ".neko", "003_webp.owner");
        if (text is null) File.Delete(file); else File.WriteAllText(file, text);

        var r = NekoResults.Read(result, _ => "");

        Assert.Equal(NekoState.InProgress, r.State);
        Assert.Equal(source, r.SourcePath, ignoreCase: true);
    }

    [Fact]
    public void Read_UnreadableOwner_IsCounted_MissingOneIsNot()
    {
        // 없는 owner는 번역 전 쪽(정상), 있는데 못 읽은 owner는 알려야 할 일
        using var t = new TempDir();
        var (source, result) = Fixture(t);
        OwnAll(result, source);
        File.Delete(Path.Combine(result, ".neko", "002_webp.owner"));
        File.WriteAllText(Path.Combine(result, ".neko", "003_webp.owner"), "not json");

        var r = NekoResults.Read(result, _ => "");

        Assert.Equal(NekoState.InProgress, r.State);
        Assert.Equal(1, r.Unreadable);
    }

    [Fact]
    public void Read_SourcePageThatCannotBeHashed_IsCounted()
    {
        using var t = new TempDir();
        var (source, result) = Fixture(t);
        OwnAll(result, source);
        Own(result, ResultPages[2], Path.Combine(t.At("옛 자리"), SourcePages[2]), 12, srcHash: "AB");   // 옛 자리 + 지문 → 지금 원본의 지문을 읽어야 함

        var r = NekoResults.Read(result, _ => "");   // 지문을 못 냄 (잠김)

        Assert.Equal(NekoState.InProgress, r.State);
        Assert.Equal(1, r.Unreadable);
    }

    [Fact]
    public void Read_MostPointedFolderIsGone_UsesTheNextOne()
    {
        // 가장 많이 가리키는 폴더가 없으면(옮겨짐) 다음으로 많이 가리키는 폴더가 원본
        using var t = new TempDir();
        var (source, result) = Fixture(t);
        Own(result, ResultPages[0], Path.Combine(t.At("lib", "gone"), SourcePages[0]), 10);
        Own(result, ResultPages[1], Path.Combine(t.At("lib", "gone"), SourcePages[1]), 11);
        Own(result, ResultPages[2], Path.Combine(source, SourcePages[2]), 12);

        var r = NekoResults.Read(result, _ => "");

        Assert.Equal(source, r.SourcePath, ignoreCase: true);
        Assert.Equal(NekoState.Finished, r.State);   // 옛 자리를 가리키는 owner도 이름·길이가 같으면 짝 (폴더를 옮긴 원본)
    }

    [Fact]
    public void Read_OwnersTiedBetweenTwoFolders_UsesTheOneThatComesFirst()
    {
        // 가리키는 수가 같으면 먼저 나온(쪽 차례) 폴더
        using var t = new TempDir();
        var (source, result) = Fixture(t);
        var other = MakeBook(t.At("lib", "book (copy)"), SourcePages);
        Own(result, ResultPages[0], Path.Combine(other, SourcePages[0]), 10);
        Own(result, ResultPages[1], Path.Combine(source, SourcePages[1]), 11);

        var r = NekoResults.Read(result, _ => "");

        Assert.Equal(other, r.SourcePath, ignoreCase: true);
    }

    [Fact]
    public void Read_PngSourceKeepsItsName_IsFinished()
    {
        // 원본이 png면 결과 쪽 이름이 원본과 같음 (001.png → 001.png, owner는 001.owner)
        using var t = new TempDir();
        var source = MakeBook(t.At("lib", "book"), "001.png", "002.png");
        var result = MakeBook(t.At("lib", "번역완료", "book_neko"), "001.png", "002.png");
        Own(result, "001.png", Path.Combine(source, "001.png"), 10);
        Own(result, "002.png", Path.Combine(source, "002.png"), 11);

        var r = NekoResults.Read(result, _ => "");

        Assert.Equal(NekoState.Finished, r.State);
    }

    [Fact]
    public void Read_OwnersPointToTwoFolders_UsesTheOneMostPointAt()
    {
        // 쪽 1의 owner만 다른(있는) 폴더를 가리킴 — 먼저 나왔다고 앞서지 않고 더 많이 가리키는 폴더가 원본
        using var t = new TempDir();
        var (source, result) = Fixture(t);
        var other = MakeBook(t.At("lib", "book (copy)"), SourcePages);
        Own(result, ResultPages[0], Path.Combine(other, "001.webp"), 10);
        Own(result, ResultPages[1], Path.Combine(source, "002.webp"), 11);
        Own(result, ResultPages[2], Path.Combine(source, "003.webp"), 12);

        var r = NekoResults.Read(result, _ => "");

        Assert.Equal(source, r.SourcePath, ignoreCase: true);
    }

    [Fact]
    public void Read_OwnersPointToAFolderWithoutPages_IsNoSource()
    {
        // 폴더는 있어도 쪽이 없으면 원본이 아님 — 견줄 쪽이 없는데 "다 있다"가 되면 안 됨
        using var t = new TempDir();
        var (_, result) = Fixture(t);
        var empty = t.At("lib", "empty");
        Directory.CreateDirectory(empty);
        File.WriteAllText(Path.Combine(empty, "readme.txt"), "x");
        OwnAll(result, empty);

        var r = NekoResults.Read(result, _ => "");

        Assert.Equal(NekoState.NoSource, r.State);
        Assert.Null(r.SourcePath);
    }

    [Fact]
    public void Read_ParentLacksOneOwnersFile_IsNoSource()
    {
        // 결과가 쪽이 든 폴더 안에 있어도 owner의 원본 이름이 다 거기 있어야 그 폴더가 원본임 (002.webp가 없음)
        using var t = new TempDir();
        var parent = MakeBook(t.At("lib", "other"), "001.webp");
        var result = MakeBook(Path.Combine(parent, "other_neko"), "001_webp.png", "002_webp.png");
        var old = t.At("lib", "old");
        Own(result, "001_webp.png", Path.Combine(old, "001.webp"), 10);
        Own(result, "002_webp.png", Path.Combine(old, "002.webp"), 11);

        var r = NekoResults.Read(result, _ => "");

        Assert.Equal(NekoState.NoSource, r.State);
        Assert.Null(r.SourcePath);
    }

    [Fact]
    public void Read_ResultWithoutAnyOwner_IsNoSource_EvenInsideAFolderWithPages()
    {
        // 주인 기록이 하나도 없으면 부모에 쪽이 있어도 그 폴더의 결과라는 근거가 없음
        using var t = new TempDir();
        var parent = MakeBook(t.At("lib", "book"), SourcePages);
        var result = MakeBook(Path.Combine(parent, "book_neko"), ResultPages);

        var r = NekoResults.Read(result, _ => "");

        Assert.Equal(NekoState.NoSource, r.State);
        Assert.Null(r.SourcePath);
    }

    [Fact]
    public void Read_OwnerSpelledInOtherCase_StillCounts()
    {
        // 윈도우의 파일 이름은 대소문자를 안 가림 — 원본 이름의 대소문자만 달라도 같은 원본임
        using var t = new TempDir();
        var (source, result) = Fixture(t);
        Own(result, ResultPages[0], Path.Combine(source, "001.webp"), 10);
        Own(result, ResultPages[1], Path.Combine(source, "002.WEBP"), 11);
        Own(result, ResultPages[2], Path.Combine(source, "003.webp"), 12);

        Assert.Equal(NekoState.Finished, NekoResults.Read(result, _ => "").State);
    }

    [Fact]
    public void Read_OwnersWithRelativeSource_AreNotASource_AndDoNotCrash()
    {
        // 상대 경로가 적힌 기록(깨진 기록 등)은 어느 폴더인지 모르니 원본으로 안 씀 — 파일 이름만 있으면 폴더 이름이 빈 글이 되는데 터지면 안 됨
        using var t = new TempDir();
        var (_, result) = Fixture(t);
        for (int i = 0; i < SourcePages.Length; i++) Own(result, ResultPages[i], SourcePages[i], 10 + i);

        var r = NekoResults.Read(result, _ => "");

        Assert.Equal(NekoState.NoSource, r.State);
        Assert.Null(r.SourcePath);
    }

    [Fact]
    public void Read_DefaultFingerprint_TellsApartSameSizeDifferentContent()
    {
        // 폴더를 옮긴 원본은 이름·길이가 같아도 내용이 다르면 짝이 아님 (무압축 bmp는 해상도가 같으면 길이가 늘 같음). 지문 함수를 안 주면 실제 파일을 읽음
        using var t = new TempDir();
        var (source, result) = Fixture(t);
        Own(result, ResultPages[0], Path.Combine(source, "001.webp"), 10);
        Own(result, ResultPages[1], Path.Combine(source, "002.webp"), 11);
        var zeros = Convert.ToHexString(SHA256.HashData(new byte[12]), 0, 16);   // MakeBook이 0으로 채운 3번 쪽(12바이트)의 지문
        Own(result, ResultPages[2], Path.Combine(t.At("lib", "old"), "003.webp"), 12, zeros);
        Assert.Equal(NekoState.Finished, NekoResults.Read(result).State);

        File.WriteAllBytes(Path.Combine(source, "003.webp"), Enumerable.Repeat((byte)1, 12).ToArray());   // 길이는 그대로 내용만 다름

        Assert.Equal(NekoState.InProgress, NekoResults.Read(result).State);
    }

    // ── 폴더 이름 · 결과가 가리키는 원본의 이름 ──

    [Theory]
    [InlineData("x_neko", true)]
    [InlineData("X_NEKO", true)]
    [InlineData("_neko", false)]
    [InlineData("x_nekoorg", false)]
    public void IsResultFolder_NeedsANameBeforeTheSuffix(string name, bool expected) =>
        Assert.Equal(expected, NekoResults.IsResultFolder(name));

    [Theory]
    [InlineData(@"C:\lib\번역완료\book_neko", "book")]
    [InlineData(@"C:\lib\번역완료\Book_NEKO", "Book")]   // 접미사는 대소문자 무시
    [InlineData(@"C:\lib\번역완료\book", "book")]         // 접미사가 없으면 그대로
    [InlineData(@"C:\lib\번역완료\_neko", "_neko")]       // 앞이 비면 결과 폴더 이름이 아니니 그대로
    public void SourceName_WithoutASource_IsTheResultNameMinusTheSuffix(string path, string expected) =>
        Assert.Equal(expected, new NekoResult(path, null, NekoState.NoSource).SourceName);

    [Fact]
    public void SourceName_WithASource_IsTheSourceFolderName() =>
        Assert.Equal("원본 이름", new NekoResult(@"C:\lib\book_neko", @"C:\lib\원본 이름", NekoState.Finished).SourceName);

    // ── SameSource — NekoManga와 같은 기준 (경로가 같거나, 이름·길이·지문이 같음). 지금 지문을 못 내면만 다름 (짝이 아님) ──

    [Theory]
    // 경로가 같으면 길이·지문이 달라도 같은 원본 (고쳐 저장한 원본도), 대소문자는 무시 — 지문은 구하지 않음(null)
    [InlineData(@"C:\lib\book\001.webp", 99L, "AAAA", @"C:\lib\book\001.webp", 10L, null, true)]
    [InlineData(@"c:\LIB\Book\001.WEBP", 10L, "AAAA", @"C:\lib\book\001.webp", 10L, null, true)]
    // 옛 기록은 지문이 없어 이름+길이까지만 봄
    [InlineData(@"C:\old\001.webp", 10L, null, @"C:\lib\book\001.webp", 10L, null, true)]
    [InlineData(@"C:\old\001.webp", 10L, "", @"C:\lib\book\001.webp", 10L, null, true)]
    // 지문이 있으면 대소문자 무시로 같아야 함 (이름도 대소문자 무시)
    [InlineData(@"C:\old\001.WEBP", 10L, "ab12", @"C:\lib\book\001.webp", 10L, "AB12", true)]
    [InlineData(@"C:\old\001.webp", 10L, "AB12", @"C:\lib\book\001.webp", 10L, "CD34", false)]
    [InlineData(@"C:\old\001.webp", 10L, "AB12", @"C:\lib\book\001.webp", 10L, "", false)]   // 지금 지문을 못 냈으면 짝이라고 못 함
    // 길이나 이름이 다르면 지문은 구하지도 않고 아님 (null)
    [InlineData(@"C:\old\001.webp", 11L, null, @"C:\lib\book\001.webp", 10L, null, false)]
    [InlineData(@"C:\old\002.webp", 10L, null, @"C:\lib\book\001.webp", 10L, null, false)]
    public void SameSource_FollowsNekoMangasRule_ExceptAnUnreadableHash(string ownerSource, long ownerLen, string? ownerHash, string sourceFile, long length, string? hashNow, bool expected)
    {
        var owner = new NekoOwner(ownerSource, ownerLen, ownerHash);
        Func<string, string> hashOf = f => hashNow ?? throw new InvalidOperationException("지문이 필요 없는 자리인데 구했다: " + f);

        Assert.Equal(expected, NekoResults.SameSource(owner, sourceFile, length, hashOf));
    }

    // ── ReadOwner · HashOf — 디스크에 있는 NekoManga의 파일 꼴 ──

    [Theory]
    // NekoManga가 쓴 그대로 (JsonSerializer 기본 설정: 경로의 \는 \\)
    [InlineData(@"{""Source"":""C:\\Users\\x\\book\\231.webp"",""SrcLen"":58418,""SavedAt"":""2026-12-11T13:22:13.1136576+09:00"",""SrcHash"":""80AB166D2AFCD4C7C0D6CF07CEBC72EC""}",
        @"C:\Users\x\book\231.webp", 58418L, "80AB166D2AFCD4C7C0D6CF07CEBC72EC")]
    // 옛 기록은 SrcHash가 없음
    [InlineData(@"{""Source"":""C:\\a\\1.png"",""SrcLen"":7,""SavedAt"":""2026-01-02T03:04:05+09:00""}", @"C:\a\1.png", 7L, null)]
    // 한글은 \uXXXX로 이스케이프됨 (만화 = \uB9CC\uD654)
    [InlineData(@"{""Source"":""D:\\\uB9CC\uD654\\1.png"",""SrcLen"":7}", @"D:\만화\1.png", 7L, null)]
    // 이름의 대소문자는 안 가림
    [InlineData(@"{""source"":""C:\\a\\1.png"",""srclen"":7,""srchash"":""AB""}", @"C:\a\1.png", 7L, "AB")]
    public void ReadOwner_ParsesWhatNekoMangaWrites(string json, string source, long srcLen, string? srcHash)
    {
        using var t = new TempDir();
        var file = t.At("001.owner");
        File.WriteAllText(file, json);

        var owner = NekoResults.ReadOwner(file);

        Assert.Equal(new NekoOwner(source, srcLen, srcHash), owner);
    }

    [Theory]
    [InlineData(null)]                                                  // 파일이 없음
    [InlineData("")]                                                    // 빈 파일
    [InlineData("not json")]                                            // 깨진 글
    [InlineData("[]")]                                                  // 객체가 아님
    [InlineData("null")]
    [InlineData(@"{""SrcLen"":5}")]                                     // 원본 경로가 없음
    [InlineData(@"{""Source"":"" "",""SrcLen"":5}")]                    // 원본 경로가 빔
    [InlineData(@"{""Source"":""C:\\a\u0000b\\1.png"",""SrcLen"":5}")]  // 경로로 못 쓰는 글자
    [InlineData(@"{""Source"":""C:\\a\\1.png"",""SrcLen"":""many""}")]  // 길이가 숫자가 아님
    public void ReadOwner_MissingOrUnreadable_ReturnsNull(string? text)
    {
        using var t = new TempDir();
        var file = t.At("001.owner");
        if (text is not null) File.WriteAllText(file, text);

        Assert.Null(NekoResults.ReadOwner(file));
    }

    [Fact]
    public void HashOf_IsTheFirst16BytesOfSha256_AsUppercaseHex()
    {
        // SHA-256("abc") = BA7816BF 8F01CFEA 414140DE 5DAE2223 B00361A3 96177A9C B410FF61 F20015AD — NekoManga의 SrcHash는 그 앞 16바이트
        using var t = new TempDir();
        var file = t.At("a.webp");
        File.WriteAllBytes(file, "abc"u8.ToArray());

        Assert.Equal("BA7816BF8F01CFEA414140DE5DAE2223", NekoResults.HashOf(file));
    }

    [Fact]
    public void HashOf_UnreadableFile_ReturnsEmpty()
    {
        using var t = new TempDir();

        Assert.Equal("", NekoResults.HashOf(t.At("none.webp")));
    }
}
