using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.ModLoader;
using TerraVoxel.Core;
using TerraVoxel.Physics;

namespace Terraria3DVR;

// Makes "3D Tweaks" and VR get along. Its remodelled creatures, furniture and mounts need nothing. What it draws in
// front of a flat camera (arms, a drawn bow, sword arcs) would hang in your face, so that rests in a headset, and
// its arms, gun kick and muzzle flash are put on your real hands instead. Every part is optional and fails quietly.
[Autoload(Side = ModSide.Client)]
public sealed class Tweaks : ModSystem
{
	private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

	public sealed class Grip
	{
		public Vector3 Gun, Bow, Muzzle;
		public float Dot;
		public object Source;
	}

	private static readonly List<FieldInfo> Rests = new(); // switches that turn its flat-screen drawing off
	private static readonly List<bool> Were = new();
	private static readonly List<FieldInfo> Sleeps = new(); // the same, for what it also works out between pictures
	private static readonly List<bool> Awake = new();
	private static bool _asleep;
	private delegate bool Catches(byte block, float far, in HookKind kind);
	private static Catches _catches;
	private static FieldInfo _shownRange;
	private static object _settings;
	private static readonly List<object> SeenHooks = new();
	private static readonly Dictionary<int, Grip> Grips = new();

	private static Func<Player, object> _arm;
	private static object _armOf;
	private static readonly VertexPositionColor[][] ArmModels = new VertexPositionColor[2][];
	private static MethodInfo _gripsOf, _flash, _smoke, _glow;
	private static FieldInfo _kick, _hookHand, _firedType, _since;
	private static Func<float> _strength;
	private static IList _hooks;
	private static Mod _mod;
	private static bool _resting;

	public override void PostSetupContent()
	{
		Forget();
		if (Main.dedServ)
			return;
		_mod = Mod;
		if (!ModLoader.TryGetMod("ThreeDTweaks", out Mod other) || other.Code == null)
			return;

		Type Class(string name) => other.Code.GetType("ThreeDTweaks." + name) ?? throw new MissingMemberException("no " + name);
		List<string> works = new();
		void Try(string what, Action link)
		{
			try
			{
				link();
				works.Add(what);
			}
			catch (Exception fault)
			{
				Mod.Logger.Warn($"3D Tweaks has changed, so its {what} won't be matched to VR. {fault.Message}");
			}
		}

		Try("screen effects", () => LinkRests(Class));
		Try("swings", () => LinkSleeps(Class));
		if (other.Code.GetType("ThreeDTweaks.Stab") != null)
			Try("spears and flails", () => LinkThrusts(Class));
		Try("hook range", () => LinkRange(Class, other));
		Try("arms", () => LinkArms(Class));
		Try("gun kick and flash", () => LinkGuns(Class));
		Try("grappling hooks", () => LinkHooks(Class));
		Mod.Logger.Info($"3D Tweaks {other.Version} matched to VR: {string.Join(", ", works)}");
	}

	public override void Unload() => Forget();

	private static void Forget()
	{
		Sleep(false);
		Sleeps.Clear();
		_catches = null;
		_settings = null;
		_shownRange = null;
		Rests.Clear();
		Were.Clear();
		SeenHooks.Clear();
		Grips.Clear();
		_arm = null;
		_armOf = null;
		ArmModels[0] = ArmModels[1] = null;
		_gripsOf = _flash = _smoke = _glow = null;
		_kick = _hookHand = _firedType = _since = null;
		_strength = null;
		_hooks = null;
		_resting = false;
	}

	public static void LinkRests(Func<string, Type> from)
	{
		foreach ((string type, string field) in new[] { ("Hand", "s_failed"), ("Recoil", "s_off"), ("Swing", "s_offArc") })
		{
			FieldInfo rest = from(type).GetField(field, Any);
			if (rest?.FieldType != typeof(bool))
				throw new MissingFieldException(type + "." + field);
			Rests.Add(rest);
		}
	}

	// It also works things out between pictures for hands on a flat camera: the fist a hook is thrown from, the sparks
	// along a swing, and the way a glowing slash lies. Those rest all the time you're in VR.
	public static void LinkSleeps(Func<string, Type> from)
	{
		foreach ((string type, string field) in new[] { ("Hand", "s_failed"), ("Swing", "s_offArc"), ("Swing", "Sweepless") })
		{
			FieldInfo sleep = from(type).GetField(field, Any);
			if (sleep?.FieldType != typeof(bool))
				throw new MissingFieldException(type + "." + field);
			Sleeps.Add(sleep);
		}
	}

	// From 2.8 it takes spears and shortswords into its own flat hands. In VR they're in yours. Its flails may stay:
	// those are solid, and hang from wherever the game says your hand is.
	public static void LinkThrusts(Func<string, Type> from)
		=> MonoModHooks.Add(from("Stab").GetMethod("Thrusts", Any, new[] { typeof(Item) }) ?? throw new MissingMethodException("Stab.Thrusts"), OnThrusts);

	public static bool OnThrusts(Func<Item, bool> orig, Item item) => !_asleep && orig(item);

	// Its marks round the crosshair when a hook would catch. Each eye has a crosshair of its own, so they're drawn there.
	public static void LinkRange(Func<string, Type> from, Mod other)
	{
		MethodInfo catches = from("Hooks").GetMethod("Catches", Any) ?? throw new MissingMethodException("Hooks.Catches");
		_shownRange = from("CameraConfig").GetField("CrosshairShowsHookRange", Any) ?? throw new MissingFieldException("CrosshairShowsHookRange");
		_settings = other.GetConfig("CameraConfig") ?? throw new MissingMemberException("its settings");
		_catches = catches.CreateDelegate<Catches>();
	}

	public static bool HookReaches(VoxelGame game, Vector3 aimed, Vector3 way)
	{
		if (_catches == null || !(bool)_shownRange.GetValue(_settings) || Main.LocalPlayer.dead)
			return false;
		try
		{
			Item item = Main.LocalPlayer.QuickGrapple_GetItemToUse();
			if (item == null || item.IsAir)
				return false;
			HookKind kind = HookKind.Of(item.shoot, item.shootSpeed);
			Vector3 inside = aimed + way * 0.05f;
			byte block = game.World.GetBlock((int)MathF.Floor(inside.X), (int)MathF.Floor(inside.Y), (int)MathF.Floor(inside.Z));
			return _catches(block, Vector3.Distance(aimed, game.Player.Position + new Vector3(0f, 1.35f, 0f)), in kind);
		}
		catch (Exception fault)
		{
			_catches = null;
			_mod?.Logger.Warn("The hook range from 3D Tweaks can't be used: " + fault);
			return false;
		}
	}

	public static void Sleep(bool vr)
	{
		if (_asleep == vr)
			return;
		_asleep = vr;
		if (vr)
			Awake.Clear();
		for (int i = 0; i < Sleeps.Count; i++)
		{
			if (vr)
				Awake.Add((bool)Sleeps[i].GetValue(null));
			Sleeps[i].SetValue(null, vr || Awake[i]);
		}
	}

	public static void LinkArms(Func<string, Type> from)
	{
		MethodInfo current = from("Hand").GetMethod("Current", Any, new[] { typeof(Player) }) ?? throw new MissingMethodException("Hand.Current");
		_arm = current.CreateDelegate<Func<Player, object>>();
	}

	public static void LinkGuns(Func<string, Type> from)
	{
		Type recoil = from("Recoil");
		MethodInfo Find(Type type, string name) => type.GetMethod(name, Any) ?? throw new MissingMethodException(name);
		FieldInfo Field(string name) => recoil.GetField(name, Any) ?? throw new MissingFieldException(name);
		MethodInfo gripsOf = Find(from("Hand"), "GripsOf"), flash = Find(recoil, "Flash"), smoke = Find(recoil, "Smoke"), glow = Find(recoil, "GlowOf");
		FieldInfo kick = Field("s_kick"), type_ = Field("s_item"), since = Field("s_since");
		_strength = (recoil.GetProperty("Strength", Any)?.GetGetMethod(true) ?? throw new MissingMemberException("Strength")).CreateDelegate<Func<float>>();
		(_gripsOf, _flash, _smoke, _glow, _kick, _firedType, _since) = (gripsOf, flash, smoke, glow, kick, type_, since);
	}

	public static void LinkHooks(Func<string, Type> from)
	{
		Type hooks = from("Hooks");
		IList list = hooks.GetField("s_seen", Any)?.GetValue(null) as IList ?? throw new MissingFieldException("s_seen");
		_hookHand = list.GetType().GetGenericArguments()[0].GetField("<Hand>k__BackingField", Any);
		if (_hookHand?.FieldType != typeof(Vector3))
			throw new MissingFieldException("Hand");
		_hooks = list;
	}

	// Round the drawing of both eyes.
	public static void BeginEyes(Vector3? leftHand)
	{
		if (_resting)
			return;
		_resting = true;
		Were.Clear();
		foreach (FieldInfo rest in Rests)
		{
			Were.Add((bool)rest.GetValue(null));
			rest.SetValue(null, true);
		}

		// It empties its list of hooks once they've been drawn, which would leave the second eye without any.
		SeenHooks.Clear();
		if (_hooks == null)
			return;
		foreach (object hook in _hooks)
		{
			if (leftHand is { } hand)
				_hookHand.SetValue(hook, hand); // hook is a boxed copy, so this changes only ours
			SeenHooks.Add(hook);
		}
	}

	public static void BeforeEye()
	{
		if (!_resting || _hooks == null)
			return;
		_hooks.Clear();
		foreach (object hook in SeenHooks)
			_hooks.Add(hook);
	}

	public static void EndEyes()
	{
		if (!_resting)
			return;
		_resting = false;
		for (int i = 0; i < Rests.Count; i++)
			Rests[i].SetValue(null, Were[i]);
		SeenHooks.Clear();
	}

	// The player's own arm, sleeve and all, sized to a hand. Null until it's made, or without 3D Tweaks. In metres.
	public static VertexPositionColor[] Arm(Player player, int side)
	{
		if (_arm == null)
			return null;
		try
		{
			object arm = _arm(player);
			if (arm == null)
				return ArmModels[side];
			if (!ReferenceEquals(arm, _armOf))
			{
				ArmModels[0] = BuildArm((IList)arm.GetType().GetField("Far", Any).GetValue(arm), -1f);
				ArmModels[1] = BuildArm((IList)arm.GetType().GetField("Near", Any).GetValue(arm), 1f);
				_armOf = arm;
			}
			return ArmModels[side];
		}
		catch (Exception fault)
		{
			_arm = null;
			ArmModels[0] = ArmModels[1] = null;
			_mod?.Logger.Warn("The arms from 3D Tweaks can't be used: " + fault);
			return null;
		}
	}

	// Its arms are modelled round the fist, with y towards the elbow and z out of the back of the hand.
	public static VertexPositionColor[] BuildArm(IList faces, float side)
	{
		if (faces.Count == 0)
			return null;
		Type pair = faces[0].GetType(), quad = pair.GetField("Item1").FieldType;
		FieldInfo face = pair.GetField("Item1"), normal = pair.GetField("Item2");
		PropertyInfo[] at = Array.ConvertAll(new[] { "A", "B", "C", "D" }, name => quad.GetProperty(name, Any));
		PropertyInfo paint = quad.GetProperty("Paint", Any);

		var made = new (Vector3[] At, Vector3 Normal, Color Paint)[faces.Count];
		float low = float.MaxValue, high = float.MinValue;
		for (int i = 0; i < faces.Count; i++)
		{
			object one = face.GetValue(faces[i]);
			Vector3[] corners = Array.ConvertAll(at, p => (Vector3)p.GetValue(one));
			made[i] = (corners, (Vector3)normal.GetValue(faces[i]), (Color)paint.GetValue(one));
			foreach (Vector3 corner in corners)
			{
				low = Math.Min(low, corner.X);
				high = Math.Max(high, corner.X);
			}
		}

		float size = 0.09f / Math.Max(0.5f, high - low), middle = (low + high) * 0.5f;
		Vector3 Turn(Vector3 v) => new(v.X * side, v.Z, v.Y);
		VertexPositionColor[] arm = new VertexPositionColor[made.Length * 6];
		int next = 0;
		foreach ((Vector3[] corners, Vector3 way, Color colour) in made)
		{
			Vector3 facing = Turn(way);
			Color lit = new(colour.ToVector3() * Math.Clamp(0.8f + 0.2f * facing.Y - 0.05f * MathF.Abs(facing.X), 0.55f, 1f));
			foreach (int corner in new[] { 0, 1, 2, 0, 2, 3 })
				arm[next++] = new VertexPositionColor(Turn((corners[corner] - new Vector3(middle, 0f, 0f)) * size) + new Vector3(0f, 0f, HandMath.HandBack), lit);
		}
		return arm;
	}

	// Where an item is held, read from its picture. Same scale as the item models: a unit across, centred.
	public static Grip GripOf(int type)
	{
		if (_gripsOf == null)
			return null;
		if (Grips.TryGetValue(type, out Grip known))
			return known;
		try
		{
			object grips = _gripsOf.Invoke(null, new object[] { type });
			if (grips == null)
				return null; // its picture hasn't loaded yet
			T Get<T>(string name) => (T)grips.GetType().GetProperty(name, Any).GetValue(grips);
			return Grips[type] = new Grip { Gun = Get<Vector3>("Gun"), Bow = Get<Vector3>("Bow"), Muzzle = Get<Vector3>("Muzzle"), Dot = Get<float>("Dot"), Source = grips };
		}
		catch (Exception)
		{
			return Grips[type] = null;
		}
	}

	// The gun jumping in the hand: up and back a little, then settling.
	public static Matrix Kick(float blocksPerMetre)
	{
		if (_kick == null)
			return Matrix.Identity;
		float kick = Math.Clamp((float)_kick.GetValue(null) * _strength(), -0.5f, 2f);
		return MathF.Abs(kick) < 0.001f
			? Matrix.Identity
			: Matrix.CreateRotationX(kick * 0.22f) * Matrix.CreateTranslation(0f, 0f, kick * 0.03f * blocksPerMetre);
	}

	// Calls draw with the smoke and then the flash of a gun that has just fired, already in front of the eye.
	public static void Fired(int type, Matrix itemToEye, Action<VertexPositionColor[], bool> draw)
	{
		if (_flash == null || _strength() <= 0f || (int)_firedType.GetValue(null) != type || (float)_since.GetValue(null) > 0.8f || GripOf(type) is not { } grip)
			return;
		try
		{
			object glow = _glow.Invoke(null, new[] { type, grip.Source });
			draw(Corners(_smoke.Invoke(null, new object[] { itemToEye, grip.Muzzle, grip.Dot })), false);
			draw(Corners(_flash.Invoke(null, new object[] { itemToEye, grip.Muzzle, grip.Dot, glow })), true);
		}
		catch (Exception fault)
		{
			_flash = null;
			_mod?.Logger.Warn("The muzzle flash from 3D Tweaks can't be used: " + fault);
		}
	}

	private static VertexPositionColor[] Corners(object made)
		=> made as VertexPositionColor[] ?? new List<VertexPositionColor>((IEnumerable<VertexPositionColor>)made).ToArray();
}
