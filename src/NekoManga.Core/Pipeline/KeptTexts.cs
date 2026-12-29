using NekoManga.Core.Engine;

namespace NekoManga.Core.Pipeline;

/// <summary>지금 손질 레이어에 원문이 되살려져 있는 글들 — 식자 탭과 손질 탭 가운데 어디서 되돌리든 글의 표시를 여기에 맞춤 (어긋나면 빈 풍선이나 겹친 글이 됨)</summary>
/// <remarks>글은 직접 넣은 글을 뺀 차례로 셈 (넣은 글은 지우면 목록에서 빠져 차례가 밀림)</remarks>
public sealed class KeptTexts
{
    /// <summary>손질 걸음에 달아 두는 것 — 그 걸음으로 원문이 되살려졌거나 걷힌 글</summary>
    /// <param name="Text">글의 차례 (직접 넣은 글은 안 셈)</param>
    /// <param name="Kept">원문이 되살려졌는지 (아니면 걷힘)</param>
    public sealed record Turn(int Text, bool Kept)
    {
        /// <summary>그 걸음을 되돌린 것</summary>
        public Turn Undone() => this with { Kept = !Kept };
    }

    private readonly HashSet<int> _now = [];

    /// <summary>저장된 글의 표시에서 시작함</summary>
    /// <param name="blocks">쪽의 글들</param>
    public KeptTexts(IReadOnlyList<TextBlockInfo> blocks)
    {
        for (int i = 0; i < blocks.Count; i++) if (blocks[i].KeptSource) _now.Add(OrderOf(blocks, i));
    }

    /// <summary>입력: 쪽의 글들·그 가운데 차례·원문을 되살린 것인지 / 반환: 그 글의 걸음</summary>
    public static Turn TurnOf(IReadOnlyList<TextBlockInfo> blocks, int index, bool kept) => new(OrderOf(blocks, index), kept);

    /// <summary>레이어에 일어난 걸음을 적음</summary>
    public void Note(Turn turn)
    {
        if (turn.Kept) _now.Add(turn.Text); else _now.Remove(turn.Text);
    }

    /// <summary>입력: 걸음 / 반환: 그 글이 지금 원문으로 보이는지</summary>
    public bool Has(Turn turn) => _now.Contains(turn.Text);

    /// <summary>글마다의 표시를 레이어에 맞춤 (원문이면 번역을 숨기고, 걷혔으면 다시 보임 — 표시가 맞는 글은 그대로)</summary>
    /// <returns>바뀐 글이 있으면 true</returns>
    public bool Sync(IList<TextBlockInfo> blocks)
    {
        bool changed = false;
        int order = 0;
        for (int i = 0; i < blocks.Count; i++)
        {
            if (blocks[i].Added) continue;
            bool kept = _now.Contains(order++);
            if (blocks[i].KeptSource == kept) continue;
            blocks[i] = blocks[i] with { Hidden = kept, KeptSource = kept };
            changed = true;
        }
        return changed;
    }

    private static int OrderOf(IReadOnlyList<TextBlockInfo> blocks, int index) => blocks.Take(index).Count(b => !b.Added);
}
