namespace NekoManga.Core.Runtime;

/// <summary>준비 창의 기능 단추가 체크한 구성요소 장부 (단추마다 제가 체크한 것만 기억)</summary>
public sealed class FeaturePicks
{
    private readonly Dictionary<InstallFeature, HashSet<Component>> _owned = [];

    /// <summary>단추가 켜져 있는지</summary>
    public bool IsActive(InstallFeature feature) => _owned.ContainsKey(feature);

    /// <summary>단추를 켬</summary>
    /// <param name="needs">그 기능에 드는 구성요소</param>
    /// <param name="free">체크할 수 있는 것인지 (아직 안 깔렸고 체크도 안 된 것)</param>
    /// <returns>이번에 새로 체크할 구성요소</returns>
    public IReadOnlyList<Component> Check(InstallFeature feature, IEnumerable<Component> needs, Func<Component, bool> free)
    {
        var added = needs.Where(free).ToList();
        _owned[feature] = [.. added];
        return added;
    }

    /// <summary>단추를 끔</summary>
    /// <param name="needsOf">기능마다 드는 구성요소</param>
    /// <returns>체크를 풀 구성요소. 켜져 있는 다른 단추가 쓰는 것은 그 단추에 넘기고 안 품</returns>
    public IReadOnlyList<Component> Uncheck(InstallFeature feature, Func<InstallFeature, IReadOnlyList<Component>> needsOf)
    {
        if (!_owned.Remove(feature, out var mine)) return [];
        var freed = new List<Component>();
        foreach (var c in mine)
        {
            var heir = _owned.Keys.FirstOrDefault(f => needsOf(f).Contains(c), feature);
            // 물려받을 단추가 없으면 풂
            if (heir == feature) freed.Add(c);
            else _owned[heir].Add(c);
        }
        return ComponentCatalog.All.Where(freed.Contains).ToList();
    }

    /// <summary>손으로 체크를 바꾼 행은 어느 단추의 것도 아니게 함</summary>
    public void Forget(Component c)
    {
        foreach (var set in _owned.Values) set.Remove(c);
    }

    /// <summary>모든 단추를 끔 (목록을 새로 지을 때)</summary>
    public void Clear() => _owned.Clear();

    /// <summary>고른 것에 딸려 받아야 하는 것</summary>
    /// <param name="picked">체크된 구성요소</param>
    /// <returns>ComfyUI 쪽을 골랐으면 ComfyUI와 압축 풀기 가운데 안 고른 것</returns>
    public static IReadOnlyList<Component> Prerequisites(IEnumerable<Component> picked)
    {
        var set = picked.ToHashSet();
        var need = new List<Component>();
        // ComfyUI 폴더에 깔리는 것·그 파이썬을 쓰는 것은 ComfyUI가 먼저
        if (set.Any(c => c.ForComfy && c != ComponentCatalog.SevenZip && c != ComponentCatalog.ComfyPortable)) need.Add(ComponentCatalog.ComfyPortable);
        if (set.Contains(ComponentCatalog.ComfyPortable) || need.Count > 0) need.Insert(0, ComponentCatalog.SevenZip);
        return need.Where(c => !set.Contains(c)).ToList();
    }
}
