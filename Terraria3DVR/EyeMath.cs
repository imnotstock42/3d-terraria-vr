using System;
using Microsoft.Xna.Framework;

namespace Terraria3DVR;

public static class EyeMath
{
	// The camera's right, matching how 3D Terraria builds its view (CreateLookAt, then rolled when gravity is flipped).
	public static Vector3 Right(Vector3 look, bool upsideDown)
	{
		Vector3 right = Vector3.Cross(look, Vector3.Up);
		float length = right.Length();
		if (length < 1e-5f)
			return Vector3.Zero; // looking exactly straight up or down, which the mod's pitch clamp prevents
		right /= length;
		return upsideDown ? -right : right;
	}

	// Blocks from the middle of the head to one eye. eye is -1 for left, +1 for right.
	public static float Offset(int eye, float eyeDistanceMm, float blocksPerMetre)
		=> eye * 0.5f * (eyeDistanceMm / 1000f) * blocksPerMetre;
}
