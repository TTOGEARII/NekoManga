using System.Drawing;
using NekoManga.Core.Codex;
using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>효과음 그림 그리기 — 원문 조각을 보내 번역문 그림을 받아 투명 레이어로 만듦</summary>
public static class SfxImageRun
{
    private static readonly Color Ink = Color.FromArgb(0x11, 0x11, 0x11);

    /// <summary>효과음 하나를 그림 (세션을 새로 띄움 — 진단용)</summary>
    /// <param name="page">원고 쪽 (BGR)</param>
    /// <param name="box">원문 상자 (0~1000)</param>
    /// <param name="dump">중간 그림을 받는 곳 (이름 src·raw·keyed, PNG 바이트)</param>
    /// <returns>레이어가 놓일 상자</returns>
    public static async Task<SfxBox> DrawOneAsync(AppSettings settings, Mat page, SfxBox box, string id, string source, string translation, CodexImageMode mode,
        Action<string, byte[]> dump, CancellationToken ct)
    {
        await using var client = await SfxCodexImage.StartAsync(settings, settings.SfxCodexModel, settings.SfxCodexEffort, ct, mode);
        var drawn = await DrawAsync(client, page, box, id, source, translation, box.H > box.W * 1.5 ? "vertical" : "horizontal", dump, ct);
        dump("keyed", drawn.Png);
        return drawn.Render;
    }

    /// <summary>그린 레이어 하나</summary>
    /// <param name="Png">투명 레이어 (PNG, BGRA)</param>
    /// <param name="Render">레이어가 놓일 상자 (0~1000, 쪽 밖도 됨)</param>
    internal sealed record Drawn(byte[] Png, SfxBox Render);

    /// <summary>원문 조각을 잘라 그림을 청하고 단색 바탕을 걷음</summary>
    /// <param name="matteChannel">단색 바탕 채널 (0=R 1=G 2=B) — null이면 효과음 기준, 주면 제목·그림 속 글 길 (캔버스를 2:3·3:2 안으로, 바탕을 걷은 뒤 섞인 가장자리도 풀고 글자 자리만 남김)</param>
    /// <param name="group">같은 꼴로 그릴 묶음의 설명 — null이면 묶음 줄 없음</param>
    /// <param name="excluded">보내는 조각에 흰색으로 가린 자리가 있는지 — 있으면 지시문에 그 문장을 넣음</param>
    /// <param name="defects">다시 그릴 때 앞 그림의 결함 목록 (JSON) — null이면 결함 줄 없음</param>
    /// <param name="parts">나누기 단계가 본 조각들 — 둘 이상이면 지시문이 묶음마다의 글을 알림</param>
    /// <exception cref="SfxDrawException">조각·받은 그림이 쓸 수 없음</exception>
    internal static async Task<Drawn> DrawAsync(ISfxImageClient client, Mat page, SfxBox box, string id, string source, string translation, string direction,
        Action<string, byte[]>? dump, CancellationToken ct, int? matteChannel = null, string? group = null, bool excluded = false, string? defects = null,
        IReadOnlyList<SfxPlanPart>? parts = null)
    {
        // 바탕 채널을 받으면 제목·그림 속 글 길 — 캔버스를 2:3·3:2 안으로 잡고 걷은 레이어는 글자 자리만 남김 (효과음은 Carrot 그대로)
        bool text = matteChannel != null;
        var rect = SfxDrawPlan.PixelRect(box, page.Width, page.Height);
        var canvas = SfxDrawPlan.Canvas(rect.Width, rect.Height, box, page.Width, page.Height, text ? SfxDrawPlan.TextCanvasRatio : SfxDrawPlan.SfxCanvasRatio);
        // 안 정하면 효과음 기준 — 검은 글·흰 테가 덜 쓰는 채널
        int matte = matteChannel ?? SfxDrawPlan.MatteChannel(Ink, Color.White);
        var request = new SfxDrawRequest(id, source, translation, direction, rect, page.Width, page.Height, canvas, matte, Excluded: excluded, Group: group, Defects: defects, Parts: parts);
        string prompt = SfxDrawPlan.Prompt(request);
        var requested = SfxDrawPlan.ImageSize(canvas.W, canvas.H);
        byte[] reference;
        using (var crop = new Mat(page, rect))
        using (var sent = Reference(crop, canvas, matte))
            Cv2.ImEncode(".png", sent, out reference);
        dump?.Invoke("src", reference);
        var raw = await client.GenerateAsync(prompt, [reference], ct);
        dump?.Invoke("raw", raw);
        using var image = Cv2.ImDecode(raw, ImreadModes.Unchanged);
        string outcome = "error";   // loc:none
        try
        {
            // 바탕 채널을 받은 제목·그림 속 글 레이어는 섞인 가장자리도 풂 (효과음은 그대로)
            using var keyed = SfxLayerKey.Key(image, matte, unmixEdges: text);
            var drawn = text ? Cut(keyed, canvas.Render) : new Drawn(SfxLayerKey.Encode(keyed), canvas.Render);
            outcome = "ok";   // loc:none
            return drawn;
        }
        catch (SfxDrawException ex)
        {
            outcome = ex.Message;
            throw;
        }
        finally { CodexDump.Draw(reference, prompt, raw, requested, (canvas.W, canvas.H), image.Empty() ? null : image.Size(), outcome); }
    }

    /// <summary>입력: 바탕을 걷은 레이어·그 레이어가 놓일 상자 / 반환: 글자 자리만 남긴 레이어와 그만큼 줄인 상자 (캔버스 전체를 상자로 두면 곁의 후보까지 가려진 것으로 봄)</summary>
    private static Drawn Cut(Mat keyed, SfxBox render)
    {
        using var cut = SfxLayerKey.Trim(keyed, out var kept);
        double sx = render.W / keyed.Width, sy = render.H / keyed.Height;
        return new Drawn(SfxLayerKey.Encode(cut), new SfxBox(render.X + kept.X * sx, render.Y + kept.Y * sy, kept.Width * sx, kept.Height * sy));
    }

    /// <summary>보낼 참고 그림 — 넓힌 캔버스면 단색 바탕 가운데에 조각을 놓음</summary>
    private static Mat Reference(Mat crop, SfxCanvas canvas, int matte)
    {
        if (!canvas.Widened) return crop.Clone();
        var color = matte switch { 0 => new Scalar(0, 0, 255), 1 => new Scalar(0, 255, 0), _ => new Scalar(255, 0, 0) };
        var sheet = new Mat(canvas.H, canvas.W, MatType.CV_8UC3, color);
        using var at = new Mat(sheet, new Rect(canvas.Left, canvas.Top, crop.Width, crop.Height));
        crop.CopyTo(at);
        return sheet;
    }
}
