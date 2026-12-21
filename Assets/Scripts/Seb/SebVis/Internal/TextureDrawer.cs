using Seb.Types;
using UnityEngine;
using UnityEngine.Rendering;

namespace Seb.Vis.Internal
{
	public readonly struct TextureDrawData
	{
		public readonly Texture texture;
		public readonly Vector2 centre;
		public readonly Vector2 size;
		public readonly Rect uv; // the part of the picture to show
		public readonly Color tint;
		public readonly Vector2 maskMin;
		public readonly Vector2 maskMax;

		public TextureDrawData(Texture texture, Vector2 centre, Vector2 size, Rect uv, Color tint, Vector2 maskMin, Vector2 maskMax)
		{
			this.texture = texture;
			this.centre = centre;
			this.size = size;
			this.uv = uv;
			this.tint = tint;
			this.maskMin = maskMin;
			this.maskMax = maskMax;
		}
	}

	// Draws pictures, one mesh each: there are only ever a few on the screen.
	public class TextureDrawer : Drawer<TextureDrawData>
	{
		static readonly int textureID = Shader.PropertyToID("_MainTex");
		static readonly int layerOffsetID = Shader.PropertyToID("LayerOffset");
		static readonly int layerScaleID = Shader.PropertyToID("LayerScale");
		static readonly int screenSpaceID = Shader.PropertyToID("useScreenSpace");
		static readonly int centreSizeID = Shader.PropertyToID("CentreSize");
		static readonly int uvID = Shader.PropertyToID("UvMinSize");
		static readonly int maskID = Shader.PropertyToID("MaskMinMax");
		static readonly int tintID = Shader.PropertyToID("Tint");

		readonly Mesh mesh;
		readonly Pool<InstancedDrawer<TextureDrawData>.DrawMaterial> materials;

		public TextureDrawer(Mesh mesh, Shader shader)
		{
			this.mesh = mesh;
			materials = new Pool<InstancedDrawer<TextureDrawData>.DrawMaterial>(() => new InstancedDrawer<TextureDrawData>.DrawMaterial(shader));
		}

		protected override void InitFrame() => materials.ReturnAll();

		protected override void DrawLayer(CommandBuffer cmd, int startIndex, int count, Draw.LayerInfo layerInfo)
		{
			for (int i = startIndex; i < startIndex + count; i++)
			{
				TextureDrawData data = allDrawData[i];
				if (data.texture == null) continue; // destroyed since

				Material mat = materials.GetNextAvailableOrCreate().material;
				mat.SetTexture(textureID, data.texture);
				mat.SetVector(layerOffsetID, layerInfo.offset);
				mat.SetFloat(layerScaleID, layerInfo.scale);
				mat.SetInt(screenSpaceID, layerInfo.useScreenSpace ? 1 : 0);
				mat.SetVector(centreSizeID, new Vector4(data.centre.x, data.centre.y, data.size.x, data.size.y));
				mat.SetVector(uvID, new Vector4(data.uv.x, data.uv.y, data.uv.width, data.uv.height));
				mat.SetVector(maskID, new Vector4(data.maskMin.x, data.maskMin.y, data.maskMax.x, data.maskMax.y));
				mat.SetVector(tintID, data.tint);
				cmd.DrawMesh(mesh, Matrix4x4.identity, mat, 0, 0);
			}
		}

		public override void Release()
		{
			base.Release();
			materials.ReturnAll();
			while (materials.HasAvailable())
			{
				Material mat = materials.PurgeNextAvailable().material;
				if (Application.isPlaying) Object.Destroy(mat);
				else Object.DestroyImmediate(mat);
			}
		}
	}
}
