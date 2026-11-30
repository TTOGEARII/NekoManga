using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using OpenCvSharp;
using OpenCvSharp.XPhoto;

namespace NekoManga.Core.Engine;

/// <summary>무늬 있는 바탕(스크린톤·줄무늬·속도선·빗금) 위의 글자 자리를 둘레의 무늬를 옮겨 메움 (<see cref="ShiftMap"/>)</summary>
/// <remarks>LaMa가 뭉개는 가는 선·망점을 가까운 자리 픽셀을 그대로 가져와 이음. 쓰는 곳은 <see cref="EmbeddedTranslator.EraseBlock"/>: 둘레가 평평하지 않은 블록(<see cref="BubbleSolver.RegenStats"/>)만.
/// 되풀이 무늬는 먼저 <see cref="LatticeFill"/>로 메우고, 안 되는 창은 평평한 둘레 쪽을 칠한 뒤(<see cref="FlatPart"/>) 나머지만 묶음별로(<see cref="Groups"/>) shift-map.
/// 한계: 입력이 조금만 달라도 결과가 크게 달라짐. 구멍이 풍선 테두리·밖 그림에 닿으면 밖 그림을 통째로 가져옴 (그래서 흰 테는 진짜 테일 때만 구멍에 넣음, <see cref="BubbleSolver.TextHalo"/>)</remarks>
internal static class TextureFill
{
    /// <summary>구멍 둘레에서 무늬를 가져오는 범위 (px). 60이면 밖의 머리카락이 들어오는 일이 잦고 130은 느리기만 함</summary>
    internal const int ContextPx = 90;
    /// <summary>메우는 범위 = 구멍을 이만큼 넓힌 것 (획 가장자리 안티에일리어싱까지)</summary>
    internal const int GrowPx = 2;
    /// <summary>창 하나에서 메울 픽셀 상한 (넘으면 안 하고 호출부가 LaMa로 넘김. 큰 구멍에 분 단위로 매달리지 않게)</summary>
    internal const int MaxHolePx = 200_000;
    /// <summary>FlatPart: 둘레 고리 안쪽·바깥쪽 (구멍 밖 px, 안쪽은 글자 번짐·흰 테 끝자락을 피해 띄움) · 평평하다고 보는 밝기 폭 (가운뎃값 ± 이만큼) ·
    /// 선·무늬가 닿은 곳에서 이 안(px)은 무늬로 메움</summary>
    internal const int FlatRimInner = 5, FlatRimOuter = 11, FlatTol = 12, FlatReachPx = 24;
    /// <summary>칠할 자리가 구멍의 이 비율에 못 미치면 창을 통째로 메움 (조금 칠해선 시간이 안 줄고 칠한 자리가 옆 무늬의 재료가 되어 결과가 흔들림)</summary>
    internal const double FlatMinShare = 0.5;
    /// <summary>Crossing: 건너가는 선을 찾는 방향 수 (180° ÷ 이 수 = 5° 간격) · 방향이 어긋난 만큼 봐주는 폭 (px)</summary>
    internal const int ChordDirections = 36, ChordTolPx = 8;
    /// <summary>Groups: 이 거리(px) 안의 조각은 한 묶음 (글자 사이 좁은 틈)</summary>
    internal const int GroupPx = 8;
    /// <summary>한 번에 돌리는 창의 수 (코어 수에 맞춤, 결과는 몇 창씩 돌려도 같음)</summary>
    /// <remarks>NEKO_TEXFILL_PAR=n으로 바꿔 잼. 여유 메모리가 모자란 PC에선 나란히 돌리는 게 더 느릴 수 있음</remarks>
    internal static int Parallelism =>
        int.TryParse(Environment.GetEnvironmentVariable("NEKO_TEXFILL_PAR"), out int forced) && forced > 0 ? Math.Min(forced, 8) : DefaultParallelism(Environment.ProcessorCount);

    /// <summary>논리 코어 수에서 한 번에 돌릴 창 수를 정함 (셋에 하나, 1~4)</summary>
    /// <param name="cores">논리 코어 수</param>
    /// <returns>창 수</returns>
    internal static int DefaultParallelism(int cores) => Math.Clamp(cores / 3, 1, 4);
    /// <summary>KeepLongLines: 먹으로 보는 밝기 (미만, 번진 가장자리를 빼려고 낮게) · 긴 선으로 보는 곧은 길이 (px) ·
    /// 이 비율 넘게 구멍 밖에 있어야 남의 줄 (글자의 긴 획은 통째로 구멍 안)</summary>
    internal const int LineDark = 16, LineRunPx = 61;
    internal const double LineOutsideShare = 0.5;

    /// <summary>구멍에서 구멍 밖으로 길게 이어지는 곧은 먹(칸 테두리·먹칠 면)을 뺌</summary>
    /// <remarks>가로·세로로 LineRunPx 넘게 곧게 이어진 어두운 줄 중 절반 넘게 구멍 밖에 있는 것을 구멍에서 뺌.
    /// 감지기 마스크가 획을 3px쯤 불려서 칸 테두리에 붙은 글은 테두리까지 덮는데, 그대로 메우면 테두리가 무늬에 파먹힘.
    /// 줄 하나하나로 봄 (덩어리로 보면 테두리에 붙은 큰 글자의 긴 획이 테두리와 한 덩어리가 됨). 남기는 줄의 이웃 픽셀은 안 남김 (남기면 먹칠 위 글자의 흰 테가 닿은 한 줄이 글자 모양 윤곽으로 남음).
    /// 새까만 픽셀(LineDark 미만)만 먹으로 셈 (번진 가장자리까지 남기면 희끄무레한 윤곽이 남음). 먹이 이보다 밝은 거친 스캔에선 이 처리가 안 듣고 전처럼 메움</remarks>
    /// <param name="patch">BGR 창</param>
    /// <param name="own">구멍 마스크 (창 좌표, 255 = 메울 자리). 남길 먹은 0으로 고침</param>
    internal static void KeepLongLines(Mat patch, Mat own)
    {
        using var gray = patch.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var dark = new Mat();
        Cv2.Threshold(gray, dark, LineDark - 1, 255, ThresholdTypes.BinaryInv);
        using var down = new Mat(); using var across = new Mat();
        using (var vertical = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(1, LineRunPx)))
        using (var horizontal = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(LineRunPx, 1)))
        {
            Cv2.MorphologyEx(dark, down, MorphTypes.Open, vertical);
            Cv2.MorphologyEx(dark, across, MorphTypes.Open, horizontal);
        }
        using var touching = new Mat();
        Cv2.BitwiseOr(down, across, touching);
        Cv2.BitwiseAnd(touching, own, touching);
        if (Cv2.CountNonZero(touching) == 0) return;   // 구멍에 닿는 긴 선이 없음

        // 곧은 줄 하나하나 (세로는 열마다, 가로는 행마다 이어진 구간)
        int w = own.Cols, h = own.Rows;
        own.GetArray(out byte[] hole);
        down.GetArray(out byte[] v);
        across.GetArray(out byte[] a);
        var keepBytes = new byte[w * h];
        // 줄 위의 이어진 구간마다 절반 넘게 구멍 밖이면 남길 자리로 표시
        void Runs(byte[] line, int count, int length, Func<int, int, int> at)
        {
            for (int k = 0; k < count; k++)
                for (int p = 0; p < length;)
                {
                    if (line[at(k, p)] == 0) { p++; continue; }
                    int start = p, inHole = 0;
                    for (; p < length && line[at(k, p)] != 0; p++) if (hole[at(k, p)] != 0) inHole++;
                    int run = p - start;
                    if (inHole == 0 || run - inHole < LineOutsideShare * run) continue;   // 구멍과 안 겹치거나 구멍 안이 더 많으면 글자의 획
                    for (int q = start; q < p; q++) keepBytes[at(k, q)] = 255;
                }
        }
        Runs(v, w, h, (x, y) => y * w + x);
        Runs(a, h, w, (y, x) => y * w + x);
        using var keep = new Mat(h, w, MatType.CV_8UC1);
        keep.SetArray(keepBytes);
        own.SetTo(Scalar.Black, keep);
    }

    /// <summary>구멍들을 둘레의 무늬로 메워 img에 붙임 (몇 개씩 어떤 순서로 돌든 같은 입력이면 같은 결과)</summary>
    /// <remarks>일감마다 따로 준비해 나란히 돌리고 차례로 붙임. 창 안에 다른 블록의 획이 걸쳐 있어도 메우지 않음 (그 블록의 일감이 맡음).
    /// 메울 자리가 없거나 무늬가 모자라거나 너무 크거나 준비·메우기가 실패한 일감은 false이고 그 자리는 그대로 (호출부가 LaMa로 넘김). 취소 말고는 안 던짐</remarks>
    /// <param name="img">BGR 쪽 그림 (결과를 제자리에서 붙임)</param>
    /// <param name="holes">일감들: Area = 쪽 좌표의 창, Own = 그 창 크기 마스크 (255 = 이 블록의 지울 자리)</param>
    /// <param name="avoid">쪽 크기, 255 = 재료로 쓰면 안 되는 자리 (쪽의 모든 글자 획과 지울 자리), 아직 안 지운 다른 블록의 글자를 안 가져오려고 재료에서만 뺌</param>
    /// <param name="tag">진단 덤프(NEKO_TEXFILL_DBG) 파일 이름 앞머리 (쪽마다 다르게 주면 안 덮임)</param>
    /// <returns>일감마다 메웠는지</returns>
    internal static bool[] FillAll(Mat img, IReadOnlyList<(Rect Area, Mat Own)> holes, Mat avoid, CancellationToken ct = default, string? tag = null) =>
        FillAll(img, holes, avoid, out _, ct, tag);

    /// <summary>FillAll + 일감마다 되풀이 무늬를 격자로 그대로 이었는지 (그대로 이은 자리는 SDXL로 다시 그릴 까닭이 없음)</summary>
    /// <remarks>차례: ① 일감마다 계획 (<see cref="Job.Plan"/>) ② 모든 일감의 묶음을 큰 것부터 나란히 shift-map ③ 일감마다 묶음 결과를 붙임.
    /// 묶음 하나라도 못 메운 일감은 통째로 실패 (반만 메운 그림을 안 남김)</remarks>
    /// <param name="byLattice">일감마다 격자로 이었는지 (그 밖은 false)</param>
    /// <returns>일감마다 메웠는지</returns>
    internal static bool[] FillAll(Mat img, IReadOnlyList<(Rect Area, Mat Own)> holes, Mat avoid, out bool[] byLattice, CancellationToken ct = default, string? tag = null)
    {
        var done = new bool[holes.Count];
        byLattice = new bool[holes.Count];
        var jobs = new Job?[holes.Count];
        try
        {
            for (int i = 0; i < holes.Count; i++)
            {
                // 준비 중 예외도 그 일감만 실패로 (밖으로 나가면 그 장이 통째로 실패함)
                try { jobs[i] = Job.Prepare(img, holes[i].Own, avoid, holes[i].Area, tag); }
                catch (Exception ex) when (ex is not OperationCanceledException) { jobs[i] = null; }
            }
            var options = new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = ct };
            Parallel.For(0, jobs.Length, options, i => jobs[i]?.Plan());
            // 큰 묶음부터 하나씩 집어 감 (범위로 나눠 주면 큰 묶음이 한 일꾼에게 몰림)
            var pieces = jobs.Where(j => j != null).SelectMany(j => j!.Pieces).OrderByDescending(p => p.HolePx).ToList();
            if (pieces.Count > 0)
                Parallel.ForEach(Partitioner.Create(pieces, EnumerablePartitionerOptions.NoBuffering), options, p => p.Run(ct, tag));
            ct.ThrowIfCancellationRequested();   // 묶음은 취소를 안 던지고 그만두므로 여기서 한 번 확인 (Piece.Run)
            for (int i = 0; i < jobs.Length; i++)
            {
                if (jobs[i] is { Nothing: true }) { done[i] = true; continue; }   // 구멍이 전부 칸 테두리라 메울 것 없음 (LaMa로도 안 넘김)
                jobs[i]?.Finish();
                if (jobs[i] is not { Filled: { } filled } job) continue;
                using var target = new Mat(img, job.Win);
                filled.CopyTo(target, job.Own);
                done[i] = true;
                byLattice[i] = job.ByLattice;
            }
        }
        finally { foreach (var j in jobs) j?.Dispose(); }
        return done;
    }

    /// <summary>구멍 가운데 둘레의 색으로 칠하면 되는 자리와 그 색을 찾음</summary>
    /// <remarks>둘레 = 구멍 밖 FlatRimInner~FlatRimOuter px의 재료. 그 가운뎃값에서 FlatTol 넘게 벗어난 픽셀이 선·무늬가 닿은 곳.
    /// 둘레가 거의 한 색인데 구멍 전체를 무늬로 메우면 느리고 옆 그림이 딸려 들어와서 나눔.
    /// 무늬로 메울 자리 = ① 닿은 곳에서 FlatReachPx 안 (닿은 선이 글자 밑으로 이어짐) ② 닿은 곳 둘을 잇는 곧은 길 (<see cref="Crossing"/>: 구멍을 건너가는 선·두 바탕의 경계, 없으면 속도선 위 큰 글에서 선이 끊긴 흰 구멍이 남음).
    /// 나머지는 평평한 둘레의 평균색으로 칠함. 톤·줄무늬처럼 둘레가 온통 무늬면 구멍 전체가 ①②에 들어 칠할 게 없음</remarks>
    /// <param name="patch">BGR 창</param>
    /// <param name="valid">255 = 재료 (다른 글자는 둘레가 아님)</param>
    /// <param name="own">구멍 마스크 (창 좌표)</param>
    /// <param name="color">칠할 색 (BGR)</param>
    /// <returns>칠할 자리 마스크 (창 크기, 호출자가 해제), 칠할 자리가 없으면 null</returns>
    internal static Mat? FlatPart(Mat patch, Mat valid, Mat own, out Scalar color)
    {
        color = default;
        using var gray = patch.Channels() == 1 ? patch.Clone() : patch.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var rim = new Mat();
        using (var outerKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * FlatRimOuter + 1, 2 * FlatRimOuter + 1)))
        using (var innerKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * FlatRimInner + 1, 2 * FlatRimInner + 1)))
        using (var skipped = new Mat())
        {
            Cv2.Dilate(own, rim, outerKernel);
            Cv2.Dilate(own, skipped, innerKernel);
            Cv2.Subtract(rim, skipped, rim);
        }
        Cv2.BitwiseAnd(rim, valid, rim);
        if (Cv2.CountNonZero(rim) < 32) return null;   // 둘레가 거의 없음 (다른 글자에 둘러싸임), 색을 알 수 없음

        int level = BubbleSolver.MedianOf(gray, rim);
        using var deviating = new Mat();
        using (var off = new Mat())
        {
            Cv2.Absdiff(gray, new Scalar(level), off);
            Cv2.Threshold(off, deviating, FlatTol, 255, ThresholdTypes.Binary);
        }
        Cv2.BitwiseAnd(deviating, rim, deviating);
        using var plain = new Mat();
        Cv2.Subtract(rim, deviating, plain);

        var flat = new Mat();
        try
        {
            Cv2.Threshold(own, flat, 0, 255, ThresholdTypes.Binary);
            if (Cv2.CountNonZero(deviating) > 0)
            {
                using var textured = new Mat();
                using (var reachKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * FlatReachPx + 1, 2 * FlatReachPx + 1)))
                    Cv2.Dilate(deviating, textured, reachKernel);
                flat.SetTo(Scalar.Black, textured);
                if (Cv2.CountNonZero(flat) > 0)   // 남은 것이 있을 때만 (방향마다 창을 돌려 봐서 비쌈)
                {
                    using var solid = new Mat();
                    Cv2.BitwiseNot(valid, solid);
                    using var crossing = Crossing(own, solid, deviating);
                    flat.SetTo(Scalar.Black, crossing);
                }
            }
            if (Cv2.CountNonZero(flat) == 0) { flat.Dispose(); return null; }
            var mean = Cv2.Mean(patch, plain);
            color = new Scalar(Math.Round(mean.Val0), Math.Round(mean.Val1), Math.Round(mean.Val2));
            return flat;
        }
        catch { flat.Dispose(); throw; }
    }

    /// <summary>구멍 가운데 벗어난 둘레 두 곳을 잇는 곧은 길 위의 픽셀을 찾음 (구멍을 건너가는 선·두 바탕의 경계 자리)</summary>
    /// <remarks>방향마다(ChordDirections, 5° 간격) 창을 돌려 그 방향 길이 가로줄이 되게 하고 solid의 이어진 구간을 봄: 구간의 양 끝 바로 밖에 닿은 곳이 있으면 길.
    /// 선이 5° 간격 사이로 비껴 있으면 양 끝이 다른 줄에 떨어지므로 닿은 곳을 ChordTolPx만큼 넓혀 봄 (그만큼 길도 굵게 잡혀 선 둘레까지 같이 메움)</remarks>
    /// <param name="own">구멍 마스크</param>
    /// <param name="solid">재료가 아닌 곳 (구멍 + 다른 글자, 길이 지나가는 자리)</param>
    /// <param name="deviating">둘레 가운데 선·무늬가 닿은 곳</param>
    /// <returns>길 위 픽셀 마스크 (창 크기, 호출자가 해제)</returns>
    internal static Mat Crossing(Mat own, Mat solid, Mat deviating)
    {
        int w = own.Cols, h = own.Rows;
        var cross = new Mat(h, w, MatType.CV_8UC1, Scalar.Black);
        try
        {
            using var marks = new Mat();
            using (var tolKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * ChordTolPx + 1, 2 * ChordTolPx + 1)))
                Cv2.Dilate(deviating, marks, tolKernel);
            int side = (int)Math.Ceiling(Math.Sqrt((double)w * w + (double)h * h)) + 4;
            var canvas = new Size(side, side);
            using var turnedSolid = new Mat(); using var turnedMarks = new Mat();
            using var path = new Mat(side, side, MatType.CV_8UC1);
            using var back = new Mat();
            var s = new byte[side * side]; var m = new byte[side * side]; var p = new byte[side * side];
            for (int k = 0; k < ChordDirections; k++)
            {
                using var turn = Cv2.GetRotationMatrix2D(new Point2f(w / 2f, h / 2f), 180.0 * k / ChordDirections, 1.0);
                turn.Set(0, 2, turn.At<double>(0, 2) + (side - w) / 2.0);
                turn.Set(1, 2, turn.At<double>(1, 2) + (side - h) / 2.0);
                Cv2.WarpAffine(solid, turnedSolid, turn, canvas, InterpolationFlags.Nearest);
                Cv2.WarpAffine(marks, turnedMarks, turn, canvas, InterpolationFlags.Nearest);
                CopyRows(turnedSolid, s, side);
                CopyRows(turnedMarks, m, side);
                Array.Clear(p);
                bool any = false;
                for (int y = 0; y < side; y++)
                {
                    int row = y * side;
                    for (int x = 0; x < side;)
                    {
                        if (s[row + x] == 0) { x++; continue; }
                        int start = x;
                        while (x < side && s[row + x] != 0) x++;
                        // [start, x) = 재료가 아닌 구간. 양 끝 바로 밖(둘레 폭 안)에 닿은 곳이 있는지 봄
                        bool before = false, after = false;
                        for (int q = Math.Max(0, start - FlatRimOuter - 1); q < start && !before; q++) before = m[row + q] != 0;
                        if (!before) continue;
                        for (int q = x, end = Math.Min(side, x + FlatRimOuter + 1); q < end && !after; q++) after = m[row + q] != 0;
                        if (!after) continue;
                        Array.Fill(p, (byte)255, row + start, x - start);
                        any = true;
                    }
                }
                if (!any) continue;
                Marshal.Copy(p, 0, path.Data, p.Length);   // path는 막 만든 이어진 버퍼 (side × side, 한 채널)
                using var unturn = new Mat();
                Cv2.InvertAffineTransform(turn, unturn);
                Cv2.WarpAffine(path, back, unturn, new Size(w, h), InterpolationFlags.Nearest);
                Cv2.BitwiseOr(cross, back, cross);
            }
            Cv2.BitwiseAnd(cross, own, cross);
            return cross;
        }
        catch { cross.Dispose(); throw; }
    }

    /// <summary>한 채널 8비트 그림을 줄마다 배열로 옮김 (줄 끝 채움 바이트는 건너뜀)</summary>
    private static void CopyRows(Mat mat, byte[] into, int width)
    {
        int rows = mat.Rows;
        for (int y = 0; y < rows; y++) Marshal.Copy(mat.Ptr(y), into, y * width, width);
    }

    /// <summary>무늬로 메울 자리를 가까운 것끼리 묶어 묶음마다 제 창과 그 창 크기의 구멍 마스크를 만듦</summary>
    /// <remarks>shift-map은 구멍이 클수록 훨씬 느려서 떨어진 덩어리를 한 창에서 같이 풀 까닭이 없음.
    /// 글자 사이 좁은 틈(GroupPx)으로 갈린 조각은 한 묶음 (따로 풀면 창만 늘고 틈 사이에서 무늬가 어긋남)</remarks>
    /// <param name="hole">메울 자리 마스크</param>
    /// <returns>묶음마다 창 (묶음 상자 + 둘레 ContextPx를 그림 안으로 자른 것)과 구멍 마스크 (호출자가 해제)</returns>
    internal static List<(Rect Window, Mat Hole)> Groups(Mat hole)
    {
        var groups = new List<(Rect Window, Mat Hole)>();
        if (Cv2.CountNonZero(hole) == 0) return groups;
        var bounds = new Rect(0, 0, hole.Cols, hole.Rows);
        using var joined = new Mat();
        using (var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * GroupPx + 1, 2 * GroupPx + 1)))
            Cv2.Dilate(hole, joined, kernel);
        using var labels = new Mat(); using var stats = new Mat(); using var centroids = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(joined, labels, stats, centroids, PixelConnectivity.Connectivity8);
        try
        {
            for (int i = 1; i < n; i++)
            {
                // 불린 덩어리 상자 안에서 이 묶음의 조각만 고름
                var grown = new Rect(stats.At<int>(i, (int)ConnectedComponentsTypes.Left), stats.At<int>(i, (int)ConnectedComponentsTypes.Top),
                    stats.At<int>(i, (int)ConnectedComponentsTypes.Width), stats.At<int>(i, (int)ConnectedComponentsTypes.Height));
                using var mine = new Mat();
                using (var lab = new Mat(labels, grown)) Cv2.InRange(lab, new Scalar(i), new Scalar(i), mine);
                using (var part = new Mat(hole, grown)) Cv2.BitwiseAnd(mine, part, mine);
                using var points = new Mat();
                Cv2.FindNonZero(mine, points);
                if (points.Empty()) continue;
                var box = Cv2.BoundingRect(points);
                box = new Rect(box.X + grown.X, box.Y + grown.Y, box.Width, box.Height);
                var window = new Rect(box.X - ContextPx, box.Y - ContextPx, box.Width + 2 * ContextPx, box.Height + 2 * ContextPx) & bounds;
                var own = new Mat(window.Height, window.Width, MatType.CV_8UC1, Scalar.Black);
                using (var dst = new Mat(own, new Rect(grown.X - window.X, grown.Y - window.Y, grown.Width, grown.Height)))
                    mine.CopyTo(dst);
                groups.Add((window, own));
            }
            return groups;
        }
        catch { foreach (var g in groups) g.Hole.Dispose(); throw; }
    }

    /// <summary>창 하나의 일감: 넣을 그림(창을 자른 사본)·재료 마스크·구멍, 그리고 결과</summary>
    private sealed class Job(Rect area, Rect win, Mat patch, Mat valid, Mat own, string? tag) : IDisposable
    {
        public Rect Win => win;
        public Mat Own => own;
        public Mat? Filled { get; private set; }
        /// <summary>칸 테두리를 빼고 나니 메울 자리가 안 남음</summary>
        public bool Nothing { get; private init; }
        /// <summary>메운 방법 (진단용): lattice | flat | flat + shiftmap | shiftmap</summary>
        public string Method { get; private set; } = "";
        /// <summary>격자만큼 옮겨 메웠는지 (Filled가 있을 때만 뜻이 있음)</summary>
        public bool ByLattice { get; private set; }
        /// <summary>shift-map으로 메울 묶음들 (Plan이 채움, 격자로 다 메웠거나 전부 칠했으면 빔)</summary>
        public List<Piece> Pieces { get; } = new();
        /// <summary>평평한 자리를 칠해 둔 그림 (묶음 결과를 붙여 Filled가 됨)</summary>
        private Mat? _work;

        /// <summary>이미지에서 창 하나를 잘라 일감을 만듦</summary>
        /// <param name="img">BGR 쪽 그림</param>
        /// <param name="hole">area 크기의 마스크 (이 블록의 구멍)</param>
        /// <param name="avoid">쪽 크기, 255 = 재료로 쓰면 안 되는 자리</param>
        /// <param name="area">쪽 좌표의 구멍 창</param>
        /// <param name="tag">진단 덤프 파일 이름 앞머리</param>
        /// <returns>일감 (메울 수 없으면 null)</returns>
        public static Job? Prepare(Mat img, Mat hole, Mat avoid, Rect area, string? tag)
        {
            if (img.Type() != MatType.CV_8UC3) return null;
            var bounds = new Rect(0, 0, img.Width, img.Height);
            if (area.Width <= 0 || area.Height <= 0 || (area & bounds) != area || hole.Empty() || hole.Size() != area.Size) return null;
            var win = new Rect(area.X - ContextPx, area.Y - ContextPx, area.Width + 2 * ContextPx, area.Height + 2 * ContextPx) & bounds;
            if (win.Width < 16 || win.Height < 16) return null;

            // 구멍을 창 좌표로
            Mat? own = new Mat(win.Height, win.Width, MatType.CV_8UC1, Scalar.Black), valid = null, patch = null;
            try
            {
                using (var dst = new Mat(own, new Rect(area.X - win.X, area.Y - win.Y, area.Width, area.Height)))
                    hole.CopyTo(dst);
                using var growKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * GrowPx + 1, 2 * GrowPx + 1));
                Cv2.Dilate(own, own, growKernel);
                int holePx = Cv2.CountNonZero(own);
                if (holePx == 0 || holePx > MaxHolePx) return null;

                // 재료 = 창에서 구멍과 다른 글자를 뺀 곳 (xphoto 마스크는 0 = 메울 자리, 그 밖 = 재료)
                using var invalid = new Mat();
                using (var others = new Mat(avoid, win)) Cv2.Dilate(others, invalid, growKernel);
                Cv2.BitwiseOr(invalid, own, invalid);
                int validPx = win.Width * win.Height - Cv2.CountNonZero(invalid);
                if (validPx < holePx / 2 || validPx < 400) return null;   // 재료가 구멍보다 한참 적으면 무늬가 되풀이될 뿐
                valid = new Mat();
                Cv2.BitwiseNot(invalid, valid);
                using (var view = new Mat(img, win)) patch = view.Clone();
                KeepLongLines(patch, own);
                var made = new Job(area, win, patch, valid, own, tag) { Nothing = Cv2.CountNonZero(own) == 0 };
                (own, valid, patch) = (null, null, null);   // 일감이 넘겨받음
                return made;
            }
            finally { own?.Dispose(); valid?.Dispose(); patch?.Dispose(); }
        }

        /// <summary>어떻게 메울지 정함: 되풀이 무늬면 격자로 다 메우고 끝, 아니면 평평한 둘레 자리를 칠하고 남은 자리를 묶음으로 나눔</summary>
        /// <remarks>칠할 자리가 구멍의 FlatMinShare에 못 미치면 창 하나를 통째로 메움 (묶음 하나).
        /// 던지지 않음: 무늬 메우기는 보너스라서 한 창의 실패가 Parallel.For를 타고 나가면 그 장이 통째로 실패함. 못 하면 Filled가 null로 남음 (호출부가 LaMa로 넘김)</remarks>
        public void Plan()
        {
            if (Nothing) return;
            Mat? work = null;
            try
            {
                if (LatticeFill.TryFill(patch, valid, own, out string note) is { } exact)
                {
                    Method = "lattice: " + note;   // loc:none
                    ByLattice = true;
                    Filled = exact;
                    Dump();
                    return;
                }
                work = patch.Clone();
                int holePx = Cv2.CountNonZero(own);
                using var flat = FlatPart(patch, valid, own, out var color);
                int painted = flat == null ? 0 : Cv2.CountNonZero(flat);
                if (flat == null || painted < FlatMinShare * holePx)
                {
                    // 칠할 자리가 없거나 적으면 창을 통째로 메움
                    Mat? whole = null, material = null, hole = null;
                    try
                    {
                        (whole, material, hole) = (patch.Clone(), valid.Clone(), own.Clone());
                        Pieces.Add(new Piece(new Rect(0, 0, own.Cols, own.Rows), whole, material, hole));
                    }
                    catch { whole?.Dispose(); material?.Dispose(); hole?.Dispose(); throw; }
                    Method = $"shiftmap ({note})";   // loc:none
                }
                else
                {
                    using var rest = own.Clone();
                    using var material = valid.Clone();
                    work.SetTo(color, flat);
                    rest.SetTo(Scalar.Black, flat);
                    Cv2.BitwiseOr(material, flat, material);   // 칠한 자리는 묶음의 재료가 됨 (다시 안 메움)
                    var groups = Groups(rest);
                    for (int g = 0; g < groups.Count; g++)
                    {
                        var (window, hole) = groups[g];
                        Mat? piecePatch = null, pieceMaterial = null;
                        try
                        {
                            using (var view = new Mat(work, window)) piecePatch = view.Clone();
                            using (var view = new Mat(material, window)) pieceMaterial = view.Clone();
                            Pieces.Add(new Piece(window, piecePatch, pieceMaterial, hole));
                        }
                        catch
                        {
                            piecePatch?.Dispose(); pieceMaterial?.Dispose();
                            for (int r = g; r < groups.Count; r++) groups[r].Hole.Dispose();   // 아직 묶음이 안 맡은 것
                            throw;
                        }
                    }
                    Method = Pieces.Count == 0 ? $"flat {painted}px ({note})"   // loc:none
                        : $"flat {painted}px + shiftmap {Pieces.Count} {holePx - painted}px ({note})";   // loc:none
                }
                _work = work;
                work = null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                foreach (var piece in Pieces) piece.Dispose();
                Pieces.Clear();
            }
            finally { work?.Dispose(); }
        }

        /// <summary>묶음들의 결과를 칠해 둔 그림에 붙여 Filled를 만듦 (묶음 하나라도 못 메웠으면 실패: Filled = null). 던지지 않음</summary>
        public void Finish()
        {
            if (Nothing || Filled != null || _work == null) return;
            try
            {
                foreach (var piece in Pieces)
                {
                    if (piece.Filled == null) return;
                    using var target = new Mat(_work, piece.Window);
                    piece.Filled.CopyTo(target, piece.Hole);
                }
                Filled = _work;
                _work = null;
                Dump();
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Filled?.Dispose(); Filled = null; }
        }

        /// <summary>진단: NEKO_TEXFILL_DBG에 폴더를 주면 창마다 넣은 그림·재료 마스크·구멍·결과·방법을 남김</summary>
        private void Dump()
        {
            if (Filled == null || Environment.GetEnvironmentVariable("NEKO_TEXFILL_DBG") is not { Length: > 0 } dbg) return;
            try
            {
                Directory.CreateDirectory(dbg);
                string stem = Path.Combine(dbg, $"{(string.IsNullOrEmpty(tag) ? "" : tag + "_")}{area.X}_{area.Y}");   // loc:none
                ImgIo.Write(stem + "_patch.png", patch); ImgIo.Write(stem + "_valid.png", valid); ImgIo.Write(stem + "_own.png", own); ImgIo.Write(stem + "_filled.png", Filled);
                File.WriteAllText(stem + "_method.txt", Method);
            }
            catch { }
        }

        /// <summary>들고 있는 그림을 해제함</summary>
        public void Dispose()
        {
            patch.Dispose(); valid.Dispose(); own.Dispose(); Filled?.Dispose(); _work?.Dispose();
            foreach (var piece in Pieces) piece.Dispose();
        }
    }

    /// <summary>shift-map으로 메울 묶음 하나: 제 창의 그림 (평평한 자리는 칠해짐) · 재료 마스크 (칠한 자리는 재료, 다른 묶음의 구멍·다른 글자는 아님) · 구멍</summary>
    private sealed class Piece(Rect window, Mat patch, Mat material, Mat hole) : IDisposable
    {
        /// <summary>일감의 창 안에서 이 묶음의 창</summary>
        public Rect Window => window;
        public Mat Hole => hole;
        public int HolePx { get; } = Cv2.CountNonZero(hole);
        public Mat? Filled { get; private set; }

        /// <summary>shift-map으로 메움 (못 하면 Filled가 null로 남음)</summary>
        /// <remarks>던지지 않음 (취소도 안 던지고 그만둠, 호출부가 확인): Job.Plan과 같은 까닭. 메우는 건 직접 옮겨 짠 <see cref="ShiftMap"/> (xphoto 것은 창 넓이의 제곱만큼 느림).
        /// 진단: NEKO_TEXFILL_OPENCV=1이면 xphoto 구현으로 (전후 비교용), NEKO_TEXFILL_DBG에 폴더를 주면 묶음마다 창 크기·구멍 넓이·걸린 시간을 pieces.txt에 적음</remarks>
        /// <param name="tag">진단 덤프 파일 이름 앞머리</param>
        public void Run(CancellationToken ct = default, string? tag = null)
        {
            Mat? filled = null;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool opencv = Environment.GetEnvironmentVariable("NEKO_TEXFILL_OPENCV") == "1";
            string detail = "";
            try
            {
                // 메울 자리(0)가 하나도 없으면 xphoto가 프로세스째 죽음 → 그림 그대로 둠
                if (Cv2.CountNonZero(material) == material.Rows * material.Cols) { Filled = patch.Clone(); return; }
                if (opencv)
                {
                    filled = new Mat();
                    CvXPhoto.Inpaint(patch, material, filled, OpenCvSharp.XPhoto.InpaintTypes.SHIFTMAP);
                }
                else filled = ShiftMap.Inpaint(patch, material, ct, note => detail = " | " + note);
                if (filled == null || filled.Empty() || filled.Size() != patch.Size() || filled.Type() != patch.Type()) return;
                Filled = filled;
                filled = null;
            }
            catch { }   // 취소 포함, 이 묶음은 못 메운 것으로 남음
            finally
            {
                filled?.Dispose();
                if (Environment.GetEnvironmentVariable("NEKO_TEXFILL_DBG") is { Length: > 0 } dbg)
                    try
                    {
                        Directory.CreateDirectory(dbg);
                        lock (LogLock)
                            File.AppendAllText(Path.Combine(dbg, "pieces.txt"),   // loc:none
                                $"{tag} {window.X},{window.Y} win {patch.Cols}x{patch.Rows} hole {HolePx} {(opencv ? "opencv" : "own")} {(Filled != null ? "ok" : "fail")} {clock.ElapsedMilliseconds}ms{detail}\n");   // loc:none
                    }
                    catch { }
            }
        }

        private static readonly object LogLock = new();

        /// <summary>들고 있는 그림을 해제함</summary>
        public void Dispose()
        {
            patch.Dispose(); material.Dispose(); hole.Dispose(); Filled?.Dispose();
        }
    }
}
