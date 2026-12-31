using System;
using Microsoft.Xna.Framework;
using TerraVoxel.Rendering;
using TerraVoxel.Rendering.PlayerModel;

namespace Terraria3DVR;

public static class ArmMath
{
	// Turns the arm about the shoulder until it points at the hand. The model is built 16 to a block, faces along its
	// own Z, is flipped along X and stands with its feet at the origin.
	public static Matrix Reach(PlayerPoses poses, PlayerSculpt.Piece piece, int bodyFrame, PlayerBody.Pose self, Vector3 hand)
	{
		Vector3 forward = new(self.Facing.X, 0f, self.Facing.Z);
		forward = forward.LengthSquared() > 1E-08f ? Vector3.Normalize(forward) : Vector3.UnitZ;
		Vector3 side = Vector3.Cross(Vector3.Up, forward);
		Vector3 local = new(-Vector3.Dot(hand, side) * 16f, hand.Y * 16f, Vector3.Dot(hand, forward) * 16f);
		Vector3 to = local - piece.Joint;
		Vector3 rest = piece.End - piece.Joint;
		if (to.LengthSquared() < 1f || rest.LengthSquared() < 1f)
			return poses.Place(piece, bodyFrame, 0);
		Matrix turn = Matrix.CreateTranslation(-piece.Joint) * Matrix.CreateFromQuaternion(Between(Vector3.Normalize(rest), Vector3.Normalize(to))) * Matrix.CreateTranslation(piece.Joint);
		float rise = poses.Rise[Math.Clamp(bodyFrame, 0, 19)];
		return rise == 0f ? turn : turn * Matrix.CreateTranslation(0f, rise, 0f);
	}

	public static Quaternion Between(Vector3 from, Vector3 to)
	{
		float dot = Vector3.Dot(from, to);
		if (dot > 0.99999f)
			return Quaternion.Identity;
		if (dot < -0.99999f)
		{
			Vector3 axis = Vector3.Cross(from, Vector3.UnitX);
			if (axis.LengthSquared() < 1E-4f)
				axis = Vector3.Cross(from, Vector3.UnitZ);
			return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
		}
		Vector3 cross = Vector3.Cross(from, to);
		Quaternion turn = new(cross, 1f + dot);
		turn.Normalize();
		return turn;
	}

	// Where the neck is, on the model's own scale.
	private const float NeckY = 30f;

	// Turns the head about the neck to face `look`, a direction in the world, as far as a neck turns.
	public static Matrix Turn(PlayerPoses poses, int bodyFrame, PlayerBody.Pose self, Vector3 look)
	{
		Vector3 forward = new(self.Facing.X, 0f, self.Facing.Z);
		forward = forward.LengthSquared() > 1E-08f ? Vector3.Normalize(forward) : Vector3.UnitZ;
		Vector3 side = Vector3.Cross(Vector3.Up, forward);
		Vector3 local = new(-Vector3.Dot(look, side), look.Y, Vector3.Dot(look, forward));
		if (local.LengthSquared() < 1E-6f)
			return Matrix.Identity;
		local.Normalize();
		float yaw = Math.Clamp(MathF.Atan2(local.X, local.Z), -1.45f, 1.45f);
		float pitch = Math.Clamp(MathF.Asin(Math.Clamp(local.Y, -1f, 1f)), -1.1f, 1.1f);
		Vector3 neck = new(0f, NeckY, 0f);
		Matrix turn = Matrix.CreateTranslation(-neck) * Matrix.CreateRotationX(-pitch) * Matrix.CreateRotationY(yaw) * Matrix.CreateTranslation(neck);
		float rise = poses.Rise[Math.Clamp(bodyFrame, 0, 19)];
		return rise == 0f ? turn : turn * Matrix.CreateTranslation(0f, rise, 0f);
	}
}
