namespace TndFinder.Core.Layout;

/// <summary>組の中の 1 つの位置 (スロット): 表示する要素と、それを表示している表示の番号。</summary>
/// <param name="Item">表示する要素 (ペインの ViewModel)。</param>
/// <param name="Handle">
/// 表示の番号 (呼び出し側が振る。判定の関数は番号を作らない)。<see cref="ViewSetPlanner.Plan"/> への入力では必ず値がある。
/// 出力の <see cref="ViewSetPlan.Sets"/> では、これから作る表示 (<see cref="ViewSetPlan.Creations"/>) の位置だけ null。
/// </param>
public readonly record struct ViewSlot(object Item, int? Handle);

/// <summary>組 = 1 つの親タブ (グループ) のペインの表示の集まり。位置の順に並ぶ。</summary>
/// <param name="Key">組のキー (親タブのペインの並び。比較子で比べる)。</param>
/// <param name="Slots">位置ごとの要素と表示。</param>
public sealed record ViewSet(object Key, IReadOnlyList<ViewSlot> Slots);

/// <summary>切り替え先の組の <paramref name="Slot"/> 番目に、<paramref name="Item"/> を表示する表示を新しく作る。</summary>
public readonly record struct ViewCreation(int Slot, object Item);

/// <summary>表示 <paramref name="Handle"/> の中身 (Content) を <paramref name="Item"/> に差し替える (つなぎ替え)。</summary>
public readonly record struct ViewRebinding(int Handle, object Item);

/// <summary>
/// <see cref="ViewSetPlanner.Plan"/> の結果。呼び出し側は、外す (<see cref="Releases"/>) → つなぎ替える (<see cref="Rebindings"/>) →
/// 作る (<see cref="Creations"/>) → 隠す・見せる、の順に当てはめ、作った表示の番号を <see cref="FillCreated"/> で入れた組の列を次の呼び出しへ渡す。
/// 見せる・隠すは、<see cref="Sets"/> の先頭の組の表示だけを見せ、ほかの組の表示を全部隠す、としても同じ結果になる。
/// </summary>
/// <param name="Sets">新しい組の列 (最後に見せた順。先頭が切り替え先の組 = いま見せる組)。</param>
/// <param name="ShownKey">見せる組のキー (= 切り替え先のキー。<see cref="Sets"/> の先頭)。</param>
/// <param name="HiddenKey">
/// 隠す組のキー。直前に見えていた組 (入力の先頭) が結果にも残っていて、切り替え先でないときだけ。直前の組を外したとき、
/// つなぎ替えで切り替え先にしたとき、切り替えが無いときは null。
/// </param>
/// <param name="Creations">切り替え先の組に新しく作る表示 (位置の順)。</param>
/// <param name="Rebindings">中身を差し替える表示 (切り替え先の組の位置の順)。</param>
/// <param name="Releases">外す表示の番号 (どの組からも外れた表示。順に意味は無い)。</param>
public sealed record ViewSetPlan(
    IReadOnlyList<ViewSet> Sets,
    object ShownKey,
    object? HiddenKey,
    IReadOnlyList<ViewCreation> Creations,
    IReadOnlyList<ViewRebinding> Rebindings,
    IReadOnlyList<int> Releases)
{
    /// <summary>
    /// <see cref="Creations"/> を順に <paramref name="createView"/> で作らせ、返った番号を入れた組の列 (次の <see cref="ViewSetPlanner.Plan"/> の入力) を返す。
    /// </summary>
    public IReadOnlyList<ViewSet> FillCreated(Func<ViewCreation, int> createView)
    {
        ArgumentNullException.ThrowIfNull(createView);
        if (Creations.Count == 0)
        {
            return Sets;
        }
        var target = Sets[0];
        var slots = target.Slots.ToArray();
        foreach (var creation in Creations)
        {
            slots[creation.Slot] = new ViewSlot(creation.Item, createView(creation));
        }
        var result = Sets.ToArray();
        result[0] = target with { Slots = slots };
        return result;
    }
}

/// <summary><see cref="ViewSetPlanner.Prune"/> の結果。呼び出し側は <see cref="Releases"/> の表示を外し、<see cref="Sets"/> を次の呼び出しへ渡す。</summary>
/// <param name="Sets">残る組 (最後に見せた順のまま。表示が 0 になった組は入らない)。</param>
/// <param name="Releases">外す表示の番号 (順に意味は無い)。</param>
public sealed record ViewSetPrune(IReadOnlyList<ViewSet> Sets, IReadOnlyList<int> Releases);

/// <summary>
/// ペインの表示を最近使った親タブの分だけ残すときの判定 (feedback-2 H02、設計書 2026-11-12-group-view-cache-design.md 3.1・3.2)。WPF に依らない。
/// どの組を見せる・隠すか、どの表示を新しく作る・つなぎ替える・外すかを、この 1 か所で決める (呼び出し側は結果を当てはめるだけ)。
/// </summary>
public static class ViewSetPlanner
{
    /// <summary>
    /// 切り替え先 (<paramref name="targetKey"/> と、その位置ごとの要素 <paramref name="targetItems"/>) を見せるための計画を返す。
    /// 切り替えが無くても (生きている要素が変わっただけ)、今の組をそのまま切り替え先として渡せば、外す表示だけが返る。
    /// 規則 (上から順に当てはめる):
    /// <list type="number">
    /// <item>どの組でも、生きていない要素 (<paramref name="liveItems"/> にも <paramref name="targetItems"/> にも無い) の表示は外す
    /// (消えたペインの表示はつなぎ替えに使わない。設計書 3.2)。</item>
    /// <item>切り替え先のキーの組がある → その組を使う。要素が一致する表示はそのまま (並びが変わっても、表示は自分の要素について行く)。
    /// 一致しない表示を、位置の順に、表示の無い要素へつなぎ替える。足りない分は作り、余った表示は外す。</item>
    /// <item>無い場合、ほかの組の数が <paramref name="limit"/> より少なければ、新しい組を作る (全部の要素を新しく作る)。</item>
    /// <item>無い場合、いちばん長く見せていない組を切り替え先の組にする: 位置ごとにつなぎ替え (要素が同じ位置はそのまま)、足りない分は作り、余りは外す。</item>
    /// <item>切り替え先でない組から、切り替え先が表示する要素の表示を外す (1 つの要素を表示する組は 1 つだけ)。表示が 0 になった組は残さない。</item>
    /// <item>組の数が <paramref name="limit"/> を超えていたら、いちばん長く見せていない組から外す (上限は動いている間に変えない前提。入力の保険)。</item>
    /// <item>切り替え先の組を「最後に見せた」(先頭) にする。直前に見えていた組 (入力の先頭) が残っていて切り替え先でなければ隠す。</item>
    /// </list>
    /// 上限 1 で生きている親タブの間を切り替えると、規則 4 で「いま見えている唯一の組を位置ごとにつなぎ替える」になる
    /// (親タブの表示を 1 組だけ使い回す。この関数の結果としては 0.2.0 の SplitGrid.SyncItems の位置ごとのつなぎ替えと同じ)。
    /// ただし上限 1 でも 0.2.0 と同じ動きではない: 1 つの親タブの中でペインの並びが変わったときは規則 2 で表示が要素について行き、
    /// 消えたペインの表示は規則 1 で外して作り直す (つなぎ替えない)。一覧の列の使い回し・隠れたときの後始末は呼び出し側の View の変更で、上限に依らない。
    /// 同じ要素が切り替え先に 2 回あれば、それぞれに表示を持たせる (SyncItems と同じ)。
    /// </summary>
    /// <param name="sets">
    /// 持っている組 (最後に見せた順。先頭がいま見えている組)。キーは重ならず、表示の番号はどれも値があり重ならないこと。
    /// 同じ要素は 2 つの組に入っていないこと (この関数の結果は規則 5 でそうなっている。ふつうの流れでは作られない入力。1 つの組の中で 2 回は良い)。
    /// 破っていれば <see cref="InvalidOperationException"/> (Task 5 F11、最終レビュー B の FB3。直さずに使うと、隠れた 2 つの組が同じペインを表示し続ける)。
    /// </param>
    /// <param name="targetKey">切り替え先の組のキー。</param>
    /// <param name="targetItems">切り替え先の位置ごとの要素。</param>
    /// <param name="liveItems">生きている要素の全体 (全部の親タブのペイン)。<paramref name="targetItems"/> はここに無くても生きているとみなす。</param>
    /// <param name="limit">残す組の数の上限 (1 以上)。</param>
    /// <param name="comparer">キーと要素の比較子。省略時は同一性 (<see cref="ReferenceEqualityComparer"/>)。</param>
    public static ViewSetPlan Plan(
        IReadOnlyList<ViewSet> sets,
        object targetKey,
        IReadOnlyList<object> targetItems,
        IEnumerable<object> liveItems,
        int limit,
        IEqualityComparer<object>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(sets);
        ArgumentNullException.ThrowIfNull(targetKey);
        ArgumentNullException.ThrowIfNull(targetItems);
        ArgumentNullException.ThrowIfNull(liveItems);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        comparer ??= ReferenceEqualityComparer.Instance;
        Validate(sets, comparer);

        var live = new HashSet<object>(liveItems, comparer);
        live.UnionWith(targetItems);
        var releases = new List<int>();

        // 規則 1: 生きていない要素の表示を外す
        var work = new List<WorkSet>(sets.Count);
        foreach (var set in sets)
        {
            var views = new List<(object Item, int Handle)>(set.Slots.Count);
            foreach (var slot in set.Slots)
            {
                if (live.Contains(slot.Item))
                {
                    views.Add((slot.Item, slot.Handle!.Value));
                }
                else
                {
                    releases.Add(slot.Handle!.Value);
                }
            }
            work.Add(new WorkSet(set.Key, views));
        }

        // 規則 2〜4: 切り替え先の組を決めて、位置ごとの表示を割り当てる
        var targetSet = work.FirstOrDefault(w => comparer.Equals(w.Key, targetKey));
        var others = work.Where(w => !ReferenceEquals(w, targetSet) && w.Views.Count > 0).ToList();
        var slots = new int?[targetItems.Count];
        var rebindings = new List<ViewRebinding>();
        if (targetSet is not null)
        {
            MatchByItem(targetSet.Views, targetItems, slots, rebindings, releases, comparer);
        }
        else if (others.Count < limit)
        {
            // 新しい組: 全部の位置を作る (slots は null のまま)
        }
        else
        {
            var oldest = others[^1];
            others.RemoveAt(others.Count - 1);
            MatchByPosition(oldest.Views, targetItems, slots, rebindings, releases, comparer);
        }

        // 規則 5: 切り替え先が表示する要素を、ほかの組から外す。表示が 0 になった組は残さない
        var shown = new HashSet<object>(targetItems, comparer);
        foreach (var other in others)
        {
            other.Views.RemoveAll(v =>
            {
                if (!shown.Contains(v.Item))
                {
                    return false;
                }
                releases.Add(v.Handle);
                return true;
            });
        }
        others.RemoveAll(o => o.Views.Count == 0);

        // 規則 6: 上限を超える分を、いちばん長く見せていない組から外す
        while (others.Count > limit - 1)
        {
            releases.AddRange(others[^1].Views.Select(v => v.Handle));
            others.RemoveAt(others.Count - 1);
        }

        // 規則 7: 切り替え先を先頭に。直前に見えていた組が残っていれば隠す
        var targetSlots = new ViewSlot[targetItems.Count];
        var creations = new List<ViewCreation>();
        for (var i = 0; i < targetItems.Count; i++)
        {
            targetSlots[i] = new ViewSlot(targetItems[i], slots[i]);
            if (slots[i] is null)
            {
                creations.Add(new ViewCreation(i, targetItems[i]));
            }
        }
        var result = new List<ViewSet>(others.Count + 1) { new ViewSet(targetKey, targetSlots) };
        result.AddRange(others.Select(o => new ViewSet(o.Key, o.Views.Select(v => new ViewSlot(v.Item, v.Handle)).ToArray())));

        object? hidden = null;
        if (sets.Count > 0 && !comparer.Equals(sets[0].Key, targetKey) && others.Any(o => comparer.Equals(o.Key, sets[0].Key)))
        {
            hidden = sets[0].Key;
        }

        return new ViewSetPlan(result, targetKey, hidden, creations, rebindings, releases);
    }

    /// <summary>
    /// 切り替え先が無いとき (SplitGrid の ItemsSource が null: 作業場の置き換えの途中・終了時) に、生きている要素が変わったときの計画。
    /// <see cref="Plan"/> の規則 1 だけを当てはめる: どの組でも、生きていない要素 (<paramref name="liveItems"/> に無い) の表示を外し、
    /// 表示が 0 になった組は残さない。組の順 (最後に見せた順) と、残る表示の位置の順は変えない。見せる・隠すは決めない (呼び出し側が全部を隠したまま)。
    /// </summary>
    /// <param name="sets">持っている組 (<see cref="Plan"/> と同じ条件)。</param>
    /// <param name="liveItems">生きている要素の全体。</param>
    /// <param name="comparer">要素の比較子。省略時は同一性。</param>
    public static ViewSetPrune Prune(IReadOnlyList<ViewSet> sets, IEnumerable<object> liveItems, IEqualityComparer<object>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(sets);
        ArgumentNullException.ThrowIfNull(liveItems);
        comparer ??= ReferenceEqualityComparer.Instance;
        Validate(sets, comparer);
        var live = new HashSet<object>(liveItems, comparer);
        var releases = new List<int>();
        var result = new List<ViewSet>(sets.Count);
        foreach (var set in sets)
        {
            var slots = new List<ViewSlot>(set.Slots.Count);
            foreach (var slot in set.Slots)
            {
                if (live.Contains(slot.Item))
                {
                    slots.Add(slot);
                }
                else
                {
                    releases.Add(slot.Handle!.Value);
                }
            }
            if (slots.Count > 0)
            {
                result.Add(slots.Count == set.Slots.Count ? set : set with { Slots = slots });
            }
        }
        return new ViewSetPrune(result, releases);
    }

    /// <summary>
    /// 切り替え先の組の中の突き合わせ: 要素が一致する表示はその要素の位置へ (1 つの表示は 1 つの位置だけ)。残りの表示を位置の順に、
    /// 表示の無い位置へつなぎ替える。それでも余った表示は外す。
    /// </summary>
    private static void MatchByItem(
        List<(object Item, int Handle)> views, IReadOnlyList<object> items, int?[] slots,
        List<ViewRebinding> rebindings, List<int> releases, IEqualityComparer<object> comparer)
    {
        var used = new bool[views.Count];
        for (var i = 0; i < items.Count; i++)
        {
            for (var j = 0; j < views.Count; j++)
            {
                if (!used[j] && comparer.Equals(views[j].Item, items[i]))
                {
                    used[j] = true;
                    slots[i] = views[j].Handle;
                    break;
                }
            }
        }

        var leftover = new Queue<int>(views.Where((_, j) => !used[j]).Select(v => v.Handle));
        for (var i = 0; i < items.Count && leftover.Count > 0; i++)
        {
            if (slots[i] is null)
            {
                var handle = leftover.Dequeue();
                slots[i] = handle;
                rebindings.Add(new ViewRebinding(handle, items[i]));
            }
        }
        releases.AddRange(leftover);
    }

    /// <summary>
    /// ほかの組を切り替え先にするときの割り当て (今の SplitGrid.SyncItems と同じ): 位置 i の表示を位置 i の要素へ。
    /// 要素が同じならそのまま、違えばつなぎ替え。表示が足りない位置は作る (null のまま)、余った表示は外す。
    /// </summary>
    private static void MatchByPosition(
        List<(object Item, int Handle)> views, IReadOnlyList<object> items, int?[] slots,
        List<ViewRebinding> rebindings, List<int> releases, IEqualityComparer<object> comparer)
    {
        for (var i = 0; i < views.Count; i++)
        {
            if (i >= items.Count)
            {
                releases.Add(views[i].Handle);
                continue;
            }
            slots[i] = views[i].Handle;
            if (!comparer.Equals(views[i].Item, items[i]))
            {
                rebindings.Add(new ViewRebinding(views[i].Handle, items[i]));
            }
        }
    }

    /// <summary>
    /// 入力の組が前提を満たすか。満たさなければ <see cref="InvalidOperationException"/> (最終レビュー B の FB3: 呼び出し側の誤りではなく、組の持ち主の状態が
    /// 壊れている。UI の入口の Guard が「古い対象への操作」(ArgumentException) として飲み込まず、上へ出して記録する。F10 の裁定)。
    /// </summary>
    private static void Validate(IReadOnlyList<ViewSet> sets, IEqualityComparer<object> comparer)
    {
        var keys = new HashSet<object>(comparer);
        var handles = new HashSet<int>();
        // 要素 → 入っている組 (Task 5 F11: 同じ要素が 2 つの組に入っている入力は前提の外。1 つの組の中で 2 回は良い)
        var owners = new Dictionary<object, object>(comparer);
        foreach (var set in sets)
        {
            if (!keys.Add(set.Key))
            {
                throw new InvalidOperationException($"組のキーが重なっている ({set.Key})");
            }
            foreach (var slot in set.Slots)
            {
                if (owners.TryGetValue(slot.Item, out var owner) && !comparer.Equals(owner, set.Key))
                {
                    throw new InvalidOperationException($"同じ要素が 2 つの組に入っている (要素 {slot.Item}、組 {owner} と {set.Key})");
                }
                owners[slot.Item] = set.Key;
                if (slot.Handle is not int handle)
                {
                    throw new InvalidOperationException($"表示の番号が無い位置がある (組 {set.Key}、要素 {slot.Item})");
                }
                if (!handles.Add(handle))
                {
                    throw new InvalidOperationException($"表示の番号が重なっている ({handle})");
                }
            }
        }
    }

    /// <summary>計画の途中の組 (表示は生きている要素の分だけ)。</summary>
    private sealed class WorkSet(object key, List<(object Item, int Handle)> views)
    {
        public object Key { get; } = key;

        public List<(object Item, int Handle)> Views { get; } = views;
    }
}
