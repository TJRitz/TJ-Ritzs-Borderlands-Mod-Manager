using TJModManager.Core.Catalog;
using TJModManager.Core.Games;

namespace TJModManager.Core.Dependencies;

/// <summary>Result of resolving a mod's dependency closure.</summary>
public sealed record DependencyResolution(
    IReadOnlyList<ModEntry> InstallOrder,
    IReadOnlyList<string> MissingDependencyIds,
    IReadOnlyList<string> CycleWarnings);

/// <summary>
/// Resolves mod dependencies depth-first so dependencies install before the
/// mods that need them. Cycles and missing dependencies become warnings,
/// never hard failures (warn-only): the requested mod still installs.
/// </summary>
public static class DependencyResolver
{
    public static DependencyResolution Resolve(
        ModEntry root,
        Func<string, ModEntry?> lookup,
        GameId game)
    {
        var order = new List<ModEntry>();
        var missing = new List<string>();
        var cycles = new List<string>();
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // 1=visiting, 2=done

        void Visit(ModEntry mod, List<string> path)
        {
            if (state.TryGetValue(mod.Id, out var s))
            {
                if (s == 1)
                    cycles.Add($"Dependency cycle: {string.Join(" → ", path.Append(mod.Id))}. Installing anyway.");
                return;
            }
            state[mod.Id] = 1;
            path.Add(mod.Id);
            foreach (var depId in mod.DependencyIds)
            {
                var dep = lookup(depId);
                if (dep is null)
                {
                    if (!missing.Contains(depId, StringComparer.OrdinalIgnoreCase))
                        missing.Add(depId);
                    continue;
                }
                if (!dep.Supports(game))
                {
                    if (!missing.Contains(depId, StringComparer.OrdinalIgnoreCase))
                        missing.Add(depId);
                    continue;
                }
                Visit(dep, path);
            }
            path.RemoveAt(path.Count - 1);
            state[mod.Id] = 2;
            order.Add(mod);
        }

        Visit(root, new List<string>());
        return new DependencyResolution(order, missing, cycles);
    }
}
