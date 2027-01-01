using System;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.Cil;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using TerraVoxel.Core;
using TerraVoxel.Physics;
using TerraVoxel.Rendering;
using TerraVoxel.World;

namespace Terraria3DVR;

// Shortswords and spears. On a screen the game takes one out of your hand and shows another stabbing forwards. In a headset
// you do the stabbing, so it stays in the hand, the other isn't shown, and it hurts whatever the blade itself runs into.
public sealed class Stabs : ModSystem
{
	private const float Out = 7.6f / 60f; // how far into a stab it's at full reach
	private const float Ahead = 0.55f;    // how far before the eyes the game thinks a hand is

	private delegate bool OrigThrust(Shots self, VoxelWorld world, Mobs mobs, ref Shot shot, in ShotKind kind, in ShotOwner owner);

	private static int _drawing;
	private static bool _own;

	public override void Load()
	{
		if (Main.dedServ)
			return;
		MonoModHooks.Modify(StereoSystem.Find(typeof(VoxelGame), "RunCombat"), KeepInHand);
		MonoModHooks.Modify(StereoSystem.Find(typeof(EntityRenderer), "DrawShots"), LeaveOut);
		MonoModHooks.Add(StereoSystem.Find(typeof(Shots), "Thrust"), OnThrust);
	}

	public static bool Is(int projectile)
		=> Ai(projectile) is ProjAIStyleID.ShortSword or ProjAIStyleID.Spear && projectile != ProjectileID.PiercingStarlight; // that one is all in its shots

	// Held by the shaft.
	public static bool Spear(Item item) => item is { IsAir: false, noUseGraphic: true } && Ai(item.shoot) == ProjAIStyleID.Spear;

	// Held out for as long as the trigger is, to ride at things with.
	public static bool Lance(Item item) => Spear(item) && item.shoot is ProjectileID.JoustingLance or ProjectileID.HallowJoustingLance or ProjectileID.ShadowJoustingLance;

	private static int Ai(int projectile)
		=> projectile > ProjectileID.None && ContentSamples.ProjectilesByType.TryGetValue(projectile, out Projectile sample) ? sample.aiStyle : -1;

	// VoxelGame.RunCombat: whether the held item is out of sight.
	public static void KeepInHand(ILContext il)
	{
		ILCursor cursor = new(il);
		CameraEdits.After(cursor, typeof(VoxelGame), "HideHeldItem");
		cursor.EmitDelegate<Func<bool, bool>>(hidden => hidden && !(Hands.Active && Is(Main.LocalPlayer.HeldItem.shoot)));
	}

	// EntityRenderer.DrawShots: it asks of each shot whether there's anything to see.
	public static void LeaveOut(ILContext il)
	{
		ILCursor cursor = new(il);
		CameraEdits.After(cursor, typeof(EntityRenderer), "DustOnly");
		cursor.Index--;
		cursor.EmitLdarg(1); // whose shots
		cursor.EmitDelegate<Func<int, Shots, int>>((type, shots) =>
		{
			_own = shots == VoxelSystem.Game?.Shots;
			return _drawing = type;
		});
		cursor.Index++;
		cursor.EmitDelegate<Func<bool, bool>>(unseen => unseen || (_own && Hands.Active && Is(_drawing)));
	}

	private static bool OnThrust(OrigThrust orig, Shots self, VoxelWorld world, Mobs mobs, ref Shot shot, in ShotKind kind, in ShotOwner owner)
	{
		if (self != VoxelSystem.Game?.Shots || !Is(kind.Id) || !Hands.Blade(out Vector3 hand, out Vector3 way))
			return orig(self, world, mobs, ref shot, in kind, in owner);

		ShotOwner blade = owner;
		blade.Hand = blade.Eye = hand;
		blade.Look = way;
		if (kind.StabReach <= 0f)
			blade.Eye -= way * Ahead; // a spear's reach is counted from there
		if (kind.Lance)
			return orig(self, world, mobs, ref shot, in kind, in blade); // the game keeps its own time for these

		float age = shot.Age;
		shot.Age = Sharp(shot, kind); // the arm does the reaching, so it's sharp for the whole swing
		bool alive = orig(self, world, mobs, ref shot, in kind, in blade);
		shot.Age = age;
		return alive;
	}

	private static float Sharp(in Shot shot, in ShotKind kind)
		=> kind.StabReach > 0f ? Out
			: kind.ThrustOut > 0f ? SpearThrust.OutTicks(Math.Max(1, (int)MathF.Round(shot.Life * 60f))) / 60f
			: shot.Life * 0.5f;
}
