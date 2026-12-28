using Mana;
using Mana.Code;
using Mana.Code.Components;
using Mana.Code.Levels;
using Mana.Code.Nodes;
using Mana.Code.UI;
using ManaEditor.Code.Levels;
using ManaEditor.Code.UI;
using ManaEditor.Code.UI.ManaUi;
using ManaEditor.Code.UI.ManaUi.Inspectors;
using ManaUI;

namespace ManaTests;

/// <summary>Moving nodes in the scene graph, copy and paste, duplicate and delete -- each undone and redone.</summary>
public static class SceneNodeEditingChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        void Check(string what, bool ok, string detail = "") => check(what, ok, detail);
        static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-3f;

        var world = new ManaWorld();
        var context = new ManaContext(null!, null!, world) { DeferGpuUploads = true };
        world.Context = context;
        context.Physics = new ManaPhysics(context);
        var scene = new ManaScene(context) { Name = "Editing" };
        world.Scenes.Add(scene);
        var level = new ManaLevel
        {
            Nodes =
            [
                new ManaLevelNode { Id = "a0000000000000000000000000000001", Name = "Holder", Kind = ManaLevelSourceKind.Group,
                    Position = [10, 0, 0], Scale = [2, 2, 2],
                    Children = [new ManaLevelNode { Id = "a0000000000000000000000000000002", Name = "Inner", Kind = ManaLevelSourceKind.Group, Position = [1, 0, 0] }] },
                new ManaLevelNode { Id = "a0000000000000000000000000000003", Name = "Crate", Kind = ManaLevelSourceKind.Group, Position = [0, 0, 5],
                    Scripts = [new ManaLevelScript { Id = "b0000000000000000000000000000001", Type = "BoxCollider" }] }
            ]
        };
        ManaLevelLoader.Load(level, context, scene, replaceAuthoredNodes: false);
        var holder = scene.Children.Single(node => node.Name == "Holder");
        var crate = scene.Children.Single(node => node.Name == "Crate");
        holder.UpdateTransform();
        crate.UpdateTransform();
        var selection = world.Selection;
        var history = new EditorUndoHistory();

        Check("a node cannot go under its own child",
            !SceneEditorOperations.CanMoveNode(world, holder, scene, holder.Children[0]) && !SceneEditorOperations.CanMoveNode(world, holder, scene, holder));

        var crateWorld = crate.WorldTransform.Translation;
        SceneNodeEditing.Move(world, selection, history, crate, scene, holder, 0);
        Check("a dragged node lands under its new parent, where it was in the world",
            crate.Parent == holder && holder.Children[0] == crate && Near(crate.WorldTransform.Translation, crateWorld)
                && Near(crate.Position, new Vector3(-5, 0, 2.5f)), $"{crate.Position}");
        history.Undo();
        Check("undo puts it back at the top, as it was",
            crate.Parent == null && scene.Children.IndexOf(crate) == 1 && Near(crate.Position, new Vector3(0, 0, 5)));
        history.Redo();
        Check("and redo moves it again", crate.Parent == holder && Near(crate.WorldTransform.Translation, crateWorld));
        history.Undo();

        var colliders = context.Physics.PhysicsMap.Count;
        SceneNodeEditing.Delete(world, selection, history, crate);
        Check("delete takes it out, and its collider's body", !scene.Children.Contains(crate) && context.Physics.PhysicsMap.Count == colliders - 1);
        history.Undo();
        Check("undo brings the same node back, collider and all",
            scene.Children.IndexOf(crate) == 1 && context.Physics.PhysicsMap.Count == colliders, $"index {scene.Children.IndexOf(crate)}, bodies {context.Physics.PhysicsMap.Count} of {colliders}");

        var copy = SceneNodeEditing.Duplicate(world, selection, history, crate);
        Check("duplicate puts a copy right after it, selected",
            copy != null && scene.Children.IndexOf(copy) == 2 && selection.SelectedNode == copy && copy.Name == "Crate"
                && copy.Components.OfType<ManaBoxColliderComponent>().Count() == 1);
        Check("with ids of its own", copy != null && copy.AuthoredId != crate.AuthoredId && !string.IsNullOrEmpty(copy.AuthoredId));
        history.Undo();
        Check("undo takes the copy away", copy != null && !scene.Children.Contains(copy) && context.Physics.PhysicsMap.Count == colliders, $"bodies {context.Physics.PhysicsMap.Count} of {colliders}");
        history.Redo();
        Check("redo brings that same copy back", copy != null && scene.Children.IndexOf(copy) == 2);

        var text = SceneNodeEditing.CaptureText(holder);
        selection.SelectedNode = crate;
        var pasted = text == null ? null : SceneNodeEditing.PasteText(world, selection, history, text);
        Check("paste puts a copy of the group, children and all, after the selection",
            pasted != null && scene.Children.IndexOf(pasted) == scene.Children.IndexOf(crate) + 1
                && pasted.Children.Count == 1 && pasted.Children[0].Name == "Inner"
                && pasted.Children[0].AuthoredId != holder.Children[0].AuthoredId);

        var undoCount = 0;
        history.RecordMerging("slider", "Change", () => undoCount--, () => undoCount++);
        history.RecordMerging("slider", "Change", () => undoCount -= 10, () => undoCount++);
        history.Undo();
        Check("a run of changes to one value is one undo step, back to where it started", undoCount == -1 && history.UndoDescription.StartsWith("Paste"));

        var before = scene.Children.Count;
        SceneAddNodeMenu.Items(selection, () => scene, null, new Vector3(3, 0, 0), history: history).Single(item => item.Text == "Empty Node").Invoke();
        var added = selection.SelectedNode;
        Check("a node from the Add menu is an undo step", scene.Children.Count == before + 1 && history.UndoDescription == "Add Node", history.UndoDescription);
        history.Undo();
        Check("undo takes it out", scene.Children.Count == before && added != null && !scene.Children.Contains(added));
        history.Redo();
        Check("redo puts the same one back, selected", added != null && scene.Children.Contains(added) && selection.SelectedNode == added);
        SceneAddNodeMenu.Items(selection, () => scene, holder, Vector3.Zero, history: history).Single(item => item.Text == "Empty Node").Invoke();
        var child = selection.SelectedNode;
        Check("one added under a node lands there", child != null && child.Parent == holder && holder.Children.Contains(child));
        history.Undo();
        Check("and undo takes it from there", child != null && !holder.Children.Contains(child) && !scene.Children.Contains(child));

        GameModes(fonts, scene, history, Check);
    }

    private static void GameModes(ManaFontManager fonts, ManaScene scene, EditorUndoHistory history, Action<string, bool, string> check)
    {
        var root = new UiRoot(fonts);
        root.Content = new StackPanel().Children(InspectorWidgetFactory.CreateDefault().BuildAll(scene, new InspectorContext(UiTheme.Dark(), null, history: history)).ToArray());
        void Click(string words)
        {
            root.UpdateLayout(new Vector2(500, 3000));
            var at = Find<Button>(root.Content!).First(button => Find<TextBlock>(button).Any(text => text.Text == words)).Bounds.Center;
            root.Input.InjectPointerMoved(at);
            root.Input.InjectPointerPressed(at, PointerButton.Left, 1.0);
            root.Input.InjectPointerReleased(at, PointerButton.Left);
        }

        Click("Add");
        check("the Inspector adds a game mode", scene.GameModes.Count == 1, $"{scene.GameModes.Count}");
        history.Undo();
        check("which undo takes away", scene.GameModes.Count == 0, "");
        history.Redo();
        Click("Remove");
        check("Remove takes it off the level", scene.GameModes.Count == 0, "");
        history.Undo();
        check("and undo puts it back", scene.GameModes.Count == 1, "");
        scene.GameModes.Clear();
    }

    private static IEnumerable<T> Find<T>(UiElement element) where T : UiElement
    {
        if (element is T typed)
        {
            yield return typed;
        }

        foreach (var child in element.VisualChildren)
        {
            foreach (var nested in Find<T>(child))
            {
                yield return nested;
            }
        }
    }
}
