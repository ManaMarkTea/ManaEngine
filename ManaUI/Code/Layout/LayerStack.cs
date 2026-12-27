namespace ManaUI
{
    /// <summary>
    /// Layers over one another, lowest first, like a stack of screens: a HUD at the bottom, cards and menus pushed
    /// over it. A card pushed with <c>hidesBelow</c> takes every layer under it away while it shows, so a modal never
    /// sits over the widgets beneath; they come back when it goes. Cards keep their own visibility.
    /// </summary>
    public class LayerStack : Grid
    {
        private readonly List<Entry> _entries = [];

        /// <summary>Pushes a layer to hold widgets: it shows unless a card above it hides what is below.</summary>
        public Grid PushLayer()
        {
            var layer = new Grid();
            var index = _entries.Count;
            layer.BindPolled(el => el.Visibility, () => LayerVisibility(index));
            _entries.Add(new Entry(layer, false, true));
            Children.Add(layer);
            return layer;
        }

        /// <summary>Pushes a card; while it is visible, <c>hidesBelow</c> hides every layer pushed before it.</summary>
        public T Push<T>(T card, bool hidesBelow) where T : UiElement
        {
            _entries.Add(new Entry(card, hidesBelow, false));
            Children.Add(card);
            return card;
        }

        /// <summary>Whether any card that hides what is below it is showing.</summary>
        public bool Covering => CoveredAbove(-1);

        /// <summary>Whether the layer or card at this place in the stack (push order) is hidden by one above it.</summary>
        public bool IsCovered(int index) => CoveredAbove(index);

        /// <summary>Applies the cards' current visibility to the layers now, rather than at the next frame's poll.</summary>
        public void Refresh()
        {
            for (var i = 0; i < _entries.Count; i++)
            {
                if (_entries[i].Layer)
                {
                    _entries[i].Element.Visibility = LayerVisibility(i);
                }
            }
        }

        private Visibility LayerVisibility(int index)
        {
            if (CoveredAbove(index))
            {
                return Visibility.Collapsed;
            }
            return Visibility.Visible;
        }

        private bool CoveredAbove(int index)
        {
            for (var i = index + 1; i < _entries.Count; i++)
            {
                var entry = _entries[i];
                if (entry.HidesBelow && entry.Element.Visibility == Visibility.Visible)
                {
                    return true;
                }
            }
            return false;
        }

        private readonly record struct Entry(UiElement Element, bool HidesBelow, bool Layer);
    }
}
