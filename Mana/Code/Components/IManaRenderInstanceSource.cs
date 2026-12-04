using ManaCore.Graphics;

namespace Mana.Code.Components
{
    /// <summary>
    /// A component that hands the renderer meshes of its own, with no node for each -- thousands of scattered copies
    /// as one list rather than thousands of nodes to walk and transform.
    /// </summary>
    public interface IManaRenderInstanceSource
    {
        void CollectRenderMeshInstances(List<ManaRenderMeshInstance> output, bool includeInEnvironmentCapture, byte postEffects);
    }
}
