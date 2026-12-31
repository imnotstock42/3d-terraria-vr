using System;
using Microsoft.Xna.Framework;

namespace Terraria3DVR;

// One mirror: an upright pane. Out is the way its glass faces, level with the ground.
public readonly record struct Pane(Vector3 Middle, Vector3 Out)
{
	public const float Wide = 2.5f, Tall = 3.3f; // blocks: the avatar in full, with room for hair

	// To the right as seen from behind the glass, looking out of it.
	public Vector3 Across => Vector3.Normalize(Vector3.Cross(Out, Vector3.Up));

	public static Pane Facing(Vector3 middle, float yaw) => new(middle, new Vector3(MathF.Sin(yaw), 0f, -MathF.Cos(yaw)));

	public float Yaw => MathF.Atan2(Out.X, -Out.Z);

	// How far along a line it's hit, from either side.
	public bool Hit(Vector3 from, Vector3 way, out float distance)
	{
		distance = 0f;
		float against = Vector3.Dot(way, Out);
		if (MathF.Abs(against) < 1e-4f)
			return false;
		distance = Vector3.Dot(Middle - from, Out) / against;
		Vector3 off = from + way * distance - Middle;
		return distance > 0f && MathF.Abs(Vector3.Dot(off, Across)) <= Wide * 0.5f && MathF.Abs(off.Y) <= Tall * 0.5f;
	}
}

// What a mirror shows is what an eye would see that stands as far behind the glass as the real one does in front,
// looking out through the glass as through a window. That's an ordinary camera with a lopsided lens, so the game can
// draw it like any other view: nothing is inside out, and whatever is behind the glass is cut off by the lens.
public struct MirrorEye
{
	public Vector3 Eye, Look;
	public Vector4 Lens;   // left, right, bottom, top slopes, as HeadMath.Projection takes them
	public float Near, FieldOfView;

	public static bool Of(in Pane pane, Vector3 eye, out MirrorEye made)
	{
		made = default;
		float away = Vector3.Dot(eye - pane.Middle, pane.Out);
		if (away < 0.04f)
			return false; // behind it, or with the nose against it
		Vector3 behind = eye - pane.Out * (2f * away), to = pane.Middle - behind;
		float across = Vector3.Dot(to, pane.Across), up = to.Y;
		made = new MirrorEye
		{
			Eye = behind,
			Look = pane.Out,
			Near = away,
			Lens = new Vector4(across - Pane.Wide * 0.5f, across + Pane.Wide * 0.5f, up - Pane.Tall * 0.5f, up + Pane.Tall * 0.5f) / away,
		};
		float most = MathF.Max(MathF.Max(MathF.Abs(made.Lens.X), MathF.Abs(made.Lens.Y)), MathF.Max(MathF.Abs(made.Lens.Z), MathF.Abs(made.Lens.W)));
		made.FieldOfView = Math.Clamp(2f * MathF.Atan(most), 0.2f, 3f);
		return true;
	}
}
