using OpenCvSharp;

namespace NekoManga.Core;

/// <summary>이미지 읽기·쓰기 (한글·일본어 경로에서도 안 깨짐)</summary>
/// <remarks>
/// Cv2.ImRead/ImWrite는 경로를 ANSI로 마샬링해 한글·일본어 경로에서 터짐 → 파일은 .NET이 읽고 쓰고 OpenCV는 메모리 버퍼만 처리함.
/// GDI+는 webp·avif를 못 읽음 (글자 그리기 전용).
/// 못 읽은 파일은 빈 Mat → 호출부가 Empty()를 보고 그 장을 실패로 둠.
/// </remarks>
public static class ImgIo
{
    /// <summary>읽을 수 있는 이미지 확장자 (소문자, 점 포함). 파일 선택·끌어놓기 필터가 씀</summary>
    /// <remarks>.avif는 뺌 (번들 OpenCV에 AVIF 코덱이 없음). 런타임을 바꾸면 다시 확인</remarks>
    public static readonly string[] ImageExts =
        [".png", ".jpg", ".jpeg", ".jpe", ".webp", ".bmp", ".tif", ".tiff", ".jp2", ".ppm", ".pgm", ".pbm", ".pnm"];

    /// <summary>이미지 확장자 파일인지 확인</summary>
    /// <returns>이미지면 true</returns>
    public static bool IsImageFile(string path) =>
        ImageExts.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>그림이지만 OpenCV 코덱이 없어 받지 않는 확장자 (뺀 수를 알릴 때 씀)</summary>
    /// <remarks>.gif는 읽히지만 받는 목록에만 없어서 여기엔 안 넣음</remarks>
    public static readonly string[] UnreadableImageExts = [".avif", ".heic", ".heif", ".jxl"];

    /// <summary>못 읽어서 뺀 파일을 형식별로 세어 알리는 한 줄 만듦</summary>
    /// <param name="skipped">목록에서 뺀 파일 경로들</param>
    /// <returns>알림 글. 해당 파일이 없으면 null</returns>
    public static string? UnreadableNotice(IEnumerable<string> skipped)
    {
        var exts = skipped.Select(f => Path.GetExtension(f).ToLowerInvariant()).ToList();
        var parts = UnreadableImageExts.Select(e => (Name: e[1..].ToUpperInvariant(), Count: exts.Count(x => x == e)))
                                       .Where(p => p.Count > 0).Select(p => Loc.F($"{p.Name} {p.Count}장")).ToList();
        return parts.Count == 0 ? null : Loc.F($"{string.Join("·", parts)}은 읽을 수 없어 뺐다냥");
    }

    /// <summary>경로의 이미지를 읽음</summary>
    /// <param name="path">이미지 파일 경로</param>
    /// <returns>이미지. 못 읽으면 빈 Mat (0바이트·깨진 파일·코덱 없는 형식)</returns>
    /// <remarks>파일이 없거나 안 열리면(잠김·권한) 예외를 그대로 던짐 (Cv2.ImRead와 다름)</remarks>
    public static Mat Read(string path, ImreadModes mode = ImreadModes.Color) => Decode(File.ReadAllBytes(path), mode);

    /// <summary>그림 파일의 바이트를 풂</summary>
    /// <returns>이미지. 못 풀면 빈 Mat (0바이트·깨진 바이트·코덱 없는 형식)</returns>
    public static Mat Decode(byte[] bytes, ImreadModes mode = ImreadModes.Color)
    {
        // 0바이트면 ImDecode가 던져서 호출부의 Empty() 판별을 못 거침 → 빈 Mat으로
        if (bytes.Length == 0) return new Mat();
        return Cv2.ImDecode(bytes, mode);
    }

    // ── 쪽 지문용 회색 읽기 (NekoOrganize에서 옮김 — 값이 달라지면 두 앱의 지문이 갈림) ──

    /// <summary>그림 파일의 탓이 아니라 읽는 부품(네이티브 DLL)이 안 뜬 예외인지 (이것은 삼키지 않음 — 모든 쪽이 못 읽은 쪽이 됨)</summary>
    private static bool IsLoadFailure(Exception ex) => ex is DllNotFoundException or TypeInitializationException or BadImageFormatException;

    /// <summary>경로의 그림을 지문용 회색조로 읽음</summary>
    /// <param name="width">그림의 원래 가로 (줄여 읽어도 원래 크기). 못 읽으면 0</param>
    /// <param name="height">그림의 원래 세로</param>
    /// <returns>회색조 그림 (JPEG은 1/4로 줄인 것). 못 읽으면 빈 Mat</returns>
    public static Mat ReadGray(string path, out int width, out int height)
    {
        width = height = 0;
        try { return DecodeGray(File.ReadAllBytes(path), out width, out height); }
        catch (Exception ex) when (!IsLoadFailure(ex))
        {
            // 쪽 하나의 어떤 실패든(잠김·너무 큰 그림·디코더 오류) 그 쪽만 "못 읽음"으로 둠 (몇 시간짜리 찾기가 파일 하나로 멈추지 않게)
            width = height = 0;
            return new Mat();
        }
    }

    /// <summary>그림 파일의 바이트를 지문용 회색조로 풂</summary>
    /// <param name="width">그림의 원래 가로 (줄여 읽어도 원래 크기). 못 풀면 0</param>
    /// <param name="height">그림의 원래 세로</param>
    /// <returns>회색조 그림. 못 풀면 빈 Mat</returns>
    /// <remarks>JPEG만 1/4로 줄여 읽음 (디코더가 평균 내며 줄여 빠르고 고름).
    /// 다른 형식의 줄여 읽기는 픽셀을 건너뛰어 가는 선이 해상도마다 다르게 잡힘 → 통째로 읽고 지문 쪽에서 면적 평균으로 줄임</remarks>
    public static Mat DecodeGray(byte[] bytes, out int width, out int height)
    {
        width = height = 0;
        if (bytes.Length == 0) return new Mat();   // 0바이트면 ImDecode가 던짐
        bool jpeg = bytes.Length > 2 && bytes[0] == 0xFF && bytes[1] == 0xD8;
        try
        {
            var img = Cv2.ImDecode(bytes, jpeg ? ImreadModes.ReducedGrayscale4 : ImreadModes.Grayscale);
            if (img.Empty()) return img;
            (width, height) = (img.Cols, img.Rows);
            if (!jpeg) return img;
            // 줄여 읽은 크기 × 4는 4의 배수로 올림됨 → 머리에 적힌 진짜 크기를 씀 (같은 크기의 다른 형식 사본보다 커 보이지 않게)
            (width, height) = (img.Cols * 4, img.Rows * 4);
            if (JpegSize(bytes) is { } size)
            {
                // 디코더가 EXIF 방향대로 돌려 읽었으면 가로·세로를 바꿈
                var (w, h) = (size.Width >= size.Height) == (img.Cols >= img.Rows) ? size : (size.Height, size.Width);
                if ((w + 3) / 4 == img.Cols && (h + 3) / 4 == img.Rows) (width, height) = (w, h);
            }
            return img;
        }
        catch (OpenCVException)
        {
            width = height = 0;
            return new Mat();
        }
    }

    /// <summary>JPEG 머리에서 그림의 크기를 읽음 (디코더 없이)</summary>
    /// <returns>(가로, 세로). JPEG이 아니거나 틀 머리를 못 찾으면 null</returns>
    internal static (int Width, int Height)? JpegSize(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 4 || bytes[0] != 0xFF || bytes[1] != 0xD8) return null;
        int at = 2;
        while (at + 4 <= bytes.Length)
        {
            if (bytes[at] != 0xFF) return null;                          // 조각의 머리가 아님
            byte marker = bytes[at + 1];
            if (marker == 0xFF) { at++; continue; }                      // 채움 바이트
            if (marker is 0x01 or (>= 0xD0 and <= 0xD8)) { at += 2; continue; }   // 길이가 없는 조각
            if (marker is 0xD9 or 0xDA) return null;                     // 틀 머리 없이 그림 데이터가 시작됨
            int length = bytes[at + 2] << 8 | bytes[at + 3];
            if (length < 2) return null;
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                // 틀 머리(SOF): 길이 2 · 정밀도 1 · 세로 2 · 가로 2
                if (at + 9 > bytes.Length) return null;
                int height = bytes[at + 5] << 8 | bytes[at + 6], width = bytes[at + 7] << 8 | bytes[at + 8];
                return width > 0 && height > 0 ? (width, height) : null;
            }
            at += 2 + length;
        }
        return null;
    }

    /// <summary>확장자에 맞춰 인코딩해 임시 파일 뒤 교체로 씀. 부모 폴더가 없으면 만듦</summary>
    /// <param name="path">저장 경로 (확장자로 포맷 결정, 없으면 png)</param>
    /// <returns>인코딩 실패면 false</returns>
    public static bool Write(string path, Mat img)
    {
        var ext = Path.GetExtension(path);
        if (string.IsNullOrEmpty(ext)) ext = ".png";
        if (!Cv2.ImEncode(ext, img, out var buf)) return false;
        WriteViaTemp(path, p => File.WriteAllBytes(p, buf));
        return true;
    }

    /// <summary>Write와 같되 파일을 못 써도 던지지 않고 false를 돌려줌</summary>
    /// <returns>쓰기까지 됐으면 true, 인코딩·쓰기 실패면 false</returns>
    /// <remarks>못 쓰면 없는 셈 치고 가는 자리용 (Write의 false는 인코딩 실패뿐). 옛 파일은 그대로 남음</remarks>
    public static bool TryWrite(string path, Mat img)
    {
        try { return Write(path, img); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.Security.SecurityException) { return false; }
    }

    /// <summary>작은 텍스트(사이드카 json)를 임시 파일 뒤 교체로 씀</summary>
    /// <remarks>반쯤 쓰인 json을 결과 창이 읽으면 역직렬화가 실패해 마스크 탭이 꺼짐</remarks>
    public static void WriteAllTextAtomic(string path, string text) =>
        WriteViaTemp(path, p => File.WriteAllText(p, text));

    /// <summary>바이트(그림·조각 PNG)를 임시 파일 뒤 교체로 씀 — 옛 파일을 잠깐 쥔 프로그램이 있으면 다시 해 보고 끝내 막히면 제자리에 씀</summary>
    public static void WriteAllBytesAtomic(string path, byte[] bytes) =>
        WriteViaTemp(path, p => File.WriteAllBytes(p, bytes));

    /// <summary>원본을 바이트 그대로 임시 파일에 복사한 뒤 교체함. 수정 시각은 지금으로 맞춤</summary>
    /// <remarks>File.Copy는 원본 시각을 물려줘서 '더 나중에 쓰인 쪽' 규칙·결과 창 캐시 도장이 변경을 못 봄</remarks>
    public static void CopyAtomic(string src, string dst)
    {
        // 복사본은 읽기 전용 속성을 풀어 둠 (안 풀면 시각 설정·덮어쓰기·임시 파일 삭제가 막힘)
        WriteViaTemp(dst, p => { File.Copy(src, p, overwrite: true); ClearReadOnly(p); });
        try { File.SetLastWriteTimeUtc(dst, DateTime.UtcNow); }
        catch { Thread.Sleep(20); try { File.SetLastWriteTimeUtc(dst, DateTime.UtcNow); } catch { } }   // 누가 쥐고 있으면 잠깐 쉬고 한 번 더
    }

    /// <summary>임시 파일에 다 쓴 뒤 제자리로 교체함</summary>
    /// <param name="path">최종 파일 경로</param>
    /// <param name="write">경로를 받아 그 파일에 쓰는 동작</param>
    /// <remarks>
    /// 읽는 쪽이 쓰는 중인 파일을 읽어 잘린 그림을 디코드하지 않게 함 (같은 볼륨의 Move는 원자적).
    /// 임시 이름은 호출마다 다르고 짧음 (동시 쓰기·MAX_PATH 대비).
    /// 디스크 가득 같은 I/O 오류는 그대로 던짐 (제자리에 다시 쓰면 멀쩡한 옛 파일이 0바이트가 됨).
    /// </remarks>
    private static void WriteViaTemp(string path, Action<string> write)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = $"{path}.{Guid.NewGuid().ToString("N")[..8]}.part";
        try
        {
            try { write(tmp); }
            catch (Exception ex) when (ex is PathTooLongException or DirectoryNotFoundException or NotSupportedException || (ex is UnauthorizedAccessException && !File.Exists(path)))
            { write(path); return; }   // 임시 파일을 못 만들 때만 제자리에 바로 씀
            MoveOrFallback(tmp, path, () => write(path));
        }
        finally { try { if (File.Exists(tmp)) { ClearReadOnly(tmp); File.Delete(tmp); } } catch { } }
    }

    /// <summary>읽기 전용 속성을 풂 (실패해도 무시)</summary>
    private static void ClearReadOnly(string path)
    {
        try { var a = File.GetAttributes(path); if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, a & ~FileAttributes.ReadOnly); } catch { }
    }

    private static readonly int[] MoveRetryMs = [30, 80, 150, 300];

    /// <summary>임시 파일을 제자리로 교체함. 막히면 재시도하고 끝내 안 되면 direct로 씀</summary>
    /// <param name="tmp">다 쓴 임시 파일</param>
    /// <param name="path">교체할 대상 경로</param>
    /// <param name="direct">끝내 교체가 안 될 때 제자리에 직접 쓰는 동작</param>
    /// <remarks>
    /// OneDrive·백신·결과 창 미리 읽기가 옛 파일을 잠깐 쥐면 rename이 공유 위반·접근 거부로 튕김 → 네 번 재시도함 (합쳐서 0.5초 남짓).
    /// 읽기 전용 대상은 풀지 않음 (사용자가 보호한 것일 수 있어 실패로 알림).
    /// </remarks>
    private static void MoveOrFallback(string tmp, string path, Action direct)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { File.Move(tmp, path, overwrite: true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt < MoveRetryMs.Length) { Thread.Sleep(MoveRetryMs[attempt]); continue; }
                direct();
                return;
            }
        }
    }
}
