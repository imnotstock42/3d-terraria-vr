using System;
using System.IO;
using Terraria;
using Terraria.ModLoader;
using Terraria.ModLoader.Config;

namespace Terraria3DVR;

public sealed class Terraria3DVR : Mod
{
	// This mod was called VoxelVR up to 0.9.1.
	private const string OldName = "VoxelVR";

	// Settings are read before Load, so settings from the old name are brought over here.
	public Terraria3DVR()
	{
		try
		{
			string old = Path.Combine(ConfigManager.ModConfigPath, OldName + "_VRConfig.json");
			string now = Path.Combine(ConfigManager.ModConfigPath, nameof(Terraria3DVR) + "_VRConfig.json");
			if (File.Exists(old) && !File.Exists(now))
				File.Copy(old, now);
		}
		catch (Exception)
		{
			// The normal settings will do.
		}
	}

	public override void Load()
	{
		if (ModLoader.HasMod(OldName))
			throw new Exception("VoxelVR is the old name of this mod, and both can't run together. Delete VoxelVR.tmod from the Mods folder, then turn 3D Terraria VR back on.");
	}

	// For other mods. "ToggleMirror" puts a mirror up in front of the player or takes the near one down, and "MirrorNear" asks if there's one.
	public override object Call(params object[] args)
	{
		if (Main.dedServ || args.Length == 0)
			return null;
		switch (args[0] as string)
		{
			case "ToggleMirror":
				Mirrors.Toggle(ahead: true);
				return Mirrors.Near();
			case "MirrorNear":
				return Mirrors.Near();
			// "HandBusy", 0 for the left hand or 1 for the right, and whether to keep its trigger from the game.
			case "HandBusy" when args.Length > 2 && args[1] is int hand and (0 or 1) && args[2] is bool busy:
				Controllers.Busy[hand] = busy;
				return true;
			case "Buzz" when args.Length > 1 && args[1] is int which and (0 or 1):
				Hands.Buzz(which);
				return true;
			// The serial numbers of the trackers worn on the body as string[], and where they are in the room in metres as Matrix[].
			case "Trackers":
				(string[] names, Microsoft.Xna.Framework.Matrix[] places) = StereoSystem.Trackers();
				return new object[] { names, places };
			case "Recentre":
				StereoSystem.Recentre(quiet: true);
				return true;
			default:
				return null;
		}
	}
}
