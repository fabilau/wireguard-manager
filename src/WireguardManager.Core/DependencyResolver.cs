namespace WireguardManager.Core;

public static class DependencyResolver
{
    /// <summary>
    /// Computes the ordered list of tunnels that must be started before (and including) targetName.
    /// Throws InvalidOperationException on circular dependencies.
    /// </summary>
    public static List<string> ResolveStartOrder(
        string targetName,
        IReadOnlyDictionary<string, IReadOnlyList<string>> dependenciesByTunnel)
    {
        var order = new List<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new List<string>();

        void Dfs(string current)
        {
            if (visited.Contains(current)) return;
            if (!visiting.Add(current))
            {
                var cyclePath = string.Join(" → ", stack.SkipWhile(x => !string.Equals(x, current, StringComparison.OrdinalIgnoreCase)).Append(current));
                throw new InvalidOperationException($"Zyklische Tunnel-Abhängigkeit erkannt: {cyclePath}");
            }

            stack.Add(current);
            if (dependenciesByTunnel.TryGetValue(current, out var deps))
            {
                foreach (var dep in deps)
                {
                    if (!string.IsNullOrWhiteSpace(dep) && !string.Equals(dep, current, StringComparison.OrdinalIgnoreCase))
                        Dfs(dep);
                }
            }
            stack.RemoveAt(stack.Count - 1);
            visiting.Remove(current);
            visited.Add(current);
            order.Add(current);
        }

        Dfs(targetName);
        return order;
    }

    public static bool WouldCreateCycle(
        string targetName,
        IEnumerable<string> proposedDeps,
        IReadOnlyDictionary<string, IReadOnlyList<string>> currentDeps)
    {
        var map = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in currentDeps)
            map[kv.Key] = kv.Value;
        map[targetName] = proposedDeps.ToList();

        try
        {
            ResolveStartOrder(targetName, map);
            return false;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }
}
