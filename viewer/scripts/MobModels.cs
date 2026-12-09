using Godot;
using Shadowbox.Core;

namespace Shadowbox.Viewer;

/// <summary>
/// Vanilla-shaped models for the common mobs: the cubes, pivots and <c>texOffs</c> of the game's own model layers
/// (pixel units, y down, feet at y = 24), skinned with the textures in the user's client JAR. Each part is its own
/// mesh around its pivot so legs and arms can swing and heads can turn. Mobs without an entry stay simple boxes.
/// </summary>
internal static class MobModels
{
    /// <summary>How a part moves: rigid, swinging with one or the other diagonal pair, or turning with the head.</summary>
    public enum Motion { Rigid, SwingA, SwingB, Head }

    public sealed record Part(Vector3 Pivot, Motion Motion, int Layer, Action<EntityMeshBuilder> Cubes);

    /// <param name="Height">Hit-box height of an adult, in blocks: recorded heights scale the model (babies are smaller).</param>
    public sealed record Model(float Height, Part[] Parts);

    private const float Right = Mathf.Pi / 2;

    private static Part P(float x, float y, float z, Motion motion, Action<EntityMeshBuilder> cubes, int layer = 0) =>
        new(new Vector3(x, y, z), motion, layer, cubes);

    private static Transform3D Rot(float x = 0, float y = 0, float z = 0) => EntityMeshBuilder.Pose(0, 0, 0, x, y, z);

    // QuadrupedModel: head, body lying along z (xRot 90°), four legs in diagonal pairs.
    private static Part[] Quadruped(int leg, Action<EntityMeshBuilder> head, float headZ, float headY,
        Action<EntityMeshBuilder> body, float bodyY, float bodyZ, float legX, float hindZ, float frontZ, int legU, int legV, int legW = 4)
    {
        void Leg(EntityMeshBuilder b) => b.Cube(Transform3D.Identity, -legW / 2f, 0, -legW / 2f, legW, leg, legW, legU, legV);
        float y = 24 - leg;
        return
        [
            P(0, headY, headZ, Motion.Head, head),
            P(0, bodyY, bodyZ, Motion.Rigid, b => body(b)),
            P(-legX, y, hindZ, Motion.SwingA, Leg), P(legX, y, hindZ, Motion.SwingB, Leg),
            P(-legX, y, frontZ, Motion.SwingB, Leg), P(legX, y, frontZ, Motion.SwingA, Leg),
        ];
    }

    private static Part[] Biped(bool zombieArms, int limb, bool wide64, bool hat = true)
    {
        float half = limb / 2f;
        var arm = zombieArms ? Rot(-Right) : Transform3D.Identity;
        return
        [
            P(0, 0, 0, Motion.Head, b =>
            {
                b.Cube(Transform3D.Identity, -4, -8, -4, 8, 8, 8, 0, 0);
                if (hat) b.Cube(Transform3D.Identity, -4, -8, -4, 8, 8, 8, 32, 0, .5f);
            }),
            P(0, 0, 0, Motion.Rigid, b => b.Cube(Transform3D.Identity, -4, 0, -2, 8, 12, 4, 16, 16)),
            P(-5, 2, 0, zombieArms ? Motion.Rigid : Motion.SwingB, b => b.Cube(arm, limb == 4 ? -3 : -half, -2, -half, limb, 12, limb, 40, 16)),
            P(5, 2, 0, zombieArms ? Motion.Rigid : Motion.SwingA, b =>
            {
                if (wide64) b.Cube(arm, -1, -2, -half, limb, 12, limb, 32, 48);
                else b.Cube(arm, limb == 4 ? -1 : -half, -2, -half, limb, 12, limb, 40, 16, mirror: true);
            }),
            P(limb == 4 ? -1.9f : -2, 12, 0, Motion.SwingA, b => b.Cube(Transform3D.Identity, -half, 0, -half, limb, 12, limb, 0, 16)),
            P(limb == 4 ? 1.9f : 2, 12, 0, Motion.SwingB, b =>
            {
                if (wide64) b.Cube(Transform3D.Identity, -half, 0, -half, limb, 12, limb, 16, 48);
                else b.Cube(Transform3D.Identity, -half, 0, -half, limb, 12, limb, 0, 16, mirror: true);
            }),
        ];
    }

    private static readonly Model Pig = new(.9f, Quadruped(6,
        b => { b.Cube(Transform3D.Identity, -4, -4, -8, 8, 8, 8, 0, 0); b.Cube(Transform3D.Identity, -2, 0, -9, 4, 3, 1, 16, 16); }, -6, 12,
        b => b.Cube(Rot(Right), -5, -10, -7, 10, 16, 8, 28, 8), 11, 2, 3, 7, -5, 0, 16));

    private static readonly Model Cow = new(1.4f, Quadruped(12,
        b =>
        {
            b.Cube(Transform3D.Identity, -4, -4, -6, 8, 8, 6, 0, 0);
            b.Cube(Transform3D.Identity, -5, -5, -4, 1, 3, 1, 22, 0);
            b.Cube(Transform3D.Identity, 4, -5, -4, 1, 3, 1, 22, 0);
        }, -8, 4,
        b => { b.Cube(Rot(Right), -6, -10, -7, 12, 18, 10, 18, 4); b.Cube(Rot(Right), -2, 2, -8, 4, 6, 1, 52, 0); }, 5, 2, 4, 7, -6, 0, 16));

    private static readonly Model Sheep = new(1.3f,
    [
        .. Quadruped(12, b => b.Cube(Transform3D.Identity, -3, -4, -6, 6, 6, 8, 0, 0), -8, 6,
            b => b.Cube(Rot(Right), -4, -10, -7, 8, 16, 6, 28, 8), 5, 2, 3, 7, -5, 0, 16),
        // Wool, on the second texture.
        P(0, 6, -8, Motion.Head, b => b.Cube(Transform3D.Identity, -3, -4, -4, 6, 6, 6, 0, 0, .6f), 1),
        P(0, 5, 2, Motion.Rigid, b => b.Cube(Rot(Right), -4, -10, -7, 8, 16, 6, 28, 8, 1.75f), 1),
        P(-3, 12, 7, Motion.SwingA, b => b.Cube(Transform3D.Identity, -2, 0, -2, 4, 6, 4, 0, 16, .5f), 1),
        P(3, 12, 7, Motion.SwingB, b => b.Cube(Transform3D.Identity, -2, 0, -2, 4, 6, 4, 0, 16, .5f), 1),
        P(-3, 12, -5, Motion.SwingB, b => b.Cube(Transform3D.Identity, -2, 0, -2, 4, 6, 4, 0, 16, .5f), 1),
        P(3, 12, -5, Motion.SwingA, b => b.Cube(Transform3D.Identity, -2, 0, -2, 4, 6, 4, 0, 16, .5f), 1),
    ]);

    private static readonly Model Chicken = new(.7f,
    [
        P(0, 15, -4, Motion.Head, b =>
        {
            b.Cube(Transform3D.Identity, -2, -6, -2, 4, 6, 3, 0, 0);
            b.Cube(Transform3D.Identity, -2, -4, -4, 4, 2, 2, 14, 0);
            b.Cube(Transform3D.Identity, -1, -2, -3, 2, 2, 2, 14, 4);
        }),
        P(0, 16, 0, Motion.Rigid, b => b.Cube(Rot(Right), -3, -4, -3, 6, 8, 6, 0, 9)),
        P(-2, 19, 1, Motion.SwingA, b => b.Cube(Transform3D.Identity, -1, 0, -3, 3, 5, 3, 26, 0)),
        P(1, 19, 1, Motion.SwingB, b => b.Cube(Transform3D.Identity, -1, 0, -3, 3, 5, 3, 26, 0)),
        P(-4, 13, 0, Motion.Rigid, b => b.Cube(Transform3D.Identity, 0, 0, -3, 1, 4, 6, 24, 13)),
        P(4, 13, 0, Motion.Rigid, b => b.Cube(Transform3D.Identity, -1, 0, -3, 1, 4, 6, 24, 13)),
    ]);

    private static readonly Model Creeper = new(1.7f,
    [
        P(0, 6, 0, Motion.Head, b => b.Cube(Transform3D.Identity, -4, -8, -4, 8, 8, 8, 0, 0)),
        P(0, 6, 0, Motion.Rigid, b => b.Cube(Transform3D.Identity, -4, 0, -2, 8, 12, 4, 16, 16)),
        P(-2, 18, 4, Motion.SwingA, b => b.Cube(Transform3D.Identity, -2, 0, -2, 4, 6, 4, 0, 16)),
        P(2, 18, 4, Motion.SwingB, b => b.Cube(Transform3D.Identity, -2, 0, -2, 4, 6, 4, 0, 16)),
        P(-2, 18, -4, Motion.SwingB, b => b.Cube(Transform3D.Identity, -2, 0, -2, 4, 6, 4, 0, 16)),
        P(2, 18, -4, Motion.SwingA, b => b.Cube(Transform3D.Identity, -2, 0, -2, 4, 6, 4, 0, 16)),
    ]);

    private static Part SpiderLeg(float side, float z, float yRot, float zRot, Motion motion) =>
        P(4 * side, 15, z, motion, b => b.Cube(Rot(0, -yRot * side, -zRot * side), side < 0 ? -15 : -1, -1, -1, 16, 2, 2, 18, 0));

    private static readonly Model Spider = new(.9f,
    [
        P(0, 15, -3, Motion.Head, b => b.Cube(Transform3D.Identity, -4, -4, -8, 8, 8, 8, 32, 4)),
        P(0, 15, 0, Motion.Rigid, b => b.Cube(Transform3D.Identity, -3, -3, -3, 6, 6, 6, 0, 0)),
        P(0, 15, 9, Motion.Rigid, b => b.Cube(Transform3D.Identity, -5, -4, -6, 10, 8, 12, 0, 12)),
        SpiderLeg(-1, 2, Mathf.Pi / 4, -Mathf.Pi / 4, Motion.SwingA), SpiderLeg(1, 2, Mathf.Pi / 4, -Mathf.Pi / 4, Motion.SwingB),
        SpiderLeg(-1, 1, Mathf.Pi / 8, -.5811946f, Motion.SwingB), SpiderLeg(1, 1, Mathf.Pi / 8, -.5811946f, Motion.SwingA),
        SpiderLeg(-1, 0, -Mathf.Pi / 8, -.5811946f, Motion.SwingA), SpiderLeg(1, 0, -Mathf.Pi / 8, -.5811946f, Motion.SwingB),
        SpiderLeg(-1, -1, -Mathf.Pi / 4, -Mathf.Pi / 4, Motion.SwingB), SpiderLeg(1, -1, -Mathf.Pi / 4, -Mathf.Pi / 4, Motion.SwingA),
    ]);

    private static readonly Model Enderman = new(2.9f,
    [
        P(0, -14, 0, Motion.Head, b =>
        {
            b.Cube(Transform3D.Identity, -4, -8, -4, 8, 8, 8, 0, 0);
            b.Cube(Transform3D.Identity, -4, -8, -4, 8, 8, 8, 0, 16, -.5f);
        }),
        P(0, -14, 0, Motion.Rigid, b => b.Cube(Transform3D.Identity, -4, 0, -2, 8, 12, 4, 32, 16)),
        P(-5, -12, 0, Motion.SwingB, b => b.Cube(Transform3D.Identity, -1, -2, -1, 2, 30, 2, 56, 0)),
        P(5, -12, 0, Motion.SwingA, b => b.Cube(Transform3D.Identity, -1, -2, -1, 2, 30, 2, 56, 0, mirror: true)),
        P(-2, -5, 0, Motion.SwingA, b => b.Cube(Transform3D.Identity, -1, 0, -1, 2, 30, 2, 56, 0)),
        P(2, -5, 0, Motion.SwingB, b => b.Cube(Transform3D.Identity, -1, 0, -1, 2, 30, 2, 56, 0, mirror: true)),
    ]);

    private static readonly Model IronGolem = new(2.7f,
    [
        P(0, -7, -2, Motion.Head, b =>
        {
            b.Cube(Transform3D.Identity, -4, -12, -5.5f, 8, 10, 8, 0, 0);
            b.Cube(Transform3D.Identity, -1, -5, -7.5f, 2, 4, 2, 24, 0);
        }),
        P(0, -7, 0, Motion.Rigid, b =>
        {
            b.Cube(Transform3D.Identity, -9, -2, -6, 18, 12, 11, 0, 40);
            b.Cube(Transform3D.Identity, -4.5f, 10, -3, 9, 5, 6, 0, 70, .5f);
        }),
        P(0, -7, 0, Motion.SwingB, b => b.Cube(Transform3D.Identity, -13, -2.5f, -3, 4, 30, 6, 60, 21)),
        P(0, -7, 0, Motion.SwingA, b => b.Cube(Transform3D.Identity, 9, -2.5f, -3, 4, 30, 6, 60, 58)),
        P(-4, 11, 0, Motion.SwingA, b => b.Cube(Transform3D.Identity, -3.5f, -3, -3, 6, 16, 5, 37, 0)),
        P(5, 11, 0, Motion.SwingB, b => b.Cube(Transform3D.Identity, -3.5f, -3, -3, 6, 16, 5, 60, 0, mirror: true)),
    ]);

    private static readonly Model Squid = new(.8f,
    [
        P(0, 8, 0, Motion.Rigid, b =>
        {
            b.Cube(Transform3D.Identity, -6, -8, -6, 12, 16, 12, 0, 0);
            for (int i = 0; i < 8; i++)
            {
                float a = i * Mathf.Pi * 2 / 8;
                b.Cube(EntityMeshBuilder.Pose(Mathf.Cos(a) * 5, 7, Mathf.Sin(a) * 5, 0, -a + Mathf.Pi / 2), -1, 0, -1, 2, 18, 2, 48, 0);
            }
        }),
    ]);

    private static readonly Transform3D I = Transform3D.Identity;
    private static Transform3D At(float x, float y, float z, float xRot = 0, float yRot = 0, float zRot = 0) =>
        EntityMeshBuilder.Pose(x, y, z, xRot, yRot, zRot);

    // AbstractEquineModel (horse, donkey, mule, skeleton and zombie horse): neck and head tilted 30° forward.
    private static Model Equine(float height) => new(height,
    [
        P(0, 4, -12, Motion.Head, b =>
        {
            var tilt = Rot(Mathf.Pi / 6);
            b.Cube(tilt, -2.05f, -6, -2, 4, 12, 7, 0, 35);
            b.Cube(tilt, -3, -11, -2, 6, 5, 7, 0, 13);
            b.Cube(tilt, -1, -11, 5.01f, 2, 16, 2, 56, 36);
            b.Cube(tilt, -2, -11, -7, 4, 5, 5, 0, 25);
            b.Cube(tilt, .55f, -13, 4, 2, 3, 1, 19, 16, -.001f);
            b.Cube(tilt, -2.55f, -13, 4, 2, 3, 1, 19, 16, -.001f);
        }),
        P(0, 11, 5, Motion.Rigid, b => b.Cube(I, -5, -8, -17, 10, 10, 22, 0, 32, .05f)),
        P(0, 6, 7, Motion.Rigid, b => b.Cube(Rot(Mathf.Pi / 6), -1.5f, 0, 0, 3, 14, 4, 42, 36)),
        P(4, 14, 7, Motion.SwingA, b => b.Cube(I, -3, -1.01f, -1, 4, 11, 4, 48, 21, mirror: true)),
        P(-4, 14, 7, Motion.SwingB, b => b.Cube(I, -1, -1.01f, -1, 4, 11, 4, 48, 21)),
        P(4, 14, -10, Motion.SwingB, b => b.Cube(I, -3, -1.01f, -1.9f, 4, 11, 4, 48, 21, mirror: true)),
        P(-4, 14, -10, Motion.SwingA, b => b.Cube(I, -1, -1.01f, -1.9f, 4, 11, 4, 48, 21)),
    ]);

    private static readonly Model Horse = Equine(1.6f), Donkey = Equine(1.5f);

    private static readonly Model Wolf = new(.85f,
    [
        P(-1, 13.5f, -7, Motion.Head, b =>
        {
            b.Cube(I, -2, -3, -2, 6, 6, 4, 0, 0);
            b.Cube(I, -2, -5, 0, 2, 2, 1, 16, 14);
            b.Cube(I, 2, -5, 0, 2, 2, 1, 16, 14);
            b.Cube(I, -.5f, -.001f, -5, 3, 3, 4, 0, 10);
        }),
        P(0, 14, 2, Motion.Rigid, b => b.Cube(Rot(Right), -3, -2, -3, 6, 9, 6, 18, 14)),
        P(-1, 14, -3, Motion.Rigid, b => b.Cube(Rot(Right), -3, -3, -3, 8, 6, 7, 21, 0)),
        P(-1, 12, 8, Motion.Rigid, b => b.Cube(Rot(Mathf.Pi / 5), 0, 0, -1, 2, 8, 2, 9, 18)),
        P(-2.5f, 16, 7, Motion.SwingA, b => b.Cube(I, 0, 0, -1, 2, 8, 2, 0, 18)),
        P(.5f, 16, 7, Motion.SwingB, b => b.Cube(I, 0, 0, -1, 2, 8, 2, 0, 18)),
        P(-2.5f, 16, -4, Motion.SwingB, b => b.Cube(I, 0, 0, -1, 2, 8, 2, 0, 18)),
        P(.5f, 16, -4, Motion.SwingA, b => b.Cube(I, 0, 0, -1, 2, 8, 2, 0, 18)),
    ]);

    // OcelotModel, drawn at 0.8 scale for cats: the height is the hit box divided by that scale.
    private static readonly Model Cat = new(.7f / .8f,
    [
        P(0, 15, -9, Motion.Head, b =>
        {
            b.Cube(I, -2.5f, -2, -3, 5, 4, 5, 0, 0);
            b.Cube(I, -1.5f, -.001f, -4, 3, 2, 2, 0, 24);
            b.Cube(I, -2, -3, 0, 1, 1, 2, 0, 10);
            b.Cube(I, 1, -3, 0, 1, 1, 2, 6, 10);
        }),
        P(0, 12, -10, Motion.Rigid, b => b.Cube(Rot(Right), -2, 3, -8, 4, 16, 6, 20, 0)),
        P(0, 15, 8, Motion.Rigid, b => b.Cube(Rot(.9f), -.5f, 0, 0, 1, 8, 1, 0, 15)),
        P(0, 20, 14, Motion.Rigid, b => b.Cube(Rot(1.4f), -.5f, 0, 0, 1, 8, 1, 4, 15)),
        P(1.1f, 18, 5, Motion.SwingA, b => b.Cube(I, -1, 0, 1, 2, 6, 2, 8, 13)),
        P(-1.1f, 18, 5, Motion.SwingB, b => b.Cube(I, -1, 0, 1, 2, 6, 2, 8, 13)),
        P(1.2f, 14.1f, -5, Motion.SwingB, b => b.Cube(I, -1, 0, 0, 2, 10, 2, 40, 0)),
        P(-1.2f, 14.1f, -5, Motion.SwingA, b => b.Cube(I, -1, 0, 0, 2, 10, 2, 40, 0)),
    ]);

    private static readonly Model Llama = new(1.87f,
    [
        P(0, 7, -6, Motion.Head, b =>
        {
            b.Cube(I, -2, -14, -10, 4, 4, 9, 0, 0);
            b.Cube(I, -4, -16, -6, 8, 18, 6, 0, 14);
            b.Cube(I, -4, -19, -4, 3, 3, 2, 17, 0);
            b.Cube(I, 1, -19, -4, 3, 3, 2, 17, 0);
        }),
        P(0, 5, 2, Motion.Rigid, b => b.Cube(Rot(Right), -6, -10, -7, 12, 18, 10, 29, 0)),
        P(-3.5f, 10, 6, Motion.SwingA, b => b.Cube(I, -2, 0, -2, 4, 14, 4, 29, 29)),
        P(3.5f, 10, 6, Motion.SwingB, b => b.Cube(I, -2, 0, -2, 4, 14, 4, 29, 29)),
        P(-3.5f, 10, -5, Motion.SwingB, b => b.Cube(I, -2, 0, -2, 4, 14, 4, 29, 29)),
        P(3.5f, 10, -5, Motion.SwingA, b => b.Cube(I, -2, 0, -2, 4, 14, 4, 29, 29)),
    ]);

    private static readonly Model Bat = new(.9f,
    [
        P(0, 17, 0, Motion.Head, b =>
        {
            b.Cube(I, -2, -3, -1, 4, 3, 2, 0, 0);
            b.Cube(At(-1.5f, -2, 0), -2.5f, -4, 0, 3, 5, 0, 1, 15);
            b.Cube(At(1.1f, -3, 0), -.1f, -3, 0, 3, 5, 0, 8, 15);
        }),
        P(0, 17, 0, Motion.Rigid, b =>
        {
            b.Cube(I, -1.5f, 0, -1, 3, 5, 2, 0, 7);
            b.Cube(At(-1.5f, 0, 0), -2, -2, 0, 2, 7, 0, 12, 0);
            b.Cube(At(-3.5f, 0, 0), -6, -2, 0, 6, 8, 0, 16, 0);
            b.Cube(At(1.5f, 0, 0), 0, -2, 0, 2, 7, 0, 12, 7);
            b.Cube(At(3.5f, 0, 0), 0, -2, 0, 6, 8, 0, 16, 8);
            b.Cube(At(0, 5, 0), -1.5f, 0, 0, 3, 2, 0, 16, 16);
        }),
    ]);

    private static readonly Model Salmon = new(.4f,
    [
        P(0, 20, -8, Motion.Head, b => b.Cube(I, -1, -2, -3, 2, 4, 3, 22, 0)),
        P(0, 20, -8, Motion.Rigid, b =>
        {
            b.Cube(I, -1.5f, -2.5f, 0, 3, 5, 8, 0, 0);
            b.Cube(At(0, -4.5f, 5), 0, 0, 0, 0, 2, 3, 4, 2);
            b.Cube(At(-1.5f, 1.5f, 0, 0, 0, -Mathf.Pi / 4), -2, 0, 0, 2, 0, 2, -4, 0);
            b.Cube(At(1.5f, 1.5f, 0, 0, 0, Mathf.Pi / 4), 0, 0, 0, 2, 0, 2, 0, 0);
        }),
        P(0, 20, 0, Motion.SwingA, b =>
        {
            b.Cube(I, -1.5f, -2.5f, 0, 3, 5, 8, 0, 13);
            b.Cube(At(0, -4.5f, -1), 0, 0, 0, 0, 2, 4, 2, 3);
            b.Cube(At(0, 0, 8), 0, -2.5f, 0, 0, 5, 6, 20, 10);
        }),
    ]);

    private static readonly Model Axolotl = new(.42f,
    [
        P(0, 20, -4, Motion.Head, b =>
        {
            b.Cube(I, -4, -3, -5, 8, 5, 5, 0, 1);
            b.Cube(At(0, -3, -1), -4, -3, 0, 8, 3, 0, 3, 37);
            b.Cube(At(-4, 0, -1), -3, -5, 0, 3, 7, 0, 0, 40);
            b.Cube(At(4, 0, -1), 0, -5, 0, 3, 7, 0, 11, 40);
        }),
        P(0, 20, 5, Motion.Rigid, b =>
        {
            b.Cube(I, -4, -2, -9, 8, 4, 10, 0, 11);
            b.Cube(I, 0, -3, -8, 0, 5, 9, 2, 17);
            b.Cube(At(0, 0, 1), 0, -3, 0, 0, 5, 12, 2, 19);
        }),
        P(-3.5f, 21, 4, Motion.SwingA, b => b.Cube(Rot(0, 0, -1.2f), -1, 0, 0, 3, 5, 0, 2, 13)),
        P(3.5f, 21, 4, Motion.SwingB, b => b.Cube(Rot(0, 0, 1.2f), -1, 0, 0, 3, 5, 0, 2, 13)),
        P(-3.5f, 21, -3, Motion.SwingB, b => b.Cube(Rot(0, 0, -1.2f), -1, 0, 0, 3, 5, 0, 2, 13)),
        P(3.5f, 21, -3, Motion.SwingA, b => b.Cube(Rot(0, 0, 1.2f), -1, 0, 0, 3, 5, 0, 2, 13)),
    ]);

    private static readonly Model Parrot = new(.9f,
    [
        P(0, 15.69f, -2.76f, Motion.Head, b =>
        {
            b.Cube(I, -1, -1.5f, -1, 2, 3, 2, 2, 2);
            b.Cube(At(0, -2, -1), -1, -.5f, -2, 2, 1, 4, 10, 0);
            b.Cube(At(0, -.5f, -1.5f), -.5f, -1, -.5f, 1, 2, 1, 11, 7);
            b.Cube(At(0, -1.75f, -2.45f), -.5f, 0, -.5f, 1, 2, 1, 16, 7);
            b.Cube(At(0, -2.15f, .15f, -.2214f), 0, -4, -2, 0, 5, 4, 2, 18);
        }),
        P(0, 16.5f, -3, Motion.Rigid, b => b.Cube(Rot(.4937f), -1.5f, 0, -1.5f, 3, 6, 3, 2, 8)),
        P(0, 21.07f, 1.16f, Motion.Rigid, b => b.Cube(Rot(1.015f), -1.5f, -1, -1, 3, 4, 1, 22, 1)),
        P(1.5f, 16.94f, -2.76f, Motion.Rigid, b => b.Cube(Rot(-.6981f, -Mathf.Pi), -.5f, 0, -1.5f, 1, 5, 3, 19, 8)),
        P(-1.5f, 16.94f, -2.76f, Motion.Rigid, b => b.Cube(Rot(-.6981f, -Mathf.Pi), -.5f, 0, -1.5f, 1, 5, 3, 19, 8)),
        P(1, 22, -1.05f, Motion.SwingA, b => b.Cube(I, -.5f, 0, -.5f, 1, 2, 1, 14, 18)),
        P(-1, 22, -1.05f, Motion.SwingB, b => b.Cube(I, -.5f, 0, -.5f, 1, 2, 1, 14, 18)),
    ]);

    // Slime of size 1; bigger ones follow their recorded height. The see-through outer shell is the second layer.
    private static readonly Model Slime = new(.52f,
    [
        P(0, 0, 0, Motion.Rigid, b =>
        {
            b.Cube(I, -3, 17, -3, 6, 6, 6, 0, 16);
            b.Cube(I, -3.25f, 18, -3.5f, 2, 2, 2, 32, 0);
            b.Cube(I, 1.25f, 18, -3.5f, 2, 2, 2, 32, 4);
            b.Cube(I, 0, 21, -3.5f, 1, 1, 1, 32, 8);
        }),
        P(0, 0, 0, Motion.Rigid, b => b.Cube(I, -4, 16, -4, 8, 8, 8, 0, 0), 1),
    ]);

    // ArmorStandModel: the wooden poles, shoulder and hip bars and the base plate.
    private static readonly Model ArmorStand = new(1.975f,
    [
        P(0, 1, 0, Motion.Head, b => b.Cube(I, -1, -7, -1, 2, 7, 2, 0, 0)),
        P(0, 0, 0, Motion.Rigid, b =>
        {
            b.Cube(I, -6, 0, -1.5f, 12, 3, 3, 0, 26);
            b.Cube(I, -3, 3, -1, 2, 7, 2, 16, 0);
            b.Cube(I, 1, 3, -1, 2, 7, 2, 48, 16);
            b.Cube(I, -4, 10, -1, 8, 2, 2, 0, 48);
        }),
        P(-5, 2, 0, Motion.Rigid, b => b.Cube(I, -2, -2, -1, 2, 12, 2, 24, 0)),
        P(5, 2, 0, Motion.Rigid, b => b.Cube(I, 0, -2, -1, 2, 12, 2, 32, 16, mirror: true)),
        P(-1.9f, 12, 0, Motion.Rigid, b => b.Cube(I, -1, 0, -1, 2, 11, 2, 8, 0)),
        P(1.9f, 12, 0, Motion.Rigid, b => b.Cube(I, -1, 0, -1, 2, 11, 2, 40, 16, mirror: true)),
        P(0, 12, 0, Motion.Rigid, b => b.Cube(I, -6, 11, -6, 12, 1, 12, 0, 32)),
    ]);

    private static readonly Model Zombie = new(1.95f, Biped(true, 4, true));
    private static readonly Model Husk = new(1.95f, Biped(true, 4, true));
    private static readonly Model Player = new(1.8f, Biped(false, 4, true));
    private static readonly Model Skeleton = new(1.99f, Biped(false, 2, false));
    private static readonly Model Piglin = new(1.95f, Biped(false, 4, true));

    /// <summary>Every entity type with a model of its own (villagers aside).</summary>
    public static readonly string[] Ids =
    [
        "minecraft:pig", "minecraft:cow", "minecraft:mooshroom", "minecraft:sheep", "minecraft:chicken", "minecraft:creeper",
        "minecraft:spider", "minecraft:cave_spider", "minecraft:enderman", "minecraft:iron_golem", "minecraft:squid",
        "minecraft:glow_squid", "minecraft:zombie", "minecraft:drowned", "minecraft:husk", "minecraft:player", "minecraft:skeleton",
        "minecraft:stray", "minecraft:wither_skeleton", "minecraft:zombified_piglin", "minecraft:piglin", "minecraft:piglin_brute",
        "minecraft:zombie_villager", "minecraft:witch", "minecraft:horse", "minecraft:donkey", "minecraft:mule",
        "minecraft:skeleton_horse", "minecraft:zombie_horse", "minecraft:wolf", "minecraft:cat", "minecraft:ocelot",
        "minecraft:llama", "minecraft:trader_llama", "minecraft:bat", "minecraft:salmon", "minecraft:axolotl",
        "minecraft:parrot", "minecraft:slime", "minecraft:armor_stand"
    ];

    /// <summary>The model for an entity type, or null to keep it a simple box.</summary>
    public static Model? For(string id) => id switch
    {
        "minecraft:pig" => Pig,
        "minecraft:cow" or "minecraft:mooshroom" => Cow,
        "minecraft:sheep" => Sheep,
        "minecraft:chicken" => Chicken,
        "minecraft:creeper" => Creeper,
        "minecraft:spider" or "minecraft:cave_spider" => Spider,
        "minecraft:enderman" => Enderman,
        "minecraft:iron_golem" => IronGolem,
        "minecraft:squid" or "minecraft:glow_squid" => Squid,
        "minecraft:zombie" or "minecraft:drowned" => Zombie,
        "minecraft:husk" => Husk,
        "minecraft:player" => Player,
        "minecraft:skeleton" or "minecraft:stray" or "minecraft:wither_skeleton" => Skeleton,
        "minecraft:zombified_piglin" or "minecraft:piglin" or "minecraft:piglin_brute" => Piglin,
        "minecraft:horse" or "minecraft:mule" or "minecraft:skeleton_horse" or "minecraft:zombie_horse" => Horse,
        "minecraft:donkey" => Donkey,
        "minecraft:wolf" => Wolf,
        "minecraft:cat" or "minecraft:ocelot" => Cat,
        "minecraft:llama" or "minecraft:trader_llama" => Llama,
        "minecraft:bat" => Bat,
        "minecraft:salmon" => Salmon,
        "minecraft:axolotl" => Axolotl,
        "minecraft:parrot" => Parrot,
        "minecraft:slime" => Slime,
        "minecraft:armor_stand" => ArmorStand,
        _ => null
    };

    /// <summary>Mobs drawn with the villager model and their own texture.</summary>
    public static string? VillagerLike(string id) => id switch
    {
        "minecraft:zombie_villager" => "minecraft:entity/zombie_villager/zombie_villager",
        "minecraft:witch" => "minecraft:entity/witch",
        _ => null
    };

    /// <summary>Every texture id an appearance key names.</summary>
    public static IEnumerable<string> Textures(string look) => look.Split('|').Where(t => t.Contains('/'));

    private static readonly string[] Dyes =
        ["f9fffe", "f9801d", "c74ebd", "3ab3da", "fed83d", "80c71f", "f38baa", "474f52", "9d9d97", "169c9c", "8932b8",
         "3c44aa", "835432", "5e7c16", "b02e26", "1d1d21"];

    /// <summary>
    /// Appearance key "texture|second texture|tint" for an entity: the variant (pig, cow, chicken), mooshroom type
    /// and wool colour come from the save when the entity is a saved one, otherwise the plain look.
    /// </summary>
    public static string Look(string id, SceneEntity? saved, string? kind = null)
    {
        if (ThingModels.Handles(id)) return ThingModels.Look(id, saved, kind);
        string Variant(string fallback) =>
            (saved?.Data["variant"]?.GetValue<string>() ?? fallback).Replace("minecraft:", "");
        string name = id.Replace("minecraft:", "");
        string Pick(string key, string[] names) =>
            names[saved?.Data[key] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<int>(out var n) ? Math.Clamp(n & 0xFF, 0, names.Length - 1) : 0];
        return id switch
        {
            "minecraft:pig" => $"minecraft:entity/pig/{Variant("temperate")}_pig||",
            "minecraft:cow" => $"minecraft:entity/cow/{Variant("temperate")}_cow||",
            "minecraft:mooshroom" => $"minecraft:entity/cow/{(saved?.Data["Type"]?.GetValue<string>() == "brown" ? "brown" : "red")}_mooshroom||",
            "minecraft:chicken" => $"minecraft:entity/chicken/{Variant("temperate")}_chicken||",
            "minecraft:sheep" => "minecraft:entity/sheep/sheep|minecraft:entity/sheep/sheep_wool|" +
                Dyes[Math.Clamp(saved?.Data["Color"] is System.Text.Json.Nodes.JsonValue c && c.TryGetValue<sbyte>(out var color) ? color : 0, 0, 15)],
            "minecraft:creeper" => "minecraft:entity/creeper/creeper||",
            "minecraft:spider" or "minecraft:cave_spider" => $"minecraft:entity/spider/{name}||",
            "minecraft:enderman" => "minecraft:entity/enderman/enderman||",
            "minecraft:iron_golem" => "minecraft:entity/iron_golem/iron_golem||",
            "minecraft:squid" or "minecraft:glow_squid" => $"minecraft:entity/squid/{name}||",
            "minecraft:zombie" or "minecraft:husk" or "minecraft:drowned" => $"minecraft:entity/zombie/{name}||",
            "minecraft:player" => "minecraft:entity/player/wide/steve||",
            "minecraft:skeleton" or "minecraft:stray" or "minecraft:wither_skeleton" => $"minecraft:entity/skeleton/{name}||",
            "minecraft:zombified_piglin" or "minecraft:piglin" or "minecraft:piglin_brute" => $"minecraft:entity/piglin/{name}||",
            "minecraft:horse" => $"minecraft:entity/horse/horse_{Pick("Variant", ["white", "creamy", "chestnut", "brown", "black", "gray", "darkbrown"])}||",
            "minecraft:donkey" or "minecraft:mule" => $"minecraft:entity/horse/{name}||",
            "minecraft:skeleton_horse" => "minecraft:entity/horse/horse_skeleton||",
            "minecraft:zombie_horse" => "minecraft:entity/horse/horse_zombie||",
            "minecraft:wolf" => Variant("pale") is var wolf && wolf == "pale" ? "minecraft:entity/wolf/wolf||" : $"minecraft:entity/wolf/wolf_{wolf}||",
            "minecraft:cat" => $"minecraft:entity/cat/{Variant("tabby")}||",
            "minecraft:ocelot" => "minecraft:entity/cat/ocelot||",
            "minecraft:llama" or "minecraft:trader_llama" => $"minecraft:entity/llama/{Pick("Variant", ["creamy", "white", "brown", "gray"])}||",
            "minecraft:bat" => "minecraft:entity/bat||",
            "minecraft:salmon" => "minecraft:entity/fish/salmon||",
            "minecraft:axolotl" => $"minecraft:entity/axolotl/axolotl_{Pick("Variant", ["lucy", "wild", "gold", "cyan", "blue"])}||",
            "minecraft:parrot" => $"minecraft:entity/parrot/parrot_{Pick("Variant", ["red_blue", "blue", "green", "yellow_blue", "grey"])}||",
            "minecraft:slime" => "minecraft:entity/slime/slime|minecraft:entity/slime/slime|ffffff99",
            "minecraft:armor_stand" => "minecraft:entity/armorstand/wood||",
            _ => VillagerLike(id) is { } texture ? texture + "||" : ""
        };
    }

    // Living-entity renderer: scale(-1,-1,1); the pivot then moves to (−x, 1.501 − y, z) in blocks.
    private static readonly Transform3D Flip = new(Basis.FromScale(new Vector3(-1, -1, 1)), Vector3.Zero);

    /// <summary>One mesh per part, skinned with the look's textures (second texture tinted).</summary>
    public static Mesh[] Build(Model model, Texture2D? first, Texture2D? second, Color tint)
    {
        var materials = new[]
        {
            EntityMeshBuilder.Skin(first, new Color("8ca7a5")),
            EntityMeshBuilder.Skin(second, Colors.White)
        };
        if (materials[1] is StandardMaterial3D wool)
        {
            wool.AlbedoColor = tint;
            if (tint.A < 1) wool.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;   // the slime's shell
        }
        return model.Parts.Select(part =>
        {
            var texture = part.Layer == 0 ? first : second;
            var builder = new EntityMeshBuilder(texture?.GetWidth() ?? 64, texture?.GetHeight() ?? 32) { Base = Flip };
            part.Cubes(builder);
            return (Mesh)builder.Commit(materials[part.Layer]);
        }).ToArray();
    }

    /// <summary>Where a part's pivot sits in an unscaled, unrotated entity standing at the origin, in blocks.</summary>
    public static Vector3 Pivot(Part part) => new(-part.Pivot.X / 16f, 1.501f - part.Pivot.Y / 16f, part.Pivot.Z / 16f);
}
