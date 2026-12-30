using Mana;
using Mana.Code;
using Mana.Code.Nodes;
using Mana.Code.Shapes;
using ManaUI;
using ManaEditor.Code.Services;

namespace ManaTests;

/// <summary>
/// The player in Play is the same size as the model placed at 1x, and moves at a pace that suits that size.
/// <para>
/// Spawning used to rescale every character to two units tall, so a mini character (about 0.75 native) came
/// out nearly three times bigger in Play than it looked in the editor.
/// </para>
/// </summary>
public static class CharacterScaleChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        void Check(string what, bool ok, string detail = "") => check(what, ok, detail);

        static bool Near(float a, float b, float tolerance = 0.02f) => MathF.Abs(a - b) <= tolerance;

        var world = new ManaWorld();
        var context = new ManaContext(null!, null!, world) { DeferGpuUploads = true };
        world.Context = context;
        world.DefaultScene = new ManaScene(context) { Name = "Default Scene" };
        world.Scenes.Add(world.DefaultScene);

        static ManaPawnNode PawnOfHeight(ManaContext context, float height, float scale = 1.0f)
        {
            var pawn = new ManaPawnNode(context, Matrix4x4.Identity);
            var body = new ManaSceneNode(context, Matrix4x4.Identity) { Name = "Body" };
            body.Components.Add(new MeshRendererComponent(body, new ManaCube(context, Vector4.One, new Vector3(0.5f, height, 0.5f))));
            pawn.AddChild(body);
            pawn.Scale = new Vector3(scale);
            pawn.UpdateTransform();
            return pawn;
        }

        // ---------------------------------------------------------------- the scaling itself
        var reference = PawnOfHeight(context, ManaPawnNode.ReferenceHeight);
        reference.ScaleLocomotionToHeight();
        Check("a pawn as tall as the height the speeds were tuned for keeps them",
            Near(reference.WalkSpeed, ManaPawnNode.DefaultWalkSpeed)
            && Near(reference.RunSpeed, ManaPawnNode.DefaultRunSpeed)
            && Near(reference.JumpHeight, ManaPawnNode.DefaultJumpHeight),
            $"{reference.WalkSpeed} / {reference.RunSpeed} / {reference.JumpHeight}");

        var small = PawnOfHeight(context, 1.0f);
        small.ScaleLocomotionToHeight();
        Check("half the height is half the speed and half the jump",
            Near(small.WalkSpeed, ManaPawnNode.DefaultWalkSpeed * 0.5f)
            && Near(small.RunSpeed, ManaPawnNode.DefaultRunSpeed * 0.5f)
            && Near(small.JumpHeight, ManaPawnNode.DefaultJumpHeight * 0.5f),
            $"{small.WalkSpeed} / {small.RunSpeed} / {small.JumpHeight}");

        var tall = PawnOfHeight(context, 2.7f);
        tall.ScaleLocomotionToHeight();
        Check("a taller one is faster",
            tall.WalkSpeed > ManaPawnNode.DefaultWalkSpeed && Near(tall.WalkSpeed, ManaPawnNode.DefaultWalkSpeed * 1.35f),
            $"{tall.WalkSpeed}");

        var scaledUp = PawnOfHeight(context, 1.0f, scale: 2.0f);
        scaledUp.ScaleLocomotionToHeight();
        Check("the pawn's own scale counts, not just its model's",
            Near(scaledUp.WalkSpeed, ManaPawnNode.DefaultWalkSpeed), $"{scaledUp.WalkSpeed}");

        small.ScaleLocomotionToHeight();
        Check("applying it twice does not compound", Near(small.WalkSpeed, ManaPawnNode.DefaultWalkSpeed * 0.5f), $"{small.WalkSpeed}");

        // ---------------------------------------------------------------- real characters
        var service = new CharacterSpawnService();
        if (service.Catalog.Count == 0)
        {
            Check("no character packs on this machine, so spawning is not checked", true);
            return;
        }

        var checkedAny = false;
        foreach (var asset in service.Catalog.GroupBy(a => a.PackName).Select(g => g.First()))
        {
            var pawn = service.Spawn(asset, world, Vector3.Zero, null, usePhysics: false);
            if (pawn == null)
            {
                Check($"{asset} spawns", false, service.LastError ?? "");
                continue;
            }

            checkedAny = true;
            pawn.TryGetBindPoseHeight(out var nativeHeight);
            Check($"{asset} is spawned at the model's own size, not resized",
                Near(pawn.Scale.X, 1.0f) && Near(pawn.Scale.Y, 1.0f) && Near(pawn.Scale.Z, 1.0f),
                $"scale {pawn.Scale}, native height {nativeHeight:0.###}");
            // Relative, not absolute: the height is measured after the animation pose has updated, a fraction
            // of a percent away from the bind-pose height the speeds were scaled from.
            var expectedWalk = ManaPawnNode.DefaultWalkSpeed * nativeHeight / ManaPawnNode.ReferenceHeight;
            Check($"{asset} moves at a pace to suit its height",
                MathF.Abs(pawn.WalkSpeed - expectedWalk) <= expectedWalk * 0.02f,
                $"walk {pawn.WalkSpeed:0.##} for {nativeHeight:0.##} tall");
        }

        Check("at least one character was spawned", checkedAny);

        // Lit by the level like all around it, whatever its file or prefab says.
        static IEnumerable<Mana.Code.Materials.ManaMaterial> Worn(ManaSceneNode node) => node.GetComponents<MeshRendererComponent>()
            .Select(renderer => renderer.Material).Concat(node.Children.SelectMany(Worn));
        static bool Shaded(ManaSceneNode node) => Worn(node).Any() && Worn(node).All(material => !material.Unlit && material.Metallic.Value < 0.5f);
        var bright = service.Characters.Where(character => !Shaded(service.Load(character, world, new ManaScene(context))!)).ToList();
        Check("every character takes light and shadow", bright.Count == 0, string.Join(", ", bright));
        var walking = service.Spawn(service.Catalog.First(a => a.PackName.Contains("blocky")), world, Vector3.Zero, null, usePhysics: false)!;
        Check("so does the one a player starts as", Shaded(walking));

        // The mini-dungeon hero is under a metre tall; a level built for two units asks for him at two.
        var heroIndex = service.IndexOf("kenney_mini-dungeon", "character-human");
        if (heroIndex >= 0)
        {
            var hero = service.Spawn(service.Catalog[heroIndex], world, Vector3.Zero, null, usePhysics: false, targetHeight: ManaPawnNode.ReferenceHeight);
            hero!.TryGetBindPoseHeight(out var heroLocalHeight);
            var heroWorldHeight = heroLocalHeight * hero.Scale.Y;
            Check("a character asked for a height is scaled to it", Near(heroWorldHeight, ManaPawnNode.ReferenceHeight),
                $"{heroWorldHeight:0.###} tall, scale {hero.Scale.Y:0.###}, native {heroLocalHeight:0.###}");
            Check("and then moves and jumps like the reference character",
                Near(hero.WalkSpeed, ManaPawnNode.DefaultWalkSpeed) && Near(hero.JumpHeight, ManaPawnNode.DefaultJumpHeight),
                $"walk {hero.WalkSpeed:0.##}, jump {hero.JumpHeight:0.##}");
        }

        // Changed in place: the same pawn, as tall and as fast, with the other's clips and none of its old parts.
        var cast = service.Characters;
        var changing = service.Spawn(service.Catalog[0], world, Vector3.Zero, null, usePhysics: false, targetHeight: 1.0f)!;
        var pace = changing.WalkSpeed;
        var badge = new ManaSceneNode(context, Matrix4x4.Identity) { Name = "Badge" };
        changing.AddChild(badge);
        foreach (var other in cast.GroupBy(character => character.Pack).Select(pack => pack.Last()))
        {
            var changed = changing.ChangeCharacter(other);
            changing.TryGetBindPoseHeight(out var otherHeight);
            Check($"a player becomes {other.Label} at the same height and pace", changed && changing.Character == other
                && Near(otherHeight * changing.Scale.Y, 1.0f) && changing.WalkSpeed == pace && changing.Animation.HasClip(changing.WalkClipName),
                $"{changed}, {otherHeight * changing.Scale.Y:0.###} tall, {changing.WalkSpeed}");
        }
        var fresh = service.Load(cast[^1], world, new ManaScene(context))!;
        var parts = changing.Children.Count;
        changing.ChangeCharacter(cast[0]);
        changing.ChangeCharacter(cast[^1]);
        Check("nothing of the old one stays, and what the game hung on the player does",
            changing.Children.Count == parts && parts == fresh.Children.Count + 1 && changing.Children.Contains(badge), $"{changing.Children.Count}, {fresh.Children.Count}");
        Check("a character this game does not have changes nothing", !changing.ChangeCharacter(new ManaCharacterId("../other", "x")) && changing.Character == cast[^1]);
        Check("a character is kept and read back as text", ManaCharacterId.Parse(cast[0].ToString()) == cast[0] && ManaCharacterId.Parse("nonsense") == default
            && new ManaCharacterId("kenney_mini-forest_1.0", "character-archer") is { Label: "Archer", PackLabel: "Mini Forest" });

        Mixing(service, world, context, Check);

        // Play with a start that names no character still gets the start's height: a metre unless it says.
        var start = new ManaPlayerStartNode(context, Vector3.Zero);
        Check("a new player start asks for a one-metre character", Near(start.CharacterHeight, ManaPlayerStartNode.DefaultCharacterHeight));
        foreach (var (label, from) in new[] { ("a start that names no character", start), ("no start at all", (ManaPlayerStartNode?)null) })
        {
            var player = service.SpawnFor(from, world, Vector3.Zero, null, usePhysics: false);
            player!.TryGetBindPoseHeight(out var local);
            Check($"{label} plays at a metre, whichever character comes up", Near(local * player.Scale.Y, 1.0f),
                $"{player.Name}: {local * player.Scale.Y:0.###} tall");
        }

        start.CharacterHeight = 0.0f;
        var ownSize = service.SpawnFor(start, world, Vector3.Zero, null, usePhysics: false);
        Check("and a height of 0 keeps the model's own size", ownSize != null && Near(ownSize.Scale.Y, 1.0f), $"{ownSize?.Scale}");
    }

    // A head from one, arms from another: the pieces hang on one skeleton, which walks as before.
    private static void Mixing(CharacterSpawnService service, ManaWorld world, ManaContext context, Action<string, bool, string> check)
    {
        IManaCharacterCast cast = service;
        check("the engine's blocky characters can be mixed", cast.Sources.Count >= 18, $"{cast.Sources.Count}");
        var mixed = ManaCharacterMix.Of(["pirate", "robot-red", "zombie", "ninja"]);
        check("a mix of pieces there are is a character; one with a piece there is not, is not", cast.Has(mixed)
            && !cast.Has(ManaCharacterMix.With(mixed, ManaCharacterSlot.Arms, "nobody")) && !cast.Has(new ManaCharacterId("mix", "pirate")), "");

        var player = service.Spawn(service.Catalog[0], world, Vector3.Zero, null, usePhysics: false, targetHeight: 1.0f)!;
        var changed = player.ChangeCharacter(mixed);
        player.TryGetBindPoseHeight(out var height);
        check("a player becomes the mix, as tall as before", changed && player.Character == mixed && MathF.Abs(height * player.Scale.Y - 1.0f) < 0.02f,
            $"{changed} {service.LastError} {height * player.Scale.Y:0.###}");
        int Meshes(string limb)
        {
            var bone = Mana.Code.Models.ManaPrefabs.Find(player, limb);
            return (bone?.GetComponents<MeshRendererComponent>().Count() ?? 0)
                + (bone?.Children.Where(child => child.Name == limb + " piece").Sum(child => child.GetComponents<MeshRendererComponent>().Count()) ?? 0);
        }
        var limbs = new[] { "head", "torso", "arm-left", "arm-right", "leg-left", "leg-right" };
        check("every limb wears one piece", limbs.All(limb => Meshes(limb) == 1), string.Join(" ", limbs.Select(Meshes)));
        check("and it walks", player.Animation.HasClip(player.WalkClipName) && player.Animation.Play(player.WalkClipName), "");

        var random = new Random(7);
        var pirates = Enumerable.Range(0, 40).Select(_ => ManaCharacterMix.Parts(ManaCharacterMix.Random(cast.Sources, "robot", random))!).ToList();
        ManaCharacterSource Of(string key) => cast.Sources.First(source => source.Key == key);
        check("a shuffle in a style uses only that style", pirates.All(keys => keys.All(key => Of(key).Tags.Contains("robot"))), "");
        var any = Enumerable.Range(0, 40).Select(_ => ManaCharacterMix.Random(cast.Sources, null, random)).ToList();
        check("a shuffle gives different characters, their hands matching their faces", any.Distinct().Count() > 30
            && any.All(id => Of(ManaCharacterMix.Parts(id)![0]).Skin == Of(ManaCharacterMix.Parts(id)![2]).Skin), "");
    }
}
