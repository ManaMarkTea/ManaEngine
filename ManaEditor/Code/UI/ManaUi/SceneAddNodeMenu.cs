using Mana;
using ManaEditor.Code.Gameplay.Course;
using ManaEditor.Code.GridMaps;
using Mana.Code;
using Mana.Code.Components;
using Mana.Code.Levels;
using Mana.Code.Nodes;
using Mana.Code.Roads;
using Mana.Code.Shapes;
using Mana.Code.UI;
using Mana.Code.Vegetation;
using ManaUI;

namespace ManaEditor.Code.UI.ManaUi
{
    /// <summary>
    /// "Add Node" -- an empty group node or a primitive shape, the same construction <see cref="ManaShapeFactory"/> and
    /// <see cref="ManaLevelLoader"/> already use, so whatever gets created here saves and reloads correctly. Shared by the
    /// Outliner (under a node, or into a scene) and the viewport's right-click menu (at the point under the pointer).
    /// </summary>
    public static class SceneAddNodeMenu
    {
        private static readonly (string Label, Func<ManaShapeFactory, Vector3, ManaSceneNode> Build)[] ShapeBuilders =
        {
            ("Cube", (shapes, position) => shapes.AddCube(position, Colors.White, 1.0f)),
            ("Sphere", (shapes, position) => shapes.AddSphere(position, Colors.White, 1.0f)),
            ("Pyramid", (shapes, position) => shapes.AddPyramid(position, Colors.White, 1.0f)),
            ("Torus", (shapes, position) => shapes.AddTorus(position, Colors.White, 1.0f))
        };

        /// <summary>
        /// The menu's entries: added under <paramref name="parent"/> when there is one, or straight into the scene
        /// <paramref name="scene"/> names when the entry is chosen (a menu can change it while open), at
        /// <paramref name="position"/> (world). With a <paramref name="surfaceNormal"/> the
        /// point is on a surface, and a shape is lifted half its size off it rather than sunk halfway in.
        /// </summary>
        public static List<MenuItem> Items(
            SceneSelectionState selection,
            Func<ManaScene> scene,
            ManaSceneNode? parent,
            Vector3 position,
            Vector3? surfaceNormal = null,
            EditorUndoHistory? history = null)
        {
            var items = new List<MenuItem>();
            var shapePosition = surfaceNormal is { } normal ? position + Vector3.Normalize(normal) * 0.5f : position;

            items.Add(new MenuItem("Empty Node", () =>
            {
                var node = new ManaSceneNode(scene().Context, Matrix4x4.CreateTranslation(position))
                {
                    Name = "Node",
                    LevelSource = ManaLevelSource.Group
                };
                Add(selection, history, scene(), parent, node);
            }).WithTooltip("An empty node that can own children -- nothing to render on its own."));

            items.Add(MenuItem.Separator());

            foreach (var (label, build) in ShapeBuilders)
            {
                items.Add(new MenuItem(label, () => Built(selection, history, scene(), parent, build(new ManaShapeFactory(scene().Context, scene()), shapePosition))));
            }

            items.Add(MenuItem.Separator());

            items.Add(new MenuItem("Water", () =>
            {
                // 16 x 16 at a modest resolution: enough to see it ripple, small enough to drag around. Size and
                // resolution are editable in the inspector afterwards.
                var water = new ManaWaterNode(scene().Context, new Vector2(16.0f, 16.0f), 64)
                {
                    LevelSource = ManaLevelSource.ForWater(new Vector2(16.0f, 16.0f), 64)
                };
                water.Position = position;
                water.UpdateTransform();
                Add(selection, history, scene(), parent, water);
            }).WithTooltip("A rippling water surface. Add a Hazard component to make it deadly, and set its size to match."));

            items.Add(new MenuItem("Terrain", () =>
            {
                // 64 x 64 metres in half-metre steps: room for a hill and a path, quick to sculpt.
                var terrain = new ManaTerrainNode(scene().Context, 129, 129, 0.5f) { Position = position };
                terrain.UpdateTransform();
                Add(selection, history, scene(), parent, terrain);
            }).WithTooltip("A heightfield of ground to sculpt into hills and paint with grass, dirt, rock and sand. Select it to sculpt."));

            var road = new MenuItem("Road").WithTooltip("A road through points you drag. It lies on the terrain under it and blends into it.");
            foreach (var style in Enum.GetValues<ManaRoadStyle>())
            {
                road.Items.Add(new MenuItem(ManaRoadComponent.StyleName(style), () => Add(selection, history, scene(), parent, NewRoad(scene(), position, style))));
            }
            road.Items.Add(new MenuItem("Junction", () => Add(selection, history, scene(), parent, NewJunction(scene(), position)))
                .WithTooltip("Joins the roads that pass or end near it. Drag it to where they meet."));
            items.Add(road);

            var plant = new MenuItem("Plant").WithTooltip("A tree, bush or tuft of grass grown from a seed. Change the seed for another of its kind.");
            foreach (var species in Enum.GetValues<ManaPlantSpecies>())
            {
                plant.Items.Add(new MenuItem(species.ToString(), () =>
                {
                    var node = new ManaSceneNode(scene().Context, Matrix4x4.CreateTranslation(position)) { Name = species.ToString(), LevelSource = ManaLevelSource.Group };
                    node.Components.Add(new ManaPlantComponent(node) { Species = species });
                    Add(selection, history, scene(), parent, node);
                }));
            }
            items.Add(plant);

            var building = new MenuItem("Building").WithTooltip("A hotel, tower or house put up from a seed. Change the seed for another of its style.");
            foreach (var style in Enum.GetValues<Mana.Code.Buildings.ManaBuildingStyle>())
            {
                building.Items.Add(new MenuItem(style.ToString(), () =>
                {
                    var node = new ManaSceneNode(scene().Context, Matrix4x4.CreateTranslation(position)) { Name = style.ToString(), LevelSource = ManaLevelSource.Group };
                    node.Components.Add(new ManaBuildingComponent(node) { Style = style });
                    Add(selection, history, scene(), parent, node);
                }));
            }
            items.Add(building);

            items.Add(new MenuItem("Grid Map", () =>
            {
                var gridMap = new ManaGridMapNode(scene().Context) { Position = position };
                gridMap.UpdateTransform();
                Add(selection, history, scene(), parent, gridMap);
                GridMapEditing.Begin(gridMap);
            }).WithTooltip("A grid of tiles painted from a palette of models -- roads, dungeon rooms. Select it to paint."));

            // pixelfx's effects, drawn live: a node standing on the point, the effect's options in the Inspector.
            var effects = new MenuItem("Pixel Effect");
            foreach (var effect in ManaPixelFx.PixelEffects.All.Where(effect => !effect.Meta.Id.StartsWith("test/", StringComparison.Ordinal)))
            {
                var id = effect.Meta.Id;
                effects.Items.Add(new MenuItem(effect.Meta.Name, () =>
                {
                    var node = new ManaSceneNode(scene().Context, Matrix4x4.CreateTranslation(position))
                    {
                        Name = effect.Meta.Name,
                        LevelSource = ManaLevelSource.Group
                    };
                    node.Components.Add(new Mana.Code.Components.ManaPixelFxComponent(node) { Effect = id });
                    Add(selection, history, scene(), parent, node);
                }).WithTooltip(effect.Meta.Description));
            }
            items.Add(effects);

            foreach (var (label, build) in CoursePieceFactory.Pieces)
            {
                items.Add(new MenuItem($"Course: {label}", () => Built(selection, history, scene(), parent, build(new ManaShapeFactory(scene().Context, scene()), position)))
                    .WithTooltip("A ready-made play piece: a shape, its behaviour and a trigger volume."));
            }

            return items;
        }

        public static MenuItem Submenu(SceneSelectionState selection, ManaScene scene, ManaSceneNode? parent, Vector3 position, EditorUndoHistory? history = null)
        {
            var addNode = new MenuItem("Add Node");
            addNode.Items.AddRange(Items(selection, () => scene, parent, position, history: history));
            return addNode;
        }

        // Four points in a gentle bend, each a ball to drag; the road hides them in play.
        private static ManaSceneNode NewRoad(ManaScene scene, Vector3 position, ManaRoadStyle style)
        {
            var node = new ManaSceneNode(scene.Context, Matrix4x4.CreateTranslation(position)) { Name = "Road", LevelSource = ManaLevelSource.Group };
            node.Components.Add(new ManaRoadComponent(node) { Style = style });
            var shapes = new ManaShapeFactory(scene.Context, scene);
            Vector3[] places = [new(-24.0f, 0.0f, 0.0f), new(-8.0f, 0.0f, 5.0f), new(8.0f, 0.0f, -5.0f), new(24.0f, 0.0f, 0.0f)];
            for (var i = 0; i < places.Length; i++)
            {
                var point = shapes.AddSphere(places[i], new Vector4(1.0f, 0.55f, 0.1f, 1.0f), 1.0f);
                scene.Children.Remove(point);
                point.Name = $"Road Point {i + 1}";
                point.Components.Add(new ManaRoadPointComponent(point));
                node.AddChild(point);
            }
            return node;
        }

        private static ManaSceneNode NewJunction(ManaScene scene, Vector3 position)
        {
            var node = new ManaShapeFactory(scene.Context, scene).AddSphere(position, new Vector4(0.2f, 0.75f, 1.0f, 1.0f), 1.4f);
            scene.Children.Remove(node);
            node.Name = "Road Junction";
            node.Components.Add(new ManaRoadJunctionComponent(node));
            return node;
        }

        // The shape factory adds straight into the scene; a node asked for under a parent moves there.
        private static void Built(SceneSelectionState selection, EditorUndoHistory? history, ManaScene scene, ManaSceneNode? parent, ManaSceneNode node)
        {
            if (parent != null)
            {
                scene.Children.Remove(node);
                parent.AddChild(node);
            }

            Select(selection, history, node);
        }

        private static void Add(SceneSelectionState selection, EditorUndoHistory? history, ManaScene scene, ManaSceneNode? parent, ManaSceneNode node)
        {
            if (parent != null)
            {
                parent.AddChild(node);
            }
            else
            {
                scene.Children.Add(node);
            }

            Select(selection, history, node);
        }

        private static void Select(SceneSelectionState selection, EditorUndoHistory? history, ManaSceneNode node)
        {
            var selectionBefore = EditorSelectionSnapshot.Capture(selection);
            selection.SelectedScene = null;
            selection.SelectedNode = node;
            selection.SelectedComponent = null;
            selection.NotifySceneGraphChanged();

            var world = node.Context.World;
            if (history == null || SceneEditorOperations.PlaceOf(world, node) is not { } place)
            {
                return;
            }
            history.Record($"Add {node.Name}",
                () =>
                {
                    SceneEditorOperations.DetachNode(world, selection, node);
                    selectionBefore.Apply(selection, sceneGraphChanged: true);
                },
                () =>
                {
                    SceneEditorOperations.RestoreNode(world, selection, node, place);
                    EditorSelectionSnapshot.SelectNode(selection, node, sceneGraphChanged: true);
                });
        }
    }
}
