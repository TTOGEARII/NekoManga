using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NekoManga.Core.Engine;

/// <summary>Hayai OCR 글자표(tokenizer.json). 토큰 번호 → 글로 풀기만 함 (GPT-2식 ByteLevel BPE)</summary>
internal sealed class HayaiTokenizer
{
    /// <summary>토큰 번호 → 바이트 (특수 토큰은 null)</summary>
    private readonly byte[]?[] _bytes;

    private HayaiTokenizer(byte[]?[] bytes) => _bytes = bytes;

    private static readonly Dictionary<char, byte> ByteOf = BuildByteMap();

    /// <summary>GPT-2 ByteLevel 글자 → 바이트 표 (0x21~0x7E 등은 그대로, 나머지는 U+0100부터, 빈칸 = "Ġ")</summary>
    /// <returns>글자 → 바이트 표</returns>
    private static Dictionary<char, byte> BuildByteMap()
    {
        // 글자 그대로 쓰는 바이트
        static bool Own(int b) => b is >= 0x21 and <= 0x7E or >= 0xA1 and <= 0xAC or >= 0xAE and <= 0xFF;
        var map = new Dictionary<char, byte>(256);
        int n = 0;
        for (int b = 0; b < 256; b++) map[Own(b) ? (char)b : (char)(256 + n++)] = (byte)b;
        return map;
    }

    /// <summary>tokenizer.json을 읽음 (바이트 단위 BPE가 아니면 <see cref="InvalidDataException"/>, 조용히 빈 글을 내지 않음)</summary>
    /// <param name="path">tokenizer.json 경로</param>
    /// <returns>글자표</returns>
    public static HayaiTokenizer Load(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            var model = doc.RootElement.GetProperty("model");
            // 바이트 단위 BPE만 받음
            if (model.GetProperty("type").GetString() != "BPE" || doc.RootElement.GetProperty("decoder").GetProperty("type").GetString() != "ByteLevel")
                throw new InvalidDataException(Path.GetFileName(path));
            var vocab = model.GetProperty("vocab");
            int size = 0;
            foreach (var entry in vocab.EnumerateObject()) size = Math.Max(size, entry.Value.GetInt32() + 1);
            if (size == 0) throw new InvalidDataException(Path.GetFileName(path));
            var bytes = new byte[]?[size];
            var one = new List<byte>(32);
            foreach (var entry in vocab.EnumerateObject())
            {
                one.Clear();
                foreach (char c in entry.Name)
                {
                    if (ByteOf.TryGetValue(c, out byte b)) one.Add(b);
                    else one.AddRange(Encoding.UTF8.GetBytes(c.ToString()));   // 표에 없는 글자는 글자 그대로
                }
                bytes[entry.Value.GetInt32()] = one.ToArray();
            }
            // 특수 토큰은 글이 아니라 null
            if (doc.RootElement.TryGetProperty("added_tokens", out var added))
                foreach (var token in added.EnumerateArray())
                {
                    int id = token.GetProperty("id").GetInt32();
                    if (id >= 0 && id < size && token.TryGetProperty("special", out var special) && special.GetBoolean()) bytes[id] = null;
                }
            return new HayaiTokenizer(bytes);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException(Path.GetFileName(path), ex);
        }
    }

    /// <summary>토큰 번호들을 글로 풂 (바이트를 다 이은 뒤 한 번에 UTF-8로 풂, 한 글자가 토큰 여럿에 갈림)</summary>
    /// <param name="ids">모델이 낸 토큰 번호들</param>
    /// <returns>읽은 글 (특수 토큰·어휘 밖 번호는 건너뜀, 깨진 바이트는 U+FFFD)</returns>
    public string Decode(IEnumerable<int> ids)
    {
        var all = new List<byte>(64);
        foreach (int id in ids)
            if (id >= 0 && id < _bytes.Length && _bytes[id] is { } b) all.AddRange(b);
        return Encoding.UTF8.GetString(all.ToArray());
    }
}

/// <summary>.npy에서 float32 2차원 표를 읽음 (Hayai OCR 위치 표). 행 우선 little-endian만 받음</summary>
internal static class NpyFile
{
    /// <summary>.npy 파일을 읽어 float32 2차원 표로 돌려줌</summary>
    /// <param name="path">.npy 경로</param>
    /// <returns>값 (행 우선), 행 수, 열 수</returns>
    public static (float[] Data, int Rows, int Cols) ReadFloat2D(string path)
    {
        var raw = File.ReadAllBytes(path);
        string name = Path.GetFileName(path);
        // npy 매직 문자열 확인
        if (raw.Length < 12 || raw[0] != 0x93 || Encoding.ASCII.GetString(raw, 1, 5) != "NUMPY") throw new InvalidDataException(name);
        // 판 1은 머리말 길이 2바이트, 판 2·3은 4바이트
        int lenBytes = raw[6] == 1 ? 2 : 4;
        int headerLen = lenBytes == 2 ? BitConverter.ToUInt16(raw, 8) : checked((int)BitConverter.ToUInt32(raw, 8));
        int dataStart = 8 + lenBytes + headerLen;
        if (dataStart > raw.Length) throw new InvalidDataException(name);
        string header = Encoding.ASCII.GetString(raw, 8 + lenBytes, headerLen);
        var shape = Regex.Match(header, @"'shape'\s*:\s*\(\s*(\d+)\s*,\s*(\d+)\s*,?\s*\)");
        // float32(little-endian)·행 우선·2차원만 받음
        if (!Regex.IsMatch(header, @"'descr'\s*:\s*'(<|\|)f4'") || !Regex.IsMatch(header, @"'fortran_order'\s*:\s*False") || !shape.Success)
            throw new InvalidDataException(name);
        int rows = int.Parse(shape.Groups[1].Value), cols = int.Parse(shape.Groups[2].Value);
        long count = (long)rows * cols;
        if (count <= 0 || raw.Length - dataStart != count * 4) throw new InvalidDataException(name);
        var data = new float[count];
        Buffer.BlockCopy(raw, dataStart, data, 0, (int)(count * 4));
        return (data, rows, cols);
    }
}
