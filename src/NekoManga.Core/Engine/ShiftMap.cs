// OpenCV(opencv_contrib) xphoto의 shift-map(inpainting.cpp·annf.hpp·whs.hpp·photomontage.hpp)과 imgproc의 gcgraph.hpp를 C#으로 옮긴 것임
// 원 소스의 고지(3-clause BSD License)를 그대로 싣는다:
//
//                           License Agreement
//                For Open Source Computer Vision Library
//                       (3-clause BSD License)
//
// Copyright (C) 2000-2019, Intel Corporation, all rights reserved.
// Copyright (C) 2009-2011, Willow Garage Inc., all rights reserved.
// Copyright (C) 2009-2016, NVIDIA Corporation, all rights reserved.
// Copyright (C) 2010-2013, Advanced Micro Devices, Inc., all rights reserved.
// Copyright (C) 2015-2016, OpenCV Foundation, all rights reserved.
// Copyright (C) 2015-2016, Itseez Inc., all rights reserved.
// Third party copyrights are property of their respective owners.
//
// Redistribution and use in source and binary forms, with or without modification,
// are permitted provided that the following conditions are met:
//
//   * Redistribution's of source code must retain the above copyright notice,
//     this list of conditions and the following disclaimer.
//
//   * Redistribution's in binary form must reproduce the above copyright notice,
//     this list of conditions and the following disclaimer in the documentation
//     and/or other materials provided with the distribution.
//
//   * Neither the names of the copyright holders nor the names of the contributors
//     may be used to endorse or promote products derived from this software
//     without specific prior written permission.
//
// This software is provided by the copyright holders and contributors "as is" and
// any express or implied warranties, including, but not limited to, the implied
// warranties of merchantability and fitness for a particular purpose are disclaimed.
// In no event shall the Intel Corporation or contributors be liable for any direct,
// indirect, incidental, special, exemplary, or consequential damages
// (including, but not limited to, procurement of substitute goods or services;
// loss of use, data, or profits; or business interruption) however caused
// and on any theory of liability, whether in contract, strict liability,
// or tort (including negligence or otherwise) arising in any way out of
// the use of this software, even if advised of the possibility of such damage.

using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using OpenCvSharp;

namespace NekoManga.Core.Engine;

/// <summary>shift-map 인페인팅: 구멍 픽셀마다 옮김(어디서 가져올지) 하나를 골라 그 자리 픽셀을 그대로 가져옴 (무늬를 베껴 톤 주기·선 굵기가 유지됨, 쓰는 곳 <see cref="TextureFill"/>)</summary>
/// <remarks>① 8×8 조각마다 가장 닮은 조각까지의 옮김을 모아 60개를 고르고 ② 구멍 픽셀마다 그 60개와 제자리 중 하나를 그래프 컷(α-확장)으로 고름.
/// OpenCV xphoto를 옮기되 헛도는 곳만 걷어 냄 (KD 나무 제자리 짓기, 덩어리별 따로 재기, 안 바뀐 덩어리는 다시 안 재기). 결과는 xphoto와 픽셀까지 같진 않음.
/// 판마다 가장 나은 옮김 하나만 받는 차례는 바꾸면 안 됨 (바로 받기·덩어리별 으뜸 옮김은 엉뚱한 조각이 들어옴). 같은 입력이면 스레드 수와 상관없이 같은 결과</remarks>
internal static class ShiftMap
{
    /// <summary>옮김 수 · 조각 한 변(px) · 나무 잎당 조각 수 · 이 거리(px) 안의 옮김은 안 셈 (옆 조각은 늘 닮음) · 조각 특징 수 (채널마다 16·4·4). xphoto 값 그대로</summary>
    internal const int MaxTransforms = 60, PatchSize = 8, LeafSize = 64, ZeroThresh = 2 * PatchSize, Features = 24;
    private static readonly int[] ChannelFeatures = [16, 4, 4];
    /// <summary>한 판에서 가장 나은 옮김이 지금 값을 이 비율 넘게 줄여야 받음 (아니면 끝, xphoto의 eps)</summary>
    internal const double Eps = 0.02;
    /// <summary>닮은 조각 찾기를 나란히 훑는 토막의 칸 수 (더 작으면 나눠 주는 비용이 더 큼)</summary>
    internal const int ScanChunk = 64;
    /// <summary>가져올 데 없는 구멍 픽셀이 이만큼(개 수, 또는 구멍의 1/StrandedShare)까지면 옆 픽셀로 채우고 넘으면 못 한 것으로 침 (몇 개 때문에 글 전체를 LaMa로 넘기면 무늬가 뭉개짐)</summary>
    internal const int StrandedFew = 16, StrandedShare = 100;

    /// <summary>구멍을 shift-map으로 메운 새 그림을 만듦 (구멍에서 2px 안 둘레는 이음매를 맞추느라 바뀔 수 있고 그 밖은 그대로)</summary>
    /// <remarks>호출부 <see cref="TextureFill"/>은 구멍 픽셀만 가져다 씀. 취소되면 예외를 던짐</remarks>
    /// <param name="patch">BGR 창 (8UC3)</param>
    /// <param name="material">8UC1, 0 = 메울 자리 · 그 밖 = 재료</param>
    /// <param name="trace">진단: 단계별 시간·크기를 한 줄로 받음 (NEKO_TEXFILL_DBG의 pieces.txt)</param>
    /// <returns>새 그림 (호출자가 해제), 메울 자리가 없으면 사본, 못 하면 null (형이 다름·너무 큼·재료 없음·가져올 데 없는 픽셀이 많음)</returns>
    internal static Mat? Inpaint(Mat patch, Mat material, CancellationToken ct = default, Action<string>? trace = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (patch.Empty() || patch.Type() != MatType.CV_8UC3 || material.Type() != MatType.CV_8UC1 || patch.Size() != material.Size()) return null;
        int w = patch.Cols, h = patch.Rows, n = w * h;
        if (w > short.MaxValue || h > short.MaxValue) return null;   // 조각 자리를 16비트로 들고 있어서 넘치면 엉뚱한 짝을 고름 (DominantTransforms)
        byte[] src = Bytes(patch, 3), mask = Bytes(material, 1);
        // 구멍 픽셀은 0으로 (닮은 조각 찾기·옮겨 오기에서 구멍 안 값은 안 씀)
        var img = (byte[])src.Clone();
        int holes = 0;
        for (int p = 0; p < n; p++)
            if (mask[p] == 0) { holes++; img[3 * p] = img[3 * p + 1] = img[3 * p + 2] = 0; }
        if (holes == 0) return patch.Clone();   // 메울 자리 없음 → 사본
        if (holes == n) return null;   // 재료 없음

        // 고를 자리 = 구멍 + 4px. 2px 안(near)은 옮김을 고르고, 바깥 2px 띠는 제자리만 (둘레 그림과 이음매를 맞대는 경계 조건)
        byte[] near, band;
        using (var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3)))
        using (var d = new Mat())
        using (var dd = new Mat())
        {
            Cv2.Erode(material, d, kernel, iterations: 2);
            Cv2.Erode(d, dd, kernel, iterations: 2);
            near = Bytes(d, 1);
            band = Bytes(dd, 1);
        }
        var backref = new int[n];
        int count = 0;
        for (int p = 0; p < n; p++) backref[p] = band[p] == 0 ? count++ : -1;
        var px = new int[count];
        var py = new int[count];
        for (int p = 0; p < n; p++)
            if (backref[p] >= 0) { px[backref[p]] = p % w; py[backref[p]] = p / w; }

        if ((long)count * (MaxTransforms + 1) * 3 > int.MaxValue) return null;   // 점×옮김×3바이트가 배열 하나에 안 들어감 (짝 찾기 전에 미리 봄)
        long prepared = clock.ElapsedMilliseconds;
        string searchDetail = "";
        var shifts = DominantTransforms(img, w, h, ct, trace == null ? null : note => searchDetail = " (" + note + ")");
        shifts.Add((0, 0));   // 마지막은 '제자리'
        long searched = clock.ElapsedMilliseconds;
        int labels = shifts.Count, identity = labels - 1;

        // 점마다: vals = 옮김별로 가져올 픽셀, valid = 그 옮김을 쓸 수 있는지 (가져올 자리가 그림 안 재료일 때, 띠의 점은 제자리만),
        // label = 처음 고른 옮김 (쓸 수 있는 것 중 마지막, 원본과 같음)
        var vals = new byte[count * labels * 3];
        var valid = new ulong[count];
        var label = new int[count];
        var free = new bool[count];
        int[] up = new int[count], down = new int[count], left = new int[count], right = new int[count];
        for (int i = 0; i < count; i++)
        {
            int x = px[i], y = py[i];
            free[i] = near[y * w + x] == 0;
            for (int j = 0; j < labels; j++)
            {
                int ux = x + shifts[j].Dx, uy = y + shifts[j].Dy;
                if (ux < 0 || ux >= w || uy < 0 || uy >= h) continue;   // 그림 밖이면 못 씀 (값 0)
                int u = uy * w + ux, at = (i * labels + j) * 3;
                vals[at] = img[3 * u]; vals[at + 1] = img[3 * u + 1]; vals[at + 2] = img[3 * u + 2];
                if ((free[i] || j == identity) && mask[u] != 0) { valid[i] |= 1UL << j; label[i] = j; }
            }
            up[i] = y > 0 ? backref[(y - 1) * w + x] : -1;
            down[i] = y + 1 < h ? backref[(y + 1) * w + x] : -1;
            left[i] = x > 0 ? backref[y * w + x - 1] : -1;
            right[i] = x + 1 < w ? backref[y * w + x + 1] : -1;
        }

        // 어느 옮김도 못 쓰는 구멍 픽셀은 풀어도 그대로 남음 → 그것만으로 너무 많으면 풀기 전에 그만둠 (끝의 판정이 같은 답을 냄)
        int stuck = 0;
        for (int i = 0; i < count; i++)
            if (valid[i] == 0 && mask[py[i] * w + px[i]] == 0) stuck++;
        if (TooManyStranded(stuck, holes))
        {
            trace?.Invoke($"points {count} labels {labels} stranded {stuck} of {holes} prepare {prepared}ms search {searched - prepared}ms{searchDetail} — gave up before the cuts");   // loc:none
            return null;
        }

        // 고를 수 있는 점끼리 이어진 덩어리. 띠의 점(늘 제자리)이 사이를 막아 확장은 덩어리마다 따로 풀림 (값은 합). 큰 덩어리부터 나란히 잼
        var groups = Components(free, up, down, left, right).OrderByDescending(g => g.Length).Select(g => new Group(g, labels)).ToList();
        var local = new int[count];
        Array.Fill(local, -1);
        foreach (var g in groups)
        {
            for (int k = 0; k < g.Points.Length; k++) local[g.Points[k]] = k;
            // 이음매 (이웃 두 점, 앞이 위·왼쪽): 아래·오른쪽은 늘, 위·왼쪽은 그 이웃이 띠의 점일 때만 (덩어리 안 이웃은 이미 들어 있음)
            var links = new List<(int A, int B)>(g.Points.Length * 2);
            foreach (int i in g.Points)
            {
                if (down[i] >= 0) links.Add((i, down[i]));
                if (right[i] >= 0) links.Add((i, right[i]));
                if (up[i] >= 0 && !free[up[i]]) links.Add((up[i], i));
                if (left[i] >= 0 && !free[left[i]]) links.Add((left[i], i));
            }
            g.Links = links.ToArray();
        }
        var pool = new ConcurrentBag<Scratch>();
        var options = new ParallelOptions { CancellationToken = ct };
        int cuts = 0, rounds = 0;
        void MeasureAll(List<Group> which)
        {
            var work = new List<(Group Group, int Alpha)>(which.Count * labels);
            foreach (var g in which)
                for (int alpha = 0; alpha < labels; alpha++) work.Add((g, alpha));
            cuts += work.Count;
            Parallel.ForEach(Partitioner.Create(work, EnumerablePartitionerOptions.NoBuffering), options, item =>
            {
                if (!pool.TryTake(out var scratch)) scratch = new Scratch();
                try { (item.Group.Flow[item.Alpha], item.Group.Moved[item.Alpha]) = Measure(item.Group, item.Alpha, identity, scratch, labels, vals, valid, label, local); }
                finally { pool.Add(scratch); }
            });
        }
        MeasureAll(groups);
        // 한 판: 옮김별 값(덩어리 합)이 가장 작은 하나만 받음, 지금 값보다 Eps 넘게 작을 때만. 바뀐 덩어리만 다시 잼
        double best = double.MaxValue;
        var total = new long[labels];
        while (groups.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            rounds++;
            Array.Clear(total);
            foreach (var g in groups)
                for (int alpha = 0; alpha < labels; alpha++) total[alpha] += g.Flow[alpha];
            int pick = 0;
            for (int alpha = 1; alpha < labels; alpha++) if (total[alpha] < total[pick]) pick = alpha;
            if (!(total[pick] < (1.0 - Eps) * best)) break;   // Eps 넘게 안 나아지면 끝
            best = total[pick];
            var changed = new List<Group>();
            foreach (var g in groups)
            {
                if (g.Moved[pick].Length == 0) continue;
                foreach (int k in g.Moved[pick]) label[g.Points[k]] = pick;
                changed.Add(g);
            }
            if (changed.Count == 0) break;
            MeasureAll(changed);
        }

        trace?.Invoke($"points {count} labels {labels} groups {groups.Count} largest {(groups.Count > 0 ? groups[0].Points.Length : 0)} prepare {prepared}ms search {searched - prepared}ms{searchDetail} rounds {rounds} cuts {cuts} cut {clock.ElapsedMilliseconds - searched}ms");   // loc:none
        var stranded = new List<int>();
        for (int i = 0; i < count; i++)
        {
            int p = py[i] * w + px[i], j = label[i];
            // 쓸 수 있는 옮김이 없던 구멍 픽셀 (xphoto는 검게 칠함) → 아래에서 옆 픽셀로 채움
            if (mask[p] == 0 && (valid[i] >> j & 1) == 0) { stranded.Add(p); continue; }
            int at = (i * labels + j) * 3;
            src[3 * p] = vals[at]; src[3 * p + 1] = vals[at + 1]; src[3 * p + 2] = vals[at + 2];
        }
        if (TooManyStranded(stranded.Count, holes) || !SpreadInto(src, w, h, stranded)) return null;   // 못 채우는 픽셀이 많거나 채울 이웃이 없으면 못 한 것
        var result = new Mat(h, w, MatType.CV_8UC3);
        try
        {
            for (int y = 0; y < h; y++) Marshal.Copy(src, y * w * 3, result.Ptr(y), w * 3);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    /// <summary>가져올 데가 없는 구멍 픽셀이 옆 픽셀로 채우기엔 너무 많은지</summary>
    /// <param name="stranded">가져올 데 없는 픽셀 수</param>
    /// <param name="holePixels">구멍 픽셀 수</param>
    /// <returns>StrandedFew개와 구멍의 1/StrandedShare 중 큰 쪽을 넘으면 true</returns>
    internal static bool TooManyStranded(int stranded, int holePixels) => stranded > Math.Max(StrandedFew, holePixels / StrandedShare);

    /// <summary>빈 픽셀을 바로 옆(위·왼쪽·오른쪽·아래 차례)의 찬 픽셀 색으로 한 겹씩 안쪽으로 채움</summary>
    /// <param name="bgr">BGR 바이트 (제자리에서 고침)</param>
    /// <param name="empty">빈 픽셀 번호들</param>
    /// <returns>다 채우면 true (찬 이웃이 하나도 없어 한 겹도 못 나아가면 false)</returns>
    internal static bool SpreadInto(byte[] bgr, int w, int h, List<int> empty)
    {
        var open = new HashSet<int>(empty);
        while (open.Count > 0)
        {
            var filled = new List<(int Pixel, int From)>();
            foreach (int p in empty)
            {
                if (!open.Contains(p)) continue;
                int x = p % w, y = p / w;
                foreach (int from in (ReadOnlySpan<int>)[y > 0 ? p - w : -1, x > 0 ? p - 1 : -1, x + 1 < w ? p + 1 : -1, y + 1 < h ? p + w : -1])
                    if (from >= 0 && !open.Contains(from)) { filled.Add((p, from)); break; }
            }
            if (filled.Count == 0) return false;
            // 이번 겹은 한꺼번에 적용 (같은 겹끼리 색을 물려받으면 훑는 차례에 따라 결과가 달라짐)
            foreach (var (p, from) in filled) { bgr[3 * p] = bgr[3 * from]; bgr[3 * p + 1] = bgr[3 * from + 1]; bgr[3 * p + 2] = bgr[3 * from + 2]; }
            foreach (var (p, _) in filled) open.Remove(p);
        }
        return true;
    }

    /// <summary>8비트 그림을 줄마다 배열로 옮김 (줄 끝 채움 바이트는 건너뜀)</summary>
    /// <returns>줄 순서대로 이은 바이트</returns>
    private static byte[] Bytes(Mat mat, int channels)
    {
        int rows = mat.Rows, rowBytes = mat.Cols * channels;
        var bytes = new byte[rows * rowBytes];
        for (int y = 0; y < rows; y++) Marshal.Copy(mat.Ptr(y), bytes, y * rowBytes, rowBytes);
        return bytes;
    }

    // ───────── ① 자주 나오는 옮김 ─────────

    /// <summary>그림에서 가장 자주 나오는 '닮은 조각까지의 옮김'을 찾음</summary>
    /// <remarks>픽셀마다 8×8 조각을 왈시-아다마르 특징 Features개로 줄여 KD 나무의 잎과 위·왼쪽 이웃이 찾은 짝의 옆자리에서 가장 닮은 조각을 찾음 (가까이 ZeroThresh 안은 뺌).
    /// 그 옮김들의 도수표를 흐려 봉우리를 셈</remarks>
    /// <param name="img">BGR 바이트 (구멍은 0)</param>
    /// <param name="trace">진단: 단계별 시간을 한 줄로 받음</param>
    /// <returns>많이 나온 차례의 옮김 (많아야 MaxTransforms개)</returns>
    internal static List<(int Dx, int Dy)> DominantTransforms(byte[] img, int w, int h, CancellationToken ct = default, Action<string>? trace = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long Lap() { long ms = clock.ElapsedMilliseconds; clock.Restart(); return ms; }
        int n = w * h;
        var feat = new float[n * Features];
        using (var plane = new Mat(h, w, MatType.CV_32FC1))
        {
            var values = new float[n];
            int offset = 0;
            for (int c = 0; c < 3; c++)
            {
                for (int p = 0; p < n; p++) values[p] = img[3 * p + c];
                plane.SetArray(values);
                WalshHadamard(plane, ChannelFeatures[c], feat, offset);
                offset += ChannelFeatures[c];
            }
        }
        ct.ThrowIfCancellationRequested();
        long featMs = Lap();

        // KD 나무: 가장 넓게 퍼진 특징으로 반씩 갈라 잎(LeafSize 이하)에 비슷한 조각을 모음. 색인 배열 하나를 제자리에서 가름 (복사하면 창 넓이의 제곱으로 느려짐)
        var idx = new int[n];
        for (int i = 0; i < n; i++) idx[i] = i;
        int[] leafStart = new int[n], leafEnd = new int[n];
        var todo = new Stack<(int Left, int Right)>();
        todo.Push((0, n));
        while (todo.Count > 0)
        {
            var (left, rightEnd) = todo.Pop();
            if (rightEnd - left <= LeafSize)
            {
                for (int i = left; i < rightEnd; i++) { leafStart[idx[i]] = left; leafEnd[idx[i]] = rightEnd; }
                continue;
            }
            int nth = left + (rightEnd - left) / 2;
            Select(idx, feat, MaxSpread(idx, feat, left, rightEnd), left, rightEnd - 1, nth);
            todo.Push((left, nth + 1));
            todo.Push((nth + 1, rightEnd));
        }
        ct.ThrowIfCancellationRequested();

        // 잎 차례로 다시 늘어놓음 (잎 하나를 훑을 때 메모리를 이어서 읽음)
        var ordered = new float[n * Features];
        var at = new int[n];
        short[] cx = new short[n], cy = new short[n];
        for (int k = 0; k < n; k++)
        {
            int p = idx[k];
            at[p] = k;
            cx[k] = (short)(p % w); cy[k] = (short)(p / w);
            Array.Copy(feat, p * Features, ordered, k * Features, Features);
        }
        feat = null!;
        long treeMs = Lap();

        // 픽셀마다 가장 닮은 조각: 제 잎과, 윗칸·왼칸이 찾은 짝의 아래·오른쪽 칸이 든 잎을 훑음 (같은 잎은 한 번만)
        // 칸 (x, y)는 윗칸·왼칸이 끝나야 볼 수 있어서, 줄을 ScanChunk칸 토막으로 잘라 같은 대각선 토막끼리 나란히 훑음
        // (차례대로 훑은 것과 결과가 같음)
        var annf = new int[n];
        void ScanPiece(int y, int piece)
        {
            for (int x = piece * ScanChunk, end = Math.Min(w, x + ScanChunk); x < end; x++)
            {
                int current = y * w + x, found = annf[current], mine = leafStart[current], above = -1;
                float dist = float.MaxValue;
                Nearest(current, current, x, y, w, h, ordered, at, idx, cx, cy, leafStart, leafEnd, ref found, ref dist);
                if (y > 0 && annf[current - w] + w is var up && up < n && (above = leafStart[up]) != mine)
                    Nearest(up, current, x, y, w, h, ordered, at, idx, cx, cy, leafStart, leafEnd, ref found, ref dist);
                if (x > 0 && annf[current - 1] + 1 is var beside && beside < n && leafStart[beside] != mine && leafStart[beside] != above)
                    Nearest(beside, current, x, y, w, h, ordered, at, idx, cx, cy, leafStart, leafEnd, ref found, ref dist);
                annf[current] = found;
            }
        }
        int pieces = (w + ScanChunk - 1) / ScanChunk;
        for (int diagonal = 0; diagonal < h + pieces - 1; diagonal++)
        {
            if ((diagonal & 63) == 0) ct.ThrowIfCancellationRequested();
            int first = Math.Max(0, diagonal - (pieces - 1)), last = Math.Min(h - 1, diagonal);
            if (first == last) ScanPiece(first, diagonal - first);
            else Parallel.For(first, last + 1, y => ScanPiece(y, diagonal - y));
        }
        long scanMs = Lap();
        // 옮김 도수표 ((2h−1)×(2w−1), 가운데가 옮김 0) → 흐림 → 9×9 안 최대가 봉우리
        int hw = 2 * w - 1, hh = 2 * h - 1;
        var counts = new double[hw * hh];
        for (int p = 0; p < n; p++)
            counts[(annf[p] / w - p / w + h - 1) * hw + annf[p] % w - p % w + w - 1]++;
        double[] smooth, peak;
        using (var hist = new Mat(hh, hw, MatType.CV_64FC1))
        using (var dilated = new Mat())
        using (var nine = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(9, 9)))
        {
            hist.SetArray(counts);
            Cv2.GaussianBlur(hist, hist, new Size(0, 0), Math.Sqrt(2.0), 0, BorderTypes.Constant);
            Cv2.Dilate(hist, dilated, nine);
            hist.GetArray(out smooth);
            dilated.GetArray(out peak);
        }
        var peaks = new List<(double Amount, int Order, int Dx, int Dy)>();
        for (int i = 0, t = 0; i < hh; i++)
            for (int j = 0; j < hw; j++)
            {
                double v = smooth[i * hw + j];
                if (v != 0 && v == peak[i * hw + j]) peaks.Add((v, t++, j - w + 1, i - h + 1));
            }
        // 많이 나온 차례 (같으면 뒤에 찾은 것 먼저, 원본 std::greater<pair>와 같음)
        peaks.Sort((a, b) => a.Amount != b.Amount ? b.Amount.CompareTo(a.Amount) : b.Order.CompareTo(a.Order));
        trace?.Invoke($"features {featMs}ms tree {treeMs}ms scan {scanMs}ms peaks {Lap()}ms");   // loc:none
        return peaks.Take(MaxTransforms).Select(p => (p.Dx, p.Dy)).ToList();
    }

    /// <summary>한 채널의 픽셀마다 8×8 조각의 왈시-아다마르 계수를 feat에 적음 (낮은 주파수부터 뱀 모양 차례)</summary>
    /// <remarks>첫 계수는 조각 평균(상자 필터), 다음 계수는 앞 계수에서 덧셈·뺄셈 한 번으로 나옴 (그레이 코드 커널, whs.hpp의 nextProjection)</remarks>
    /// <param name="plane">한 채널 (32F)</param>
    /// <param name="count">적을 계수 수</param>
    /// <param name="feat">픽셀별 특징 (Features칸씩)</param>
    /// <param name="offset">feat에서 적기 시작할 칸</param>
    private static void WalshHadamard(Mat plane, int count, float[] feat, int offset)
    {
        int w = plane.Cols, h = plane.Rows, pw = w + 2 * PatchSize, ph = h + 2 * PatchSize;
        float[] cur;
        using (var padded = new Mat())
        using (var box = new Mat())
        {
            Cv2.CopyMakeBorder(plane, padded, PatchSize, PatchSize, PatchSize, PatchSize, BorderTypes.Constant, Scalar.All(0));
            Cv2.BoxFilter(padded, box, MatType.CV_32F, new Size(PatchSize, PatchSize), new Point(-1, -1), true, BorderTypes.Reflect);
            box.GetArray(out cur);
        }
        var next = new float[cur.Length];
        var snake = Snake(count);
        for (int k = 0; ; k++)
        {
            for (int y = 0; y < h; y++)
            {
                int from = (y + PatchSize) * pw + PatchSize, to = y * w * Features + offset + k;
                for (int x = 0; x < w; x++) feat[to + x * Features] = cur[from + x];
            }
            if (k + 1 >= count) break;
            var (a, b) = (snake[k], snake[k + 1]);
            bool plus = ((a.X != b.X ? BitOperations.PopCount((uint)(a.X & b.X)) + (b.X > a.X ? 1 : 0) : 0) & 1) != 0
                     || ((a.Y != b.Y ? BitOperations.PopCount((uint)(a.Y & b.Y)) + (b.Y > a.Y ? 1 : 0) : 0) & 1) != 0;
            int bits = BitOperations.PopCount((uint)(PatchSize - 1));
            int dx = a.X != b.X ? 1 << (bits - BitOperations.PopCount((uint)(a.X ^ b.X))) : 0;
            int dy = a.Y != b.Y ? 1 << (bits - BitOperations.PopCount((uint)(a.Y ^ b.Y))) : 0;
            for (int i = 0; i < cur.Length; i++) next[i] = -cur[i];
            for (int y = dy; y < ph; y++)
            {
                int row = y * pw, prev = (y - dy) * pw;
                if (plus) for (int x = dx; x < pw; x++) next[row + x] += cur[prev + x - dx] - next[prev + x - dx];
                else for (int x = dx; x < pw; x++) next[row + x] -= cur[prev + x - dx] - next[prev + x - dx];
            }
            (cur, next) = (next, cur);
        }
    }

    /// <summary>계수의 차례 = (0,0)에서 낮은 주파수부터 뱀 모양으로 도는 (x, y)들 (whs.hpp의 generate_snake)</summary>
    /// <param name="count">계수 수</param>
    /// <returns>(x, y) 목록</returns>
    private static List<(int X, int Y)> Snake(int count)
    {
        var snake = new List<(int X, int Y)> { (0, 0) };
        var prev = (X: 0, Y: 0);
        for (int k = 1, num = 1; num <= count; k++)
        {
            var d0 = (X: (k & 1) == 0 ? 1 : 0, Y: k & 1);
            var d1 = (X: -(k & 1), Y: (k & 1) == 0 ? -1 : 0);
            prev = (prev.X - d1.X, prev.Y - d1.Y);
            snake.Add(prev); num++;
            foreach (var d in new[] { d0, d1 })
                for (int j = 0; j < k && num < count; j++)
                {
                    prev = (prev.X + d.X, prev.Y + d.Y);
                    snake.Add(prev); num++;
                }
        }
        return snake;
    }

    /// <summary>색인 구간 [left, right)의 조각들에서 값이 가장 넓게 퍼진 특징을 찾음</summary>
    /// <returns>특징 번호</returns>
    private static unsafe int MaxSpread(int[] idx, float[] feat, int left, int right)
    {
        int step = Vector<float>.Count;
        Span<float> lo = stackalloc float[Features], hi = stackalloc float[Features];
        fixed (float* f = feat)
        {
            if (Features % step == 0)
            {
                Span<Vector<float>> min = stackalloc Vector<float>[Features / step], max = stackalloc Vector<float>[Features / step];
                for (int k = 0; k < min.Length; k++) min[k] = max[k] = Unsafe.ReadUnaligned<Vector<float>>(f + (long)idx[left] * Features + k * step);
                for (int i = left + 1; i < right; i++)
                {
                    float* row = f + (long)idx[i] * Features;
                    for (int k = 0; k < min.Length; k++)
                    {
                        var v = Unsafe.ReadUnaligned<Vector<float>>(row + k * step);
                        min[k] = Vector.Min(min[k], v); max[k] = Vector.Max(max[k], v);
                    }
                }
                for (int k = 0; k < min.Length; k++) { min[k].CopyTo(lo[(k * step)..]); max[k].CopyTo(hi[(k * step)..]); }
            }
            else
            {
                for (int d = 0; d < Features; d++) lo[d] = hi[d] = f[(long)idx[left] * Features + d];
                for (int i = left + 1; i < right; i++)
                {
                    float* row = f + (long)idx[i] * Features;
                    for (int d = 0; d < Features; d++) { if (row[d] < lo[d]) lo[d] = row[d]; if (row[d] > hi[d]) hi[d] = row[d]; }
                }
            }
        }
        int widest = 0;
        for (int d = 1; d < Features; d++) if (hi[d] - lo[d] > hi[widest] - lo[widest]) widest = d;
        return widest;
    }

    /// <summary>색인 구간 [l, r] (양 끝 포함)을 특징 dim 값으로 갈라 k번째 자리에 그 차례의 조각이 오게 함 (빠른 고르기: 왼쪽은 안 크고 오른쪽은 안 작음)</summary>
    /// <remarks>같은 값이 많아도 (평평한 바탕은 특징이 다 같음) 한 번 훑을 때마다 구간이 줄어듦</remarks>
    private static void Select(int[] idx, float[] feat, int dim, int l, int r, int k)
    {
        while (l < r)
        {
            float pivot = feat[idx[k] * Features + dim];
            int i = l, j = r;
            do
            {
                while (feat[idx[i] * Features + dim] < pivot) i++;
                while (pivot < feat[idx[j] * Features + dim]) j--;
                if (i <= j) { (idx[i], idx[j]) = (idx[j], idx[i]); i++; j--; }
            } while (i <= j);
            if (j < k) l = i;
            if (k < i) r = j;
        }
    }

    /// <summary>leafOf가 든 잎을 훑어 current 조각과 가장 닮은 조각을 찾음 (지금까지의 dist보다 닮았을 때만 바꿈)</summary>
    /// <remarks>가까이(가로·세로 다 ZeroThresh 안) 있는 조각과 그림 가장자리 조각은 짝으로 안 침</remarks>
    /// <param name="leafOf">훑을 잎이 든 조각 번호</param>
    /// <param name="current">짝을 찾는 조각 번호 (자리는 x, y)</param>
    /// <param name="found">닮은 조각 번호 (갱신)</param>
    /// <param name="dist">found까지의 거리 제곱 (갱신)</param>
    private static unsafe void Nearest(int leafOf, int current, int x, int y, int w, int h, float[] ordered, int[] at, int[] idx, short[] cx, short[] cy,
        int[] leafStart, int[] leafEnd, ref int found, ref float dist)
    {
        if ((uint)leafOf >= (uint)at.Length) return;
        int step = Vector<float>.Count;
        fixed (float* f = ordered)
        {
            float* mine = f + (long)at[current] * Features;
            for (int k = leafStart[leafOf], end = leafEnd[leafOf]; k < end; k++)
            {
                int nx = cx[k], ny = cy[k];
                if (Math.Abs(ny - y) < ZeroThresh && Math.Abs(nx - x) < ZeroThresh) continue;   // 가까운 조각은 짝이 아님
                if (nx >= w - 1 || nx < 1 || ny >= h - 1 || ny < 1) continue;   // 가장자리 조각은 짝이 아님
                float* other = f + (long)k * Features;
                // 앞 특징 몇 개(낮은 주파수에 차이 대부분이 있음)만으로 이미 지금 것보다 멀면 나머지는 안 셈 (더할 것이 0 이상이라 결과 같음)
                var head = Unsafe.ReadUnaligned<Vector<float>>(mine) - Unsafe.ReadUnaligned<Vector<float>>(other);
                float sum = Vector.Dot(head, head);
                if (sum >= dist) continue;
                int d = step;
                for (; d <= Features - step; d += step)
                {
                    var diff = Unsafe.ReadUnaligned<Vector<float>>(mine + d) - Unsafe.ReadUnaligned<Vector<float>>(other + d);
                    sum += Vector.Dot(diff, diff);
                }
                for (; d < Features; d++) { float diff = mine[d] - other[d]; sum += diff * diff; }
                if (sum < dist) { dist = sum; found = idx[k]; }
            }
        }
    }

    // ───────── ② 옮김 고르기 ─────────

    /// <summary>고를 수 있는 점끼리 위·아래·왼쪽·오른쪽으로 이어진 덩어리를 찾음</summary>
    /// <returns>덩어리마다 점 번호들 (작은 것부터)</returns>
    private static List<int[]> Components(bool[] free, int[] up, int[] down, int[] left, int[] right)
    {
        var groups = new List<int[]>();
        var seen = new bool[free.Length];
        var stack = new Stack<int>();
        var members = new List<int>();
        for (int start = 0; start < free.Length; start++)
        {
            if (!free[start] || seen[start]) continue;
            members.Clear();
            seen[start] = true;
            stack.Push(start);
            while (stack.Count > 0)
            {
                int i = stack.Pop();
                members.Add(i);
                foreach (int n in (ReadOnlySpan<int>)[up[i], down[i], left[i], right[i]])
                    if (n >= 0 && free[n] && !seen[n]) { seen[n] = true; stack.Push(n); }
            }
            members.Sort();
            groups.Add(members.ToArray());
        }
        return groups;
    }

    /// <summary>고를 수 있는 점끼리 이어진 덩어리 하나: 점들(번호, 작은 것부터) · 이음매 · 옮김마다 잰 것 (절단의 값, 그 옮김으로 바뀌는 점들의 덩어리 안 차례)</summary>
    private sealed class Group(int[] points, int labels)
    {
        public readonly int[] Points = points;
        public (int A, int B)[] Links = [];
        public readonly long[] Flow = new long[labels];
        public readonly int[][] Moved = new int[labels][];
    }

    /// <summary>확장 하나를 재는 데 쓰는 작업 공간 (재는 일마다 하나씩 빌려 써서 나란히 재도 안 섞임)</summary>
    private sealed class Scratch
    {
        public readonly Graph Graph = new();
        public int[] Node = [];      // 점 → 그래프의 꼭짓점(없으면 -1)
        public bool[] Stuck = [];    // 그 옮김을 못 쓰는 점 (지금 옮김에 묶여 있음)
        public int[] Moved = [];     // 바뀌는 점들(덩어리 안의 차례)
        /// <summary>배열이 size보다 작으면 늘림</summary>
        public void Fit(int size)
        {
            if (Node.Length >= size) return;
            Node = new int[size]; Stuck = new bool[size]; Moved = new int[size];
        }
    }

    /// <summary>덩어리 하나에서 옮김 alpha로의 확장을 잼 (점마다 지금 옮김을 지킬지 alpha로 바꿀지를 최소 절단으로 정함)</summary>
    /// <remarks>이음매 값의 짜임은 xphoto(photomontage.hpp의 setWeights) 그대로 (셋째 변을 앞 점 한 픽셀로만 세는 별난 식까지).
    /// 그래프에는 alpha를 쓸 수 있고 아직 alpha가 아닌 점만 넣음. alpha를 못 쓰는 점(띠의 점은 제자리만 씀)은 원본에서 원천에 굵게 묶여 늘 지키는 쪽이라 넣지 않고,
    /// 그 점으로 가던 변의 무게를 이웃의 원천 무게로 옮김 (최대 흐름 값이 같음). 양 끝이 다 그런 사이 점은 값만 더함</remarks>
    /// <param name="group">잴 덩어리</param>
    /// <param name="alpha">확장할 옮김 번호</param>
    /// <param name="identity">제자리 옮김 번호</param>
    /// <param name="vals">점별·옮김별로 가져올 색</param>
    /// <param name="valid">점별로 쓸 수 있는 옮김 (비트)</param>
    /// <param name="label">점별 지금 옮김 (안 건드림)</param>
    /// <param name="local">점 번호 → 덩어리 안 차례</param>
    /// <returns>절단의 값 (작을수록 이음매가 덜 어긋남)과 alpha로 바뀌는 점들 (덩어리 안 차례)</returns>
    private static (long Flow, int[] Moved) Measure(Group group, int alpha, int identity, Scratch scratch, int labels, byte[] vals, ulong[] valid, int[] label, int[] local)
    {
        var points = group.Points;
        scratch.Fit(points.Length);
        var graph = scratch.Graph;
        int[] node = scratch.Node;
        bool[] stuck = scratch.Stuck;
        ulong bit = 1UL << alpha;
        graph.Clear();
        for (int k = 0; k < points.Length; k++)
        {
            int i = points[k];
            stuck[k] = (valid[i] & bit) == 0;
            node[k] = !stuck[k] && label[i] != alpha ? graph.AddVertex() : -1;
        }
        bool bandStuck = alpha != identity;
        long constant = 0;
        foreach (var (a, b) in group.Links)
        {
            int ka = local[a], kb = local[b];
            int na = ka >= 0 ? node[ka] : -1, nb = kb >= 0 ? node[kb] : -1;
            int la = label[a], lb = label[b];
            if (la == lb)
            {
                if (la == alpha || (na < 0 && nb < 0)) continue;
                int apart = Seam(vals, labels, a, b, la, alpha);
                if (apart == 0) continue;
                if (na >= 0 && nb >= 0) graph.AddEdges(na, nb, apart, apart);
                else graph.AddTerminal(na >= 0 ? na : nb, apart, 0);   // 다른 쪽은 α를 못 쓰는 점 (같은 옮김인데 꼭짓점이 아님)
            }
            else
            {
                bool fa = ka >= 0 ? stuck[ka] : bandStuck, fb = kb >= 0 ? stuck[kb] : bandStuck;
                int now = Seam(vals, labels, a, b, la, lb);
                int first = Seam(vals, labels, a, b, la, alpha), second = 2 * Apart(vals, (a * labels + alpha) * 3, (a * labels + lb) * 3);
                int held = (fa ? first : 0) + (fb ? second : 0);   // 못 바꾸는 끝점에서 들어오는 무게
                bool toA = na >= 0 && first != 0, toB = nb >= 0 && second != 0;
                if (!toA && !toB) { constant += Math.Min(now, held); continue; }
                int between = graph.AddVertex();
                graph.AddTerminal(between, held, now);
                if (toA) graph.AddEdges(na, between, first, first);
                if (toB) graph.AddEdges(between, nb, second, second);
            }
        }
        long flow = constant + graph.MaxFlow();
        int moved = 0;
        for (int k = 0; k < points.Length; k++)
            if (node[k] >= 0 && graph.InSink(node[k])) scratch.Moved[moved++] = k;
        return (flow, moved == 0 ? [] : scratch.Moved.AsSpan(0, moved).ToArray());
    }

    /// <summary>두 점이 옮김 la와 lb로 갈릴 때의 어긋남 (두 점 각각에서 두 옮김이 가져오는 색 차의 제곱 합)</summary>
    /// <returns>어긋남 (작을수록 이음매가 매끈함)</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Seam(byte[] vals, int labels, int a, int b, int la, int lb) =>
        Apart(vals, (a * labels + la) * 3, (a * labels + lb) * 3) + Apart(vals, (b * labels + la) * 3, (b * labels + lb) * 3);

    /// <summary>두 색(BGR)의 차의 제곱 합</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Apart(byte[] vals, int p, int q)
    {
        int b = vals[p] - vals[q], g = vals[p + 1] - vals[q + 1], r = vals[p + 2] - vals[q + 2];
        return b * b + g * g + r * r;
    }

    /// <summary>최대 흐름 = 최소 절단 (Boykov–Kolmogorov). OpenCV GCGraph를 옮긴 것</summary>
    /// <remarks>AddTerminal로 점마다 원천·수채 무게, AddEdges로 점 사이 양방향 변을 넣고 MaxFlow 뒤 InSink로 수채 쪽에 남은 점을 앎. Clear로 비워 다시 씀 (배열은 유지).
    /// 무게는 정수로 셈 (float은 합이 1,600만을 넘으면 뭉개짐)</remarks>
    internal sealed class Graph
    {
        /// <summary>꼭짓점 (OpenCV GCGraph의 Vtx): Weight &gt; 0은 원천, &lt; 0은 수채에 닿은 무게 · T = 속한 나무 (0 원천, 1 수채) · Parent = 부모 변</summary>
        private struct Vertex { public int Next, Parent, First, Ts, Dist, Weight; public byte T; }
        /// <summary>변: Dst = 도착 꼭짓점 · Next = 같은 꼭짓점의 다음 변 · Weight = 남은 용량</summary>
        private struct Edge { public int Dst, Next, Weight; }
        /// <summary>Parent 값: Terminal = 원천·수채에 직접 닿음, Orphan = 부모를 잃음 · Next 값: None = 대기열 밖, Nil = 대기열의 끝</summary>
        private const int Terminal = -1, Orphan = -2, None = -1, Nil = -2;

        private Vertex[] _v = new Vertex[1024];
        private Edge[] _e = new Edge[4096];
        private int _vertices, _edges = 2;   // 변은 2번부터 (0은 없음, 짝 변은 맨 아래 비트를 뒤집어 찾음)
        private long _flow;
        private readonly Stack<int> _orphans = new();

        /// <summary>그래프를 비움 (배열은 그대로 둠)</summary>
        public void Clear() { _vertices = 0; _edges = 2; _flow = 0; }

        /// <summary>꼭짓점을 더함</summary>
        /// <returns>꼭짓점 번호</returns>
        public int AddVertex()
        {
            if (_vertices == _v.Length) Array.Resize(ref _v, _v.Length * 2);
            _v[_vertices] = new Vertex { Next = None };
            return _vertices++;
        }

        /// <summary>i와 j 사이에 변을 더함</summary>
        /// <param name="weight">i에서 j로 가는 무게</param>
        /// <param name="reverse">j에서 i로 가는 무게</param>
        public void AddEdges(int i, int j, int weight, int reverse)
        {
            if (_edges + 2 > _e.Length) Array.Resize(ref _e, _e.Length * 2);
            _e[_edges] = new Edge { Dst = j, Next = _v[i].First, Weight = weight };
            _v[i].First = _edges++;
            _e[_edges] = new Edge { Dst = i, Next = _v[j].First, Weight = reverse };
            _v[j].First = _edges++;
        }

        /// <summary>점 i와 원천·수채 사이의 무게를 더함</summary>
        /// <param name="source">원천 쪽 무게</param>
        /// <param name="sink">수채 쪽 무게</param>
        public void AddTerminal(int i, int source, int sink)
        {
            int had = _v[i].Weight;
            if (had > 0) source += had; else sink -= had;
            _flow += Math.Min(source, sink);
            _v[i].Weight = source - sink;
        }

        /// <summary>점이 수채 쪽에 남았는지 봄 (MaxFlow 뒤에 부름)</summary>
        /// <remarks>어느 나무에도 없는 점(양쪽 길이 다 막힘)은 false. 어느 쪽에 둬도 절단 값이 같고, 한때 수채 쪽이던 흔적(T)으로는 안 가름</remarks>
        /// <returns>수채 쪽 나무에 달려 있으면 true</returns>
        public bool InSink(int i) => _v[i].T != 0 && _v[i].Parent != 0;

        /// <summary>최대 흐름을 구함</summary>
        /// <returns>흐름의 값 (= 최소 절단의 값)</returns>
        public long MaxFlow()
        {
            var v = _v; var e = _e;
            int first = Nil, last = Nil, time = 0, pulling = 0;
            // 원천·수채에 닿은 점에서 두 나무를 기름
            for (int i = 0; i < _vertices; i++)
            {
                v[i].Ts = 0;
                if (v[i].Weight != 0)
                {
                    if (last == Nil) first = i; else v[last].Next = i;
                    last = i;
                    v[i].Dist = 1; v[i].Parent = Terminal; v[i].T = v[i].Weight < 0 ? (byte)1 : (byte)0;
                    if (v[i].Weight < 0) pulling++;
                }
                else v[i].Parent = 0;
            }
            if (last != Nil) v[last].Next = Nil;
            // 수채에 닿은 점이 없으면 흘릴 것이 없음 (원천 나무를 끝까지 기르지 않고 끝냄)
            if (pulling == 0) return _flow;

            while (true)
            {
                int at, to, e0 = -1, ei = 0, ej;
                // 두 나무를 넓히다 서로 닿는 변을 찾음
                while (first != Nil)
                {
                    at = first;
                    if (v[at].Parent != 0)
                    {
                        int side = v[at].T;
                        for (ei = v[at].First; ei != 0; ei = e[ei].Next)
                        {
                            if (e[ei ^ side].Weight == 0) continue;
                            to = e[ei].Dst;
                            if (v[to].Parent == 0)
                            {
                                v[to].T = (byte)side; v[to].Parent = ei ^ 1; v[to].Ts = v[at].Ts; v[to].Dist = v[at].Dist + 1;
                                if (v[to].Next == None) { v[to].Next = Nil; v[last].Next = to; last = to; }
                                continue;
                            }
                            if (v[to].T != side) { e0 = ei ^ side; break; }
                            if (v[to].Dist > v[at].Dist + 1 && v[to].Ts <= v[at].Ts) { v[to].Parent = ei ^ 1; v[to].Ts = v[at].Ts; v[to].Dist = v[at].Dist + 1; }
                        }
                        if (e0 > 0) break;
                    }
                    first = v[first].Next;
                    v[at].Next = None;
                }
                if (e0 <= 0) break;

                // 찾은 길에서 가장 좁은 곳만큼 흘림
                int room = e[e0].Weight;
                for (int k = 1; k >= 0; k--)
                {
                    for (at = e[e0 ^ k].Dst; ; at = e[ei].Dst)
                    {
                        if ((ei = v[at].Parent) < 0) break;
                        room = Math.Min(room, e[ei ^ k].Weight);
                    }
                    room = Math.Min(room, Math.Abs(v[at].Weight));
                }
                e[e0].Weight -= room;
                e[e0 ^ 1].Weight += room;
                _flow += room;
                for (int k = 1; k >= 0; k--)
                {
                    for (at = e[e0 ^ k].Dst; ; at = e[ei].Dst)
                    {
                        if ((ei = v[at].Parent) < 0) break;
                        e[ei ^ (k ^ 1)].Weight += room;
                        if ((e[ei ^ k].Weight -= room) == 0) { _orphans.Push(at); v[at].Parent = Orphan; }
                    }
                    v[at].Weight += room * (1 - k * 2);
                    if (v[at].Weight == 0) { _orphans.Push(at); v[at].Parent = Orphan; }
                }

                // 끊긴 점들에 새 부모를 찾아 줌
                time++;
                while (_orphans.Count > 0)
                {
                    int lost = _orphans.Pop();
                    int d, nearest = int.MaxValue;
                    int side = v[lost].T;
                    e0 = 0;
                    for (ei = v[lost].First; ei != 0; ei = e[ei].Next)
                    {
                        if (e[ei ^ (side ^ 1)].Weight == 0) continue;
                        to = e[ei].Dst;
                        if (v[to].T != side || v[to].Parent == 0) continue;
                        // 뿌리까지의 거리
                        for (d = 0; ;)
                        {
                            if (v[to].Ts == time) { d += v[to].Dist; break; }
                            ej = v[to].Parent;
                            d++;
                            if (ej < 0)
                            {
                                if (ej == Orphan) d = int.MaxValue - 1;
                                else { v[to].Ts = time; v[to].Dist = 1; }
                                break;
                            }
                            to = e[ej].Dst;
                        }
                        if (++d < int.MaxValue)
                        {
                            if (d < nearest) { nearest = d; e0 = ei; }
                            for (to = e[ei].Dst; v[to].Ts != time; to = e[v[to].Parent].Dst) { v[to].Ts = time; v[to].Dist = --d; }
                        }
                    }
                    if ((v[lost].Parent = e0) > 0) { v[lost].Ts = time; v[lost].Dist = nearest; continue; }

                    // 부모를 못 찾으면 나무에서 떨어짐
                    v[lost].Ts = 0;
                    for (ei = v[lost].First; ei != 0; ei = e[ei].Next)
                    {
                        to = e[ei].Dst;
                        ej = v[to].Parent;
                        if (v[to].T != side || ej == 0) continue;
                        if (e[ei ^ (side ^ 1)].Weight != 0 && v[to].Next == None) { v[to].Next = Nil; v[last].Next = to; last = to; }
                        if (ej > 0 && e[ej].Dst == lost) { _orphans.Push(to); v[to].Parent = Orphan; }
                    }
                }
            }
            return _flow;
        }
    }
}
