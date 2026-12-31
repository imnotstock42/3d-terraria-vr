using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Valve.VR;

namespace Terraria3DVR;

public enum VRButton { Attack, Use, Jump, Inventory, Map, Heal, Grapple, Crouch, Dash, Mount }

public struct TrackedHand
{
	public bool Tracked;
	public Matrix Place;      // in the room, in metres
	public Vector3 Velocity;  // metres a second
	public Vector3 Spin;      // radians a second
}

// The controllers as SteamVR reports them. Which button does what is in Input/, and players can change it in SteamVR.
public sealed class Controllers
{
	private const string Set = "/actions/play";
	private static readonly string[] HandNames = { "left", "right" };

	private readonly ulong _set, _move, _turn;
	private readonly ulong[] _buttons = new ulong[Enum.GetValues<VRButton>().Length];
	private readonly ulong[] _hands = new ulong[2], _buzz = new ulong[2];
	private readonly bool[] _down = new bool[Enum.GetValues<VRButton>().Length];
	private readonly VRActiveActionSet_t[] _active;

	public TrackedHand[] Hands { get; } = new TrackedHand[2];
	public Vector2 Move { get; private set; }
	public Vector2 Turn { get; private set; }

	public Controllers(string actionsPath)
	{
		Check(OpenVR.Input.SetActionManifestPath(Path.GetFullPath(actionsPath)), "read the controls file");
		Check(OpenVR.Input.GetActionSetHandle(Set, ref _set), "find the controls");
		foreach (VRButton button in Enum.GetValues<VRButton>())
			_buttons[(int)button] = Action("in/" + button.ToString().ToLowerInvariant());
		_move = Action("in/move");
		_turn = Action("in/turn");
		for (int hand = 0; hand < 2; hand++)
		{
			_hands[hand] = Action("in/hand_" + HandNames[hand]);
			_buzz[hand] = Action("out/buzz_" + HandNames[hand]);
		}
		_active = new[] { new VRActiveActionSet_t { ulActionSet = _set } };
	}

	private static ulong Action(string name)
	{
		ulong handle = 0;
		Check(OpenVR.Input.GetActionHandle($"{Set}/{name}", ref handle), "find " + name);
		return handle;
	}

	private static void Check(EVRInputError error, string doing)
	{
		if (error != EVRInputError.None)
			throw new HeadsetException($"SteamVR couldn't {doing}: {error}");
	}

	// A hand that another mod uses for something of its own. Its trigger does nothing in the game meanwhile.
	public static readonly bool[] Busy = new bool[2];

	public bool Down(VRButton button) => _down[(int)button] && !(Busy[0] && button == VRButton.Grapple) && !(Busy[1] && button == VRButton.Attack);

	public void Update()
	{
		OpenVR.Input.UpdateActionState(_active, (uint)Marshal.SizeOf<VRActiveActionSet_t>());

		for (int i = 0; i < _buttons.Length; i++)
		{
			InputDigitalActionData_t button = default;
			_down[i] = OpenVR.Input.GetDigitalActionData(_buttons[i], ref button, (uint)Marshal.SizeOf<InputDigitalActionData_t>(), 0) == EVRInputError.None
				&& button.bActive && button.bState;
		}
		Move = Stick(_move);
		Turn = Stick(_turn);

		for (int hand = 0; hand < 2; hand++)
		{
			InputPoseActionData_t data = default;
			EVRInputError error = OpenVR.Input.GetPoseActionDataForNextFrame(_hands[hand], ETrackingUniverseOrigin.TrackingUniverseStanding,
				ref data, (uint)Marshal.SizeOf<InputPoseActionData_t>(), 0);
			bool tracked = error == EVRInputError.None && data.bActive && data.pose.bPoseIsValid;
			if (!tracked)
			{
				Hands[hand].Tracked = false;
				Hands[hand].Velocity = Hands[hand].Spin = Vector3.Zero;
				continue;
			}
			HmdVector3_t velocity = data.pose.vVelocity, spin = data.pose.vAngularVelocity;
			Hands[hand] = new TrackedHand
			{
				Tracked = true,
				Place = HeadMath.ToXna(data.pose.mDeviceToAbsoluteTracking),
				Velocity = new Vector3(velocity.v0, velocity.v1, velocity.v2),
				Spin = new Vector3(spin.v0, spin.v1, spin.v2),
			};
		}
	}

	private static Vector2 Stick(ulong action)
	{
		InputAnalogActionData_t stick = default;
		return OpenVR.Input.GetAnalogActionData(action, ref stick, (uint)Marshal.SizeOf<InputAnalogActionData_t>(), 0) == EVRInputError.None && stick.bActive
			? new Vector2(stick.x, stick.y)
			: Vector2.Zero;
	}

	public void Buzz(int hand, float seconds, float strength)
		=> OpenVR.Input.TriggerHapticVibrationAction(_buzz[hand], 0f, seconds, 120f, strength, 0);
}
