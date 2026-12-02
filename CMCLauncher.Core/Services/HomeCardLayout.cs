// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 首页卡片布局：管理首页卡片的移动、创建与排序，返回布局是否发生变化。
//
// Home  card  layout:  manages  moving,  creating,  and  ordering  home 
// cards,  returning  whether  the  layout  changed.
// ============================================================================

// ============================================================================
// 首页卡片布局：管理卡片（account/game/performance/note/news）的排序。
//
// Home card layout: manages the ordering of cards
// (account/game/performance/note/news).
// ============================================================================

namespace CMCLauncher;

// 首页卡片布局：管理卡片（account/game/performance/note/news）的排序。
// Home card layout: manages the ordering of cards (account/game/performance/note/news).
public static class HomeCardLayout
{
    /// <summary>
    /// Moves the specified card to before/after the target card (to the end when target is null);
    /// creates a new card with default width 1 if it does not exist. Returns whether the layout changed.
    /// 把指定卡片移动到目标卡片之前/之后（target 为 null 时移到末尾）；
    /// 卡片不存在时按默认宽度 1 新建。返回布局是否发生变化。
    /// </summary>
    /// <param name="cards">The list of card placements to reorder.</param>
    /// <param name="id">The id of the card to move.</param>
    /// <param name="target">The id of the card to move relative to; null moves to the end.</param>
    /// <param name="after">If true, insert after the target; otherwise before.</param>
    /// <returns>True if the layout changed; false if the move was a no-op or invalid.</returns>
    public static bool Move(
        List<HomeCardPlacement> cards,
        string id,
        string? target = null,
        bool after = false
    )
    {
        // Rejects invalid card ids or a move onto itself.
        // 拒绝无效的卡片 id 或移动到自身。
        if (id is not ("account" or "game" or "performance" or "note" or "news") || id == target)
            return false;
        // Finds the current index of the card to move.
        // 查找要移动的卡片当前索引。
        var source = cards.FindIndex(c => c.Id == id);
        // If a target is specified but does not exist, the move is invalid.
        // 若指定了目标但目标不存在，则移动无效。
        if (target != null && !cards.Any(c => c.Id == target))
            return false;
        // Uses the existing card if found; otherwise creates a new one with default width 1.
        // 若找到已有卡片则使用之，否则按默认宽度 1 新建。
        var card = source >= 0 ? cards[source] : new HomeCardPlacement { Id = id, Width = 1 };
        // Captures the order before the move to detect whether it actually changed.
        // 记录移动前的顺序，用于检测是否实际发生变化。
        var before = cards.Select(c => c.Id).ToArray();
        if (source >= 0)
            cards.RemoveAt(source);
        // Computes the insertion index: end of list if no target, otherwise adjacent to the target.
        // 计算插入索引：无目标时插入末尾，否则插入目标相邻位置。
        var destination =
            target == null ? cards.Count : cards.FindIndex(c => c.Id == target) + (after ? 1 : 0);
        cards.Insert(destination, card);
        return !before.SequenceEqual(cards.Select(c => c.Id));
    }
}