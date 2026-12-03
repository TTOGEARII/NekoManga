using System.Text.Json;
using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>손질 레이어의 사이드카: 결과 폴더의 <c>.neko\&lt;이름&gt;.retouch.png</c>(BGRA) + <c>.retouch.json</c>(어느 원고의 것인지·그림 크기)</summary>
/// <remarks>식자 전 원고(base) 파일은 자동 결과 그대로 두고, 식자할 때마다 이 레이어를 얹음 (<see cref="RetouchLayer.Composite(Mat, Mat)"/>).
/// 그래서 base가 새로 만들어져도 손질이 남고, 파일만 지우면 자동 결과로 돌아감.
/// 이 원고의 것이 아니거나 크기가 다르거나 못 읽는 레이어는 없는 셈 (식자는 전과 같이 돎)</remarks>
/// <param name="Source">원고 경로</param>
/// <param name="SrcLen">원고 바이트 길이 (폴더를 옮긴 같은 원고를 가림)</param>
/// <param name="Width">레이어 너비 (= 식자 전 원고)</param>
/// <param name="Height">레이어 높이</param>
public sealed record RetouchSidecar(string Source, long SrcLen, int Width, int Height)
{
    private const string BaseTail = ".base.png", PngTail = ".retouch.png", JsonTail = ".retouch.json";

    /// <summary>결과 파일에 대응하는 손질 레이어(png) 경로</summary>
    public static string PngPathFor(string outPath) =>
        Path.Combine(Path.GetDirectoryName(outPath)!, ".neko", Path.GetFileNameWithoutExtension(outPath) + PngTail);

    /// <summary>결과 파일에 대응하는 손질 기록(json) 경로</summary>
    public static string JsonPathFor(string outPath) =>
        Path.Combine(Path.GetDirectoryName(outPath)!, ".neko", Path.GetFileNameWithoutExtension(outPath) + JsonTail);

    /// <summary>이 레이어가 그 원고의 것인지 (경로가 같거나, 이름과 길이가 같으면 폴더를 옮긴 같은 원고)</summary>
    /// <remarks>같은 자리라도 길이가 다르면 다른 그림으로 바뀐 것 (다음 화를 같은 이름으로 덮어씀 — 앞 화의 손질을 얹으면 안 됨).
    /// 길이를 못 재면 (옛 기록·그 경로에 파일이 없음) 경로로 믿음</remarks>
    /// <returns>같은 원고면 true</returns>
    public bool BelongsTo(string file)
    {
        long len = MaskSidecar.LengthOf(file);
        if (string.Equals(Full(Source), Full(file), StringComparison.OrdinalIgnoreCase)) return SrcLen <= 0 || len <= 0 || len == SrcLen;
        if (!string.Equals(Path.GetFileName(Source), Path.GetFileName(file), StringComparison.OrdinalIgnoreCase)) return false;
        return SrcLen > 0 && SrcLen == len;
    }

    /// <summary>전체 경로로 바꿈 (못 바꾸면 그대로)</summary>
    private static string Full(string p) { try { return Path.GetFullPath(p); } catch { return p; } }

    /// <summary>레이어를 저장함 (칠한 것이 없으면 두 파일을 지움)</summary>
    /// <param name="outPath">결과 파일 경로</param>
    /// <param name="source">원고 경로</param>
    /// <param name="layerBgra">레이어 (BGRA)</param>
    /// <param name="srcLen">원고 길이를 못 잴 때 적을 길이 (폴더를 옮겨 source에 파일이 없는 결과 창이 식자 정보에 적힌 길이를 넘김 — 러너는 새 자리의 원고를 이름+길이로 알아봄)</param>
    /// <exception cref="ArgumentException">레이어가 BGRA가 아님</exception>
    /// <exception cref="IOException">못 씀</exception>
    public static void Save(string outPath, string source, Mat layerBgra, long srcLen = 0)
    {
        if (layerBgra.Type() != MatType.CV_8UC4) throw new ArgumentException("layer must be BGRA", nameof(layerBgra));   // loc:none
        using (var alpha = new Mat())
        {
            Cv2.ExtractChannel(layerBgra, alpha, 3);
            if (Cv2.CountNonZero(alpha) == 0) { Delete(outPath); return; }   // 빈 레이어는 안 남김
        }
        // 그림 먼저, 기록은 뒤에 (기록이 있으면 그림이 온전함)
        if (!ImgIo.Write(PngPathFor(outPath), layerBgra)) throw new IOException(Loc.F($"손질을 저장하지 못했다냥: {Path.GetFileName(PngPathFor(outPath))}"));
        long len = MaskSidecar.LengthOf(source);
        ImgIo.WriteAllTextAtomic(JsonPathFor(outPath), JsonSerializer.Serialize(new RetouchSidecar(source, len > 0 ? len : srcLen, layerBgra.Width, layerBgra.Height)));
    }

    /// <summary>손질 레이어 파일을 지움 (기록 먼저: 기록이 없으면 그림은 없는 셈)</summary>
    public static void Delete(string outPath)
    {
        File.Delete(JsonPathFor(outPath));
        File.Delete(PngPathFor(outPath));
    }

    /// <summary>이 원고의 손질 레이어를 읽음</summary>
    /// <param name="outPath">결과 파일 경로</param>
    /// <param name="source">원고 경로</param>
    /// <param name="width">식자 전 원고의 너비</param>
    /// <param name="height">식자 전 원고의 높이</param>
    /// <returns>레이어 (BGRA, 호출자가 해제). 없거나 다른 원고의 것이거나 크기가 다르거나 깨졌으면 null</returns>
    /// <exception cref="IOException">파일이 있는데 다른 프로그램이 쥐고 있어 끝내 못 읽음 (없는 셈 치면 손질이 빠진 결과물로 덮음)</exception>
    public static Mat? Load(string outPath, string source, int width, int height) =>
        Load(PngPathFor(outPath), JsonPathFor(outPath), source, width, height, LockRetries, LockWaitMs);

    /// <summary>쥐인 파일을 다시 읽어 보는 횟수·그 사이 쉬는 시간(ms) — 결과 창이 막 쓴 레이어를 백신·동기화가 잠깐 쥠 (식자 정보를 기다리는 것과 같은 요령)</summary>
    internal const int LockRetries = 2, LockWaitMs = 700;

    /// <summary>경로를 직접 받아 레이어를 읽음 (쥐인 파일은 잠깐 기다렸다 다시 읽음)</summary>
    /// <param name="retries">쥐여 있을 때 다시 읽어 볼 횟수</param>
    /// <param name="waitMs">다시 읽기 전에 쉬는 시간</param>
    /// <returns>레이어, 없거나 남의 것이거나 깨졌으면 null</returns>
    /// <exception cref="IOException">끝내 쥐여 있음</exception>
    internal static Mat? Load(string png, string json, string source, int width, int height, int retries, int waitMs)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (!File.Exists(json) || !File.Exists(png)) return null;
                var record = JsonSerializer.Deserialize<RetouchSidecar>(File.ReadAllText(json));
                if (record == null || !record.BelongsTo(source) || record.Width != width || record.Height != height) return null;
                var layer = ImgIo.Read(png, ImreadModes.Unchanged);
                if (layer.Empty() || layer.Type() != MatType.CV_8UC4 || layer.Width != width || layer.Height != height) { layer.Dispose(); return null; }
                return layer;
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33)
            {
                // 다른 프로그램이 쥠 (32 = 공유 위반, 33 = 잠금 위반): 기다려도 안 풀리면 없는 셈 치지 않고 알림
                if (attempt >= retries)
                    throw new IOException(Loc.F($"손질 레이어(.neko 폴더의 {Path.GetFileName(png)})를 다른 프로그램이 쥐고 있어 읽지 못했다냥 — 손질이 빠진 결과물로 덮지 않도록 멈췄다냥. 잠시 뒤 다시 해 줘냥."), ex);
                Thread.Sleep(waitMs);
            }
            catch { return null; }   // 깨짐·그사이 지워짐: 없는 셈
        }
    }

    /// <summary>식자 전 원고 파일(<c>&lt;이름&gt;.base.png</c>) 옆의 손질 레이어가 있으면 그림에 얹음</summary>
    /// <param name="basePath">식자 전 원고의 경로</param>
    /// <param name="source">원고 경로</param>
    /// <param name="baseBgr">그 파일에서 읽은 그림 (BGR, 직접 고침)</param>
    /// <returns>얹었으면 true (이름이 .base.png로 안 끝나면 false)</returns>
    /// <exception cref="IOException">레이어가 있는데 쥐여 있어 못 읽음</exception>
    internal static bool ApplyBeside(string basePath, string source, Mat baseBgr)
    {
        var name = Path.GetFileName(basePath);
        var dir = Path.GetDirectoryName(basePath);
        if (string.IsNullOrEmpty(dir) || !name.EndsWith(BaseTail, StringComparison.OrdinalIgnoreCase)) return false;
        var stem = name[..^BaseTail.Length];
        return Apply(Path.Combine(dir, stem + PngTail), Path.Combine(dir, stem + JsonTail), source, baseBgr);
    }

    /// <summary>레이어를 읽어 그림에 얹음</summary>
    private static bool Apply(string png, string json, string source, Mat baseBgr)
    {
        if (baseBgr.Empty() || baseBgr.Type() != MatType.CV_8UC3) return false;
        using var layer = Load(png, json, source, baseBgr.Width, baseBgr.Height, LockRetries, LockWaitMs);
        if (layer == null) return false;
        RetouchLayer.Composite(baseBgr, layer);
        return true;
    }
}
