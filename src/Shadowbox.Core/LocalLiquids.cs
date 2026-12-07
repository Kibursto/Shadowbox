namespace Shadowbox.Core;

/// <summary>Approximate water and lava propagation around the active chunks.</summary>
internal sealed class LocalLiquids
{
    private const string Water = "minecraft:water";
    private const string Lava = "minecraft:lava";
    private const int Budget = 512;
    private readonly Func<LocalCell, bool> _open;
    private readonly Dictionary<LocalCell, Liquid> _cells = new();
    private readonly Dictionary<(int X, int Z), Queue<LocalCell>> _queues = new();
    private readonly HashSet<LocalCell> _queued = new();
    private bool _dirty;

    private readonly record struct Liquid(string Kind, int Level, bool Fixed, Voxel? Original = null)
    {
        public double Height => Level >= 8 ? 1 : (8 - Level) / 9d;
    }

    public LocalLiquids(IReadOnlyList<SavedFluid> original, Func<LocalCell, bool> open)
    {
        _open = open;
        foreach (var fluid in original)
        {
            var block = fluid.Block;
            var cell = new LocalCell(block.X, block.Y, block.Z);
            _cells[cell] = new(fluid.Kind, fluid.Level, fluid.Level == 0 || block.Id != fluid.Kind ||
                fluid.Kind is not (Water or Lava), block);
        }
        foreach (var (cell, liquid) in _cells)
        {
            if (liquid.Kind is not (Water or Lava)) continue;
            if (!liquid.Fixed) Queue(cell);
            if (!liquid.Fixed || liquid.Level != 0 || !_open(cell)) continue;
            var below = cell.Offset(0, -1, 0);
            if (CanFall(below, liquid.Kind)) Queue(below);
            else
                foreach (var (x, z) in LocalSimulation.Neighbors)
                    Queue(cell.Offset(x, 0, z));
        }
    }

    public int Count => _cells.Count;
    public bool Contains(LocalCell cell) => _cells.ContainsKey(cell);
    public bool IsWater(LocalCell cell) => _cells.TryGetValue(cell, out var liquid) && liquid.Kind == Water;

    public void Advance(LocalCell center, int step)
    {
        var (x, z) = center.Chunk;
        var visible = _queues.Where(p => Math.Abs(p.Key.X - x) <= 3 && Math.Abs(p.Key.Z - z) <= 3 && p.Value.Count > 0)
            .OrderBy(p => p.Key.X).ThenBy(p => p.Key.Z).Select(p => p.Value).ToArray();
        if (visible.Length == 0) return;
        int perChunk = Math.Max(1, Budget / visible.Length);
        var changes = new List<(LocalCell Cell, Liquid? Value)>();
        var deferred = new List<LocalCell>();
        bool lavaTick = step % 4 == 0;
        foreach (var queue in visible)
        {
            int amount = Math.Min(queue.Count, perChunk);
            for (int i = 0; i < amount; i++)
            {
                var cell = queue.Dequeue();
                _queued.Remove(cell);
                var exists = _cells.TryGetValue(cell, out var old);
                if (exists && old.Fixed) continue;
                var update = Compute(cell, exists ? old.Kind : null);
                if (!lavaTick && (old.Kind == Lava || update?.Kind == Lava))
                {
                    deferred.Add(cell);
                    continue;
                }
                if (exists && update is { } next && old.Kind == next.Kind && old.Level == next.Level) continue;
                if (!exists && update is null) continue;
                changes.Add((cell, update));
            }
        }
        foreach (var cell in deferred) Queue(cell);
        foreach (var (cell, update) in changes)
        {
            if (update is { } liquid) _cells[cell] = liquid;
            else _cells.Remove(cell);
            Queue(cell.Offset(0, -1, 0));
            Queue(cell.Offset(0, 1, 0));
            foreach (var (dx, dz) in LocalSimulation.Neighbors) Queue(cell.Offset(dx, 0, dz));
        }
        _dirty |= changes.Count > 0;
    }

    private Liquid? Compute(LocalCell cell, string? oldKind)
    {
        if (!_open(cell)) return null;
        var top = cell.Offset(0, 1, 0);
        if (_cells.TryGetValue(top, out var above) && Flows(above, oldKind) && _open(top))
            return new(above.Kind, 8, false);

        Liquid? strongest = null;
        foreach (var (x, z) in LocalSimulation.Neighbors)
        {
            var adjacent = cell.Offset(x, 0, z);
            if (!_cells.TryGetValue(adjacent, out var other) || !Flows(other, oldKind) || !_open(adjacent)
                || CanFall(adjacent.Offset(0, -1, 0), other.Kind)) continue;
            int loss = other.Kind == Lava ? 2 : 1;
            int level = (other.Level >= 8 ? 0 : other.Level) + loss;
            if (level <= 7 && (strongest is null || level < strongest.Value.Level))
                strongest = new(other.Kind, level, false);
        }
        return strongest;
    }

    private static bool Flows(Liquid source, string? target) =>
        (source.Kind is Water or Lava) && (target is null || source.Kind == target);

    private bool CanFall(LocalCell cell, string kind) => _open(cell) &&
        (!_cells.TryGetValue(cell, out var below) || below.Kind == kind && !below.Fixed);

    private void Queue(LocalCell cell)
    {
        if ((_cells.TryGetValue(cell, out var existing) && existing.Fixed) || !_open(cell) || !_queued.Add(cell)) return;
        if (!_queues.TryGetValue(cell.Chunk, out var queue))
            _queues.Add(cell.Chunk, queue = new Queue<LocalCell>());
        queue.Enqueue(cell);
    }

    public IReadOnlyList<SavedFluid>? TakeVisibleChanges(int step)
    {
        // The renderer retains the old liquid mesh between batches.
        if (!_dirty || step % 8 != 0) return null;
        _dirty = false;
        var result = new List<SavedFluid>(_cells.Count);
        foreach (var (cell, liquid) in _cells)
        {
            double x = 0, z = 0;
            foreach (var (dx, dz) in LocalSimulation.Neighbors)
            {
                var neighbor = cell.Offset(dx, 0, dz);
                if (!_cells.TryGetValue(neighbor, out var next) || next.Kind != liquid.Kind) continue;
                var gradient = liquid.Height - next.Height;
                x += dx * gradient;
                z += dz * gradient;
            }
            var y = liquid.Level >= 8 ? -1d : 0;
            var norm = Math.Sqrt(x * x + y * y + z * z);
            var b = liquid.Original ?? new Voxel(cell.X, cell.Y, cell.Z, liquid.Kind);
            result.Add(norm > 0 ? new(b, liquid.Kind, liquid.Level, x / norm, y / norm, z / norm) :
                new(b, liquid.Kind, liquid.Level, 0, 0, 0));
        }
        return result;
    }
}
