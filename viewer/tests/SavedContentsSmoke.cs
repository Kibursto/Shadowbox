using Godot;
using Shadowbox.Core;

namespace Shadowbox.Viewer;

public partial class SavedContentsSmoke : Node
{
    public override async void _Ready()
    {
        VoxelPreview.LightPreferencesPath = null;   // the 「光影」 choice of a real run is neither read nor changed
        try
        {
            var args = OS.GetCmdlineUserArgs();
            bool large = args.Contains("--large");
            bool local = args.Contains("--local");
            var selection = large
                ? new AreaSelection("overworld", [new(511, -688), new(800, -688), new(800, -461), new(511, -461)], true, 0, 0)
                : new AreaSelection("overworld", [new(0, 0), new(12, 0), new(12, 12), new(0, 12)], false, 70, 78);
            var contents = SavedWorldContents.Read(args[0], selection);
            var entities = contents.Scene.Entities ?? [];
            var blocks = contents.Scene.BlockEntities ?? [];
            if (!large)
            {
                Check(entities.Any(e => e.Id == "minecraft:cow"), "Fixture cow missing");
                Check(entities.Any(e => e.Id == "minecraft:villager"), "Fixture villager missing");
                Check(blocks.Any(e => e.Id == "minecraft:chest"), "Fixture chest missing");
                Check(contents.Fluids.Any(f => f.Kind == "minecraft:water"), "Fixture water missing");
                Check(contents.Fluids.Any(f => f.Kind == "minecraft:lava"), "Fixture lava missing");
            }
            VoxelPreview.AutoPlayLife = false;   // stills and checks need the mobs where the save left them
            var preview = new VoxelPreview();
            AddChild(preview);
            var resources = args.Length > 2 ? args[2] : null;
            preview.OpenSavedContents(contents, resources);
            if (resources is not null)
            {
                Check(preview.PreviewMesh.SurfaceGetMaterial(0) is ShaderMaterial, "Terrain did not use client textures");
                // Lighting: the shared block shader takes the stored light out of the texture coordinates.
                var material = (ShaderMaterial)preview.PreviewMesh.SurfaceGetMaterial(0);
                Check(material.Shader.Code.Contains("sb_lightmap"), "Block shader has no lightmap");
                var uv = preview.PreviewMesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.TexUV].AsVector2Array();
                Check(uv.Length > 0 && uv.All(v => v.X >= 1 && v.Y >= 1), "Terrain vertices carry no light");
                Check(uv.Any(v => Mathf.Floor(v.X / 4) > 0), "No terrain face has sky light");
            }
            // The view opens at the save's time (fixture level.dat: DayTime 6000, noon); time and style switch freely.
            Check(Mathf.IsEqualApprox((float)preview.DayNight.Time, DayCycle.Noon), "Did not start at the saved DayTime");
            preview.SetTime(DayCycle.Midnight, false);
            foreach (int style in new[] { 1, 2, 3, 0 }) preview.SetLightStyle(style);
            Check(preview.DayNight.StyleIndex == 0 && Mathf.IsEqualApprox((float)preview.DayNight.Time, DayCycle.Midnight), "Time or style not applied");
            Check(All(preview).OfType<Label>().Any(l => l.Text.StartsWith("你離開時是第 1 天 12:00")), "No hint about the saved time");
            var slider = All(preview).OfType<HSlider>().Single(s => s.MaxValue == DayCycle.DayLength - 1);
            Check(slider.Value == 0, "Time slider does not run by the clock (midnight = 00:00 at the left)");
            preview.SetLightStyle(3);
            Check(!slider.Editable && All(preview).OfType<Label>().Single(l => l.Text == "此風格不分日夜").Visible, "Time row not greyed out without lighting");
            preview.SetLightStyle(0);
            Check(slider.Editable, "Time row stays greyed out");
            // 「光影效果」: opt-in. 原版 has no shadow or glow; 高品質 turns them on with uniforms and Environment
            // settings and a swap among fixed shader variants (no mesh rebuild); each switch works on its own.
            preview.SetTime(DayCycle.Noon, false);
            var environment = All(preview).OfType<WorldEnvironment>().Single().Environment;
            var blockShaders = SceneShaders(preview);
            Check(blockShaders.Count > 0 && blockShaders.All(sh => !sh.Code.Contains("VERTEX += sb_wave_offset") && !sh.Code.Contains("void light()")),
                "原版 does not use the plain shaders of before");
            Check(!preview.DayNight.CastsShadows && !environment.GlowEnabled && environment.TonemapMode == Godot.Environment.ToneMapper.Linear,
                "原版 has shadows or glow");
            int rebuilds = preview.VisualRebuilds;
            preview.SetLightStyle(4);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(preview.DayNight.ActiveEffects == ShaderEffects.All, "高品質 does not turn the effects on");
            Check(preview.DayNight.CastsShadows && environment.GlowEnabled, "高品質 casts no shadow or has no glow");
            Check(preview.VisualRebuilds == rebuilds, "Changing the style rebuilt the scene");
            var boxes = All(preview).OfType<CheckBox>().ToDictionary(b => b.Text);
            foreach (var name in new[] { "陰影", "植物擺動", "水面", "泛光", "光束", "薄霧" })
                Check(boxes.TryGetValue(name, out var box) && box.ButtonPressed, $"No 「{name}」 switch, or it is off under 高品質");
            var styleMenu = All(preview).OfType<OptionButton>().Single(o => o.ItemCount == LightStyle.All.Count);
            Check(!styleMenu.Text.Contains("自訂"), "高品質 with its own switches is marked 自訂");
            // Dusk, night and dawn with 「陰影」 on: the shadow map keeps its size (no reallocation, no memory climb).
            int atlas = DayNight.AtlasChanges;
            foreach (var t in new[] { DayCycle.Sunset - 200.0, DayCycle.Sunset + 400, DayCycle.Midnight, 23200, 23900, DayCycle.Noon })
                preview.SetTime(t, false);
            Check(DayNight.AtlasChanges == atlas, $"The shadow map was resized over a day ({DayNight.AtlasChanges - atlas} times)");
            // The haze leaves what the camera looks at clear: at the default camera and at the default distance of a
            // medium area (about 300 blocks), the centre of the picture is the same with and without it (within 5 %),
            // for both high-quality styles. Measured on the rendered frame, not the fog settings.
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var distanceField = typeof(VoxelPreview).GetField("_distance", flags)!;
            var updateCamera = typeof(VoxelPreview).GetMethod("UpdateCamera", flags)!;
            float defaultDistance = (float)typeof(VoxelPreview).GetField("_surfaceDistance", flags)!.GetValue(preview)!;
            async Task<Color> Centre(float distance)
            {
                distanceField.SetValue(preview, distance);
                updateCamera.Invoke(preview, null);
                for (int i = 0; i < 4; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                var image = preview.GetTexture().GetImage();
                int cx = image.GetWidth() / 2, cy = image.GetHeight() / 2, half = 4;
                float r = 0, g = 0, b = 0; int n = 0;
                for (int y = cy - half; y < cy + half; y++)
                    for (int x = cx - half; x < cx + half; x++) { var c = image.GetPixel(x, y); r += c.R; g += c.G; b += c.B; n++; }
                return new Color(r / n, g / n, b / n);
            }
            foreach (int style in new[] { 4, 5 })
            {
                preview.SetLightStyle(style);
                foreach (float distance in new[] { defaultDistance, 304f })
                {
                    var hazy = await Centre(distance);
                    preview.SetEffects(preview.DayNight.Effects with { Haze = false });
                    var clear = await Centre(distance);
                    preview.SetEffects(preview.DayNight.Effects with { Haze = true });
                    Check(Math.Abs(hazy.R - clear.R) <= Math.Max(.05f * clear.R, 3 / 255f) && Math.Abs(hazy.G - clear.G) <= Math.Max(.05f * clear.G, 3 / 255f) &&
                        Math.Abs(hazy.B - clear.B) <= Math.Max(.05f * clear.B, 3 / 255f),
                        $"Haze tints what the camera looks at ({LightStyle.All[style].Name}, {distance:0} blocks: {hazy} vs {clear})");
                }
            }
            // ...but it does show beyond: with the camera 150 blocks from the selection and looking at a point 10 blocks
            // away, the selection (behind the haze's start) is visibly hazier with it than without.
            preview.SetLightStyle(4);
            var surfaceTarget = (Vector3)typeof(VoxelPreview).GetField("_surfaceTarget", flags)!.GetValue(preview)!;
            float farYaw = (float)typeof(VoxelPreview).GetField("_yaw", flags)!.GetValue(preview)!, farPitch = .6f;
            var towardCamera = new Vector3(Mathf.Sin(farYaw) * Mathf.Cos(farPitch), Mathf.Sin(farPitch), Mathf.Cos(farYaw) * Mathf.Cos(farPitch));
            var targetField = typeof(VoxelPreview).GetField("_target", flags)!;
            var savedView = ((Vector3)targetField.GetValue(preview)!, farYaw, (float)typeof(VoxelPreview).GetField("_pitch", flags)!.GetValue(preview)!,
                (float)distanceField.GetValue(preview)!);
            preview.View(surfaceTarget + towardCamera * 140, farYaw, farPitch, 10);
            preview.DayNight.ViewDistance = 10;
            var farHazy = await Centre(10);
            preview.SetEffects(preview.DayNight.Effects with { Haze = false });
            var farClear = await Centre(10);
            preview.SetEffects(preview.DayNight.Effects with { Haze = true });
            float farChange = Math.Max(Math.Abs(farHazy.R - farClear.R), Math.Max(Math.Abs(farHazy.G - farClear.G), Math.Abs(farHazy.B - farClear.B)));
            Check(farChange >= 6 / 255f, $"The haze does not show beyond the target ({farHazy} vs {farClear})");
            preview.View(savedView.Item1, savedView.Item2, savedView.Item3, savedView.Item4);   // back on the selection: later checks need it in view
            preview.DayNight.ViewDistance = savedView.Item4;
            // Rain eases in over the haze: on its first frame the haze is fading, not gone.
            preview.Weather.EaseSeconds = 5;
            preview.SetWeather(WeatherKind.Rain);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(environment.FogMode == Godot.Environment.FogModeEnum.Depth && environment.FogDensity > 0 && preview.Weather.Level > 0,
                $"The haze vanishes as rain starts ({environment.FogMode}, {environment.FogDensity}, level {preview.Weather.Level})");
            // With no easing (as the review shots use) rain still turns to snow; Settle jumps there without easing.
            preview.Weather.EaseSeconds = 0;
            for (int i = 0; i < 3; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            preview.SetWeather(WeatherKind.Snow);
            for (int i = 0; i < 4; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(preview.Weather.Showing == WeatherKind.Snow && preview.Weather.SnowAmount == 1 && preview.Weather.Level > .99f,
                $"Rain does not turn to snow with EaseSeconds 0 (showing {preview.Weather.Showing}, level {preview.Weather.Level})");
            preview.Weather.EaseSeconds = 5;
            preview.SetWeather(WeatherKind.Rain);
            preview.Weather.Settle();
            Check(preview.Weather.Showing == WeatherKind.Rain && preview.Weather.Level == 1 && preview.Weather.SnowAmount == 0, "Settle does not jump to the weather");
            // Steady rain at half strength gets its full fog with the haze on, the same as with it off.
            preview.SetWeather(WeatherKind.Rain, .5f);
            preview.Weather.Settle();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            float halfRainFog = environment.FogDensity;
            preview.SetEffects(preview.DayNight.Effects with { Haze = false });
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(environment.FogMode == Godot.Environment.FogModeEnum.Exponential && Mathf.IsEqualApprox(halfRainFog, environment.FogDensity, 1e-6f) &&
                Mathf.IsEqualApprox(halfRainFog, .0035f * .5f, 1e-5f), $"Steady 50 % rain loses fog with the haze on ({halfRainFog} vs {environment.FogDensity})");
            preview.SetEffects(preview.DayNight.Effects with { Haze = true });
            preview.SetWeather(WeatherKind.Clear);
            preview.Weather.Settle();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            // An empty check box shows on the dark toolbar, greyed too.
            foreach (var iconName in new[] { "unchecked", "unchecked_disabled" })
                Check(boxes["陰影"].GetThemeIcon(iconName).GetImage().GetPixel(1, 8).A >= .25f, $"The empty check box ({iconName}) has no visible outline");
            preview.SetLightStyle(4);
            // The effects say that shadows do not reach far: at 304 blocks, not at 40.
            distanceField.SetValue(preview, 304f);
            preview.DayNight.ViewDistance = 304;
            Check(!preview.DayNight.ShadowsReachView, "Shadows claim to reach 304 blocks at 中");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var labels = All(preview).OfType<Label>().ToList();
            Check(labels.Any(l => l.Text.Contains("遠處沒有陰影")), "No 「遠處沒有陰影」 note with the camera far away");
            distanceField.SetValue(preview, 40f);
            preview.DayNight.ViewDistance = 40;
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(preview.DayNight.ShadowsReachView && !labels.Any(l => l.Text.Contains("遠處沒有陰影")), "「遠處沒有陰影」 stays with the camera close");
            var lit = SceneShaders(preview);
            Check(lit.Count == blockShaders.Count && lit.All(sh => sh.Code.Contains("void light()")), "Shadows do not switch to the lit shader variants");
            boxes["陰影"].ButtonPressed = false;
            Check(!preview.DayNight.CastsShadows && !preview.DayNight.Effects.Shadows && environment.GlowEnabled, "The shadow switch did not work alone");
            boxes["泛光"].ButtonPressed = false;
            Check(!environment.GlowEnabled, "The glow switch did not work");
            Check(styleMenu.Text.Contains("自訂"), $"Changed switches are not marked 自訂 ({styleMenu.Text})");
            preview.SetLightStyle(3);
            Check(boxes["陰影"].Disabled && !preview.DayNight.CastsShadows && !environment.GlowEnabled, "Effects stay on under 不套用光照");
            Check(boxes["水面"].ButtonPressed && boxes["水面"].Disabled, "不套用光照 clears the switches instead of greying them");
            var qualityLabel = All(preview).OfType<Label>().Single(l => l.Text == "陰影品質");
            Check(qualityLabel.Modulate.A < 1, "「陰影品質」 is not greyed under 不套用光照");
            // Back to the style used before 不套用光照: its switches as they were; another style: that style's own.
            preview.SetLightStyle(4);
            Check(!boxes["陰影"].Disabled && boxes["水面"].ButtonPressed && !boxes["泛光"].ButtonPressed && !preview.DayNight.CastsShadows &&
                styleMenu.Text.Contains("自訂"), "Back from 不套用光照 does not restore the switches of before");
            preview.SetLightStyle(1);
            Check(!boxes["水面"].ButtonPressed && !styleMenu.Text.Contains("自訂"), "Another lit style does not reset the switches");
            preview.SetLightStyle(0);
            preview.SetLightStyle(3);
            preview.SetLightStyle(4);
            Check(preview.DayNight.Effects == ShaderEffects.All && !styleMenu.Text.Contains("自訂"), "原版 → 不套用光照 → 高品質 does not turn all effects on");
            preview.SetLightStyle(0);
            preview.SetEffects(ShaderEffects.None with { Shadows = true });
            Check(preview.DayNight.CastsShadows && boxes["陰影"].ButtonPressed, "Shadows cannot be added to 原版");
            preview.DayNight.Hidden = true;
            Check(!preview.DayNight.CastsShadows, "A minimised window still draws the shadow map");
            preview.DayNight.Hidden = false;
            preview.SetEffects(ShaderEffects.None with { Waving = true });
            var waving = SceneShaders(preview);
            if (resources is not null)
                Check(waving.Any(sh => sh.Code.Contains("VERTEX += sb_wave_offset")) && waving.All(sh => !sh.Code.Contains("void light()")),
                    "Wind alone does not switch to the unshaded variant with wind");
            preview.SetLightStyle(0);
            var after = SceneShaders(preview);
            Check(after.SetEquals(blockShaders) && after.Count <= 6 && after.All(sh => sh.Code.Contains("unshaded")),
                $"原版 does not go back to the plain shaders of before ({blockShaders.Count} before, {after.Count} after)");
            // The 「光影」 choice is remembered; on slow graphics a high-quality one is not restored.
            VoxelPreview.LightPreferencesPath = "user://smoke-light.cfg";
            preview.SetLightStyle(4);
            preview.SetEffects(preview.DayNight.Effects with { Bloom = false });
            var saved = VoxelPreview.LoadLightPreferences();
            Check(saved.Style == 4 && !saved.Effects.Bloom && saved.Effects.Shadows, $"The 光影 choice was not saved ({saved.Format()})");
            Check(saved.Restore(GpuClass.Software).FellBack && saved.Restore(GpuClass.Software).Applied.Style == 0 &&
                saved.Restore(GpuClass.Dedicated).Applied == saved, "Restoring the 光影 choice ignores the graphics");
            // Restarting (the remembered choice read again into a cleared view): a style parked by 「不套用光照」 or by the
            // software fallback gives its own switches back when picked again; any other style gets its defaults.
            var restore = typeof(VoxelPreview).GetMethod("RestoreLightPreferences", flags)!;
            var realGpu = VoxelPreview.Gpu;
            void Restart(GpuClass gpu)
            {
                VoxelPreview.LightPreferencesPath = null;
                preview.SetLightStyle(1);
                VoxelPreview.LightPreferencesPath = "user://smoke-light.cfg";
                VoxelPreview.Gpu = gpu;
                restore.Invoke(preview, null);
            }
            var customFx = ShaderEffects.All with { Bloom = false };
            preview.SetLightStyle(3);
            Restart(GpuClass.Dedicated);
            Check(preview.DayNight.StyleIndex == 3 && VoxelPreview.LoadLightPreferences().Parked == (4, customFx), $"不套用光照 does not remember the style before it ({VoxelPreview.LoadLightPreferences().Format()})");
            preview.SetLightStyle(4);
            Check(preview.DayNight.Effects == customFx, $"Restart on 不套用光照, back to 高品質: customFx switches lost ({preview.DayNight.Effects.Spec})");
            foreach (int other in new[] { 5, 0 })
            {
                preview.SetLightStyle(3);
                Restart(GpuClass.Dedicated);
                preview.SetLightStyle(other);
                Check(preview.DayNight.Effects == (LightStyle.All[other].Effects ?? ShaderEffects.None),
                    $"Restart on 不套用光照, then {LightStyle.All[other].Name}: got another style's switches ({preview.DayNight.Effects.Spec})");
            }
            preview.SetLightStyle(4);
            preview.SetEffects(customFx);
            Restart(GpuClass.Software);
            Check(preview.DayNight.StyleIndex == 0 && VoxelPreview.LoadLightPreferences().Parked == (4, customFx), "The software fallback forgets the 高品質 switches");
            Restart(GpuClass.Software);   // a second start still on 原版 keeps them parked
            preview.SetLightStyle(4);
            Check(preview.DayNight.Effects == customFx, $"After the software fallback, 高品質 does not get its switches back ({preview.DayNight.Effects.Spec})");
            VoxelPreview.Gpu = realGpu;
            DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath("user://smoke-light.cfg"));
            VoxelPreview.LightPreferencesPath = null;
            preview.SetLightStyle(0);
            if (resources is not null)
            {
                var colors = preview.PreviewMesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Color].AsColorArray();
                Check(colors.Any(c => c.A < 1), "Terrain vertices carry no face axis (vertex colour alpha)");
            }
            preview.SetTime(DayCycle.Midnight, false);
            var panel = All(preview).OfType<PanelContainer>().First();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            float open = panel.Size.Y;
            preview.ToolbarCollapsed = true;
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(panel.Size.Y < open / 3, $"Folded toolbar does not free the screen ({panel.Size.Y} of {open})");
            preview.ToolbarCollapsed = false;
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            // At the smallest window the toolbar wraps instead of running past the edge, folded or not.
            var size = preview.Size;
            preview.Size = new Vector2I(700, 560);
            var fold = All(preview).OfType<Button>().Single(b => b.Text.Contains("工具列"));
            foreach (bool folded in new[] { false, true })
            {
                preview.ToolbarCollapsed = folded;
                for (int i = 0; i < 3; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                Check(panel.GetGlobalRect().End.X <= 700 && fold.GetGlobalRect().End.X <= 700 && fold.GetGlobalRect().Position.X >= 0,
                    $"Toolbar wider than a 700-pixel window (folded {folded}: panel ends at {panel.GetGlobalRect().End.X}, button at {fold.GetGlobalRect().End.X})");
            }
            // The same with the 「光影效果」 row open, under 高品質 and 高品質・自訂, with the longest notes
            // (software rendering, camera beyond the shadows).
            preview.ToolbarCollapsed = false;
            var effectsButton = All(preview).OfType<Button>().Single(b => b.Text.StartsWith("光影效果"));
            var gpu = VoxelPreview.Gpu;
            VoxelPreview.Gpu = GpuClass.Software;
            effectsButton.EmitSignal(BaseButton.SignalName.Pressed);
            distanceField.SetValue(preview, 304f);
            foreach (var custom in new[] { false, true })
            {
                preview.SetLightStyle(4);
                if (custom) preview.SetEffects(preview.DayNight.Effects with { Bloom = false });
                for (int i = 0; i < 4; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                var widest = All(preview).OfType<Control>().Where(c => c.IsVisibleInTree()).Max(c => c.GetGlobalRect().End.X);
                Check(panel.GetGlobalRect().End.X <= 700 && widest <= 700,
                    $"Toolbar wider than a 700-pixel window with the effects open ({(custom ? "自訂" : "高品質")}: panel {panel.GetGlobalRect().End.X}, widest {widest})");
            }
            effectsButton.EmitSignal(BaseButton.SignalName.Pressed);
            VoxelPreview.Gpu = gpu;
            preview.SetLightStyle(0);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            float narrow = panel.Size.Y;
            preview.Size = size;
            for (int i = 0; i < 3; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(size.X <= 700 || panel.Size.Y <= narrow, $"Toolbar keeps the narrow window's height after widening ({panel.Size.Y} > {narrow})");
            // Saved mobs are actors (same models as the simulation); entity-rendered blocks get vanilla models.
            var actors = All(preview).OfType<ObservedActors>().Single();
            Check(actors.ActorCount == entities.Count, "Missing or duplicate saved mobs");
            int entityRendered = blocks.Count(e => contents.Terrain.Block((int)e.X, (int)e.Y, (int)e.Z) is { } state &&
                SavedWorldContents.DrawnByEntityRenderer(state.Id));
            var savedContents = All(preview).OfType<Node3D>().First(n => n.Name == "SavedContents");
            Check((int)savedContents.GetMeta("block_entities_drawn") == entityRendered,
                "Missing or duplicate entity-rendered blocks");
            if (!large)
            {
                Check(entityRendered == blocks.Count(e => e.Id == "minecraft:chest"), "Fixture chest is not entity-rendered");
                Check(contents.Terrain.SurfaceBlocks().Any(b => b.Id == "minecraft:dirt_path" &&
                    contents.Terrain.Block(b.X, b.Y + 1, b.Z)?.Id == "minecraft:white_carpet"),
                    "Block under a carpet is not drawn");
            }
            Check(preview.FaceCount > 0, "No terrain was drawn");
            if (local)
            {
                // A server recording in which the fixture villager walks two blocks east and the water source's
                // neighbour fills: the window plays both without simulating anything.
                var villager = entities.Select((e, i) => (e, i)).First(p => p.e.Id == "minecraft:villager");
                string id = SavedActors.Id(villager.e, villager.i);
                var ints = System.Text.Json.Nodes.JsonNode.Parse(id)!.AsArray().Select(n => (uint)n!.GetValue<int>()).ToArray();
                string hex = string.Concat(ints.Select(n => n.ToString("x8")));
                string uuid = $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}";
                var water = contents.Fluids.First(f => f.Kind == "minecraft:water");
                var tmp = Path.Combine(Path.GetTempPath(), "shadowbox-smoke-recording.jsonl");
                var lines = new List<string>
                {
                    "{\"format\":\"shadowbox-server-recording\",\"version\":1,\"dimension\":\"minecraft:overworld\"," +
                    "\"corners\":[{\"x\":0,\"z\":0},{\"x\":12,\"z\":0},{\"x\":12,\"z\":12},{\"x\":0,\"z\":12}],\"minY\":70,\"maxY\":78," +
                    "\"sampleTicks\":5,\"startTick\":100}"
                };
                for (int i = 0; i < 9; i++)
                {
                    string e = FormattableString.Invariant($"[\"{uuid}\",\"minecraft:villager\",{villager.e.X + i * .25},{villager.e.Y},{villager.e.Z},-90,0,0.6,1.95]");
                    string f = i == 0 ? FormattableString.Invariant($",\"f\":[[{water.Block.X},{water.Block.Y},{water.Block.Z},\"minecraft:water\",0.8888889,8,true,0,0,0]]")
                        : i == 4 ? ",\"fg\":[[" + water.Block.X + "," + water.Block.Y + "," + water.Block.Z + "]]" : "";
                    lines.Add($"{{\"t\":{100 + i * 5},\"e\":[{e}]{f}}}");
                }
                System.IO.File.WriteAllLines(tmp, lines);
                var recording = LifeRecording.Read(tmp, selection);
                Check(recording.Steps == 9 && recording.MoverCount == 1 && recording.FluidChangeCount == 1, "Server recording was not read back");
                var dialog = All(preview).OfType<FileDialog>().Single(d => d.Title == "選擇伺服器錄製檔");
                dialog.EmitSignal(FileDialog.SignalName.FileSelected, tmp);
                Label? status = null;
                for (int i = 0; i < 40 && status is null; i++)
                {
                    await ToSignal(GetTree().CreateTimer(.2), SceneTreeTimer.SignalName.Timeout);
                    status = All(preview).OfType<Label>().FirstOrDefault(l => l.Text.StartsWith("伺服器錄製 "));
                }
                var start = All(preview).OfType<Button>().Single(b => b.Text.Contains("伺服器錄製") && b.Text != "載入伺服器錄製");
                Check(status is not null && start.Text == "暫停伺服器錄製", "Desktop did not play the server recording");
                Check(preview.LifeMovers == 1, "The recorded villager is not moving");
                start.EmitSignal(Button.SignalName.Pressed);
                Check(start.Text == "繼續伺服器錄製", "Server recording could not pause");
                System.IO.File.Delete(tmp);
                GD.Print("PASS: a server recording played without any local simulation");
            }
            if (args.Length > 1 && !large && !local)
            {
                var expected = WorldObservation.Read(args[1], selection);
                var fileDialog = All(preview).OfType<FileDialog>().Single();
                var tmp = Path.GetTempFileName();
                try
                {
                    System.IO.File.Copy(args[1], tmp, true);
                    fileDialog.EmitSignal(FileDialog.SignalName.FileSelected, tmp);
                    await WaitForTick(expected.GameTick);
                    Check(expected.LoadedChunks > 0, "No live world state was applied");
                    Check(expected.Fluids.Any(f => f.Flow is { Length: 3 } vector && vector.Any(v => v != 0)),
                        "Engine did not report a moving liquid");
                    if (args.Length > 3)
                    {
                        var actor = All(preview).OfType<ObservedActors>().Single();
                        var id = expected.Entities.Single(e => e.Id == "minecraft:villager").Uuid;
                        var original = actor.VillagerPosition(id)!.Value;
                        var next = WorldObservation.Read(args[3], selection);
                        System.IO.File.Copy(args[3], tmp, true);
                        System.IO.File.SetLastWriteTimeUtc(tmp, DateTime.UtcNow.AddSeconds(1));
                        await WaitForTick(next.GameTick);
                        Check(actor.MovingVillagers == 1, "A moving villager was not reported");
                        var follow = All(preview).OfType<Button>().Single(button => button.Text == "跟拍村民");
                        Check(!follow.Disabled, "Villager camera is unavailable");
                        follow.EmitSignal(Button.SignalName.Pressed);
                        await ToSignal(GetTree().CreateTimer(.35), SceneTreeTimer.SignalName.Timeout);
                        var location = actor.VillagerPosition(id)!.Value;
                        var destination = next.Entities.Single(e => e.Uuid == id);
                        var end = new Vector3((float)destination.X, (float)destination.Y + destination.Height * .6f, (float)destination.Z);
                        Check(location.DistanceTo(original) > .01f && location.DistanceTo(end) > .01f,
                            "Villager location was not interpolated");
                        await ToSignal(GetTree().CreateTimer(2.1), SceneTreeTimer.SignalName.Timeout);
                        Check(actor.VillagerPosition(id)!.Value.DistanceTo(end) < .01f, "Villager did not reach the observed position");
                    }
                }
                finally { System.IO.File.Delete(tmp); }

                async Task WaitForTick(long tick)
                {
                    string marker = $"Minecraft tick {tick:N0} ·";
                    for (int i = 0; i < 24; i++)
                    {
                        if (All(preview).OfType<Label>().Any(label => label.Text.StartsWith(marker))) return;
                        await ToSignal(GetTree().CreateTimer(.2), SceneTreeTimer.SignalName.Timeout);
                    }
                    throw new Exception("Desktop did not display observation tick " + tick);
                }
            }

            GD.Print($"PASS: original selection {contents.Scene.Report.RequestedChunks} chunks, {entities.Count} entities, " +
                $"{blocks.Count} block entities, {contents.Fluids.Count} fluids, {preview.FaceCount} terrain faces");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            GetTree().Quit(1);
        }
    }

    /// <summary>The block and entity shaders in use (those built on the shared lighting code).</summary>
    private static HashSet<Shader> SceneShaders(Node root)
    {
        var shaders = new HashSet<Shader>();
        foreach (var mesh in All(root).OfType<MeshInstance3D>().Select(m => m.Mesh).OfType<ArrayMesh>())
            for (int i = 0; i < mesh.GetSurfaceCount(); i++)
                if (mesh.SurfaceGetMaterial(i) is ShaderMaterial { Shader: { } shader } && shader.Code.Contains("sb_sun_split")) shaders.Add(shader);
        return shaders;
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static IEnumerable<Node> All(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            yield return child;
            foreach (var nested in All(child)) yield return nested;
        }
    }
}
