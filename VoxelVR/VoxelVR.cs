using Terraria;
using Terraria.ModLoader;

namespace VoxelVR;

public sealed class VoxelVR : Mod
{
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
			default:
				return null;
		}
	}
}
