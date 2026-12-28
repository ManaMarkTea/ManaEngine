using Mana.Code.Components;
using Mana.Code.Materials;
using Mana.Code.Nodes;
using ManaCore.Graphics;

namespace Mana.Code.Roads
{
    /// <summary>
    /// The nodes that show a road's or a junction's sheets under its node: editor-transient, never saved, and used again
    /// when it is laid anew.
    /// </summary>
    internal sealed class ManaRoadParts(ManaSceneNode owner, string name)
    {
        private sealed class Part
        {
            public required ManaMeshSceneNode Node;
            public ManaCollisionComponent? Body;
        }

        private readonly List<Part> _parts = new();
        private ManaSceneNode? _group;
        private ManaMaterial? _surface;
        private ManaMaterial? _fade;
        private ManaMaterial? _paint;
        private ManaRoadStyle? _style;

        /// <summary>Shows these stretches. <paramref name="frame"/> places them under the node when they are not measured in its own frame.</summary>
        public void Lay(IEnumerable<ManaRoadChunk> chunks, ManaRoadLook look, bool solid, Matrix4x4? frame = null)
        {
            UseMaterials(look);
            EnsureGroup().SetLocalTransform(frame ?? Matrix4x4.Identity);
            var used = 0;
            foreach (var chunk in chunks)
            {
                Place(ref used, name, chunk.Center, chunk.Surface, _surface!, solid);
                // Solid too: it is the bank down from a road that stands above the ground.
                Place(ref used, $"{name} Fade", chunk.Center, chunk.Fade, _fade!, solid);
                Place(ref used, $"{name} Paint", chunk.Center, chunk.Paint, _paint!, false);
            }
            Keep(used);
            _group?.UpdateTransform();
        }

        public void Clear() => Keep(0);

        /// <summary>Takes everything away, the node that held it too.</summary>
        public void Remove()
        {
            Keep(0);
            if (_group != null)
            {
                lock (owner.Context.World.SceneLock)
                {
                    owner.RemoveChild(_group);
                }
                _group = null;
            }
        }

        private ManaSceneNode EnsureGroup()
        {
            if (_group == null)
            {
                _group = new ManaSceneNode(owner.Context, Matrix4x4.Identity) { Name = $"{name} Meshes", IsEditorTransient = true };
                lock (owner.Context.World.SceneLock)
                {
                    owner.AddChild(_group);
                }
            }
            return _group;
        }

        private void UseMaterials(ManaRoadLook look)
        {
            if (_style != look.Style || _surface == null || _fade == null || _paint == null)
            {
                _surface = Material(look.Material, look.MaterialMean, look);
                _fade = Material(look.EdgeMaterial ?? look.Material, look.EdgeMaterialMean, look);
                _fade.OpacityMode = ManaOpacityMode.Blend;
                _paint = Material(null, Vector3.One, look);
                _paint.Roughness.Value = 0.6f;
                _style = look.Style;
            }
            if (look.Glow > 0.0f)
            {
                foreach (var material in new[] { _surface, _paint })
                {
                    material.Emission.Value = Vector4.One;
                    material.EmissionStrength = look.Glow;
                }
            }
        }

        private ManaMaterial Material(string? pack, Vector3 mean, ManaRoadLook look)
        {
            var material = new ManaMaterial(owner.Context);
            material.Roughness.Value = look.Roughness;
            // A material starts out coloured: white leaves the road's own colours as they are.
            material.Albedo.Value = Vector4.One;
            if (pack == null)
            {
                return material;
            }
            try
            {
                ManaMaterialLoaderZip.ApplyTo(material, pack);
                // The picture brought to white on average, so the road's own colours are the ones seen.
                material.Albedo.Value = new Vector4(1.0f / mean.X, 1.0f / mean.Y, 1.0f / mean.Z, 1.0f);
                material.UvScale = Vector2.One / MathF.Max(look.MaterialMetres, 0.1f);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[Road] {pack} could not be read, so the road is plain: {error.Message}");
            }
            return material;
        }

        private void Place(ref int used, string called, Vector3 center, ManaRoadSheet sheet, ManaMaterial material, bool solid)
        {
            if (sheet.IsEmpty)
            {
                return;
            }
            var group = EnsureGroup();
            if (used == _parts.Count)
            {
                var made = new ManaMeshSceneNode(owner.Context, new Mana.Code.Shapes.ManaMesh(owner.Context) { Name = called }) { IsEditorTransient = true };
                lock (owner.Context.World.SceneLock)
                {
                    group.AddChild(made);
                }
                _parts.Add(new Part { Node = made });
            }
            var part = _parts[used++];
            part.Node.Name = called;
            part.Node.Position = center;
            part.Node.Mesh.Materials = [material];
            part.Node.MeshRenderer.Material = material;
            sheet.Fill(part.Node.Mesh);
            RemoveBody(part);
            if (solid && owner.Context.Physics is { } physics)
            {
                // The body takes its pose from the node, which must be in place first.
                group.UpdateTransform();
                part.Body = physics.AddTriangleMeshBody(part.Node, sheet.Triangles());
                part.Body.FollowsVisualBounds = false;
            }
        }

        /// <summary>Takes away the parts from <paramref name="from"/> on.</summary>
        private void Keep(int from)
        {
            for (var i = _parts.Count - 1; i >= from; i--)
            {
                RemoveBody(_parts[i]);
                lock (owner.Context.World.SceneLock)
                {
                    _group?.RemoveChild(_parts[i].Node);
                }
                _parts.RemoveAt(i);
            }
        }

        private void RemoveBody(Part part)
        {
            if (part.Body == null)
            {
                return;
            }
            var physics = owner.Context.Physics;
            if (physics != null && physics.PhysicsMap.ContainsKey(part.Body.Body))
            {
                physics.RemoveBody(part.Body.Body);
            }
            lock (owner.Context.World.SceneLock)
            {
                part.Node.Components.Remove(part.Body);
            }
            part.Body = null;
        }
    }
}
