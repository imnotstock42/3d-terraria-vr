using System;
using System.Diagnostics;
using Microsoft.Xna.Framework;
using Valve.VR;

namespace Terraria3DVR;

// Where the floating interface sits. It stays put while you look about a little, and drifts back in front
// of you when you look further away, so it can be read without being stuck to your face.
public sealed class PanelPlace
{
	private const float Settled = 0.035f; // radians: close enough to stop moving

	private bool _placed, _catching, _menu;

	public float Yaw { get; private set; }
	public float Pitch { get; private set; }
	public Vector3 From { get; private set; } // the point it's centred round, in metres

	public void Reset() => _placed = false;

	public void Follow(Matrix head, bool menu, float seconds)
	{
		float yaw = HeadMath.Yaw(head), pitch = Math.Clamp(HeadMath.Pitch(head), -0.9f, 0.7f);
		if (!_placed)
		{
			Yaw = yaw;
			Pitch = pitch;
			From = head.Translation;
			_placed = true;
			_catching = false;
			_menu = menu;
			return;
		}

		// With a menu open it needs to hold still: you're reading and clicking on it.
		if (menu && !_menu)
			_catching = true;
		_menu = menu;

		float aside = MathHelper.WrapAngle(yaw - Yaw), above = pitch - Pitch;
		float room = MathHelper.ToRadians(menu ? 40f : 14f), roomUp = MathHelper.ToRadians(menu ? 28f : 9f);
		if (MathF.Abs(aside) > room || MathF.Abs(above) > roomUp)
			_catching = true;

		float share = 1f - MathF.Exp(-7f * Math.Clamp(seconds, 0f, 0.1f));
		if (_catching)
		{
			Yaw = MathHelper.WrapAngle(Yaw + aside * share);
			Pitch += above * share;
			if (MathF.Abs(aside) < Settled && MathF.Abs(above) < Settled)
				_catching = false;
		}
		From = Vector3.Lerp(From, head.Translation, share);
	}

	private Matrix Turn => Matrix.CreateRotationX(Pitch) * Matrix.CreateRotationY(-Yaw);

	public Matrix Place(float distance)
	{
		Matrix place = Turn;
		place.Translation = From + place.Forward * distance;
		return place;
	}

	// The camera that sees the world exactly as the panel covers it. Anything the game marks on its interface
	// with this, such as a damage number, ends up in front of the real thing.
	public Matrix Camera(float bodyYaw, float distance, float width, float height)
	{
		float across = width * 0.5f / distance, up = height * 0.5f / distance;
		return Matrix.Transpose(Turn * Matrix.CreateRotationY(-bodyYaw)) * HeadMath.Projection(new Vector4(-across, across, -up, up), 0.1f, 1000f);
	}
}

// SteamVR's side of it. SteamVR draws the panel itself, so it stays sharp whatever resolution the world is drawn at.
public sealed class Panel : IDisposable
{
	private readonly Stopwatch _clock = Stopwatch.StartNew();
	private double _last;
	private ulong _handle;
	private bool? _solid;
	private bool _shown;

	public PanelPlace Place { get; } = new();

	public Panel()
	{
		const string key = "voxelvr.interface";
		EVROverlayError error = OpenVR.Overlay.CreateOverlay(key, "3D Terraria interface", ref _handle);
		if (error == EVROverlayError.KeyInUse)
			error = OpenVR.Overlay.FindOverlay(key, ref _handle);
		if (error != EVROverlayError.None)
			throw new HeadsetException("SteamVR wouldn't make the interface panel: " + error);
	}

	public void Follow(Matrix head, bool menu)
	{
		double now = _clock.Elapsed.TotalSeconds;
		Place.Follow(head, menu, (float)(now - _last));
		_last = now;
	}

	// solid: the picture covers everything behind it, like the full map.
	public EVROverlayError Show(IntPtr texture, bool solid, float distance, float width)
	{
		if (_solid != solid)
		{
			OpenVR.Overlay.SetOverlayFlag(_handle, VROverlayFlags.IsPremultiplied, !solid);
			OpenVR.Overlay.SetOverlayFlag(_handle, VROverlayFlags.IgnoreTextureAlpha, solid);
			_solid = solid;
		}
		HmdMatrix34_t place = HeadMath.ToSteam(Place.Place(distance));
		OpenVR.Overlay.SetOverlayWidthInMeters(_handle, width);
		OpenVR.Overlay.SetOverlayTransformAbsolute(_handle, ETrackingUniverseOrigin.TrackingUniverseStanding, ref place);

		Texture_t picture = new() { handle = texture, eType = ETextureType.DirectX, eColorSpace = EColorSpace.Gamma };
		EVROverlayError error = OpenVR.Overlay.SetOverlayTexture(_handle, ref picture);
		if (!_shown && error == EVROverlayError.None)
		{
			error = OpenVR.Overlay.ShowOverlay(_handle);
			_shown = error == EVROverlayError.None;
		}
		return error;
	}

	public void Dispose()
	{
		if (_handle != 0)
			OpenVR.Overlay?.DestroyOverlay(_handle);
		_handle = 0;
	}
}
