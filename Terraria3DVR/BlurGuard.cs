using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ModLoader;

namespace Terraria3DVR;

// SilkyUI and Quality of Terraria only create their blur texture while Terraria draws chat bubbles.
// 3D Terraria replaces the chat bubble drawing, so if the very first frame of a world is already 3D the
// texture never gets made and the game crashes. This makes sure it exists before they use it.
[Autoload(Side = ModSide.Client)]
public sealed class BlurGuard : ModSystem
{
	private const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

	private static readonly List<(Func<bool> Wanted, Action Prepare)> Blurs = new();

	public override void Load()
	{
		if (!Main.dedServ)
			On_Main.DrawInterface += BeforeInterface;
	}

	public override void PostSetupContent()
	{
		Blurs.Clear();
		if (Main.dedServ)
			return;
		Watch("SilkyUIFramework", "SilkyUIFramework.BlurMakeSystem");
		Watch("ImproveGame", "ImproveGame.UIFramework.BlurMakeSystem");
	}

	public override void Unload() => Blurs.Clear();

	private void Watch(string modName, string typeName)
	{
		if (!ModLoader.TryGetMod(modName, out Mod other))
			return;

		Type type = other.Code?.GetType(typeName);
		MethodInfo wanted = type?.GetProperty("BlurAvailable", Any)?.GetGetMethod(true);
		MethodInfo prepare = type?.GetMethod("WatchRenderTarget", Any, Type.EmptyTypes);
		if (wanted?.ReturnType != typeof(bool) || prepare?.ReturnType != typeof(void))
		{
			Mod.Logger.Warn($"{modName} has changed, so its blur can't be guarded. If the game crashes when entering a 3D world, turn its blur off.");
			return;
		}

		Blurs.Add((wanted.CreateDelegate<Func<bool>>(), prepare.CreateDelegate<Action>()));
		Mod.Logger.Info($"Guarding {modName}'s blur");
	}

	private static void BeforeInterface(On_Main.orig_DrawInterface orig, Main self, GameTime gameTime)
	{
		if (!Main.gameMenu && Main.screenTarget is { IsDisposed: false })
		{
			foreach ((Func<bool> wanted, Action prepare) in Blurs)
			{
				if (wanted())
					prepare();
			}
		}
		orig(self, gameTime);
	}
}
