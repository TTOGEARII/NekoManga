using System.Text.Json;

namespace NekoManga.Core.Tests;

/// <summary>Koharu 이식 시험의 사례·골든 읽기 (출력 폴더의 TestData/koharu — 골든은 Carrot 377709c 원본을 Node로 돌려 지음)</summary>
internal static class KoharuGolden
{
    /// <summary>입력: 파일 이름(확장자 뺌) / 반환: 그 JSON의 뿌리</summary>
    public static JsonElement Load(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "koharu", name + ".json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.Clone();
    }

    /// <summary>입력: 바이트 수 / 반환: 바이트 i = (i*37+11)%256 (gen.mjs와 같은 식)</summary>
    public static byte[] Pixels(int count)
    {
        var b = new byte[count];
        for (int i = 0; i < count; i++) b[i] = (byte)((i * 37 + 11) % 256);
        return b;
    }

    /// <summary>입력: 사례 파일 이름 / 반환: 사례 id 목록 (MemberData용)</summary>
    public static IEnumerable<object[]> Ids(string casesName) =>
        Load(casesName).EnumerateArray().Select(c => new object[] { c.GetProperty("id").GetString()! }).ToList();

    /// <summary>입력: 파일 이름·id / 반환: 그 id의 항목</summary>
    public static JsonElement Case(string name, string id) =>
        Load(name).EnumerateArray().Single(c => c.GetProperty("id").GetString() == id);
}
