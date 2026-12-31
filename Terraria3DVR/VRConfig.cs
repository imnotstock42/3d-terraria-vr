using System.ComponentModel;
using Terraria.ModLoader.Config;

namespace Terraria3DVR;

public sealed class VRConfig : ModConfig
{
	public override ConfigScope Mode => ConfigScope.ClientSide;

	// Distance between the eyes, in millimetres. 63 is about average.
	[DefaultValue(63)]
	[Range(50, 75)]
	public int EyeDistanceMm;

	// How many blocks make one real metre. The 3D player's eyes are 2.45 blocks up,
	// so about 1.5 blocks per metre makes you feel human sized.
	[DefaultValue(1.5f)]
	[Range(0.5f, 4f)]
	[Increment(0.1f)]
	public float BlocksPerMetre;

	// Off: left eye on the left half. On: swapped, for viewing cross-eyed.
	[DefaultValue(false)]
	public bool SwapEyes;

	// Head bob is one of the quickest ways to feel sick in VR.
	[DefaultValue(true)]
	public bool TurnOffHeadBob;

	// Percent of the picture size SteamVR asks for. Lower is faster and blurrier.
	[DefaultValue(80)]
	[Range(40, 150)]
	[Increment(5)]
	[Slider]
	public int HeadsetResolution;

	// The floating interface, in metres.
	[DefaultValue(2.4f)]
	[Range(1f, 5f)]
	[Increment(0.1f)]
	public float PanelWidth;

	[DefaultValue(2f)]
	[Range(1f, 5f)]
	[Increment(0.1f)]
	public float PanelDistance;

	// Swinging your arm swings the sword or tool. The trigger always works too.
	[DefaultValue(true)]
	public bool SwingToAttack;

	[DefaultValue(false)]
	public bool SmoothTurning;

	[DefaultValue(30)]
	[Range(15, 90)]
	[Increment(15)]
	[Slider]
	public int TurnDegrees;

	// How many times a swing strikes the block it lands on.
	[DefaultValue(2)]
	[Range(1, 5)]
	[Slider]
	public int HitsPerSwing;

	// Bows only shoot when the string is pulled back. Off: holding the trigger away from the string shoots too.
	[DefaultValue(true)]
	public bool PullBackBows;

	// Shots from a swung sword, like the Terra Blade's, go where you're looking. Off: where the blade points.
	[DefaultValue(true)]
	public bool SwordShotsFollowHead;

	// Other players with this mod see your arms move where your hands are.
	[DefaultValue(true)]
	public bool ShowArmsToOthers;

	// The wobble of the air in the Underworld, as a share of what the game draws on a flat screen.
	[DefaultValue(25)]
	[Range(0, 100)]
	[Slider]
	public int HeatShimmer;

	// How many blocks away a mirror still shows something. 0 leaves them blank.
	[DefaultValue(14)]
	[Range(0, 40)]
	public int MirrorDistance;

	// The height of the picture in a mirror, in pixels.
	[DefaultValue(900)]
	[Range(300, 1600)]
	[Increment(100)]
	[Slider]
	public int MirrorSharpness;
}
