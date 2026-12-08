using System.Text.Json.Nodes;

namespace Shadowbox.Core;

/// <param name="StartBlocked">Nearby mobs whose saved position is not a place they can stand.</param>
/// <param name="Enclosed">Nearby mobs that can stand but have no reachable neighbour (pens, trading cells).</param>
public sealed record LocalSimulationFrame(long Tick, ObservedEntity[] Entities, int ActiveAnimals,
    int LiquidCells, IReadOnlyList<SavedFluid>? ChangedFluids, int StartBlocked = 0, int Enclosed = 0);

internal readonly record struct LocalCell(int X, int Y, int Z)
{
    public (int X, int Z) Chunk => (X >> 4, Z >> 4);
    public LocalCell Offset(int x, int y, int z) => new(X + x, Y + y, Z + z);
    public static LocalCell At(double x, double y, double z) => new((int)Math.Floor(x), (int)Math.Floor(y), (int)Math.Floor(z));
}

/// <summary>A read-only world preview with bounded, in-memory simulation near the viewer.</summary>
public sealed class LocalSimulation
{
    internal static readonly (int X, int Z)[] Neighbors = [(1, 0), (-1, 0), (0, 1), (0, -1)];
    private const double SecondsPerStep = .25;
    private const int BehaviorRadius = 48;
    private readonly SavedTerrain _terrain;
    private readonly HashSet<LocalCell> _fixtures;
    private readonly LocalLiquids _liquids;
    private readonly Animal[] _animals;
    private readonly Random _random;
    private int _step, _firstAnimal;
    private const int SearchesPerStep = 16;
    /// <summary>Vanilla step height and approximate jump height for walking mobs.</summary>
    private const double StepUp = .6, JumpUp = 1.25, MaxDrop = 3, Epsilon = 1e-6;
    private readonly Dictionary<Voxel, double> _tops = new(ReferenceEqualityComparer.Instance);

    private enum Stuck : byte { None, Start, Enclosed }

    private sealed class Animal(ObservedEntity state, int behavior, int wait)
    {
        public ObservedEntity State = state;
        public readonly int Behavior = behavior;
        public int Wait = wait;
        public Stuck Reason;
        public readonly Queue<(LocalCell Cell, double Feet)> Path = new();
    }

    public LocalSimulation(SavedWorldContents world, int? seed = null)
    {
        _terrain = world.Terrain;
        _random = seed is int n ? new Random(n) : new Random();
        _fixtures = (world.Scene.BlockEntities ?? []).Select(e => LocalCell.At(e.X, e.Y, e.Z)).ToHashSet();
        _liquids = new LocalLiquids(world.Fluids, OpenForLiquid);
        var entities = world.Scene.Entities ?? [];
        var passengers = new HashSet<string>();
        foreach (var entity in entities)
            if (entity.Data["Passengers"] is JsonArray list)
                foreach (var passenger in list.OfType<JsonObject>())
                    if (Uuid(passenger) is { } id) passengers.Add(id);
        var states = SavedActors(entities);
        _animals = entities.Select((entity, index) =>
        {
            var state = states[index];
            int kind = passengers.Contains(state.Uuid) || Flag(entity.Data, "NoAI") ||
                entity.Data.ContainsKey("SleepingX") ? 0 : Behavior(entity.Id);
            return new Animal(state, kind, _random.Next(0, 8));
        }).ToArray();
    }

    /// <summary>Saved entities as actor states: the identity, position and size the local simulation starts from.</summary>
    public static ObservedEntity[] SavedActors(IReadOnlyList<SceneEntity> entities) => entities.Select((entity, index) =>
    {
        var (width, height) = Dimensions(entity.Id);
        if (entity.Data["Age"] is JsonValue age && age.TryGetValue<int>(out var years) && years < 0)
        {
            width *= .5f;
            height *= .5f;
        }
        return new ObservedEntity(entity.Id, ActorId(entity, index), entity.X, entity.Y, entity.Z, entity.Yaw, entity.Pitch, width, height);
    }).ToArray();

    /// <summary>Stable actor id of a saved entity (its UUID), shared by the simulation and the viewer.</summary>
    public static string ActorId(SceneEntity entity, int index) => Uuid(entity.Data) ?? $"saved-{index}";

    /// <param name="radius">Mobs further than this from the focus stand still; a recording uses the whole selection.</param>
    public LocalSimulationFrame Advance(double focusX, double focusZ, int radius = BehaviorRadius)
    {
        _step++;
        var center = LocalCell.At(focusX, 0, focusZ);
        _liquids.Advance(center, _step);
        int budget = SearchesPerStep, active = 0, blocked = 0, enclosed = 0;
        for (int i = 0; i < _animals.Length; i++)
        {
            var animal = _animals[(_firstAnimal + i) % _animals.Length];
            if (animal.Behavior == 0 || Math.Abs(animal.State.X - focusX) > radius ||
                Math.Abs(animal.State.Z - focusZ) > radius) continue;
            active++;
            if (animal.Reason == Stuck.Start) blocked++;
            else if (animal.Reason == Stuck.Enclosed) enclosed++;
            if (animal.Path.Count == 0)
            {
                if (animal.Wait > 0) { animal.Wait--; continue; }
                if (budget == 0) continue;
                budget--;
                Plan(animal);
            }
            if (animal.Path.TryPeek(out var target))
                Move(animal, target);
        }
        if (_animals.Length > 0) _firstAnimal = (_firstAnimal + SearchesPerStep) % _animals.Length;
        return new(_step * 5L, _animals.Select(a => a.State).ToArray(), active, _liquids.Count,
            _liquids.TakeVisibleChanges(_step), blocked, enclosed);
    }

    /// <summary>Explains, for up to <paramref name="limit"/> mobs, why they cannot leave their saved position.</summary>
    public IReadOnlyList<string> DescribeStuck(int limit)
    {
        var lines = new List<string>();
        foreach (var animal in _animals)
        {
            if (lines.Count >= limit) break;
            if (animal.Reason == Stuck.None) continue;
            var s = animal.State;
            var cell = LocalCell.At(s.X, s.Y + .01, s.Z);
            string Name(LocalCell c) => !_terrain.IsKnown(c.X, c.Y, c.Z) ? "未載入" :
                _liquids.Contains(c) ? "液體" : _terrain.Block(c.X, c.Y, c.Z)?.Id ?? "空氣";
            lines.Add(animal.Reason == Stuck.Start
                ? $"{s.Id} ({s.X:0.##}, {s.Y:0.##}, {s.Z:0.##}) 無法起步：所在 {Name(cell)}，腳下 {Name(cell.Offset(0, -1, 0))}，頭部 {Name(cell.Offset(0, Head(animal), 0))}"
                : $"{s.Id} ({s.X:0.##}, {s.Y:0.##}, {s.Z:0.##}) 四周沒有可走的格子");
        }
        return lines;
    }

    private void Plan(Animal animal)
    {
        if (Start(animal) is not { } origin)
        {
            animal.Reason = Stuck.Start;
            animal.Wait = 8;
            return;
        }
        var (start, startFeet) = origin;
        const int limit = 80;
        var parents = new Dictionary<LocalCell, LocalCell> { [start] = start };
        var cells = new List<(LocalCell Cell, double Feet)>(limit) { (start, startFeet) };
        int angle = _random.Next(4);
        for (int i = 0; i < cells.Count && cells.Count < limit; i++)
        {
            foreach (var next in Steps(animal, cells[i].Cell, cells[i].Feet, angle))
            {
                int dx = next.Cell.X - start.X, dz = next.Cell.Z - start.Z;
                if (dx * dx + dz * dz > 36 || Math.Abs(next.Cell.Y - start.Y) > 3 ||
                    !parents.TryAdd(next.Cell, cells[i].Cell)) continue;
                cells.Add(next);
                if (cells.Count == limit) break;
            }
        }
        animal.Wait = _random.Next(4, 15);
        animal.Reason = cells.Count <= 1 ? Stuck.Enclosed : Stuck.None;
        if (cells.Count <= 1) return;
        var feet = cells.ToDictionary(c => c.Cell, c => c.Feet);
        var path = new Stack<LocalCell>();
        for (var end = cells[_random.Next(1, cells.Count)].Cell; end != start; end = parents[end])
            path.Push(end);
        foreach (var cell in path) animal.Path.Enqueue((cell, feet[cell]));
    }

    /// <summary>The cell a mob occupies at its saved position, tolerating partial blocks and small float errors.</summary>
    private (LocalCell Cell, double Feet)? Start(Animal animal)
    {
        var s = animal.State;
        var cell = LocalCell.At(s.X, s.Y + .01, s.Z);
        foreach (var candidate in new[] { cell, cell.Offset(0, -1, 0) })
            if (Feet(animal, candidate) is double feet && (animal.Behavior == 2 ||
                feet <= s.Y + StepUp && feet >= s.Y - 1))
                return (candidate, feet);
        return null;
    }

    private static readonly int[] Levels = [0, 1, -1, -2];

    private IEnumerable<(LocalCell Cell, double Feet)> Steps(Animal animal, LocalCell from, double fromFeet, int angle)
    {
        for (int i = 0; i < Neighbors.Length; i++)
        {
            var (x, z) = Neighbors[(angle + i) % Neighbors.Length];
            if (animal.Behavior == 2)
            {
                var swim = from.Offset(x, 0, z);
                if (Feet(animal, swim) is double wet) yield return (swim, wet);
                continue;
            }
            foreach (int level in Levels)
            {
                var next = from.Offset(x, level, z);
                if (Feet(animal, next) is not double feet) continue;
                double rise = feet - fromFeet, crossing = Math.Max(feet, fromFeet);
                if (rise > JumpUp + Epsilon || rise < -MaxDrop - Epsilon) break;
                // Jumps need headroom above the start; drops need the target column clear at the start height.
                if (rise > StepUp + Epsilon && !BodyClear(animal, from.X, from.Z, crossing)) break;
                if (rise < -Epsilon && !BodyClear(animal, next.X, next.Z, crossing)) break;
                yield return (next, feet);
                break;
            }
        }
        if (animal.Behavior == 2)
            foreach (int y in new[] { -1, 1 })
                if (Feet(animal, from.Offset(0, y, 0)) is double wet) yield return (from.Offset(0, y, 0), wet);
    }

    private void Move(Animal animal, (LocalCell Cell, double Feet) step)
    {
        var state = animal.State;
        var (target, feet) = step;
        double x = target.X + .5 - state.X, z = target.Z + .5 - state.Z;
        double y = feet - state.Y;
        var horizontal = Math.Sqrt(x * x + z * z);
        double yaw = horizontal > .01 ? Math.Atan2(-x, z) * 180 / Math.PI : state.Yaw;
        // Jump before crossing an edge (small steps blend in). Step down after crossing it.
        if (animal.Behavior == 1 && y > StepUp) { x = 0; z = 0; }
        if (animal.Behavior == 1 && y < -.01 && horizontal > .01) y = 0;
        var distance = Math.Sqrt(x * x + y * y + z * z);
        double stride = SecondsPerStep * (animal.Behavior == 2 ? 1.3 : 1.45);
        double factor = distance > stride ? stride / distance : 1;
        state = state with { X = state.X + x * factor, Y = state.Y + y * factor,
            Z = state.Z + z * factor, Yaw = (float)yaw };
        if (Math.Abs(state.X - target.X - .5) < .01 && Math.Abs(state.Z - target.Z - .5) < .01 &&
            Math.Abs(state.Y - feet) < .01)
            animal.Path.Dequeue();
        animal.State = state;
    }

    /// <summary>Foot height if the mob can occupy <paramref name="cell"/>, standing on its partial block or the block below.</summary>
    private double? Feet(Animal animal, LocalCell cell)
    {
        if (!_terrain.IsKnown(cell.X, cell.Y, cell.Z)) return null;
        double top = Top(cell);
        if (animal.Behavior == 2) return _liquids.IsWater(cell) && top == 0 ? cell.Y + .2 : null;
        if (top >= 1 || Hazard(cell)) return null;
        if (top == 0)
        {
            var ground = cell.Offset(0, -1, 0);
            if (!_terrain.IsKnown(ground.X, ground.Y, ground.Z) || Math.Abs(Top(ground) - 1) > Epsilon ||
                Hazard(ground) || _liquids.Contains(ground)) return null;
        }
        double feet = cell.Y + top;
        return BodyClear(animal, cell.X, cell.Z, feet) ? feet : null;
    }

    /// <summary>True when the column has room for the mob's body with its feet at <paramref name="feet"/>.</summary>
    private bool BodyClear(Animal animal, int x, int z, double feet)
    {
        int bottom = (int)Math.Floor(feet + Epsilon), top = (int)Math.Ceiling(feet + animal.State.Height - Epsilon);
        for (int y = bottom; y < Math.Max(top, bottom + 1); y++)
        {
            var p = new LocalCell(x, y, z);
            // Shallow water at the feet is wadeable (villager pens, water streams); deeper water and lava are not.
            bool wading = y == bottom && _liquids.IsWater(p);
            if (!_terrain.IsKnown(x, y, z) || _liquids.Contains(p) && !wading || Hazard(p) ||
                Top(p) > Math.Max(0, feet - y) + Epsilon) return false;
        }
        return true;
    }

    private double Top(LocalCell p)
    {
        if (_terrain.Block(p.X, p.Y, p.Z) is not { } block) return _fixtures.Contains(p) ? BlockCollision.Full : 0;
        if (!_tops.TryGetValue(block, out var top))
            _tops[block] = top = BlockCollision.Top(block.Id, block.Properties);
        return top;
    }

    private bool Hazard(LocalCell p) => _terrain.Block(p.X, p.Y, p.Z) is { } block && BlockCollision.Hazard(block.Id);
    private static int Head(Animal animal) => Math.Max(0, (int)Math.Ceiling(animal.State.Height) - 1);
    // Liquids keep the earlier occupancy rule: anything but grass and ferns stops a flow.
    private bool OpenForLiquid(LocalCell p) => _terrain.IsKnown(p.X, p.Y, p.Z) && !_fixtures.Contains(p) &&
        _terrain.BlockId(p.X, p.Y, p.Z) is null or "minecraft:short_grass" or "minecraft:tall_grass" or
            "minecraft:fern" or "minecraft:large_fern";

    private static string? Uuid(JsonObject data) => data["UUID"] is JsonArray { Count: 4 } id ? id.ToJsonString() : null;
    private static bool Flag(JsonObject data, string name) => data[name] is JsonValue flag &&
        (flag.TryGetValue<sbyte>(out var b) && b != 0 || flag.TryGetValue<int>(out var n) && n != 0 ||
         flag.TryGetValue<bool>(out var value) && value);

    private static int Behavior(string id) => id switch
    {
        "minecraft:cod" or "minecraft:salmon" or "minecraft:tropical_fish" or "minecraft:pufferfish" or
        "minecraft:squid" or "minecraft:glow_squid" => 2,
        "minecraft:villager" or "minecraft:wandering_trader" or "minecraft:cow" or "minecraft:mooshroom" or
        "minecraft:pig" or "minecraft:sheep" or "minecraft:chicken" or "minecraft:rabbit" or
        "minecraft:horse" or "minecraft:donkey" or "minecraft:llama" or "minecraft:trader_llama" or
        "minecraft:goat" or "minecraft:cat" or "minecraft:wolf" or "minecraft:iron_golem" or
        "minecraft:zombie" or "minecraft:husk" or "minecraft:skeleton" or "minecraft:creeper" => 1,
        _ => 0
    };

    private static (float Width, float Height) Dimensions(string id) => id switch
    {
        "minecraft:villager" or "minecraft:wandering_trader" => (.6f, 1.95f),
        "minecraft:cow" or "minecraft:mooshroom" => (.9f, 1.4f),
        "minecraft:pig" => (.9f, .9f),
        "minecraft:sheep" => (.9f, 1.3f),
        "minecraft:chicken" => (.4f, .7f),
        "minecraft:rabbit" => (.4f, .5f),
        "minecraft:horse" or "minecraft:donkey" or "minecraft:llama" or "minecraft:trader_llama" => (1.35f, 1.6f),
        "minecraft:iron_golem" => (1.4f, 2.7f),
        "minecraft:zombie" or "minecraft:husk" or "minecraft:skeleton" => (.6f, 1.95f),
        "minecraft:creeper" => (.6f, 1.7f),
        "minecraft:item" or "minecraft:experience_orb" => (.25f, .25f),
        _ => (.6f, .65f)
    };
}
