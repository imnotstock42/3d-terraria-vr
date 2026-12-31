using System;
using Microsoft.Xna.Framework;
using Valve.VR;

namespace Terraria3DVR;

// Turning tracked head positions into 3D Terraria's camera. Both use x right, y up, -z forward,
// so only the units differ: metres in the headset, blocks in the game.
public static class HeadMath
{
	// How far the view may drift from the body, in metres, before it stops. Keeps heads out of walls.
	public const float MostLean = 0.6f;

	public struct EyeView
	{
		public Vector3 Offset;  // from the player's eyes to this eye, in blocks
		public Matrix View;     // rotation only, as the renderer expects
	}

	// OpenVR writes its matrices the other way round to XNA.
	public static Matrix ToXna(in HmdMatrix34_t m) => new(
		m.m0, m.m4, m.m8, 0f,
		m.m1, m.m5, m.m9, 0f,
		m.m2, m.m6, m.m10, 0f,
		m.m3, m.m7, m.m11, 1f);

	public static HmdMatrix34_t ToSteam(Matrix m) => new()
	{
		m0 = m.M11, m1 = m.M21, m2 = m.M31, m3 = m.M41,
		m4 = m.M12, m5 = m.M22, m6 = m.M32, m7 = m.M42,
		m8 = m.M13, m9 = m.M23, m10 = m.M33, m11 = m.M43,
	};

	// Which way the head faces round the vertical axis, 0 being straight ahead and right being positive like the game.
	public static float Yaw(Matrix head)
	{
		Vector3 ahead = head.Forward;
		float flat = MathF.Sqrt(ahead.X * ahead.X + ahead.Z * ahead.Z);
		if (flat < 0.15f) // nearly straight up or down: the top of the head says more than the nose
			ahead = ahead.Y < 0f ? head.Up : -head.Up;
		return MathF.Atan2(ahead.X, -ahead.Z);
	}

	public static float Pitch(Matrix head) => MathF.Asin(Math.Clamp(head.Forward.Y, -1f, 1f));

	// The head's lean from where the view was centred, limited, turned to face the way the body does, in blocks.
	public static Vector3 Lean(Matrix head, Vector3 centre, float bodyYaw, float blocksPerMetre)
	{
		Vector3 lean = head.Translation - centre;
		float flat = MathF.Sqrt(lean.X * lean.X + lean.Z * lean.Z);
		if (flat > MostLean)
		{
			lean.X *= MostLean / flat;
			lean.Z *= MostLean / flat;
		}
		lean.Y = Math.Clamp(lean.Y, -1.2f, 0.4f);
		return Vector3.TransformNormal(lean, Matrix.CreateRotationY(-bodyYaw)) * blocksPerMetre;
	}

	public static Vector3 Look(Matrix head, float bodyYaw) => Vector3.TransformNormal(head.Forward, Matrix.CreateRotationY(-bodyYaw));

	public static EyeView Eye(Matrix head, Matrix eyeToHead, Vector3 centre, float bodyYaw, float blocksPerMetre)
	{
		Matrix body = Matrix.CreateRotationY(-bodyYaw);
		Matrix turn = eyeToHead * head * body;
		turn.Translation = Vector3.Zero;
		Vector3 fromHead = Vector3.TransformNormal(eyeToHead.Translation, head * body) * blocksPerMetre;
		return new EyeView
		{
			Offset = Lean(head, centre, bodyYaw, blocksPerMetre) + fromHead,
			View = Matrix.Transpose(turn), // a rotation's inverse
		};
	}

	// OpenVR gives the edges of the lens as slopes. Its "top" is the smaller one, so it goes in as XNA's bottom.
	public static Matrix Projection(Vector4 leftRightTopBottom, float near, float far) => Matrix.CreatePerspectiveOffCenter(
		leftRightTopBottom.X * near, leftRightTopBottom.Y * near,
		leftRightTopBottom.Z * near, leftRightTopBottom.W * near, near, far);
}
