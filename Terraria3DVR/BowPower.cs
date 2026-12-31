using Terraria;
using Terraria.ModLoader;

namespace Terraria3DVR;

// Makes an arrow drawn by hand worth the time it took.
public sealed class BowPower : ModPlayer
{
	public override void ModifyWeaponDamage(Item item, ref StatModifier damage)
	{
		if (Player.whoAmI == Main.myPlayer && Hands.ShotPower is { } power)
			damage *= power;
	}
}
