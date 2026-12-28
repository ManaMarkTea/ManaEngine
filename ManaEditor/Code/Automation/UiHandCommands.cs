using Mana.Code.Automation;
using ManaUI;

namespace ManaEditor.Code.Automation
{
    /// <summary>
    /// Commands that use the editor as a person does, by what is written on it: <c>ui_click</c>, <c>ui_set</c>,
    /// <c>ui_type</c> and <c>ui_read</c>. They go through the pointer and the keyboard, so a button that is hidden,
    /// covered or switched off fails the script, where the other commands would reach past the interface.
    /// </summary>
    public static class UiHandCommands
    {
        // A field belongs to a label when it is on its row and to its right, within this many pixels.
        private const float RowSlack = 12.0f;

        public static void Register(ManaCommandRunner runner)
        {
            var context = runner.Context;
            var clock = 0.0;
            UiRoot Root() => context.GameMode?.ManaUi?.Root ?? throw new InvalidOperationException("The editor's interface is unavailable.");

            runner.Register("ui_click", command =>
            {
                var root = Root();
                var name = command.Name ?? throw new InvalidDataException("ui_click: needs the 'name' written on what to click.");
                var element = Named(root, name, command.Count);
                clock += 1.0;
                Press(root, element, command.Preset, clock, $"ui_click '{name}'");
                Console.WriteLine($"Command file: ui_click {name} at {element.Bounds.Center}.");
            });

            runner.Register("ui_set", command =>
            {
                var root = Root();
                var name = command.Name ?? throw new InvalidDataException("ui_set: needs the 'name' of the row.");
                var label = Named(root, name, command.Count, element => element is TextBlock);
                var row = label.Bounds.Center.Y;
                var field = Walk(root).Where(IsShown)
                        .Where(element => element is TextBox or TextArea && MathF.Abs(element.Bounds.Center.Y - row) < RowSlack
                            && element.Bounds.Left > label.Bounds.Left)
                        .OrderBy(element => element.Bounds.Left).FirstOrDefault()
                    ?? throw new InvalidDataException($"ui_set: no field to type in beside '{name}'.");
                clock += 1.0;
                Press(root, field, null, clock, $"ui_set '{name}'");
                Type(root, command.Part ?? "", true);
                Console.WriteLine($"Command file: ui_set {name} to {command.Part}.");
            });

            runner.Register("ui_type", command => Type(Root(), command.Name ?? "", false));

            runner.Register("ui_read", command =>
            {
                var words = Walk(Root()).Where(IsShown).Select(element => element.Words).Where(text => text.Length > 0);
                Console.WriteLine($"Command file: ui_read {command.Name}: {string.Join(" | ", words)}");
            });
        }

        // The last drawn is the topmost, so an open menu's entry wins over the same word under it.
        private static UiElement Named(UiRoot root, string name, int count, Func<UiElement, bool>? kind = null)
        {
            var found = Walk(root).Where(element => kind?.Invoke(element) != false).Where(element => string.Equals(element.Words.Trim(), name, StringComparison.OrdinalIgnoreCase) && IsShown(element)).ToList();
            if (found.Count == 0)
            {
                throw new InvalidDataException($"Nothing on screen says '{name}'.");
            }
            if (count > 0)
            {
                return found[Math.Min(count, found.Count) - 1];
            }
            return found[^1];
        }

        private static void Press(UiRoot root, UiElement element, string? how, double time, string what)
        {
            for (var parent = element.Parent; parent != null; parent = parent.Parent)
            {
                if (parent is ScrollViewer scroll)
                {
                    scroll.ScrollIntoView(element);
                }
            }
            root.UpdateLayout(root.Size);
            var at = element.Bounds.Center;
            var hit = root.HitTest(at.X, at.Y);
            if (hit == null || !(IsWithin(hit, element) || IsWithin(element, hit)))
            {
                throw new InvalidDataException($"{what}: it is covered by {hit?.GetType().Name ?? "nothing"} at {at}.");
            }
            for (var parent = hit; parent != null; parent = parent.Parent)
            {
                if (!parent.IsEnabled)
                {
                    throw new InvalidDataException($"{what}: it is switched off.");
                }
            }
            var button = PointerButton.Left;
            if (how == "right")
            {
                button = PointerButton.Right;
            }
            root.Input.InjectPointerMoved(at);
            root.Input.InjectPointerPressed(at, button, time);
            root.Input.InjectPointerReleased(at, button);
            if (how == "double")
            {
                root.Input.InjectPointerPressed(at, button, time + 0.1);
                root.Input.InjectPointerReleased(at, button);
            }
        }

        private static void Type(UiRoot root, string text, bool replace)
        {
            if (replace)
            {
                root.Input.InjectKeyDown(UiKey.A, UiModifiers.Control);
                root.Input.InjectKeyUp(UiKey.A, UiModifiers.Control);
            }
            root.Input.InjectTextInput(text);
            if (replace)
            {
                root.Input.InjectKeyDown(UiKey.Enter);
                root.Input.InjectKeyUp(UiKey.Enter);
            }
        }

        private static bool IsWithin(UiElement element, UiElement whole)
        {
            for (var parent = element; parent != null; parent = parent.Parent)
            {
                if (ReferenceEquals(parent, whole))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsShown(UiElement element)
        {
            if (element.Bounds.Width <= 0.0f || element.Bounds.Height <= 0.0f)
            {
                return false;
            }
            for (var parent = element; parent != null; parent = parent.Parent)
            {
                if (parent.Visibility != Visibility.Visible)
                {
                    return false;
                }
            }
            return true;
        }

        private static IEnumerable<UiElement> Walk(UiElement element)
        {
            yield return element;
            foreach (var child in element.VisualChildren)
            {
                foreach (var nested in Walk(child))
                {
                    yield return nested;
                }
            }
        }
    }
}
