using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ArrivalMeetings;

internal sealed class TravelDestination
{
    internal string Zone = "", OwnerLabel = "";
    internal HashSet<NPCName> Owners = new();
    internal bool PlayerOwned;
    internal List<Vector2Int> Tiles = new();
    private HashSet<Vector2Int>? tileSet;
    internal bool Contains(Vector2Int tile) => (tileSet ??= new HashSet<Vector2Int>(Tiles)).Contains(tile) &&
        MapZone.GetPositionZoneName(tile) == Zone;
}

internal static class TravelLocations
{
    private static readonly System.Reflection.FieldInfo Registry = AccessTools.Field(typeof(MapZone), "registered");

    // A named-property transfer can override a vanilla plot. That mod also treats
    // holding keys as access, which need not mean the player owns the building.
    private delegate bool TryOwners(Vector2Int position, out NPCName[] owners);
    private static readonly TryOwners? NamedOwners;
    private static readonly Func<Vector2Int, bool>? NamedPlayer;

    static TravelLocations()
    {
        if (!BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("Saelac.Silverpine.NamedNPCProperty")) return;
        try
        {
            var type = System.Type.GetType("NamedNPCProperty.PropertyController, NamedNPCProperty", true);
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
            var owners = type!.GetMethod("TryOwners", flags, null, new[] { typeof(Vector2Int), typeof(NPCName[]).MakeByRefType() }, null);
            var player = type.GetMethod("PlayerOwns", flags, null, new[] { typeof(Vector2Int) }, null);
            if (owners == null || player == null) throw new MissingMethodException("Named property lookup methods unavailable.");
            var lookup = (TryOwners)Delegate.CreateDelegate(typeof(TryOwners), owners);
            NamedPlayer = (Func<Vector2Int, bool>)Delegate.CreateDelegate(typeof(Func<Vector2Int, bool>), player);
            NamedOwners = lookup;
        }
        catch (Exception ex) { Plugin.Log.LogWarning("Using native property bounds. NamedNPCProperty lookup failed: " + ex); }
    }

    // Index the active bounds once per menu. Large bounds use a fallback list
    // so an unusually large custom plot cannot force an unbounded allocation.
    private sealed class PlotIndex
    {
        private readonly Dictionary<(int x, int y), List<Plot>> buckets = new();
        private readonly List<Plot> large = new();
        private readonly HashSet<NPCName> owners = new();

        internal PlotIndex()
        {
            // The optional property mod rebuilds its generated plots lazily.
            if (NamedOwners != null) NamedOwners(Player.Instance.transform.GetVector2IntPosition(), out _);
            foreach (var plot in Plot.allPlots)
            {
                if (plot == null || !plot.gameObject.activeInHierarchy || plot.owners == null) continue;
                var b = plot.bounds;
                if (b.xMin >= b.xMax || b.yMin >= b.yMax) continue;
                int left = b.xMin >> 4, right = (b.xMax - 1) >> 4;
                int bottom = b.yMin >> 4, top = (b.yMax - 1) >> 4;
                if ((long)(right - left + 1) * (top - bottom + 1) > 256) { large.Add(plot); continue; }
                for (int x = left; x <= right; x++)
                    for (int y = bottom; y <= top; y++)
                    {
                        if (!buckets.TryGetValue((x, y), out var list)) buckets.Add((x, y), list = new());
                        list.Add(plot);
                    }
            }
        }

        internal bool OwnersAt(Vector2Int tile, out HashSet<NPCName> result)
        {
            result = owners;
            owners.Clear();
            if (NamedOwners != null && NamedPlayer != null && NamedOwners(tile, out var managed))
            {
                foreach (var id in managed) if (id != NPCName.None) owners.Add(id);
                return NamedPlayer(tile);
            }
            var point = new Vector3Int(tile.x, tile.y, 0);
            bool player = Collect(large, point);
            if (buckets.TryGetValue((tile.x >> 4, tile.y >> 4), out var plots)) player |= Collect(plots, point);
            return player;
        }

        private bool Collect(List<Plot> plots, Vector3Int point)
        {
            bool player = false;
            foreach (var plot in plots)
            {
                if (!plot.bounds.Contains(point)) continue;
                foreach (var id in plot.owners)
                {
                    if (WorldInfoManager.Instance.ownedPlots.Contains(id)) player = true;
                    if (id != NPCName.None) owners.Add(id);
                }
            }
            return player;
        }
    }

    internal static List<TravelDestination> Snapshot()
    {
        // The public enumeration is faction-filtered. Read each live named tile once.
        var registered = Registry.GetValue(null) as Dictionary<Vector2Int, MapZone>;
        if (registered == null || registered.Count == 0) return new();
        var plots = new PlotIndex();
        var groups = new Dictionary<string, List<TravelDestination>>(StringComparer.Ordinal);
        foreach (var entry in registered)
        {
            MapZone zone = entry.Value;
            if (zone == null || !zone.isActiveAndEnabled || string.IsNullOrWhiteSpace(zone.zoneName) || zone.zoneName == "Outside") continue;
            bool playerOwned = plots.OwnersAt(entry.Key, out var owners);
            if (!groups.TryGetValue(zone.zoneName, out var rooms)) groups.Add(zone.zoneName, rooms = new());
            TravelDestination? destination = null;
            foreach (var room in rooms)
                if (room.PlayerOwned == playerOwned && room.Owners.SetEquals(owners)) { destination = room; break; }
            if (destination == null)
            {
                string label = playerOwned ? "Player property (" + Player.Instance.playerName + ")" :
                    owners.Count == 0 ? "Public / unowned" :
                    string.Join(" & ", owners.Select(NameOf).OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
                destination = new TravelDestination { Zone = zone.zoneName, OwnerLabel = label, Owners = new(owners), PlayerOwned = playerOwned };
                rooms.Add(destination);
            }
            destination.Tiles.Add(entry.Key);
        }
        return groups.Values.SelectMany(rooms => rooms).OrderBy(d => d.OwnerLabel, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.Zone, StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static bool StillValid(TravelDestination destination, IEnumerable<Vector2Int> positions)
    {
        var registered = Registry.GetValue(null) as Dictionary<Vector2Int, MapZone>;
        if (registered == null) return false;
        var plots = new PlotIndex();
        foreach (var tile in positions.Distinct())
            if (!registered.TryGetValue(tile, out var zone) || zone == null || !zone.isActiveAndEnabled ||
                zone.zoneName != destination.Zone || !SafeTile(tile, destination.Zone) ||
                plots.OwnersAt(tile, out var owners) != destination.PlayerOwned || !destination.Owners.SetEquals(owners)) return false;
        return true;
    }

    private static string NameOf(NPCName name) => NeuralNPC.neuralNPCs.TryGetValue(name, out var npc) && MeetingController.HasName(npc)
        ? npc.GetFinalName() : name.ToString();

    internal static bool SafeTile(Vector2Int tile, string zone) => MapZone.GetPositionZoneName(tile) == zone &&
        Turfs.IsValidTurf(tile) && !HasBlockingScenery(tile) &&
        Turfs.GetTurfComponent<IPseudoBumpHandler>(tile) == null;

    private static bool HasBlockingScenery(Vector2Int tile) =>
        TurfCollider.TryGetImpassableColliders(tile, out var colliders) &&
        colliders.Any(c => c.GetComponent<Player>() == null && c.GetComponent<NeuralNPC>() == null);

    internal static IEnumerable<Vector2Int> MeetingTiles(Vector2Int at, string zone)
    {
        for (int x = at.x - 1; x <= at.x + 1; x++)
            for (int y = at.y - 1; y <= at.y + 1; y++)
            {
                var tile = new Vector2Int(x, y);
                if (SafeTile(tile, zone)) yield return tile;
            }
    }

    // Keep the party in one connected area. Use separate tiles when available, then share them.
    internal static List<Vector2Int> Formation(IEnumerable<Vector2Int> safeTiles, int count)
    {
        if (count <= 0) return new();
        var remaining = new HashSet<Vector2Int>(safeTiles);
        // Iterate a stable copy of the seeds only once, even for scattered floor tiles.
        var largest = new List<Vector2Int>();
        var component = new List<Vector2Int>();
        Vector2Int best = default;
        foreach (var seed in remaining.ToArray())
        {
            if (!remaining.Remove(seed)) continue;
            component.Clear();
            component.Add(seed);
            var min = seed;
            for (int i = 0; i < component.Count; i++)
            {
                var point = component[i];
                if (Before(point, min)) min = point;
                Expand(point, remaining, component);
            }
            if (component.Count > largest.Count || (component.Count == largest.Count && Before(min, best)))
            {
                best = min;
                (component, largest) = (largest, component);
            }
        }
        if (largest.Count == 0) return new();
        double centerX = largest.Average(p => p.x), centerY = largest.Average(p => p.y);
        var center = best;
        double distance = double.MaxValue;
        foreach (var p in largest)
        {
            double d = Math.Abs(p.x - centerX) + Math.Abs(p.y - centerY);
            if (d < distance || (d == distance && Before(p, center))) { distance = d; center = p; }
        }
        remaining.UnionWith(largest);
        remaining.Remove(center);
        var result = new List<Vector2Int>(count) { center };
        for (int i = 0; i < result.Count && result.Count < count; i++) Expand(result[i], remaining, result);
        if (result.Count > count) result.RemoveRange(count, result.Count - count);
        int distinctCount = result.Count;
        while (result.Count < count) result.Add(result[result.Count % distinctCount]);
        return result;
    }

    private static bool Before(Vector2Int a, Vector2Int b) => a.x < b.x || (a.x == b.x && a.y < b.y);

    private static void Expand(Vector2Int p, HashSet<Vector2Int> remaining, List<Vector2Int> queue)
    {
        void Visit(Vector2Int neighbor) { if (remaining.Remove(neighbor)) queue.Add(neighbor); }
        Visit(new(p.x - 1, p.y)); Visit(new(p.x + 1, p.y));
        Visit(new(p.x, p.y - 1)); Visit(new(p.x, p.y + 1));
    }
}
