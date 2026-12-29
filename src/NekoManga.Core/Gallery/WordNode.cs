using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace NekoManga.Core.Gallery;

/// <summary>낱말 찾아보기 파일의 한 마디 — 낱말의 열쇠가 차례대로 든 나무 (열쇠마다 작품 번호들의 자리, 열쇠 사이마다 아래 마디)</summary>
/// <param name="Keys">열쇠들 (작은 것부터)</param>
/// <param name="Places">열쇠마다 번호 파일 안의 자리와 길이 (바이트)</param>
/// <param name="Below">아래 마디들의 자리 (열쇠의 앞·사이·뒤, 없으면 0)</param>
internal sealed record WordNode(IReadOnlyList<byte[]> Keys, IReadOnlyList<(long At, int Length)> Places, IReadOnlyList<long> Below)
{
    /// <summary>마디 하나의 가장 큰 크기 (바이트)·든 열쇠의 가장 많은 수·열쇠의 가장 큰 크기</summary>
    internal const int MostBytes = 464, MostKeys = 16, LongestKey = 32;
    /// <summary>나무의 가장 깊은 층 (이보다 내려가면 꼴이 다른 파일)</summary>
    internal const int Deepest = 12;
    /// <summary>작품 번호들의 가장 큰 크기 (바이트)</summary>
    private const int MostIdBytes = 40_000_000;

    /// <summary>입력: 낱말 (작은 글자) / 반환: 나무에서 찾을 열쇠</summary>
    internal static byte[] KeyOf(string word) => SHA256.HashData(Encoding.UTF8.GetBytes(word))[..4];

    /// <summary>입력: 마디의 자리에서 읽은 바이트 (뒤에 다른 마디가 딸려 와도 됨) / 반환: 마디 (꼴이 다르면 던짐)</summary>
    internal static WordNode Decode(byte[] bytes)
    {
        int at = 0;
        var keys = new byte[Count(Int())][];
        for (int i = 0; i < keys.Length; i++) keys[i] = Take(Int() is >= 1 and <= LongestKey and var size ? size : throw Shape()).ToArray();
        if (Count(Int()) != keys.Length) throw Shape();
        var places = new (long At, int Length)[keys.Length];
        for (int i = 0; i < places.Length; i++) places[i] = (Long(), Int());
        var below = new long[MostKeys + 1];
        for (int i = 0; i < below.Length; i++) below[i] = Long();
        return new WordNode(keys, places, below);

        ReadOnlySpan<byte> Take(int size) => at + size <= bytes.Length ? bytes.AsSpan((at += size) - size, size) : throw Shape();
        int Int() => BinaryPrimitives.ReadInt32BigEndian(Take(4));
        long Long() => BinaryPrimitives.ReadInt64BigEndian(Take(8)) is >= 0 and var n ? n : throw Shape();
        static int Count(int n) => n is >= 0 and <= MostKeys ? n : throw Shape();
    }

    /// <summary>입력: 찾을 열쇠 / 반환: 그 열쇠의 자리 (Found) 또는 내려갈 아래 마디의 차례</summary>
    internal (int Index, bool Found) Find(byte[] key)
    {
        for (int i = 0; i < Keys.Count; i++)
        {
            int order = key.AsSpan().SequenceCompareTo(Keys[i]);
            if (order <= 0) return (i, order == 0);
        }
        return (Keys.Count, false);
    }

    /// <summary>입력: 번호 파일 안의 길이 / 반환: 읽어도 되는 길이인지 (번호가 하나는 들고 터무니없이 길지 않음)</summary>
    internal static bool CanRead(int length) => length is >= 8 and <= MostIdBytes;

    /// <summary>입력: 번호 파일에서 읽은 바이트 (수 + 번호들) / 반환: 작품 번호들 (꼴이 다르면 던짐)</summary>
    internal static int[] Ids(byte[] bytes) =>
        bytes.Length >= 4 && BinaryPrimitives.ReadInt32BigEndian(bytes) == (bytes.Length - 4) / 4 ? GalleryIds.Decode(bytes[4..]) : throw Shape();

    /// <summary>꼴이 다르다는 문제</summary>
    internal static GalleryException Shape() => GalleryException.Shape(Loc.T("낱말 찾아보기"));
}
