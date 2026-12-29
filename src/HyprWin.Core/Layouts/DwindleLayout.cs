namespace HyprWin.Core.Layouts;

/// <summary>
/// Hyprland's dwindle: a binary tree where each new window splits the focused one in two.
/// A split runs across the longer side of its box, so directions alternate by themselves
/// and adapt when the box changes shape, unless <paramref name="preserveSplit"/> is set.
/// </summary>
public sealed class DwindleLayout(SplitDirection direction = SplitDirection.Auto, bool preserveSplit = false) : ILayout
{

    private sealed class Node
    {
        public Node? Parent, First, Second;
        public nint Window;
        public double Ratio = 0.5;
        public Rect Box;
        public int MinWidth, MinHeight;
        public bool SideBySide, Placed, Manual, Suspended;
    }

    private readonly Dictionary<nint, Node> _leaves = [];
    private Node? _root;

    public IEnumerable<nint> Windows => Leaves(_root).Select(n => n.Window);

    public Direction? Preselect { get; set; }

    public void Add(nint window, nint near) => Insert(window, near, null);

    // Restores, tab changes and workspace transfers must not consume the next launch direction.
    public void Open(nint window, nint near)
    {
        Insert(window, near, Preselect);
        Preselect = null;
    }

    private void Insert(nint window, nint near, Direction? side)
    {
        if (_leaves.ContainsKey(window)) return;
        var leaf = _leaves[window] = new Node { Window = window };
        if (_root is null)
        {
            _root = leaf;
            return;
        }

        var target = _leaves.TryGetValue(near, out var n) && n != leaf && !n.Suspended ? n
            : Leaves(_root).LastOrDefault(l => !l.Suspended) ?? Leaves(_root).Last();
        var split = new Node { First = target, Second = leaf };
        if (side is not null)
        {
            split.Manual = true;
            split.SideBySide = side is Direction.Left or Direction.Right;
            if (side is Direction.Left or Direction.Up) (split.First, split.Second) = (leaf, target);
        }
        Replace(target, split);
        target.Parent = leaf.Parent = split;
    }

    /// <summary>Reinsert this leaf on a chosen side, leaving the next launch direction intact.</summary>
    public bool MoveBeside(nint window, nint neighbor, Direction side)
    {
        if (window == neighbor || !_leaves.TryGetValue(window, out var leaf) || leaf.Suspended
            || !_leaves.TryGetValue(neighbor, out var target) || target.Suspended) return false;
        Remove(window);
        Insert(window, neighbor, side);
        return true;
    }

    public void Remove(nint window)
    {
        if (!_leaves.Remove(window, out var leaf)) return;
        if (leaf.Parent is not { } split)
        {
            _root = null;
            return;
        }
        Replace(split, split.First == leaf ? split.Second! : split.First!);
    }

    public void Suspend(nint window, bool suspended)
    {
        if (_leaves.TryGetValue(window, out var node)) node.Suspended = suspended;
    }

    public void ReplaceWindow(nint old, nint replacement)
    {
        if (_leaves.ContainsKey(replacement) || !_leaves.Remove(old, out var node)) return;
        node.Window = replacement;
        _leaves.Add(replacement, node);
    }

    public bool SwapSplit(nint window)
    {
        if (!_leaves.TryGetValue(window, out var node) || node.Parent is not { } split) return false;
        (split.First, split.Second) = (split.Second, split.First);
        split.Ratio = 1 - split.Ratio;
        return true;
    }

    public void Swap(nint a, nint b)
    {
        if (!_leaves.TryGetValue(a, out var na) || !_leaves.TryGetValue(b, out var nb)) return;
        (na.Window, nb.Window) = (b, a);
        (_leaves[a], _leaves[b]) = (nb, na);
    }

    /// <summary>Rotate just this pair and keep its direction until the split is removed.</summary>
    public bool ToggleSplit(nint window)
    {
        if (!_leaves.TryGetValue(window, out var node) || node.Parent is not { Placed: true } split) return false;
        split.Manual = true;
        split.SideBySide = !split.SideBySide;
        return true;
    }

    public bool MoveEdge(nint window, Direction edge, int delta)
    {
        if (!_leaves.TryGetValue(window, out var node)) return false;
        bool horizontal = edge is Direction.Left or Direction.Right;
        bool windowIsFirst = edge is Direction.Right or Direction.Down;

        // The edge belongs to the nearest split along that axis that has the window on the matching side.
        for (; node.Parent is { } split; node = split)
        {
            if (split.First!.Suspended || split.Second!.Suspended) continue;
            if (split.SideBySide != horizontal || (split.First == node) != windowIsFirst) continue;
            int extent = Math.Max(1, horizontal ? split.Box.Width : split.Box.Height);
            double pixel = 1.0 / Math.Max(2, extent);
            split.Ratio = Math.Clamp(split.Ratio + (double)delta / extent, pixel, 1 - pixel);
            return true;
        }
        return false;
    }

    public IReadOnlyList<(nint Window, Rect Box)> Arrange(Rect area) => Arrange(area, 1);

    public IReadOnlyList<(nint Window, Rect Box)> Arrange(Rect area, int minimum)
    {
        if (_root is null) return [];
        MarkSuspended(_root);
        Place(_root, area, false);
        // Measure the chosen split axes bottom-up. Reserve enough pixels for
        // both subtrees without modifying the user's ratios or rotating them.
        Measure(_root, minimum);
        Place(_root, area, true);
        return Leaves(_root).Where(n => !n.Suspended).Select(n => (n.Window, n.Box)).ToList();
    }

    private static bool MarkSuspended(Node node)
    {
        // Both branches must be visited after every resume, even if the first is visible.
        if (node.First is not null) node.Suspended = MarkSuspended(node.First) & MarkSuspended(node.Second!);
        return node.Suspended;
    }

    private static void Measure(Node node, int minimum)
    {
        if (node.Suspended) { node.MinWidth = node.MinHeight = 0; return; }
        if (node.First is not { } a) { node.MinWidth = node.MinHeight = minimum; return; }
        var b = node.Second!;
        Measure(a, minimum);
        Measure(b, minimum);
        node.MinWidth = node.SideBySide ? a.MinWidth + b.MinWidth : Math.Max(a.MinWidth, b.MinWidth);
        node.MinHeight = node.SideBySide ? Math.Max(a.MinHeight, b.MinHeight) : a.MinHeight + b.MinHeight;
    }

    private void Place(Node node, Rect box, bool constrained)
    {
        if (node.Suspended) return;
        node.Box = box;
        if (node.First is null) return;
        if (node.First.Suspended || node.Second!.Suspended)
        {
            Place(node.First.Suspended ? node.Second! : node.First, box, constrained);
            return;
        }
        if (!constrained && !node.Manual && (!node.Placed || !preserveSplit))
            node.SideBySide = direction == SplitDirection.Auto ? box.Width >= box.Height : direction == SplitDirection.Right;
        node.Placed = true;
        if (node.SideBySide)
        {
            int first = (int)Math.Round(box.Width * node.Ratio);
            if (constrained && node.MinWidth <= box.Width)
                first = Math.Clamp(first, node.First.MinWidth, box.Width - node.Second!.MinWidth);
            Place(node.First, box with { Width = first }, constrained);
            Place(node.Second!, box with { X = box.X + first, Width = box.Width - first }, constrained);
        }
        else
        {
            int first = (int)Math.Round(box.Height * node.Ratio);
            if (constrained && node.MinHeight <= box.Height)
                first = Math.Clamp(first, node.First.MinHeight, box.Height - node.Second!.MinHeight);
            Place(node.First, box with { Height = first }, constrained);
            Place(node.Second!, box with { Y = box.Y + first, Height = box.Height - first }, constrained);
        }
    }

    private void Replace(Node old, Node replacement)
    {
        replacement.Parent = old.Parent;
        if (old.Parent is not { } parent) _root = replacement;
        else if (parent.First == old) parent.First = replacement;
        else parent.Second = replacement;
    }

    public LayoutState Capture()
    {
        List<SplitState> splits = [];
        long Save(Node node)
        {
            if (node.First is null) return node.Window;
            long first = Save(node.First), second = Save(node.Second!);
            splits.Add(new(first, second, node.SideBySide, node.Manual, node.Ratio));
            return first;
        }
        if (_root is not null) Save(_root);
        return new(LayoutType.Dwindle, Windows.Select(w => (long)w).ToArray(), [.. splits]);
    }

    internal bool Restore(LayoutState state)
    {
        if (state.Splits is not { } splits || splits.Length != state.Order.Length - 1) return false;
        // Postorder pairs let us validate and rebuild the tree without following untrusted pointers.
        var roots = new Dictionary<long, (Node Node, int Depth)>();
        foreach (long id in state.Order)
        {
            var leaf = _leaves[(nint)id] = new Node { Window = (nint)id };
            roots.Add(id, (leaf, 1));
        }
        foreach (var s in splits)
        {
            if (s is null || !(s.Ratio is > 0 and < 1)
                || !roots.Remove(s.First, out var a) || !roots.Remove(s.Second, out var b)) return false;
            int depth = Math.Max(a.Depth, b.Depth) + 1;
            if (depth > 256) return false;
            var split = new Node
            {
                First = a.Node, Second = b.Node, Ratio = s.Ratio,
                SideBySide = s.SideBySide, Manual = s.Manual, Placed = true
            };
            a.Node.Parent = b.Node.Parent = split;
            roots.Add(s.First, (split, depth));
        }
        _root = roots.Single().Value.Node;
        return true;
    }

    private static IEnumerable<Node> Leaves(Node? node) =>
        node is null ? []
        : node.First is null ? [node]
        : Leaves(node.First).Concat(Leaves(node.Second));
}
