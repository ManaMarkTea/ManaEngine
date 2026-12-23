using System.Numerics;
using ManaCore.Graphics;

namespace ManaUI;

/// <summary>A retained layout rendered directly into a mesh texture. Shares the host's font and image atlases.</summary>
public sealed class ManaUiTexture(UiRoot root, int width, int height) : ManaDynamicTexture(width, height)
{
    public UiRoot Root { get; } = root;

    public void Update()
    {
        lock (Sync)
        {
            Root.UpdateLayout(new Vector2(Width, Height));
            if (Revision == 0 || !Root.IsVisualValid)
            {
                Root.Render();
                Publish();
            }
        }
    }
}
