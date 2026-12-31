using System;
using Microsoft.Xna.Framework;

namespace Terraria3DVR;

// Drawing a bow: grab the string beside the bow hand, pull back, let go. Everything's in metres, in the room.
public sealed class BowString
{
	private const float StringBack = 0.12f; // the string rests this far behind the bow hand
	private const float GrabReach = 0.18f;
	private const float FullPull = 0.45f;
	private const float LeastPull = 0.2f;   // any less is letting go by accident

	private bool _wasDown;

	public bool Drawing { get; private set; }
	public float Pull { get; private set; }     // 0 to 1
	public Vector3 Way { get; private set; }    // where the arrow points

	public void Reset()
	{
		Drawing = false;
		Pull = 0f;
	}

	public static bool Near(Matrix bow, Matrix hand) => Vector3.Distance(hand.Translation, bow.Translation - bow.Forward * StringBack) < GrabReach;

	// Returns how far it was pulled when an arrow is loosed, otherwise nothing.
	public float? Update(Matrix bow, Matrix hand, bool trigger)
	{
		bool pressed = trigger && !_wasDown;
		_wasDown = trigger;
		if (!Drawing)
		{
			if (!pressed || !Near(bow, hand))
				return null;
			Drawing = true;
		}

		Vector3 along = bow.Translation - hand.Translation;
		float apart = along.Length();
		if (trigger)
		{
			// Too close together to say which way it points, so the bow hand decides until it's pulled.
			float sure = Math.Clamp((apart - 0.08f) / 0.12f, 0f, 1f);
			Vector3 pulled = apart > 0.01f ? along / apart : bow.Forward;
			Way = Vector3.Normalize(Vector3.Lerp(Vector3.Normalize(bow.Forward), pulled, sure));
			Pull = Math.Clamp((apart - StringBack) / FullPull, 0f, 1f);
			return null;
		}

		float loosed = Pull;
		Reset();
		return loosed >= LeastPull ? loosed : null;
	}

	// The bow turns to face the way the arrow does, keeping the tilt of the hand.
	public static Matrix Turn(Matrix bow, Vector3 way)
	{
		Vector3 up = bow.Up;
		if (MathF.Abs(Vector3.Dot(Vector3.Normalize(up), way)) > 0.98f)
			up = bow.Right;
		return Matrix.CreateWorld(bow.Translation, way, up);
	}

	private const float PullTime = 1.3f; // seconds: about what a proper pull takes

	// Pulling is slower than a button, so an arrow makes up for the shots it replaces, and a full pull earns a quarter more.
	// Only a pull's worth of time counts, so standing about doesn't save up a huge hit.
	public static float Power(float pull, float sinceLast, float useSeconds)
		=> MathHelper.Lerp(0.5f, 1.25f, pull) * Math.Max(1f, Math.Min(sinceLast, PullTime) / Math.Max(0.05f, useSeconds));
}
