using Godot;
using Shadowbox.Core;

namespace Shadowbox.Viewer;

/// <summary>Interpolates actual server samples and keeps a stable identity for each actor.</summary>
internal partial class ObservedActors : Node3D
{
    private sealed class Actor
    {
        public required ObservedEntity Sample;
        public Vector3 Start, End, Position;
        public float StartYaw, EndYaw, Yaw;
        public float Phase;
        public float Step;
        public bool Moving;
    }

    private sealed class Batch(string id, Node3D parent, Texture2D? villagerSkin)
    {
        public int Count => Actors.Count;
        public readonly bool Villager = id == "minecraft:villager";
        private readonly Vector3 _size = id switch
        {
            "minecraft:cow" or "minecraft:mooshroom" => new(.7f, 1.2f, 1.12f),
            "minecraft:sheep" => new(.65f, 1.1f, 1f),
            "minecraft:pig" => new(.65f, .85f, .95f),
            _ => Vector3.One
        };
        private readonly MultiMesh[] _parts = MakeParts(id, parent, villagerSkin);

        private static MultiMesh[] MakeParts(string id, Node3D parent, Texture2D? skin)
        {
            Mesh[] meshes;
            if (id == "minecraft:villager")
                meshes = VillagerModel.Parts(EntityMeshBuilder.Skin(skin, new Color("b4885f")));
            else
            {
                var color = id switch
                {
                    "minecraft:cow" or "minecraft:mooshroom" => new Color("694c3d"),
                    "minecraft:sheep" => new Color("ede6d3"),
                    "minecraft:pig" => new Color("e6979d"),
                    "minecraft:item" or "minecraft:experience_orb" => new Color("ecca61"),
                    _ => new Color("8ca7a5")
                };
                meshes = [new BoxMesh { Material = new StandardMaterial3D { AlbedoColor = color } }];
            }
            return meshes.Select(mesh =>
            {
                var multi = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = mesh };
                parent.AddChild(new MultiMeshInstance3D { Multimesh = multi });
                return multi;
            }).ToArray();
        }

        public List<Actor> Actors { get; } = [];

        public void Draw()
        {
            foreach (var part in _parts)
                if (part.InstanceCount != Actors.Count) part.InstanceCount = Actors.Count;
            for (int i = 0; i < Actors.Count; i++)
            {
                var actor = Actors[i];
                var basis = new Basis(Vector3.Up, actor.Yaw);
                var sample = actor.Sample;
                float width = Math.Max(.05f, sample.Width);
                float height = Math.Max(.05f, sample.Height);
                if (Villager)
                {
                    var scale = new Vector3(width / .6f, height / 1.95f, width / .6f);
                    var shape = basis.ScaledLocal(scale);
                    _parts[0].SetInstanceTransform(i, new(shape, actor.Position));
                    for (int leg = 0; leg < 2; leg++)
                    {
                        // Part 1 is the right leg (model x -2 → +2/16 after the renderer's x flip), part 2 the left.
                        float side = leg == 0 ? 1f : -1f;
                        var pivot = actor.Position + shape * new Vector3(.125f * side, .75f, 0);
                        var foot = shape * new Basis(Vector3.Right, actor.Step * side);
                        _parts[leg + 1].SetInstanceTransform(i, new(foot, pivot));
                    }
                }
                else
                {
                    var scale = new Vector3(width, height, width * _size.Z / _size.X);
                    _parts[0].SetInstanceTransform(i, new(basis.ScaledLocal(scale), actor.Position + Vector3.Up * height / 2));
                }
            }
        }
    }

    private readonly Dictionary<string, Actor> _actors = new();
    private readonly Dictionary<string, Batch> _batches = new();
    private int _originX, _originZ;
    private Func<string, string> _appearance = _ => "";
    private Func<string, Texture2D?> _villagerSkin = _ => null;
    private float _elapsed, _duration;
    private long? _tick;
    private bool _paused;

    public int MovingVillagers { get; private set; }

    public int ActorCount => _actors.Count;

    /// <param name="appearance">Villager appearance key for an actor id (biome type, profession, level).</param>
    /// <param name="villagerSkin">Composited skin for an appearance key.</param>
    public void Configure(int originX, int originZ, Func<string, string> appearance, Func<string, Texture2D?> villagerSkin)
    {
        _originX = originX;
        _originZ = originZ;
        _appearance = appearance;
        _villagerSkin = villagerSkin;
        SetProcess(false);
    }

    public void ResetSamples()
    {
        _actors.Clear();
        foreach (var batch in _batches.Values)
        {
            batch.Actors.Clear();
            batch.Draw();
        }
        _tick = null;
        _paused = false;
        SetProcess(false);
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        SetProcess(!paused && _actors.Count > 0);
    }

    public void Apply(WorldObservation frame) => Apply(frame.GameTick, frame.Entities);

    public void Apply(long sampleTick, IReadOnlyList<ObservedEntity> entities)
    {
        float interval = _tick is long tick && sampleTick > tick
            ? Math.Clamp((sampleTick - tick) / 20f, .12f, 2f) : .5f;
        if (_tick is long previous && sampleTick < previous) ResetSamples();
        _tick = sampleTick;
        _duration = interval;
        _elapsed = 0;
        foreach (var batch in _batches.Values) batch.Actors.Clear();
        var found = new HashSet<string>();
        MovingVillagers = 0;
        foreach (var sample in entities)
        {
            if (string.IsNullOrEmpty(sample.Uuid) || !found.Add(sample.Uuid)) continue;
            var position = new Vector3((float)(sample.X - _originX), (float)sample.Y, (float)(sample.Z - _originZ));
            float yaw = Mathf.Pi - Mathf.DegToRad(sample.Yaw);
            if (!_actors.TryGetValue(sample.Uuid, out var actor) || actor.Sample.Id != sample.Id)
                _actors[sample.Uuid] = actor = new Actor { Sample = sample, Position = position, Yaw = yaw, End = position };
            bool moved = actor.End.DistanceSquaredTo(position) > .0004f;
            actor.Sample = sample;
            actor.End = position;
            actor.Start = actor.Position.DistanceSquaredTo(position) > 64 ? position : actor.Position;
            actor.StartYaw = actor.Start == position ? yaw : actor.Yaw;
            actor.EndYaw = yaw;
            actor.Moving = moved;
            string look = sample.Id == "minecraft:villager" ? _appearance(sample.Uuid) : "";
            string key = sample.Id + "|" + look;
            if (!_batches.TryGetValue(key, out var batch))
                _batches.Add(key, batch = new Batch(sample.Id, this, look.Length > 0 ? _villagerSkin(look) : null));
            batch.Actors.Add(actor);
            if (batch.Villager && moved) MovingVillagers++;
        }
        foreach (var id in _actors.Keys.Where(id => !found.Contains(id)).ToArray()) _actors.Remove(id);
        Draw(0);
        SetProcess(!_paused && _actors.Count > 0);
    }

    public string? SelectVillager(Vector3 near, string? current)
    {
        var available = _actors.Values.Where(a => a.Sample.Id == "minecraft:villager")
            .OrderBy(a => a.Sample.Uuid, StringComparer.Ordinal).ToArray();
        if (available.Length == 0) return null;
        var index = Array.FindIndex(available, actor => actor.Sample.Uuid == current);
        if (index >= 0) return available[(index + 1) % available.Length].Sample.Uuid;
        return available.OrderByDescending(a => a.Moving).ThenBy(a => a.Position.DistanceSquaredTo(near)).First().Sample.Uuid;
    }

    public Vector3? VillagerPosition(string id) =>
        _actors.TryGetValue(id, out var actor) ? actor.Position + Vector3.Up * actor.Sample.Height * .6f : null;

    public override void _Process(double delta) => Draw((float)delta);

    private void Draw(float delta)
    {
        _elapsed = Math.Min(_duration, _elapsed + delta);
        float t = _duration > 0 ? _elapsed / _duration : 1;
        foreach (var actor in _actors.Values)
        {
            var before = actor.Position;
            actor.Position = actor.Start.Lerp(actor.End, t);
            actor.Yaw = Mathf.LerpAngle(actor.StartYaw, actor.EndYaw, t);
            var path = actor.Position - before;
            path.Y = 0;
            if (path.LengthSquared() > .0000001f) actor.Phase += path.Length() * 10f;
            var swing = actor.Moving && t < 1 ? Mathf.Sin(actor.Phase) * .6f : 0;
            actor.Step = Mathf.MoveToward(actor.Step, swing, delta * 7f);
        }
        foreach (var batch in _batches.Values) batch.Draw();
        if (t >= 1 && _actors.Values.All(a => a.Step == 0)) SetProcess(false);
    }
}
