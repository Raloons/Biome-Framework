namespace BiomeFramework.Playable;

// addAfter inserts: only call it on the actual current tail.
internal static class GraphAssembly
{
    public static T Build<T>(GraphPlan.Plan plan, Func<T> start, Func<string, string, T> room, Func<T> exit, Action<T, T> addAfter) where T : class
    {
        if (plan.MainChain.Length == 0 || plan.MainChain.Distinct().Count() != plan.MainChain.Length)
            throw new InvalidOperationException("a run is one chain of different rooms");
        var root = start();
        var tail = root;
        foreach (var id in plan.MainChain)
        {
            var next = room(id, "biome-" + id);
            addAfter(next, tail);
            tail = next;
        }
        addAfter(exit(), tail);
        return root;
    }
}
