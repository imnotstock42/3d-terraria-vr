using System;
using System.Collections.Generic;
using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using TerraVoxel.Rendering;
using TerraVoxel.Rendering.PlayerModel;

namespace Terraria3DVR;

public static class ArmIl
{
	// The game poses an arm with one swing angle. Where it does that with nothing in use, ask here instead.
	public static void Edit(ILContext il, MethodInfo replacement)
	{
		ILCursor cursor = new(il);
		MethodInfo place = typeof(PlayerPoses).GetMethod("Place") ?? throw new MissingMethodException("Place");
		FieldInfo bodyFrame = typeof(PlayerBody.Pose).GetField("BodyFrame") ?? throw new MissingFieldException("BodyFrame");
		if (!cursor.TryGotoNext(MoveType.Before, i => i.MatchCallOrCallvirt(place)))
			throw new InvalidOperationException("the arm drawing has changed");
		// The pose is loaded just before .BodyFrame: a local or argument, perhaps reached through a field or two.
		List<Instruction> pose = null;
		for (int k = cursor.Index - 1; k > 2 && k > cursor.Index - 12; k--)
		{
			if (!il.Instrs[k].MatchLdfld(bodyFrame))
				continue;
			pose = new List<Instruction>();
			int at = k - 1;
			while (at > 0 && il.Instrs[at].OpCode == OpCodes.Ldfld)
				pose.Insert(0, il.Instrs[at--]);
			pose.Insert(0, il.Instrs[at]);
			break;
		}
		if (pose == null)
			throw new InvalidOperationException("the arm drawing has changed");
		foreach (Instruction load in pose)
		{
			switch (load.Operand)
			{
				case null: cursor.Emit(load.OpCode); break;
				case VariableDefinition variable: cursor.Emit(load.OpCode, variable); break;
				case ParameterDefinition parameter: cursor.Emit(load.OpCode, parameter); break;
				case FieldReference field: cursor.Emit(load.OpCode, field); break;
				default: throw new InvalidOperationException("the arm drawing has changed");
			}
		}
		cursor.Next.OpCode = OpCodes.Call;
		cursor.Next.Operand = il.Import(replacement);
	}
}
