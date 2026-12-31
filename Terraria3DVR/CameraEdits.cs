using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoMod.Cil;
using TerraVoxel.Rendering;

namespace Terraria3DVR;

// 3D Terraria only knows a camera with no tilt, a symmetrical lens and a picture the size of the window.
// These edits let the eye being drawn supply its own. With no eye being drawn they change nothing.
//
// They edit the methods that use the camera, not the small ones that make it: .NET can paste small methods into
// their callers, and then a hook on them is never reached (which happened when other mods hooked first).
public static class CameraEdits
{
	private const string Changed = "This version of 3D Terraria draws its camera differently. Terraria3DVR needs updating.";

	// VoxelRenderer.Draw: the size of the picture.
	public static void PictureSize(ILContext il)
	{
		ILCursor cursor = new(il);
		After(cursor, typeof(PresentationParameters), "get_BackBufferWidth");
		cursor.EmitDelegate<Func<int, int>>(StereoSystem.PictureWidth);
		cursor.Index = 0;
		After(cursor, typeof(PresentationParameters), "get_BackBufferHeight");
		cursor.EmitDelegate<Func<int, int>>(StereoSystem.PictureHeight);
	}

	// VoxelRenderer.DrawScene: which way the camera points, and its lens.
	public static void Scene(ILContext il)
	{
		ILCursor cursor = new(il);
		After(cursor, typeof(Matrix), "CreateLookAt");
		cursor.EmitDelegate<Func<Matrix, Matrix>>(StereoSystem.EyeTurn);
		Lens(il);
	}

	// Anything that builds the ordinary lens: the scene and both parts of the sky.
	public static void Lens(ILContext il)
	{
		ILCursor cursor = new(il);
		After(cursor, typeof(Matrix), "CreatePerspectiveFieldOfView");
		cursor.Index--;
		cursor.Remove();
		cursor.EmitDelegate<Func<float, float, float, float, Matrix>>(StereoSystem.EyeLens);
	}

	// HeldItemRenderer.Draw: held items ignore the camera, so each eye has to move them.
	public static void HeldItem(ILContext il)
	{
		ILCursor cursor = new(il);
		After(cursor, typeof(HeldItemPose), "Projection");
		cursor.EmitDelegate<Func<Matrix, Matrix>>(StereoSystem.HandLens);
	}

	// HeldItemRenderer.Draw again: where the item is, so it can be in a hand.
	public static void HeldPlace(ILContext il)
	{
		ILCursor cursor = new(il);
		After(cursor, typeof(HeldItemPose), "ForItem");
		cursor.EmitLdarg(2); // the item
		cursor.EmitLdarg(5); // how it's held
		cursor.EmitDelegate<Func<Matrix, int, HeldHold, Matrix>>(Hands.ItemPlace);
	}

	// VoxelGame.RunCombat: where shots appear to leave from.
	public static void ShotStart(ILContext il)
	{
		ILCursor cursor = new(il);
		After(cursor, typeof(TerraVoxel.Core.VoxelGame), "HandPosition");
		cursor.EmitDelegate<Func<Vector3, Vector3>>(Hands.ShotFrom);
	}

	// VoxelGame.SwingAt: which way the blade itself cuts, both for monsters and for spells it can break.
	public static void BladeAim(ILContext il)
	{
		ILCursor cursor = new(il);
		for (int i = 0; i < 2; i++)
		{
			After(cursor, typeof(TerraVoxel.Physics.PlayerController), "get_LookDirection");
			cursor.EmitDelegate<Func<Vector3, Vector3>>(Hands.BladeWay);
		}
	}

	private static void After(ILCursor cursor, Type type, string method)
	{
		if (!cursor.TryGotoNext(MoveType.After, i => i.MatchCallOrCallvirt(type, method)))
			throw new MissingMethodException(Changed + $" ({type.Name}.{method})");
	}
}
