using System.Buffers.Binary;
using fNbt;
using Shadowbox.Core;

// Pure lighting logic: time of day, the lightmap, face light choice and the stored-light lookup.
int passed = 0;
void Check(bool ok, string message) { if (!ok) throw new Exception("FAIL: " + message); passed++; }
bool Near(double a, double b, double e = 1e-3) => Math.Abs(a - b) <= e;

// Time of day (the game's own curves).
Check(Near(DayCycle.CelestialAngle(DayCycle.Noon), 0) && Near(DayCycle.CelestialAngle(DayCycle.Midnight), .5), "noon/midnight sun angle");
Check(Near(DayCycle.SkyDarken(DayCycle.Noon), 1) && Near(DayCycle.SkyDarken(DayCycle.Midnight), .2), "sky darkening day 1, night 0.2");
Check(Near(DayCycle.SkyDarken(DayCycle.Noon, rain: 1), 1 - 5 / 16.0 * .8, 1e-6), "rain takes 5/16 of the daylight");
Check(DayCycle.SkyDarken(DayCycle.Noon, 1, 1) < DayCycle.SkyDarken(DayCycle.Noon, 1, 0), "thunder darkens more");
Check(DayCycle.SkyDarken(DayCycle.Sunset) is > .2 and < 1, "sunset is in between");
for (long t = DayCycle.Noon; t < DayCycle.Midnight; t += 500)
    Check(DayCycle.SkyDarken(t + 500) <= DayCycle.SkyDarken(t) + 1e-9, $"afternoon gets darker at {t}");
Check(Near(DayCycle.SkyFactor(.2, flash: 1), 1) && Near(DayCycle.SkyFactor(1), 1), "lightning flash lights the sky fully");
Check(DayCycle.StarBrightness(DayCycle.Noon) == 0 && DayCycle.StarBrightness(DayCycle.Midnight) > .4, "stars only at night");
Check(DayCycle.StarBrightness(DayCycle.Midnight, rain: 1) == 0, "rain hides the stars");
Check(DayCycle.VisibleStars(12500) < .03 && DayCycle.VisibleStars(23500) < .03, "stars are next to invisible at dusk and dawn");
Check(DayCycle.VisibleStars(DayCycle.Midnight) > .99 && DayCycle.VisibleStars(DayCycle.Noon) == 0, "stars full at midnight, none at noon");
Check(DayCycle.VisibleStars(13000) < DayCycle.VisibleStars(13500), "stars come out as the sky darkens");
Check(DayCycle.SunsetGlow(DayCycle.Noon) is null && DayCycle.SunsetGlow(DayCycle.Sunset) is { A: > .3 }, "sunset glow");
Check(DayCycle.SunDirection(DayCycle.Sunrise + 300).X > .9 && DayCycle.SunDirection(DayCycle.Sunset - 300).X < -.9, "sun rises east, sets west");
Check(DayCycle.MoonPhase(0) == 0 && DayCycle.MoonPhase(24000 * 9 + 5) == 1 && DayCycle.MoonPhase(24000 * 8 + 100) == 0, "moon phase per day");
Check(DayCycle.Clock(DayCycle.Noon) == "12:00" && DayCycle.Clock(0) == "06:00" && DayCycle.Clock(DayCycle.Midnight) == "00:00", "clock");
Check(DayCycle.Wrap(24000L * 1000 + 13000) == 13000 && DayCycle.Wrap(-1) == 23999, "level.dat DayTime wraps");

// Lightmap.
var vanilla = LightStyle.Vanilla;
(double R, double G, double B) Map(double sky, double block, long time, LightStyle style, double rain = 0)
{
    double darken = DayCycle.SkyDarken(time, rain);
    return Lightmap.Color(sky, block, DayCycle.SkyFactor(darken), Lightmap.SkyLightColor(darken, style), style);
}
var noon = Map(15, 0, DayCycle.Noon, vanilla);
Check(noon.R > .97 && noon.G > .97 && noon.B > .97, $"noon in the open looks as before lighting ({noon})");
var night = Map(15, 0, DayCycle.Midnight, vanilla);
Check(night.R < .6 && night.B > night.R, $"midnight in the open is dark and bluish ({night})");
var torch = Map(0, 14, DayCycle.Midnight, vanilla);
Check(torch.R > .9 && torch.R >= torch.B, $"torch light is bright and warm ({torch})");
var cave = Map(0, 0, DayCycle.Noon, vanilla);
Check(cave.R < .1, $"a dark cave stays dark at noon ({cave})");
Check(Map(15, 0, DayCycle.Noon, vanilla, rain: 1).R < noon.R, "rain darkens the light");
for (int level = 0; level < 15; level++)
{
    Check(Map(level + 1, 0, DayCycle.Noon, vanilla).R >= Map(level, 0, DayCycle.Noon, vanilla).R, $"sky light grows with level {level}");
    Check(Map(0, level + 1, DayCycle.Midnight, vanilla).R >= Map(0, level, DayCycle.Midnight, vanilla).R, $"block light grows with level {level}");
}
Check(Map(8, 0, DayCycle.Noon, LightStyle.Soft).R > Map(8, 0, DayCycle.Noon, vanilla).R, "soft style lifts the shadows");
var warm = Map(0, 12, DayCycle.Midnight, LightStyle.WarmNight);
Check(warm.R - warm.B > torch.R - torch.B, "warm night style makes torches warmer");
Check(Map(0, 0, DayCycle.Midnight, LightStyle.Off) == (1, 1, 1), "no-lighting style is the old look");
Check(Lightmap.Brightness(0) == 0 && Lightmap.Brightness(1) == 1 && Near(Lightmap.Brightness(.5), .2), "brightness curve");

// 「光影效果」 (shader-pack-like styles): the first four styles are untouched, the new ones are opt-in.
foreach (var style in new[] { LightStyle.Vanilla, LightStyle.Soft, LightStyle.WarmNight, LightStyle.Off })
    Check(style.Effects is null && style.Look is null, $"{style.Name} has no effects (looks exactly as before)");
Check(LightStyle.All[0] == LightStyle.Vanilla && LightStyle.All[3] == LightStyle.Off && LightStyle.All[4] == LightStyle.HighQuality
    && LightStyle.All[5] == LightStyle.Cinematic, "style indices kept, new styles appended");
Check(LightStyle.MenuOrder.Order().SequenceEqual(Enumerable.Range(0, LightStyle.All.Count)) && LightStyle.MenuOrder[^1] == 3,
    "menu lists every style once, 不套用光照 last");
Check(LightStyle.HighQuality.Effects == ShaderEffects.All && LightStyle.Cinematic.Effects!.Shadows, "high-quality styles turn the effects on");
Check(LightStyle.HighQuality with { NightTint = (1, 1, 1), Effects = null, Look = null, Name = "原版" } == LightStyle.Vanilla,
    "高品質 keeps the vanilla lightmap (only a bluer night)");
Check(!ShaderEffects.None.Any && ShaderEffects.All.Any, "effects none/all");
Check(ShaderEffects.None.With("shadows,high") == ShaderEffects.None with { Shadows = true, Quality = ShadowQuality.High }, "effect spec on");
Check(ShaderEffects.All.With("-bloom,-haze,low") == ShaderEffects.All with { Bloom = false, Haze = false, Quality = ShadowQuality.Low }, "effect spec off");
Check(ShaderEffects.All.With("none") == ShaderEffects.None && ShaderEffects.None.With("all") == ShaderEffects.All, "effect spec none/all");
Check(ShadowSettings.For(ShadowQuality.Low).AtlasSize == 512 && ShadowSettings.For(ShadowQuality.Medium).AtlasSize == 2048 &&
    ShadowSettings.For(ShadowQuality.High).AtlasSize == 4096, "shadow map sizes 512/2048/4096");
Check(ShadowSettings.For(ShadowQuality.Low).Distance < ShadowSettings.For(ShadowQuality.Medium).Distance &&
    ShadowSettings.For(ShadowQuality.Medium).Distance < ShadowSettings.For(ShadowQuality.High).Distance, "shadow reach grows with quality");
Check(ShadowSettings.For(ShadowQuality.High).Bytes == 32L << 20 && ShadowSettings.For(ShadowQuality.Medium).Bytes == 8L << 20, "shadow map memory");

// Shadow strength against time and weather.
var noonShadow = SunLight.Shadow(DayCycle.Noon, 0, 0, 25);
Check(!noonShadow.Moon && noonShadow.Strength > .99 && noonShadow.Y > .85 && noonShadow.Z > .3, $"noon: full sun shadow, tilted south ({noonShadow})");
Check(SunLight.Shadow(DayCycle.Noon, 0, 0, 0).Z == 0, "no tilt: the game's east-west circle");
int horizonTicks = 0;
for (long t = 0; t < DayCycle.DayLength; t += 10)
    if (Math.Abs(DayCycle.SunDirection(t).Y) < .02) { horizonTicks++; Check(SunLight.Shadow(t, 0, 0, 25).Strength < .02, $"no shadow while the sun or moon is on the horizon ({t})"); }
Check(horizonTicks > 4, "the sun crosses the horizon twice a day");
Check(SunLight.Shadow(DayCycle.Sunset + 300, 0, 0, 25).Strength < SunLight.Shadow(DayCycle.Sunset - 2500, 0, 0, 25).Strength,
    "shadows weaken as the sun gets low");
var moonShadow = SunLight.Shadow(DayCycle.Midnight, 0, 0, 25);
Check(moonShadow.Moon && moonShadow.Y > .85 && moonShadow.Strength is > .3 and < .9, $"midnight: weaker moon shadow from above ({moonShadow})");
Check(moonShadow.Color.B > moonShadow.Color.R && noonShadow.Color.R >= noonShadow.Color.B, "moonlight bluish, sunlight warm");
var lowSun = SunLight.Shadow(DayCycle.Sunset + 300, 0, 0, 25);
Check(lowSun.Color.B < noonShadow.Color.B - .2, "low sun is orange");
Check(SunLight.Shadow(DayCycle.Noon, 1, 0, 25).Strength is > 0 and < .15, "rain mostly takes the shadows away");
Check(SunLight.Shadow(DayCycle.Noon, 1, 1, 25).Strength == 0, "a thunderstorm has no shadows");
Check(SunLight.Shadow(DayCycle.Noon, .5, 0, 25).Strength < noonShadow.Strength, "shadows fade while rain comes in");
Check(Near(SunLight.Shadow(DayCycle.Noon, 0, 0, 25, .5).Strength, .5), "the style's shadow depth scales the strength");
for (long t = 0; t < DayCycle.DayLength; t += 250)
{
    var sh = SunLight.Shadow(t, 0, 0, 25);
    Check(sh.Y >= -1e-9 && sh.Strength is >= 0 and <= 1, $"the shadow light is always above the horizon ({t})");
}
Check(SunLight.Wind(0, 0) == 1 && SunLight.Wind(1, 0) > 1.5 && SunLight.Wind(1, 1) > SunLight.Wind(1, 0), "wind stronger in rain and thunder");
Check(SunLight.Haze(DayCycle.Sunrise + 300, 0, .002) > SunLight.Haze(DayCycle.Noon, 0, .002) && SunLight.Haze(DayCycle.Noon, 1, .002) == 0,
    "haze thicker at dawn, none in rain");
Check(SunLight.Shafts(DayCycle.Sunset - 300, 0) > SunLight.Shafts(DayCycle.Noon, 0) && SunLight.Shafts(DayCycle.Sunset - 300, 1) == 0 &&
    SunLight.Shafts(DayCycle.Midnight, 0) < .25, "sun shafts strongest with a low sun, none in rain, faint at night");

// The shadow split of the lightmap (what the block shader computes per vertex).
double DarkenAt(long t) => DayCycle.SkyDarken(t);
var noSplit = SunLight.Split(15, 0, DayCycle.SkyFactor(1), Lightmap.SkyLightColor(1, vanilla), vanilla, 0, (1, 1, 1));
Check(noSplit.Base == Map(15, 0, DayCycle.Noon, vanilla) && noSplit.Extra == (0, 0, 0), "shadows off: the plain lightmap");
var split = SunLight.Split(15, 0, DayCycle.SkyFactor(1), Lightmap.SkyLightColor(1, vanilla), vanilla, .5, (1, 1, 1));
Check(Near(split.Base.R, noSplit.Base.R * .5, .02) && Near(split.Base.R + split.Extra.R, noSplit.Base.R, 1e-9),
    $"open air at noon: shadow keeps half, sun adds it back ({split})");
var caveSplit = SunLight.Split(0, 0, DayCycle.SkyFactor(1), Lightmap.SkyLightColor(1, vanilla), vanilla, .5, (1, 1, 1));
Check(caveSplit.Extra == (0, 0, 0) && caveSplit.Base == Map(0, 0, DayCycle.Noon, vanilla), "no sky light (caves, indoors): no sun at all");
var torchSplit = SunLight.Split(15, 14, DayCycle.SkyFactor(1), Lightmap.SkyLightColor(1, vanilla), vanilla, .5, (1, 1, 1));
Check(torchSplit.Base.R > split.Base.R + .1, "a torch keeps a shadowed wall lit");
var nightSplit = SunLight.Split(15, 0, DayCycle.SkyFactor(DarkenAt(DayCycle.Midnight)), Lightmap.SkyLightColor(DarkenAt(DayCycle.Midnight), vanilla),
    vanilla, moonShadow.Strength * .5, moonShadow.Color);
Check(nightSplit.Extra.B > nightSplit.Extra.R && nightSplit.Base.R < noSplit.Base.R, "moonlight adds a bluish light at night");
Check(SunLight.Split(15, 0, 1, (1, 1, 1), LightStyle.Off, .5, (1, 1, 1)).Extra == (0, 0, 0), "no shadows under 不套用光照");

// Vertex flags in the vertex colour's alpha.
Check(VertexFlags.Axis(0, 1, 0) == 3 && VertexFlags.Axis(0, 0, -1) == 6 && VertexFlags.Axis(-1, 0, 0) == 2 && VertexFlags.Axis(.7, 0, .7) == 0,
    "face axis codes (slanted plant crosses: 0)");
for (int axis = 0; axis <= 6; axis++)
for (int wave = 0; wave <= 15; wave++)
foreach (bool glow in new[] { false, true })
{
    byte code = VertexFlags.Pack(axis, wave, glow);
    Check(VertexFlags.Unpack(code) == (axis, wave, glow), "flag round trip");
    Check(Math.Abs(Math.Round((1 - VertexFlags.Alpha(code)) * 255) - code) < .01, "flag survives 8-bit alpha");
}
Check(VertexFlags.Alpha(0) == 1, "no flags = the old alpha of 1");
Check(VertexFlags.Kind("minecraft:oak_leaves") == WaveKind.Leaves && VertexFlags.Kind("minecraft:short_grass") == WaveKind.Plant &&
    VertexFlags.Kind("minecraft:wheat") == WaveKind.Plant && VertexFlags.Kind("minecraft:poppy") == WaveKind.Plant &&
    VertexFlags.Kind("minecraft:vine") == WaveKind.Hanging && VertexFlags.Kind("minecraft:stone") == WaveKind.None &&
    VertexFlags.Kind("minecraft:oak_sapling") == WaveKind.Plant, "which blocks wave");
Check(VertexFlags.Kind("minecraft:tall_grass", new Dictionary<string, string> { ["half"] = "upper" }) == WaveKind.TallUpper &&
    VertexFlags.Kind("minecraft:tall_grass", new Dictionary<string, string> { ["half"] = "lower" }) == WaveKind.TallLower, "two-block plants");
Check(VertexFlags.Wave(WaveKind.Plant, 0) == 0 && VertexFlags.Sway(VertexFlags.Wave(WaveKind.Plant, 1)) == 1, "plants rooted at the bottom, sway at the top");
Check(Near(VertexFlags.Sway(VertexFlags.Wave(WaveKind.TallLower, 1)), VertexFlags.Sway(VertexFlags.Wave(WaveKind.TallUpper, 0)), .01),
    "the two halves of a tall plant meet");
Check(VertexFlags.Wave(WaveKind.Leaves, .3) == VertexFlags.Leaves && VertexFlags.Wave(WaveKind.None, 1) == 0, "leaves move as a whole; stone not at all");
Check(VertexFlags.Kind("minecraft:kelp_plant") == WaveKind.Underwater && VertexFlags.Kind("minecraft:kelp") == WaveKind.Underwater &&
    VertexFlags.Wave(VertexFlags.Kind("minecraft:kelp_plant"), 0) == 0, "kelp is rooted like seagrass");
// Round 1 review: spec round trip, 自訂, shadow reach, haze at the camera distance, graphics, remembered choice.
foreach (var fx in new[] { ShaderEffects.None, ShaderEffects.All, ShaderEffects.All with { Bloom = false, Quality = ShadowQuality.High },
    ShaderEffects.None with { Waving = true, Quality = ShadowQuality.Low } })
    Check(ShaderEffects.None.With(fx.Spec) == fx, $"effect spec round trip ({fx.Spec})");
Check(!ShaderEffects.All.IsCustomFor(LightStyle.HighQuality) && (ShaderEffects.All with { Bloom = false }).IsCustomFor(LightStyle.HighQuality) &&
    !ShaderEffects.None.IsCustomFor(LightStyle.Vanilla) && (ShaderEffects.None with { Shadows = true }).IsCustomFor(LightStyle.Vanilla) &&
    !ShaderEffects.All.IsCustomFor(LightStyle.Off), "自訂 when the switches differ from the style's own");
var medium = ShadowSettings.For(ShadowQuality.Medium);
Check(medium.Reach(20) == medium.Distance && medium.Covers(20) && medium.Reach(150) == 198 && medium.Covers(150) &&
    medium.Reach(304) == medium.MaxDistance && !medium.Covers(304), "shadow reach follows the camera within the preset");
Check(ShadowSettings.For(ShadowQuality.Low).MaxDistance < medium.MaxDistance && medium.MaxDistance < ShadowSettings.For(ShadowQuality.High).MaxDistance,
    "reach limits grow with quality");
foreach (var look in new[] { ShaderLook.Balanced, ShaderLook.Cinematic })
    foreach (var t in new[] { DayCycle.Sunrise + 300.0, DayCycle.Noon, DayCycle.Sunset - 300.0 })
        foreach (var view in new[] { 20.0, 304 })
        {
            var fog = SunLight.HazeFog(t, 0, look.HazeDensity, view);
            Check(fog.Begin > view * 1.1 && fog.End > fog.Begin && fog.Amount is > 0 and <= .4, $"haze starts behind the target ({look.Tonemap}, {t}, {view})");
            Check(SunLight.HazeFog(t, 1, look.HazeDensity, view).Amount == 0, "no haze in rain");
        }
Check(SunLight.HazeFog(DayCycle.Noon, 0, .001, 300) is var h && h.End - h.Begin >= 96 && h.End - h.Begin <= 160 && h.Amount >= .1,
    "the haze builds up within about 128 blocks behind the target, enough to see");
Check(SunLight.HazeFog(DayCycle.Sunrise + 300, 0, .001, 50).Amount > SunLight.HazeFog(DayCycle.Noon, 0, .001, 50).Amount, "thicker haze at dawn");
Check(ShaderLook.Balanced.ShadowDepth >= .65 && ShaderLook.Cinematic.ShadowDepth >= .75 && ShaderLook.Cinematic.HazeDensity < .0018,
    "deeper shadows, thinner cinematic haze");
Check(Gpu.Classify("llvmpipe (LLVM 15.0.6, 256 bits)", 0) == GpuClass.Software && Gpu.Classify("SwiftShader Device", 0) == GpuClass.Software &&
    Gpu.Classify("Mesa Intel(R) UHD Graphics 620 (KBL GT2)", 0) == GpuClass.Integrated && Gpu.Classify("AMD Radeon(TM) Graphics", 0) == GpuClass.Integrated &&
    Gpu.Classify("NVIDIA GeForce RTX 3060/PCIe/SSE2", 0) == GpuClass.Dedicated && Gpu.Classify("Intel(R) Arc(TM) A770 Graphics", 0) == GpuClass.Dedicated &&
    Gpu.Classify("Whatever", 2) == GpuClass.Dedicated && Gpu.Classify("Whatever", 1) == GpuClass.Integrated && Gpu.Classify("x", 4) == GpuClass.Software &&
    Gpu.Classify("", 0) == GpuClass.Unknown, "graphics classification");
Check(Gpu.LikelySlow(GpuClass.Software) && Gpu.LikelySlow(GpuClass.Integrated) && !Gpu.LikelySlow(GpuClass.Dedicated) && !Gpu.LikelySlow(GpuClass.Unknown),
    "which graphics get the slow warning");
var prefs = new LightPreferences(4, ShaderEffects.All with { Bloom = false });
Check(LightPreferences.Parse(prefs.Format()) == prefs && LightPreferences.Parse(null) == LightPreferences.Default &&
    LightPreferences.Parse("style=99;fx=bogus") == LightPreferences.Default && LightPreferences.Parse("garbage") == LightPreferences.Default,
    "remembered 光影 choice round trip, bad text gives the default");
// Quitting under 「不套用光照」 (or after a fallback) keeps the parked style and its own switches.
var parked = new LightPreferences(3, ShaderEffects.All with { Bloom = false }, (4, ShaderEffects.All with { Bloom = false, Shadows = false }));
Check(parked.Format().Contains(";prev=4;prevfx=") && LightPreferences.Parse(parked.Format()) == parked &&
    LightPreferences.Parse("style=3;fx=none;prev=99;prevfx=none").Parked is null && LightPreferences.Parse("style=3;fx=none;prev=4").Parked is null &&
    LightPreferences.Parse(prefs.Format()).Parked is null,
    "parked 光影 choice round trip; a bad or half parked choice is dropped");
Check(prefs.Restore(GpuClass.Dedicated) == (prefs, false) && prefs.Restore(GpuClass.Unknown) == (prefs, false) &&
    prefs.Restore(GpuClass.Integrated) == (prefs, false) &&
    prefs.Restore(GpuClass.Software) == (LightPreferences.Default with { Parked = (4, prefs.Effects) }, true) &&
    !new LightPreferences(3, ShaderEffects.All, (4, ShaderEffects.All)).Restore(GpuClass.Software).FellBack &&
    new LightPreferences(0, ShaderEffects.None with { Shadows = true }).Restore(GpuClass.Software).FellBack &&
    !new LightPreferences(4, ShaderEffects.None with { Water = true, Waving = true }).Restore(GpuClass.Software).FellBack &&
    new LightPreferences(1, ShaderEffects.None).Restore(GpuClass.Software) == (new LightPreferences(1, ShaderEffects.None), false),
    "heavy effects are not restored under software rendering; integrated graphics and cheap effects are");

// Face light choice.
Check(BlockLighting.Pack(15, 3) == 0xF3 && BlockLighting.Sky(0xF3) == 15 && BlockLighting.Block(0xF3) == 3, "packing");
var open = BlockLighting.Corner(0xF0, 0xF0, 0xF0, 0xF0, true, true);
Check(open == (15f, 0f), "open ground corner");
var wall = BlockLighting.Corner(0xF0, 0x00, 0xF0, 0xC0, false, true);
Check(wall == (14.25f, 0f), $"solid side counts as the centre ({wall})");
var hidden = BlockLighting.Corner(0x80, 0x00, 0x00, 0xF0, false, false);
Check(hidden == (8f, 0f), $"diagonal hidden behind two solid sides ({hidden})");
Check(BlockLighting.Inner(0x00, 0xF0, true) == 0xF0 && BlockLighting.Inner(0x5A, 0xF0, false) == 0x5A, "inner face light");
Check(BlockLighting.Flat(0x00, 0x7E) == 0x7E && BlockLighting.Flat(0xF0, 0x7E) == 0xF0, "flat face light");
Check(BlockLighting.Emission("minecraft:glowstone", null) == 15 && BlockLighting.Emission("minecraft:stone", null) == 0, "emission");
Check(BlockLighting.Emission("minecraft:furnace", new Dictionary<string, string> { ["lit"] = "true" }) == 13 &&
      BlockLighting.Emission("minecraft:furnace", new Dictionary<string, string> { ["lit"] = "false" }) == 0, "lit furnace");
Check(BlockLighting.Emission("minecraft:respawn_anchor", new Dictionary<string, string> { ["charges"] = "4" }) == 15, "anchor");

// Stored light read from a save, including sections that leave their sky light out.
var world = Path.Combine(Path.GetTempPath(), "shadowbox-light-" + Guid.NewGuid());
Directory.CreateDirectory(Path.Combine(world, "region"));
File.WriteAllBytes(Path.Combine(world, "level.dat"), [0]);
try
{
    WriteChunk();
    var contents = SavedWorldContents.Read(world, new AreaSelection("overworld", [new(0, 0), new(15, 0), new(15, 15), new(0, 15)], false, 0, 47));
    var terrain = contents.Terrain;
    Check(terrain.Light(5, 1, 5) == BlockLighting.Pack(11, 14), $"stored sky and block light ({terrain.Light(5, 1, 5):X2})");
    Check(terrain.Light(6, 1, 5) == BlockLighting.Pack(11, 0), "neighbour cell");
    Check(terrain.Light(3, 20, 3) == BlockLighting.Pack(9, 0) && terrain.Light(4, 20, 3) == BlockLighting.Pack(15, 0),
        "missing sky light comes from the section above");
    Check(terrain.Light(3, 40, 3) == BlockLighting.Pack(9, 0), "section above keeps its own array");
    Check(terrain.Light(3, 100, 3) == BlockLighting.Daylight, "above the selection is daylight");
    Check(terrain.Light(3, -1, 3) == BlockLighting.Daylight && terrain.Light(16, 1, 3) == BlockLighting.Daylight,
        "cut sides of the selection look into daylight");
    Check(terrain.LightSections.Full == 3, $"uniform sections are not stored in full ({terrain.LightSections})");
    Check(contents.Fluids.Count == 0, "fixture has no fluids");
}
finally { Directory.Delete(world, true); }

// Where to centre a selection: the single-player position, else the world spawn.
var levelFolder = Directory.CreateTempSubdirectory("shadowbox-level-").FullName;
try
{
    string level = Path.Combine(levelFolder, "level.dat");
    void Level(params NbtTag[] tags) => new NbtFile(new NbtCompound("") { new NbtCompound("Data", tags) }).SaveToFile(level, NbtCompression.GZip);
    Level(new NbtLong("DayTime", 30000), new NbtInt("SpawnX", -12), new NbtInt("SpawnZ", 40),
        new NbtCompound("Player") { new NbtList("Pos", new NbtTag[] { new NbtDouble(100.5), new NbtDouble(64), new NbtDouble(-200.25) }),
            new NbtString("Dimension", "minecraft:overworld") });
    var meta = WorldMetadata.Read(level);
    Check(meta.PlayerPosition == (100.5, 64, -200.25) && meta.PlayerDimension == "minecraft:overworld", "single-player position is read");
    Check(meta.Spawn == (-12, 40) && meta.DayTime == 30000, "world spawn is read");
    Level(new NbtInt("SpawnX", 7), new NbtInt("SpawnZ", 8));
    meta = WorldMetadata.Read(level);
    Check(meta.PlayerPosition is null && meta.Spawn == (7, 8), "a server world has no player position");
    var square = new AreaSelection("overworld", AreaSelection.Square(100, -200, 64), true, 0, 0);
    square.Validate();
    Check(square.MinX == 36 && square.MaxX == 164 && square.MinZ == -264 && square.MaxZ == -136, "square around a point");
    Check(new AreaSelection("overworld", AreaSelection.Square(655, -574, 144), true, 0, 0).ChunkCount ==
        (long)(AreaSelection.Chunk(799) - AreaSelection.Chunk(511) + 1) * (AreaSelection.Chunk(-430) - AreaSelection.Chunk(-718) + 1), "chunk count of the bounding box");
    Check(new AreaSelection("overworld", [new(511, -688), new(800, -688), new(800, -461), new(511, -461)], true, 0, 0).ChunkCount == 300,
        "the 300-chunk test area counts 300");
    Check(AreaSelection.EstimatedMegabytes(300) is > 840 and < 900, "estimate matches the 300-chunk area while playing (≈ 860 MB)");
    Check(AreaSelection.EstimatedMegabytes(300, .25) < AreaSelection.EstimatedMegabytes(300), "a lower height range estimates less");
    Check(new AreaSelection("overworld", AreaSelection.Square(0, 0, 8), false, 0, 95).HeightFraction == .25, "height share of the range");
}
finally { Directory.Delete(levelFolder, true); }
Console.WriteLine($"PASS: {passed} checks — day cycle, lightmap, styles, shader effects (shadows, wind, haze, flags), face light, emission, stored light lookup, area helpers");

void WriteChunk()
{
    var root = new NbtCompound("") { new NbtInt("DataVersion", 4440), new NbtInt("xPos", 0), new NbtInt("zPos", 0), new NbtString("Status", "minecraft:full") };
    var sections = new NbtList("sections", NbtTagType.Compound);
    byte[] Nibbles(Func<int, int, int, int> value)
    {
        var data = new byte[2048];
        for (int i = 0; i < 4096; i++) data[i >> 1] |= (byte)(value(i & 15, i >> 8, (i >> 4) & 15) << ((i & 1) * 4));
        return data;
    }
    NbtCompound Air() => new("block_states") { new NbtList("palette", new NbtTag[] { new NbtCompound { new NbtString("Name", "minecraft:air") } }) };
    // Section 0: stone floor at y = 0, sky light 11 above it, a torch's 14 at (5, 1, 5).
    var palette = new NbtList("palette", new NbtTag[] { new NbtCompound { new NbtString("Name", "minecraft:air") }, new NbtCompound { new NbtString("Name", "minecraft:stone") } });
    var packed = new long[256];
    for (int i = 0; i < 256; i++) packed[i / 16] |= 1L << ((i % 16) * 4);
    sections.Add(new NbtCompound { new NbtByte("Y", 0), new NbtCompound("block_states") { palette, new NbtLongArray("data", packed) },
        new NbtByteArray("SkyLight", Nibbles((x, y, z) => y == 0 ? 0 : 11)), new NbtByteArray("BlockLight", Nibbles((x, y, z) => x == 5 && y == 1 && z == 5 ? 14 : 0)) });
    // Section 1: no light arrays at all; section 2: full daylight except column (3, 3).
    sections.Add(new NbtCompound { new NbtByte("Y", 1), Air() });
    sections.Add(new NbtCompound { new NbtByte("Y", 2), Air(), new NbtByteArray("SkyLight", Nibbles((x, y, z) => x == 3 && z == 3 ? 9 : 15)) });
    root.Add(sections);
    using var compressed = new MemoryStream();
    new NbtFile(root).SaveToStream(compressed, NbtCompression.ZLib);
    var payload = compressed.ToArray(); int count = (payload.Length + 5 + 4095) / 4096;
    var bytes = new byte[8192 + count * 4096];
    bytes[2] = 2; bytes[3] = (byte)count;
    BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8192), payload.Length + 1); bytes[8196] = 2; payload.CopyTo(bytes, 8197);
    File.WriteAllBytes(Path.Combine(world, "region", "r.0.0.mca"), bytes);
}
