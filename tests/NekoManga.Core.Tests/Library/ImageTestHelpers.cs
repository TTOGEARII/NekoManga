using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>그림 파일을 다루는 시험이 함께 쓰는 도우미 — 합성 그림을 만들어 임시 폴더에 쓴다(실제 원고를 쓰지 않는다).</summary>
internal static class ImageTestHelpers
{
    /// <summary>한글·일본어·공백이 섞인 폴더 이름 — 경로를 코드페이지로 옮기는 API는 이런 이름에서 깨진다.</summary>
    public const string UnicodeName = "만화 폴더 テスト";

    /// <summary>칸마다 색이 다른 작은 컬러 그림(씨앗이 같으면 같은 그림).</summary>
    public static Mat ColorImage(int width = 64, int height = 48, int seed = 1)
    {
        var img = new Mat(height, width, MatType.CV_8UC3, Scalar.White);
        var rnd = new Random(seed);
        for (int i = 0; i < 12; i++)
        {
            var rect = new Rect(rnd.Next(width - 8), rnd.Next(height - 8), 4 + rnd.Next(width / 3), 4 + rnd.Next(height / 3));
            Cv2.Rectangle(img, rect, new Scalar(rnd.Next(256), rnd.Next(256), rnd.Next(256)), -1);
        }
        return img;
    }

    /// <summary>그림을 그 확장자의 형식으로 인코딩한다(OpenCV가 그 이름으로는 쓰지 못하는 확장자는 같은 형식의 다른 이름으로).</summary>
    public static byte[] Encode(Mat img, string ext)
    {
        string codec = ext.ToLowerInvariant() switch { ".jfif" => ".jpg", var e => e };
        Assert.True(Cv2.ImEncode(codec, img, out var bytes), $"전제: OpenCV가 {codec}로 인코딩할 수 있다");
        return bytes;
    }

    /// <summary>그림을 파일로 쓴다(없는 폴더는 만든다). 형식은 확장자를 따른다.</summary>
    public static string WriteImage(string path, Mat img)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Encode(img, Path.GetExtension(path)));
        return path;
    }

    /// <summary>폴더 아래의 파일 전부(상대 경로, 정렬) — 임시 파일이 남지 않았는지 볼 때 쓴다.</summary>
    public static string[] FilesUnder(string root) =>
        [.. Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f)).Order(StringComparer.Ordinal)];
}
