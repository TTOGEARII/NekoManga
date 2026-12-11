using System.Text;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Pipeline;

/// <summary>번역 검수 표 (CSV). 한 줄이 블록 하나: 결과 파일, 번호, 원문, 번역</summary>
/// <remarks>엑셀에서 '번역' 칸만 고쳐 다시 들여옴. 모든 칸을 따옴표로 감싸고, 읽을 때는 RFC 4180대로 BOM·CRLF도 받음</remarks>
public static class ReviewSheet
{
    /// <summary>표의 한 줄 (블록 하나)</summary>
    public sealed record Row(string OutPath, int Index, string Source, string Translation);

    /// <summary>머리 줄 (파일 안의 글이라 화면 언어와 상관없이 한국어)</summary>
    /// <remarks>'확인' 칸은 읽기 전용 (메움·못 옮김·검수 줄 거르기용), 들여올 때는 넷째 칸까지만 읽음</remarks>
    public const string Header = "결과 파일,번호,원문,번역,확인";   // loc:none

    /// <summary>검수 표 CSV 글을 만듦</summary>
    /// <param name="pages">결과 파일 경로와 그 장의 블록 목록</param>
    /// <param name="skipOutsideSound">풍선 밖 소리 글(IsOutsideSound)의 줄을 뺄지</param>
    /// <returns>머리 줄 + 블록마다 한 줄인 CSV 글. 번호는 블록 목록의 자리라 줄을 빼도 안 당겨짐 (들여올 때 그 번호로 찾음)</returns>
    public static string Write(IEnumerable<(string OutPath, IReadOnlyList<TextBlockInfo> Blocks)> pages, bool skipOutsideSound = false)
    {
        var sb = new StringBuilder();
        sb.Append(Header).Append("\r\n");
        foreach (var (outPath, blocks) in pages)
            for (int i = 0; i < blocks.Count; i++)
            {
                // 풍선 밖 소리 글은 빼 달라고 했으면 줄을 안 적음
                if (skipOutsideSound && IsOutsideSound(blocks[i])) continue;
                sb.Append(Quote(outPath)).Append(',').Append(i + 1).Append(',')
                  .Append(Quote(blocks[i].SourceText ?? "")).Append(',').Append(Quote(blocks[i].Translation ?? "")).Append(',').Append(Quote(CheckWord(blocks[i]))).Append("\r\n");
            }
        return sb.ToString();
    }

    /// <summary>풍선 밖 소리 글인지: 앱이 풍선 밖 효과음으로 가른 블록 (덮어 쓴 효과음, 목소리 꼴이라 늦게 번역한 신음·한숨)</summary>
    /// <remarks>풍선 안의 신음·감탄과 다시 감지해 찾은 글(LateBlocks.Found)은 대사로 봄 (사용자 결정)</remarks>
    /// <returns>풍선 밖 소리 글이면 true</returns>
    public static bool IsOutsideSound(TextBlockInfo b) => b.Sfx || b.Late is LateBlocks.Marked or LateBlocks.Voice;

    /// <summary>표에 적힐 줄 수와 빠질 줄 수를 셈</summary>
    /// <returns>(적힐 줄, 풍선 밖 소리 글이라 빠질 줄)</returns>
    public static (int Rows, int Skipped) Count(IEnumerable<(string OutPath, IReadOnlyList<TextBlockInfo> Blocks)> pages, bool skipOutsideSound)
    {
        int rows = 0, skipped = 0;
        foreach (var (_, blocks) in pages)
            foreach (var b in blocks)
                if (skipOutsideSound && IsOutsideSound(b)) skipped++; else rows++;
        return (rows, skipped);
    }

    /// <summary>'확인' 칸의 글 (검수할 줄만, 아니면 빈 글)</summary>
    private static string CheckWord(TextBlockInfo b) =>
        !b.NeedsReview() ? "" : b.Review switch { ReviewMark.Filled => "메움", ReviewMark.Revised => "검수", _ => "못 옮김" };   // loc:none

    /// <summary>칸 하나를 따옴표로 감쌈 (안의 "는 ""로, 줄바꿈은 LF로)</summary>
    private static string Quote(string field) => "\"" + field.Replace("\r\n", "\n").Replace("\"", "\"\"") + "\"";

    /// <summary>CSV 글을 줄 목록으로 바꿈 (머리 줄·빈 줄·잘못된 줄은 건너뜀)</summary>
    /// <returns>읽은 줄 목록</returns>
    public static List<Row> Parse(string csv)
    {
        var rows = new List<Row>();
        foreach (var fields in Records(csv ?? ""))
        {
            if (fields.Count < 4) continue;
            // 번호가 숫자 아니면 건너뜀 (머리 줄도 여기서 걸러짐)
            if (!int.TryParse(fields[1].Trim(), out int index)) continue;
            rows.Add(new Row(fields[0].Trim(), index, Lf(fields[2]), Lf(fields[3])));
        }
        return rows;
    }

    /// <summary>CR·CRLF를 LF로 맞춤</summary>
    private static string Lf(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>CSV 글을 레코드별 칸 목록으로 나눔 (따옴표 안의 쉼표·줄바꿈은 안 가름, 앞 BOM은 뗌)</summary>
    private static IEnumerable<List<string>> Records(string text)
    {
        var fields = new List<string>();
        var cur = new StringBuilder();
        bool quoted = false, any = false;
        int i = text.Length > 0 && text[0] == '﻿' ? 1 : 0;
        for (; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { cur.Append('"'); i++; }
                    else quoted = false;
                }
                else cur.Append(c);
                continue;
            }
            switch (c)
            {
                case '"': quoted = true; any = true; break;
                case ',': fields.Add(cur.ToString()); cur.Clear(); any = true; break;
                case '\r':
                    if (i + 1 < text.Length && text[i + 1] == '\n') break;   // CRLF면 다음 LF가 레코드를 끝냄
                    goto case '\n';   // CR만 쓰는 옛 형식도 레코드 끝
                case '\n':
                    if (any || cur.Length > 0) { fields.Add(cur.ToString()); yield return fields; }
                    fields = new List<string>(); cur.Clear(); any = false;
                    break;
                default: cur.Append(c); any = true; break;
            }
        }
        if (any || cur.Length > 0) { fields.Add(cur.ToString()); yield return fields; }
    }

    /// <summary>표의 줄을 블록 목록에 적용함 (번호로 찾아 번역 글만 바꿈)</summary>
    /// <returns>새 목록, 바뀐 블록 수, 원문이 안 맞아 건너뛴 줄 수</returns>
    public static (List<TextBlockInfo> Blocks, int Changed, int Mismatched) Apply(IReadOnlyList<TextBlockInfo> blocks, IEnumerable<Row> rows)
    {
        var list = blocks.ToList();
        int changed = 0, mismatched = 0;
        foreach (var r in rows)
        {
            int i = r.Index - 1;
            if (i < 0 || i >= list.Count) continue;
            var src = Lf(r.Source ?? "").Trim();
            var have = Lf(list[i].SourceText ?? "").Trim();
            // 원문이 다르면 번호가 밀린 것 (블록을 넣고 뺀 뒤) → 건너뜀
            if (src.Length > 0 && have.Length > 0 && src != have) { mismatched++; continue; }
            var tr = Lf(r.Translation ?? "").Trim();
            if (tr.Length == 0 || tr == Lf(list[i].Translation ?? "").Trim()) continue;
            list[i] = list[i] with { Translation = tr };
            changed++;
        }
        return (list, changed, mismatched);
    }
}
