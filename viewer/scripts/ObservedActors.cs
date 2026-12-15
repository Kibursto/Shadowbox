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
        public float HeadTurn, HeadTarget;
        public bool Moving;
        public Vector3I LightCell = new(int.MinValue, 0, 0);
        public Color Light = LightingShader.Instance(BlockLighting.Daylight);
    }

    private sealed class Batch
    {
        public int Count => Actors.Count;
        public readonly bool Villager;
        private readonly bool _villagerShape;
        private readonly MobModels.Model? _model;
        private readonly bool _thing;
        private readonly Vector3 _size;
        private readonly MultiMesh[] _parts;

        public Batch(string id, string look, Node3D parent, Texture2D? villagerSkin, Func<string, Texture2D?> texture)
        {
            Villager = id == "minecraft:villager";
            _model = MobModels.For(id);
            _size = id switch
            {
                "minecraft:cow" or "minecraft:mooshroom" => new(.7f, 1.2f, 1.12f),
                "minecraft:sheep" => new(.65f, 1.1f, 1f),
                "minecraft:pig" => new(.65f, .85f, .95f),
                _ => Vector3.One
            };
            Mesh[] meshes;
            var layers = look.Split('|');
            Texture2D? Layer(int i) => layers.Length > i && layers[i].Length > 0 ? texture(layers[i]) : null;
            if (Villager)
            {
                _villagerShape = true;
                meshes = VillagerModel.Parts(EntityMeshBuilder.Skin(villagerSkin, new Color("b4885f")));
            }
            else if (MobModels.VillagerLike(id) is not null)
            {
                _villagerShape = true;
                meshes = VillagerModel.Parts(EntityMeshBuilder.Skin(Layer(0), new Color("6e8f5e")));
            }
            else if (ThingModels.Build(id, look, texture) is { } thing)
            {
                _thing = true;
                meshes = [thing];
            }
            else if (_model is not null)
                meshes = MobModels.Build(_model, Layer(0), Layer(1), layers.Length > 2 && layers[2].Length > 0 ? new Color(layers[2]) : Colors.White);
            else
            {
                var color = id switch
                {
                    "minecraft:item" or "minecraft:experience_orb" => new Color("ecca61"),
                    _ => new Color("8ca7a5")
                };
                meshes = [new BoxMesh { Material = EntityMeshBuilder.Skin(null, color) }];
            }
            EntityMeshBuilder.UseInstanceLight(meshes);
            _parts = meshes.Select(mesh =>
            {
                // Custom data carries each actor's light (sky, block) to the shared entity shader.
                var multi = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseCustomData = true, Mesh = mesh };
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
                foreach (var part in _parts) part.SetInstanceCustomData(i, actor.Light);
                var basis = new Basis(Vector3.Up, actor.Yaw);
                var sample = actor.Sample;
                float width = Math.Max(.05f, sample.Width);
                float height = Math.Max(.05f, sample.Height);
                if (_villagerShape)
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
                else if (_thing)
                {
                    // Item frames on floors and ceilings are tipped up or down by their pitch.
                    var tip = new Basis(Vector3.Right, -Mathf.DegToRad(sample.Pitch));
                    _parts[0].SetInstanceTransform(i, new(basis * tip, actor.Position));
                }
                else if (_model is not null)
                {
                    var shape = basis.ScaledLocal(Vector3.One * Math.Clamp(height / _model.Height, .2f, 4f));
                    for (int p = 0; p < _model.Parts.Length; p++)
                    {
                        var part = _model.Parts[p];
                        var turn = part.Motion switch
                        {
                            MobModels.Motion.SwingA => new Basis(Vector3.Right, actor.Step),
                            MobModels.Motion.SwingB => new Basis(Vector3.Right, -actor.Step),
                            MobModels.Motion.Head => new Basis(Vector3.Up, actor.HeadTurn),
                            _ => Basis.Identity
                        };
                        _parts[p].SetInstanceTransform(i, new(shape * turn, actor.Position + shape * MobModels.Pivot(part)));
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
    private Func<string, string, string?, string> _look = (_, _, _) => "";
    private Func<string, Texture2D?> _texture = _ => null;
    private Func<int, int, int, byte>? _light;
    private float _elapsed, _duration;
    private long? _tick;
    private bool _paused;

    public int MovingVillagers { get; private set; }

    public int ActorCount => _actors.Count;

    /// <param name="appearance">Villager appearance key for an actor id (biome type, profession, level).</param>
    /// <param name="villagerSkin">Composited skin for an appearance key.</param>
    /// <param name="look">Appearance key (<see cref="MobModels.Look"/>) for an entity type, actor id and what it carries.</param>
    /// <param name="texture">Entity texture from the client JAR by texture id, e.g. "minecraft:entity/pig/temperate_pig".</param>
    /// <param name="light">Stored light of a world cell (sky × 16 + block); actors take it at eye height, as the game does.</param>
    public void Configure(int originX, int originZ, Func<string, string> appearance, Func<string, Texture2D?> villagerSkin,
        Func<string, string, string?, string>? look = null, Func<string, Texture2D?>? texture = null, Func<int, int, int, byte>? light = null)
    {
        _light = light;
        _look = look ?? ((_, _, _) => "");
        _texture = texture ?? (_ => null);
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
            string look = sample.Id == "minecraft:villager" ? _appearance(sample.Uuid) : _look(sample.Id, sample.Uuid, sample.Kind);
            string key = sample.Id + "|" + look;
            if (!_batches.TryGetValue(key, out var batch))
                _batches.Add(key, batch = new Batch(sample.Id, look, this,
                    sample.Id == "minecraft:villager" && look.Length > 0 ? _villagerSkin(look) : null, _texture));
            // Head turned away from the body (degrees in the game, radians here, same sense as the body yaw).
            actor.HeadTarget = float.IsNaN(sample.HeadYaw) ? 0 : Mathf.Wrap(-Mathf.DegToRad(sample.HeadYaw - sample.Yaw), -Mathf.Pi, Mathf.Pi);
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
            actor.HeadTurn = Mathf.MoveToward(actor.HeadTurn, Mathf.Clamp(actor.HeadTarget, -1.3f, 1.3f), delta * 4f);
            if (_light is not null)
            {
                var cell = new Vector3I(Mathf.FloorToInt(actor.Position.X) + _originX,
                    Mathf.FloorToInt(actor.Position.Y + actor.Sample.Height * .85f), Mathf.FloorToInt(actor.Position.Z) + _originZ);
                if (cell != actor.LightCell)
                {
                    actor.LightCell = cell;
                    actor.Light = LightingShader.Instance(_light(cell.X, cell.Y, cell.Z));
                }
            }
        }
        foreach (var batch in _batches.Values) batch.Draw();
        if (t >= 1 && _actors.Values.All(a => a.Step == 0 && a.HeadTurn == Mathf.Clamp(a.HeadTarget, -1.3f, 1.3f))) SetProcess(false);
    }
}
