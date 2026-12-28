using System.Text.Json;
using NekoManga.Core.Library;
using static NekoManga.Core.Tests.LibraryTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>BookMover·MovedLog — 작품을 정해 준 자리로 옮기고 기록을 남김. 임시 폴더의 가짜 쪽 파일만 씀.
/// 덮거나 반만 옮긴 채 두면 사용자의 작품이 섞이거나 갈려 남음</summary>
public class BookMoverTests
{
    private static readonly DateTime Now = new(2026, 12, 28, 10, 20, 30, DateTimeKind.Local);

    private static ArtistBook BookAt(TempDir t, string path) => Scan(t.At("작가")).Books.BookAt(path);

    [Fact]
    public void MoveTo_BookWithNothingElse_MovesTheWholeFolder_WithItsSidecars()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "작품A"), 3);
        File.WriteAllBytes(Path.Combine(a, "Thumbs.db"), [1]);
        Directory.CreateDirectory(Path.Combine(a, ".메모"));
        File.WriteAllText(Path.Combine(a, ".메모", "x.txt"), "x");
        var target = t.At("작가", "미번역", "일본어", "작품A");

        var record = BookMover.MoveTo(BookAt(t, a), target, Now);

        Assert.Equal(new MovedRecord(a, target, "", 3, "Folder", Now.ToString("o")), record);
        Assert.False(Directory.Exists(a));
        Assert.Equal(3, Directory.GetFiles(target, "*.jpg").Length);
        Assert.True(File.Exists(Path.Combine(target, "Thumbs.db")));
        Assert.True(File.Exists(Path.Combine(target, ".메모", "x.txt")));
    }

    [Fact]
    public void MoveTo_UnicodeAndSpaces_Moved()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "作品 あ 1 (한글)"), 2);
        var target = t.At("작가", "미번역", "일본어", "作品 あ 1 (한글)");

        BookMover.MoveTo(BookAt(t, a), target, Now);

        Assert.Equal(["001.jpg", "002.jpg"], Directory.GetFiles(target).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void MoveTo_BookWithOtherFiles_MovesOnlyItsPages_AndLeavesTheRest()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "작품A"), 2);
        File.WriteAllText(Path.Combine(a, "후기.txt"), "x");
        var target = t.At("작가", "번역", "작품A");

        var record = BookMover.MoveTo(BookAt(t, a), target, Now);

        Assert.Equal("Files", record.Mode);
        Assert.Equal(2, Directory.GetFiles(target).Length);
        Assert.Equal(["후기.txt"], Directory.GetFiles(a).Select(Path.GetFileName));   // 딸린 파일은 제자리
    }

    [Fact]
    public void MoveTo_BookWithABookInside_MovesOnlyItsOwnPages()
    {
        using var t = new TempDir();
        var outer = MakeBook(t.At("작가", "시리즈"), 2);
        var inner = MakeBook(Path.Combine(outer, "특전"), 1);
        var target = t.At("작가", "번역", "시리즈");

        var record = BookMover.MoveTo(BookAt(t, outer), target, Now);

        Assert.Equal("Files", record.Mode);
        Assert.Equal(2, Directory.GetFiles(target).Length);
        Assert.Single(Directory.GetFiles(inner));   // 안쪽 작품은 안 딸려 감
    }

    [Fact]
    public void MoveTo_TargetFolderWithoutFiles_TakesThePages()
    {
        // 안쪽 작품을 먼저 옮겨 생긴 자리(폴더만 있음)에는 쪽을 넣음
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "시리즈"), 2);
        Directory.CreateDirectory(t.At("작가", "번역", "시리즈", "1권"));

        var record = BookMover.MoveTo(BookAt(t, a), t.At("작가", "번역", "시리즈"), Now);

        Assert.Equal("Files", record.Mode);
        Assert.Equal(2, Directory.GetFiles(t.At("작가", "번역", "시리즈")).Length);
    }

    [Fact]
    public void MoveTo_TargetAlreadyHoldsFiles_Fails_AndNothingMoves()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "작품A"), 2);
        var there = MakeBook(t.At("작가", "번역", "작품A"), "x.jpg");
        var book = BookAt(t, a);

        Assert.Throws<IOException>(() => BookMover.MoveTo(book, there, Now));

        Assert.Equal(2, Directory.GetFiles(a).Length);
        Assert.Equal(["x.jpg"], Directory.GetFiles(there).Select(Path.GetFileName));   // 덮지도 섞지도 않음
    }

    [Fact]
    public void MoveTo_TargetIsAFile_Fails()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "작품A"), 2);
        Directory.CreateDirectory(t.At("작가", "번역"));
        File.WriteAllText(t.At("작가", "번역", "작품A"), "x");

        Assert.Throws<IOException>(() => BookMover.MoveTo(BookAt(t, a), t.At("작가", "번역", "작품A"), Now));
        Assert.Equal(2, Directory.GetFiles(a).Length);
    }

    [Fact]
    public void MoveTo_PagesOneByOne_FailsHalfway_PutsThemAllBack()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "작품A"), 3);
        File.WriteAllText(Path.Combine(a, "후기.txt"), "x");   // 쪽만 옮기기 모드
        var target = t.At("작가", "번역", "작품A");
        int calls = 0;

        Assert.Throws<IOException>(() => BookMover.MoveTo(BookAt(t, a), target, Now, (from, to) =>
        {
            // 셋째 쪽을 옮길 때 실패 (되돌리는 옮기기는 됨)
            if (++calls == 3) throw new IOException("쥐여 있음");
            File.Move(from, to);
        }));

        Assert.Equal(3, Directory.GetFiles(a, "*.jpg").Length);   // 옮긴 두 쪽이 돌아옴
        Assert.False(Directory.Exists(target));                    // 이번에 만든 빈 자리는 치움
    }

    [Fact]
    public void MoveTo_RollbackThatCannotPutAPageBack_SaysWhereItIsLeft()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "작품A"), 3);
        File.WriteAllText(Path.Combine(a, "후기.txt"), "x");
        var target = t.At("작가", "번역", "작품A");
        int calls = 0;

        var ex = Assert.Throws<IOException>(() => BookMover.MoveTo(BookAt(t, a), target, Now, (from, to) =>
        {
            // 둘째 쪽에서 실패하고, 그 뒤의 되돌리기도 실패
            if (++calls >= 2) throw new IOException("쥐여 있음");
            File.Move(from, to);
        }));

        Assert.Contains(target, ex.Message);
        Assert.Single(Directory.GetFiles(target));   // 못 돌아온 쪽이 남은 자리를 알림
    }

    [Fact]
    public void MoveTo_PageHeldForAMoment_IsTriedAgain_AndMoves()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "작품A"), 2);
        File.WriteAllText(Path.Combine(a, "후기.txt"), "x");
        var target = t.At("작가", "번역", "작품A");
        int calls = 0;

        BookMover.MoveTo(BookAt(t, a), target, Now, (from, to) =>
        {
            // 첫 시도는 공유 위반 (다른 프로그램이 잠깐 쥠)
            if (++calls == 1) throw new IOException("sharing violation", unchecked((int)0x80070020));
            File.Move(from, to);
        });

        Assert.Equal(2, Directory.GetFiles(target).Length);
    }

    [Fact]
    public void MoveTo_WholeFolderInUse_Fails_AndNothingMoves()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "작품A"), 2);
        var target = t.At("작가", "번역", "작품A");
        var book = BookAt(t, a);

        using (File.Open(Path.Combine(a, "001.jpg"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(() => BookMover.MoveTo(book, target, Now));

        Assert.Equal(2, Directory.GetFiles(a).Length);
        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public void MoveTo_PathPastWhatExplorerCanOpen_IsRefused()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "작품A"), 2);
        var target = Path.Combine(t.At("작가", "미번역", "일본어"), new string('가', 250));
        Assert.True(target.Length + 8 >= 260 && a.Length + 8 < 260);

        Assert.Throws<IOException>(() => BookMover.MoveTo(BookAt(t, a), target, Now));
        Assert.Equal(2, Directory.GetFiles(a).Length);
    }

    [Fact]
    public void MoveTo_LongSidecarPath_CountsTowardTheLimit()
    {
        // 폴더째 옮길 때는 안에 든 사이드카의 경로도 한도에 셈
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "작품A"), "1.jpg");
        Directory.CreateDirectory(Path.Combine(a, ".neko"));
        File.WriteAllBytes(Path.Combine(a, ".neko", new string('x', 60) + ".json"), [1]);
        var target = Path.Combine(t.At("작가", "번역"), new string('가', 250 - t.At("작가", "번역").Length - 60));
        Assert.True(target.Length + 7 < 260);

        Assert.Throws<IOException>(() => BookMover.MoveTo(BookAt(t, a), target, Now));
    }

    [Fact]
    public void Append_WritesTheNekoOrganizeShape()
    {
        using var t = new TempDir();
        Directory.CreateDirectory(t.At("작가"));

        MovedLog.Append(t.At("작가"), [new MovedRecord(@"C:\작가\作品 あ", @"C:\작가\미번역\일본어\作品 あ", "", 3, "Folder", "2026-12-28T10:20:30.0000000+09:00")]);

        var path = t.At("작가", ".nekoorg", "moved.json");
        var text = File.ReadAllText(path);
        Assert.Contains("\n", text);                 // 들여 쓴 꼴
        Assert.Contains("作品 あ", text);              // 한글·가나를 \u로 안 바꿈
        using var doc = JsonDocument.Parse(text);
        var row = Assert.Single(doc.RootElement.EnumerateArray());
        Assert.Equal(["From", "To", "Keeper", "Pages", "Mode", "MovedAt"], row.EnumerateObject().Select(p => p.Name));
        Assert.Equal("", row.GetProperty("Keeper").GetString());
        Assert.Equal(3, row.GetProperty("Pages").GetInt32());
    }

    [Fact]
    public void Append_AddsToAnExistingArray()
    {
        // NekoOrganize가 먼저 써 둔 줄 뒤에 붙임
        using var t = new TempDir();
        Directory.CreateDirectory(t.At("작가", ".nekoorg"));
        File.WriteAllText(t.At("작가", ".nekoorg", "moved.json"),
            """[{"From":"a","To":"b","Keeper":"","Pages":1,"Mode":"Files","MovedAt":"2026-12-16T00:00:00.0000000+09:00"}]""");

        MovedLog.Append(t.At("작가"), [new MovedRecord("c", "d", "", 2, "Folder", "x"), new MovedRecord("e", "f", "", 3, "Folder", "y")]);

        using var doc = JsonDocument.Parse(File.ReadAllText(t.At("작가", ".nekoorg", "moved.json")));
        Assert.Equal(["a", "c", "e"], doc.RootElement.EnumerateArray().Select(r => r.GetProperty("From").GetString()));
    }

    [Fact]
    public void Append_BrokenFile_IsSetAside_NotOverwritten()
    {
        using var t = new TempDir();
        Directory.CreateDirectory(t.At("작가", ".nekoorg"));
        File.WriteAllText(t.At("작가", ".nekoorg", "moved.json"), "[ 깨진");

        MovedLog.Append(t.At("작가"), [new MovedRecord("c", "d", "", 2, "Folder", "x")]);

        var aside = Assert.Single(Directory.GetFiles(t.At("작가", ".nekoorg"), "moved.json.broken-*"));
        Assert.Equal("[ 깨진", File.ReadAllText(aside));
        using var doc = JsonDocument.Parse(File.ReadAllText(t.At("작가", ".nekoorg", "moved.json")));
        Assert.Single(doc.RootElement.EnumerateArray());
    }

    [Fact]
    public void Append_LockedFile_Throws_AndKeepsTheRecord()
    {
        using var t = new TempDir();
        Directory.CreateDirectory(t.At("작가", ".nekoorg"));
        var path = t.At("작가", ".nekoorg", "moved.json");
        File.WriteAllText(path, "[]");

        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => MovedLog.Append(t.At("작가"), [new MovedRecord("c", "d", "", 2, "Folder", "x")]));

        Assert.Equal("[]", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(t.At("작가", ".nekoorg"), "*.broken-*"));   // 잠긴 기록은 깨진 것이 아님
    }

    [Fact]
    public void Append_Nothing_WritesNothing()
    {
        using var t = new TempDir();
        Directory.CreateDirectory(t.At("작가"));

        MovedLog.Append(t.At("작가"), []);

        Assert.False(Directory.Exists(t.At("작가", ".nekoorg")));
    }
}
