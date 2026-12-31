using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;

namespace Terraria3DVR;

// Arrows built from their own pictures, one cube to a pixel, so every kind looks right.
public static class Arrows
{
	private const float Length = 0.72f; // metres
	private static readonly Dictionary<int, VertexPositionColor[]> Made = new();

	public static void Clear() => Made.Clear();

	public static VertexPositionColor[] Of(int projectile)
	{
		if (Made.TryGetValue(projectile, out VertexPositionColor[] arrow))
			return arrow;
		Main.instance.LoadProjectile(projectile);
		Texture2D picture = TextureAssets.Projectile[projectile].Value;
		int tall = picture.Height / Math.Max(1, Main.projFrames[projectile]);
		Color[] pixels = new Color[picture.Width * tall];
		picture.GetData(0, new Rectangle(0, 0, picture.Width, tall), pixels, 0, pixels.Length);
		return Made[projectile] = Build(pixels, picture.Width, tall);
	}

	// Arrow pictures point up. The model points along -z with its nock at the middle.
	public static VertexPositionColor[] Build(Color[] pixels, int wide, int tall)
	{
		int top = tall, bottom = -1, left = wide, right = -1;
		for (int i = 0; i < pixels.Length; i++)
		{
			if (pixels[i].A < 96)
				continue;
			top = Math.Min(top, i / wide);
			bottom = Math.Max(bottom, i / wide);
			left = Math.Min(left, i % wide);
			right = Math.Max(right, i % wide);
		}
		if (bottom < 0)
			return Array.Empty<VertexPositionColor>();

		float size = Length / (bottom - top + 1), middle = (left + right + 1) * 0.5f, half = size * 0.4f;
		float across = size * 0.5f; // arrow pictures are drawn wide to be readable; in the hand that looks like a paddle
		List<VertexPositionColor> corners = new();
		bool Full(int x, int y) => x >= 0 && y >= 0 && x < wide && y < tall && pixels[x + y * wide].A >= 96;
		for (int y = top; y <= bottom; y++)
		{
			for (int x = left; x <= right; x++)
			{
				if (!Full(x, y))
					continue;
				Color colour = pixels[x + y * wide];
				float x0 = (x - middle) * across, x1 = x0 + across, z0 = -(bottom + 1 - y) * size, z1 = z0 + size;
				Face(new(x0, half, z0), new(x1, half, z0), new(x1, half, z1), new(x0, half, z1), 1f);
				Face(new(x0, -half, z0), new(x1, -half, z0), new(x1, -half, z1), new(x0, -half, z1), 0.55f);
				if (!Full(x - 1, y)) Face(new(x0, -half, z0), new(x0, half, z0), new(x0, half, z1), new(x0, -half, z1), 0.75f);
				if (!Full(x + 1, y)) Face(new(x1, -half, z0), new(x1, half, z0), new(x1, half, z1), new(x1, -half, z1), 0.75f);
				if (!Full(x, y - 1)) Face(new(x0, -half, z0), new(x1, -half, z0), new(x1, half, z0), new(x0, half, z0), 0.88f);
				if (!Full(x, y + 1)) Face(new(x0, -half, z1), new(x1, -half, z1), new(x1, half, z1), new(x0, half, z1), 0.88f);

				void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float light)
				{
					Color lit = new(colour.ToVector3() * light);
					foreach (Vector3 at in new[] { a, b, c, a, c, d })
						corners.Add(new VertexPositionColor(at, lit));
				}
			}
		}
		return corners.ToArray();
	}
}
