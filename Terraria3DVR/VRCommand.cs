using Terraria.ModLoader;

namespace Terraria3DVR;

public sealed class VRCommand : ModCommand
{
	public override CommandType Type => CommandType.Chat;
	public override string Command => "vr";
	public override string Usage => "/vr, /vr monitor, /vr recentre, /vr mirror, /vr speed";
	public override string Description => "Turn the headset on or off, show both eyes on the monitor, or reset the view";

	public override void Action(CommandCaller caller, string input, string[] args)
	{
		switch (args.Length == 0 ? "" : args[0].ToLowerInvariant())
		{
			case "":
				StereoSystem.Switch(StereoMode.Headset);
				break;
			case "monitor":
			case "stereo":
				StereoSystem.Switch(StereoMode.Monitor);
				break;
			case "recentre":
			case "recenter":
				StereoSystem.Recentre();
				break;
			case "mirror":
				Mirrors.Toggle(ahead: false);
				break;
			case "speed":
				StereoSystem.Speed();
				break;
			default:
				caller.Reply(Usage);
				break;
		}
	}
}
