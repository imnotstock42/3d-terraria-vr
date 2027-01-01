using System;
using Microsoft.Xna.Framework;
using TerraVoxel.Rendering;

namespace Terraria3DVR;

// The sums behind the hands, kept apart from the game so they can be checked on their own.
public static class HandMath
{
	public const float SwingSpeed = 2.4f;  // metres a second at the tip: faster than waving about, slower than a proper swing
	public const float StabSpeed = 1.3f;   // and for a spear, pushed the way it points
	private const float Blade = 0.5f;      // metres from the hand to the part that hits

	// The hand in the game: which way it's turned, and where it is from the player's eyes, in blocks.
	public static Matrix InGame(Matrix hand, Matrix head, Vector3 centre, float bodyYaw, float blocksPerMetre)
	{
		Matrix body = Matrix.CreateRotationY(-bodyYaw);
		Matrix place = hand * body;
		place.Translation = HeadMath.Lean(head, centre, bodyYaw, blocksPerMetre)
			+ Vector3.TransformNormal(hand.Translation - head.Translation, body) * blocksPerMetre;
		return place;
	}

	// How fast a spear is being pushed the way it points, in metres a second.
	public static float PushSpeed(in TrackedHand hand) => Vector3.Dot(hand.Velocity, Vector3.Normalize(hand.Place.Forward));

	public static float TipSpeed(in TrackedHand hand)
		=> TipVelocity(hand).Length();

	public static (float Yaw, float Pitch) Angles(Vector3 look)
		=> (MathF.Atan2(look.X, -look.Z), MathF.Asin(Math.Clamp(look.Y, -1f, 1f)));

	// The same walk, described from another facing. Walking follows the head while the game faces where the hand aims.
	public static Vector2 WalkFrom(Vector2 rightAhead, float wantedYaw, float facingYaw)
	{
		float turn = wantedYaw - facingYaw, cos = MathF.Cos(turn), sin = MathF.Sin(turn);
		return new Vector2(rightAhead.Y * sin + rightAhead.X * cos, rightAhead.Y * cos - rightAhead.X * sin);
	}

	// Where a pointing hand meets the panel, from the top left as a share of its size.
	public static bool OnPanel(Matrix hand, Matrix panel, float width, float height, out Vector2 at)
	{
		at = default;
		Matrix toPanel = Matrix.Invert(panel);
		Vector3 from = Vector3.Transform(hand.Translation, toPanel), way = Vector3.TransformNormal(hand.Forward, toPanel);
		if (way.Z > -0.05f || from.Z <= 0f)
			return false;
		Vector3 hit = from + way * (from.Z / -way.Z);
		at = new Vector2(hit.X / width + 0.5f, 0.5f - hit.Y / height);
		return at.X is >= 0f and <= 1f && at.Y is >= 0f and <= 1f;
	}

	// From an item's picture to the hand holding it, in blocks. The picture is a unit across its longest side and centred,
	// with x right and y up. In the hand, -z is where it points.
	// at: where on the picture it's held, if something knows better than the guess here.
	public static Matrix HoldItem(HeldHold hold, int wide, int tall, float blocksPerMetre, Vector3? at = null)
	{
		float pixels = MathF.Max(MathF.Max(wide, tall), 28f), halfWide = wide * 0.5f / pixels, halfTall = tall * 0.5f / pixels;
		float natural = pixels / 16f;
		Vector3 grip, x, y;
		float size;
		switch (hold)
		{
			case HeldHold.Swung: // drawn corner to corner, handle bottom left
			case HeldHold.Flail:
			case HeldHold.Club:
				grip = new Vector3(-halfWide + SwungGrip, -halfTall + SwungGrip, 0f);
				x = Vector3.Normalize(new Vector3(0f, -1f, -1f));
				y = Vector3.Normalize(new Vector3(0f, 1f, -1f));
				size = SwungSize(natural);
				break;
			case HeldHold.Aimed: // drawn side on, pointing right
				grip = new Vector3(-halfWide * 0.55f, -halfTall * 0.35f, 0f);
				x = Vector3.Forward;
				y = Vector3.Up;
				size = Math.Clamp(natural * 0.5f, 0.7f, 1.9f);
				break;
			case HeldHold.Bow:
				grip = new Vector3(halfWide * 0.3f, 0f, 0f); // the wood, with the string behind
				x = Vector3.Forward;
				y = Vector3.Up;
				size = Math.Clamp(natural * 0.6f, 0.9f, 1.9f);
				break;
			case HeldHold.Block:
				grip = new Vector3(0f, 0f, 0.55f);
				x = Vector3.Right;
				y = Vector3.Up;
				size = 0.3f;
				break;
			default: // torches, potions and the rest, drawn standing up
				grip = new Vector3(0f, -halfTall + 0.15f, 0f);
				x = Vector3.Right;
				y = Vector3.Normalize(new Vector3(0f, 0.75f, -0.65f));
				size = Math.Clamp(natural * 0.45f, 0.5f, 1.2f);
				break;
		}
		grip = at ?? grip;
		Vector3 z = Vector3.Cross(x, y);
		Matrix turn = new(x.X, x.Y, x.Z, 0f, y.X, y.Y, y.Z, 0f, z.X, z.Y, z.Z, 0f, 0f, 0f, 0f, 1f);
		return Matrix.CreateTranslation(-grip) * Matrix.CreateScale(size) * turn * Matrix.CreateTranslation(0f, 0f, HandBack * blocksPerMetre);
	}

	// A spear, drawn corner to corner with its point at the top right. Held part way up the shaft.
	public static Matrix HoldSpear(int wide, int tall, float blocksPerMetre)
	{
		float pixels = MathF.Max(MathF.Max(wide, tall), 28f);
		Vector3 grip = new((SpearGrip - 0.5f) * wide / pixels, (SpearGrip - 0.5f) * tall / pixels, 0f);
		Vector3 x = Vector3.Normalize(new Vector3(0f, -1f, -1f)), y = Vector3.Normalize(new Vector3(0f, 1f, -1f)), z = Vector3.Cross(x, y);
		Matrix turn = new(x.X, x.Y, x.Z, 0f, y.X, y.Y, y.Z, 0f, z.X, z.Y, z.Z, 0f, 0f, 0f, 0f, 1f);
		return Matrix.CreateTranslation(-grip) * Matrix.CreateScale(Math.Clamp(pixels / 16f * 0.8f, 1.6f, 3f)) * turn * Matrix.CreateTranslation(0f, 0f, HandBack * blocksPerMetre);
	}

	private const float SpearGrip = 0.38f;

	private const float SwungGrip = 0.05f;

	private static float SwungSize(float natural) => Math.Clamp(natural * 0.6f, 0.9f, 2.2f);

	// From the hand to the end of a swung item, in blocks.
	public static float SwungLength(int wide, int tall)
	{
		float pixels = MathF.Max(MathF.Max(wide, tall), 28f);
		float along = ((wide + tall) / pixels - 2f * SwungGrip) / MathF.Sqrt(2f);
		return along * SwungSize(pixels / 16f);
	}

	public static Vector3 TipVelocity(in TrackedHand hand) => hand.Velocity + Vector3.Cross(hand.Spin, hand.Place.Forward * Blade);

	// SteamVR's pointing pose starts at the front of the controller; the fist is this far behind it, in metres.
	public const float HandBack = 0.05f;
}
