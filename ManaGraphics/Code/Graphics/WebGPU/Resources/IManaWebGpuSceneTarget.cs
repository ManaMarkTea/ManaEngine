using Silk.NET.Maths;
using ManaGraphics.Code.Graphics.Bindings;

namespace ManaGraphics.Code.Graphics.Resources
{
    /// <summary>What the scene draws against besides its colour view: the window's swap chain, or a VR eye.</summary>
    internal unsafe interface IManaWebGpuSceneTarget
    {
        Vector2D<int> Size { get; }

        TextureView* Depth { get; }

        /// <summary>The always-on-top handles depth-test against one another here, not against the scene.</summary>
        TextureView* HandleDepth { get; }
    }
}
