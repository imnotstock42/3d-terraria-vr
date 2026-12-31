using System;
using System.Collections;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.Cil;
using Terraria.ModLoader;
using TerraVoxel.Physics;

namespace Terraria3DVR;

// Makes the Building Helper in "3D Terraria: Quality of Life" work with hands. Everything here is optional:
// without that mod, or with a version that has changed, the rest of the addon carries on as normal.
[Autoload(Side = ModSide.Client)]
public sealed class BuildTools : ModSystem
{
	private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
	private const string Space = "QualityOfLife3D.BuildingHelper.";

	private delegate void OrigRead(bool raw);

	private static readonly TapHold X = new(), Y = new(), Next = new(), Menu = new();
	private static Func<bool> _on;
	private static Action<Matrix> _setMarks;
	private static Action<Vector3> _setMarksFrom;
	private static IList _keys;
	private static FieldInfo _bind, _down, _name;
	private static PropertyInfo[] _binds;
	private static readonly string[] Jobs = { "Toggle", "Menu", "NextTool", "Turn", "Undo", "Size", "Shape" };
	private static readonly string[] Names = { "Y (hold)", "R stick", "L trigger", "X", "Y", "L stick", "X (hold)" };

	public static bool Ready { get; private set; }

	// Builder mode is on, so the buttons are building buttons.
	public static bool On => Ready && Hands.Active && _on();

	public override void PostSetupContent()
	{
		Ready = false;
		if (Terraria.Main.dedServ)
			return;
		if (!ModLoader.TryGetMod("QualityOfLife3D", out Mod other) || other.Code == null)
			return;
		try
		{
			Type Class(string name) => other.Code.GetType(Space + name) ?? throw new MissingMemberException("no " + name);

			Type keys = Class("BuilderKeys"), ghost = Class("Ghost");
			_on = Class("Builder").GetProperty("On", Any).GetGetMethod(true).CreateDelegate<Func<bool>>();
			_setMarks = ghost.GetProperty("ToScreen", Any).GetSetMethod(true).CreateDelegate<Action<Matrix>>();
			_setMarksFrom = ghost.GetProperty("Eye", Any).GetSetMethod(true).CreateDelegate<Action<Vector3>>();
			_keys = (IList)keys.GetField("All", Any).GetValue(null);
			Type key = keys.GetNestedType("Key", Any);
			_bind = key.GetField("Bind", Any);
			_down = key.GetField("Down", Any);
			_name = key.GetField("Name", Any);
			_binds = Array.ConvertAll(Jobs, job => keys.GetProperty(job, Any) ?? throw new MissingMemberException("no key for " + job));
			if (_bind == null || _down?.FieldType != typeof(bool) || _name?.FieldType != typeof(string))
				throw new MissingMemberException("its keys have changed");

			MonoModHooks.Add(StereoSystem.Find(keys, "Read"), OnRead);
			MonoModHooks.Modify(AimMethod(Class("Aim")), AimFromHand);
			Ready = true;
			Mod.Logger.Info($"Building Helper {other.Version} works with the controllers");
		}
		catch (Exception fault)
		{
			Mod.Logger.Warn("Building Helper has changed, so its controller buttons are off. " + fault.Message);
		}
	}

	public override void Unload()
	{
		Ready = false;
		_on = null;
		_setMarks = null;
		_setMarksFrom = null;
		_keys = null;
		_binds = null;
		_bind = _down = _name = null;
	}

	// The one that asks where the player is looking.
	public static MethodInfo AimMethod(Type aim)
	{
		foreach (MethodInfo method in aim.GetMethods(Any | BindingFlags.DeclaredOnly))
		{
			ParameterInfo[] takes = method.GetParameters();
			if (method.IsStatic && method.ReturnType.IsValueType && takes.Length > 0 && Array.Exists(takes, p => p.ParameterType == typeof(TerraVoxel.Core.VoxelGame)))
				return method;
		}
		throw new MissingMemberException("no aiming method");
	}

	// Building works at arm's length and at forty blocks, so it aims from the hand itself, not from the eyes.
	public static void AimFromHand(ILContext il)
	{
		ILCursor cursor = new(il);
		if (!cursor.TryGotoNext(MoveType.After, i => i.MatchCallOrCallvirt(typeof(PlayerController), "get_EyePosition")))
			throw new MissingMethodException("its aiming has changed");
		cursor.EmitDelegate<Func<Vector3, Vector3>>(Hands.BuildFrom);
		cursor.Index = 0;
		if (!cursor.TryGotoNext(MoveType.After, i => i.MatchCallOrCallvirt(typeof(PlayerController), "get_LookDirection")))
			throw new MissingMethodException("its aiming has changed");
		cursor.EmitDelegate<Func<Vector3, Vector3>>(Hands.BuildWay);
	}

	// Once a tick, before the game reads its keys.
	public static void Tick(Controllers hands, bool menu)
	{
		X.Update(!menu && hands.Down(VRButton.Heal));
		Y.Update(hands.Down(VRButton.Map));
		Next.Update(!menu && hands.Down(VRButton.Grapple));
		Menu.Update(hands.Down(VRButton.Mount));
	}

	// The map button opens the map with a tap, because holding it turns builder mode on.
	public static bool MapPressed(bool menu) => Y.Tapped && (menu || !On);

	private static void OnRead(OrigRead orig, bool raw)
	{
		orig(raw);
		if (!Hands.Active)
			return;
		bool building = _on();
		foreach (object key in _keys)
		{
			object bind = _bind.GetValue(key);
			int job = Array.FindIndex(_binds, b => ReferenceEquals(b.GetValue(null), bind));
			if (job < 0)
				continue;
			_name.SetValue(key, Names[job]); // so its hints show the right buttons
			if (!raw)
				continue;
			bool down = Jobs[job] switch
			{
				"Toggle" => Y.Held,
				"Menu" => building && Menu.Tapped,
				"NextTool" => building && (Next.Tapped || Next.Held),
				"Turn" => building && X.Tapped,
				"Undo" => building && Y.Tapped,
				"Size" => building && Hands.Holding(VRButton.Dash), // held while the right stick changes the number
				"Shape" => building && X.Held,
				_ => false,
			};
			if (down)
				_down.SetValue(key, true);
		}
	}

	// Its measurements are labels on the interface, so they need the panel's camera like everything else there.
	public static void MarkOnPanel(Matrix camera, Vector3 from)
	{
		if (!Ready)
			return;
		_setMarks(camera);
		_setMarksFrom(from);
	}

	// Takes the wobble out of a hand pointing far away, without slowing down a real move.
	public static Vector3 Steady(Vector3 before, Vector3 now, float seconds)
	{
		if (before == Vector3.Zero)
			return now;
		float apart = MathF.Acos(Math.Clamp(Vector3.Dot(before, now), -1f, 1f)); // radians
		float quick = MathHelper.Lerp(5f, 60f, Math.Clamp((apart - 0.004f) / 0.04f, 0f, 1f));
		return Vector3.Normalize(Vector3.Lerp(before, now, 1f - MathF.Exp(-quick * seconds)));
	}
}
