namespace TestPlatform;

public sealed class FlowSectionMap
{
    public int[] Depths { get; init; } = [];
    public Dictionary<int, int> BlockEnd { get; } = [];
    public Dictionary<int, int> BlockStart { get; } = [];
    public Dictionary<int, int> NextBranch { get; } = [];
    public Dictionary<int, List<int>> Cases { get; } = [];
    public Dictionary<int, int> DefaultCase { get; } = [];
    public Dictionary<int, int> BreakTarget { get; } = [];
    public Dictionary<int, int> ContinueTarget { get; } = [];
    public Dictionary<int, int> GotoTarget { get; } = [];
}

public static class FlowGraph
{
    public const int DefaultMaxIterations = 10_000;
    public const int MaxAllowedIterations = 1_000_000;

    public static bool IsBlockOpener(FlowKind kind) => kind is FlowKind.If or FlowKind.Select
        or FlowKind.For or FlowKind.ForEach or FlowKind.While or FlowKind.DoWhile or FlowKind.SweepLoop;

    public static bool IsLoop(FlowKind kind) => kind is FlowKind.For or FlowKind.ForEach
        or FlowKind.While or FlowKind.DoWhile or FlowKind.SweepLoop;

    public static bool IsStructuralMidOrEnd(FlowKind kind) => kind is FlowKind.Else or FlowKind.ElseIf
        or FlowKind.Case or FlowKind.End;

    sealed class OpenFrame
    {
        public int Index;
        public FlowKind Kind;
        public int LastBranch;
        public bool HasElse;
        public bool HasCase;
    }

    public static FlowSectionMap Build(IReadOnlyList<StepDefinition> steps)
    {
        var depths = new int[steps.Count];
        var map = new FlowSectionMap { Depths = depths };
        var idToIndex = new Dictionary<string, int>(steps.Count);
        for (int i = 0; i < steps.Count; i++) idToIndex[steps[i].Id] = i;

        var stack = new Stack<OpenFrame>();
        var enclosingGuarded = new HashSet<int>[steps.Count];

        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            int depth = stack.Count;
            if (stack.Count > 0 && stack.Peek().Kind == FlowKind.Select && stack.Peek().HasCase)
                depth++;

            if (s.Type != StepType.FlowControl)
            {
                if (stack.Count > 0 && stack.Peek().Kind == FlowKind.Select && !stack.Peek().HasCase)
                    throw new InvalidDataException($"Select 与首个 Case 之间不允许存在步骤: {s.Name}");
                depths[i] = depth;
                enclosingGuarded[i] = CaptureGuarded(stack);
                continue;
            }

            var f = s.Flow ?? throw new InvalidDataException($"FlowControl 步骤缺少 flow 配置: {s.Name}");
            if (f.MaxIterations is < 1 or > MaxAllowedIterations)
                throw new InvalidDataException($"最大迭代/跳转次数超出范围 (1..{MaxAllowedIterations}): {s.Name}");
            if (IsStructuralMidOrEnd(f.Kind) && !s.Enabled)
                throw new InvalidDataException($"结构步骤 {f.Kind} 不允许单独禁用: {s.Name}");

            ValidateFields(s, f);

            if (stack.Count > 0 && stack.Peek().Kind == FlowKind.Select && !stack.Peek().HasCase
                && f.Kind is not (FlowKind.Case or FlowKind.End))
                throw new InvalidDataException($"Select 与首个 Case 之间不允许存在步骤: {s.Name}");

            switch (f.Kind)
            {
                case FlowKind.If:
                case FlowKind.Select:
                case FlowKind.For:
                case FlowKind.ForEach:
                case FlowKind.While:
                case FlowKind.DoWhile:
                case FlowKind.SweepLoop:
                    depths[i] = depth;
                    enclosingGuarded[i] = CaptureGuarded(stack);
                    if (f.Kind == FlowKind.Select) map.Cases[i] = [];
                    stack.Push(new OpenFrame { Index = i, Kind = f.Kind, LastBranch = i });
                    break;

                case FlowKind.ElseIf:
                case FlowKind.Else:
                {
                    if (stack.Count == 0 || stack.Peek().Kind != FlowKind.If)
                        throw new InvalidDataException($"{f.Kind} 缺少配对的 If: {s.Name}");
                    var top = stack.Peek();
                    if (top.HasElse)
                        throw new InvalidDataException($"Else 之后不能再出现 {f.Kind}: {s.Name}");
                    depths[i] = stack.Count - 1;
                    map.NextBranch[top.LastBranch] = i;
                    map.BlockStart[i] = top.Index;
                    top.LastBranch = i;
                    if (f.Kind == FlowKind.Else) top.HasElse = true;
                    enclosingGuarded[i] = CaptureGuarded(stack);
                    break;
                }

                case FlowKind.Case:
                {
                    if (stack.Count == 0 || stack.Peek().Kind != FlowKind.Select)
                        throw new InvalidDataException($"Case 缺少配对的 Select: {s.Name}");
                    var top = stack.Peek();
                    depths[i] = stack.Count;
                    map.BlockStart[i] = top.Index;
                    top.HasCase = true;
                    if (f.IsDefault == true)
                    {
                        if (!map.DefaultCase.TryAdd(top.Index, i))
                            throw new InvalidDataException($"Select 中只能有一个默认 Case: {s.Name}");
                    }
                    else
                    {
                        map.Cases[top.Index].Add(i);
                    }
                    enclosingGuarded[i] = CaptureGuarded(stack);
                    break;
                }

                case FlowKind.End:
                {
                    if (stack.Count == 0)
                        throw new InvalidDataException($"多余的 End 步骤: {s.Name}");
                    var top = stack.Pop();
                    depths[i] = stack.Count;
                    map.BlockEnd[top.Index] = i;
                    map.BlockStart[i] = top.Index;
                    if (top.Kind == FlowKind.If)
                    {
                        map.NextBranch[top.LastBranch] = i;
                        foreach (var kv in map.BlockStart.Where(kv => kv.Value == top.Index && kv.Key != i).ToList())
                            map.BlockEnd[kv.Key] = i;
                    }
                    else if (top.Kind == FlowKind.Select)
                    {
                        foreach (var c in map.Cases[top.Index]) map.BlockEnd[c] = i;
                        if (map.DefaultCase.TryGetValue(top.Index, out var def)) map.BlockEnd[def] = i;
                    }
                    enclosingGuarded[i] = CaptureGuarded(stack);
                    break;
                }

                case FlowKind.Break:
                {
                    depths[i] = depth;
                    enclosingGuarded[i] = CaptureGuarded(stack);
                    var target = stack.FirstOrDefault(fr => IsLoop(fr.Kind) || fr.Kind == FlowKind.Select)
                        ?? throw new InvalidDataException($"Break 必须位于循环或 Select 块内: {s.Name}");
                    map.BreakTarget[i] = target.Index;
                    break;
                }

                case FlowKind.Continue:
                {
                    depths[i] = depth;
                    enclosingGuarded[i] = CaptureGuarded(stack);
                    var target = stack.FirstOrDefault(fr => IsLoop(fr.Kind))
                        ?? throw new InvalidDataException($"Continue 必须位于循环块内: {s.Name}");
                    map.ContinueTarget[i] = target.Index;
                    break;
                }

                case FlowKind.Goto:
                    depths[i] = depth;
                    enclosingGuarded[i] = CaptureGuarded(stack);
                    break;
            }
        }

        if (stack.Count > 0)
        {
            var unclosed = steps[stack.Peek().Index];
            throw new InvalidDataException($"流程块缺少配对的 End: {unclosed.Name}");
        }

        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            if (s.Type == StepType.FlowControl && s.Flow!.Kind == FlowKind.Goto)
            {
                if (string.IsNullOrWhiteSpace(s.Target) || !idToIndex.TryGetValue(s.Target, out int targetIdx))
                    throw new InvalidDataException($"Goto 目标步骤不存在: {s.Name}");
                if (targetIdx == i)
                    throw new InvalidDataException($"Goto 不能跳转到自身: {s.Name}");
                if (!enclosingGuarded[targetIdx].IsSubsetOf(enclosingGuarded[i]))
                    throw new InvalidDataException($"Goto 不能跳入未激活的循环或 Select 块内部: {s.Name}");
                map.GotoTarget[i] = targetIdx;
            }
            if (s.OnFail == PostActionType.GotoStep && !string.IsNullOrWhiteSpace(s.OnFailTargetStepId)
                && idToIndex.TryGetValue(s.OnFailTargetStepId, out int failTargetIdx))
            {
                if (!enclosingGuarded[failTargetIdx].IsSubsetOf(enclosingGuarded[i]))
                    throw new InvalidDataException($"失败跳转不能跳入未激活的循环或 Select 块内部: {s.Name}");
            }
        }

        return map;
    }

    static HashSet<int> CaptureGuarded(Stack<OpenFrame> stack)
    {
        HashSet<int> set = [];
        foreach (var fr in stack)
            if (IsLoop(fr.Kind) || fr.Kind == FlowKind.Select)
                set.Add(fr.Index);
        return set;
    }

    static void ValidateFields(StepDefinition s, FlowSpec f)
    {
        void Require(string? value, string field)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new InvalidDataException($"{f.Kind} 步骤缺少 {field}: {s.Name}");
        }
        switch (f.Kind)
        {
            case FlowKind.If:
            case FlowKind.ElseIf:
            case FlowKind.While:
            case FlowKind.DoWhile:
            case FlowKind.Select:
                Require(f.Condition, "condition");
                break;
            case FlowKind.Case:
                if (f.IsDefault != true) Require(f.Condition, "condition");
                break;
            case FlowKind.For:
                Require(f.Condition, "condition");
                break;
            case FlowKind.ForEach:
                Require(f.CollectionExpression, "collectionExpression");
                Require(f.ItemVariable, "itemVariable");
                break;
            case FlowKind.SweepLoop:
                Require(f.Variable, "variable");
                Require(f.StartExpression, "startExpression");
                Require(f.StopExpression, "stopExpression");
                Require(f.StepExpression, "stepExpression");
                break;
            case FlowKind.Goto:
                Require(s.Target, "target");
                break;
        }
    }

    public static int[] ComputeDepths(IReadOnlyList<(StepType Type, FlowKind? Kind)> steps)
    {
        var depths = new int[steps.Count];
        var stack = new Stack<(FlowKind Kind, bool HasCase)>();
        for (int i = 0; i < steps.Count; i++)
        {
            var (type, kind) = steps[i];
            int current = stack.Count + (stack.Count > 0 && stack.Peek().Kind == FlowKind.Select && stack.Peek().HasCase ? 1 : 0);
            if (type != StepType.FlowControl || !kind.HasValue)
            {
                depths[i] = current;
                continue;
            }
            switch (kind.Value)
            {
                case FlowKind.If:
                case FlowKind.Select:
                case FlowKind.For:
                case FlowKind.ForEach:
                case FlowKind.While:
                case FlowKind.DoWhile:
                case FlowKind.SweepLoop:
                    depths[i] = current;
                    stack.Push((kind.Value, false));
                    break;
                case FlowKind.ElseIf:
                case FlowKind.Else:
                    depths[i] = Math.Max(0, stack.Count - 1);
                    break;
                case FlowKind.Case:
                    if (stack.Count > 0 && stack.Peek().Kind == FlowKind.Select)
                    {
                        var top = stack.Pop();
                        stack.Push((top.Kind, true));
                        depths[i] = stack.Count;
                    }
                    else depths[i] = current;
                    break;
                case FlowKind.End:
                    if (stack.Count > 0) stack.Pop();
                    depths[i] = stack.Count;
                    break;
                default:
                    depths[i] = current;
                    break;
            }
        }
        return depths;
    }
}
