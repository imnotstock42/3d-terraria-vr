using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using Terraria;
using Terraria.ModLoader;
using TerraVoxel.Net;
using TerraVoxel.Rendering;
using TerraVoxel.Rendering.PlayerModel;

namespace Terraria3DVR;

// Lets other players see your arms move in multiplayer.
//
// 3D Terraria only sends where you stand, which way you face and one swing number, so everyone else's arms are
// animated from that. Here each VR player tacks the two hand positions onto the position message the game already
// sends, the server passes them on with the position it relays, and a player who also has this mod points that
// character's arms at those hands. Anyone without the mod just ignores the extra bytes and sees the usual arms.
//
// The server must run this mod too, since it is the one that relays the hands. The mod is "NoSync", so players
// without it can still join.
public sealed class ArmSync : ModSystem
{
	private delegate void OrigSend(int toClient, byte[] bytes);
	private delegate void OrigHandle(byte[] bytes, int n, int whoAmI);
	private delegate PlayerBody.Pose OrigGet(PlayerBody self, Player player, float walked, bool moving, bool onGround, bool hideItem);

	private const byte Marker = ArmWire.Marker;
	private const double Stale = 0.6;

	// A hand, in blocks, from the player's feet along the world's axes.
	private struct Pair
	{
		public Vector3? Left, Right, Head;
		public double At;
	}

	private sealed class Aim
	{
		public Vector3? Left, Right, Head;
		public double Stamp;
	}

	private static readonly Dictionary<int, Pair> Heard = new();
	private static readonly object Gate = new();
	private static readonly ConditionalWeakTable<PlayerBody.Pose, Aim> Aims = new();
	private static readonly Stopwatch Clock = Stopwatch.StartNew();
	private static Vector3? _myLeft, _myRight, _myHead;
	private static double _myAt = -10;
	private static int _fromClient, _relayed;
	private static bool _linked;

	private static double Now => Clock.Elapsed.TotalSeconds;

	// Called every frame by the hand tracking with where the hands are, from the player's feet.
	public static void Mine(Vector3? left, Vector3? right, Vector3? head)
	{
		lock (Gate)
		{
			_myLeft = left;
			_myRight = right;
			_myHead = head;
			_myAt = Now;
		}
	}

	public override void Load()
	{
		_linked = false;
		Heard.Clear();
		try
		{
			Type glue = typeof(global::TerraVoxel.TerraVoxel).Assembly.GetType("TerraVoxel.Net.Game.NetGlue")
				?? throw new MissingMemberException("it has no NetGlue");
			MethodInfo send = StereoSystem.Find(glue, "Send");
			MethodInfo handle = StereoSystem.Find(glue, "HandleOne");

			// How long a position message is, so the hands can be found after it without guessing.
			using MemoryStream stream = new();
			using BinaryWriter writer = new(stream);
			new NetPlayerState().Write(writer);
			writer.Flush();
			_fromClient = 1 + (int)stream.Length;
			_relayed = _fromClient + 4;

			MonoModHooks.Add(send, (Action<OrigSend, int, byte[]>)OnSend);
			MonoModHooks.Add(handle, (Action<OrigHandle, byte[], int, int>)OnHandle);
			_linked = true;
			Mod.Logger.Info($"Arm sync linked ({(Main.dedServ ? "server" : "client")}, positions are {_fromClient} bytes)");
		}
		catch (Exception fault)
		{
			Mod.Logger.Warn("Other players' arms can't be shared with this version of 3D Terraria. " + fault.Message);
		}
		if (Main.dedServ)
			return;
		try
		{
			MonoModHooks.Add(StereoSystem.Find(typeof(PlayerBody), "Get"), (Func<OrigGet, PlayerBody, Player, float, bool, bool, bool, PlayerBody.Pose>)OnGet);
			MonoModHooks.Modify(StereoSystem.Find(typeof(EntityRenderer), "DrawSelfModelOnce"), il => ArmIl.Edit(il, typeof(ArmSync).GetMethod(nameof(PlaceFor), BindingFlags.Public | BindingFlags.Static)));
		}
		catch (Exception fault)
		{
			Mod.Logger.Warn("Other players' arms can't be drawn from their hands with this version of 3D Terraria. " + fault.Message);
		}
	}

	public override void Unload()
	{
		lock (Gate)
		{
			Heard.Clear();
			_myLeft = _myRight = _myHead = null;
		}
	}

	// ---- on the way out ----

	private static void OnSend(OrigSend orig, int toClient, byte[] bytes)
	{
		try
		{
			if (_linked && bytes != null && bytes.Length > 0 && bytes[0] == (byte)NetMsg.PlayerState)
			{
				if (Main.netMode == 1 && bytes.Length == _fromClient && Wanted())
					bytes = With(bytes, Mine());
				else if (Main.netMode == 2 && bytes.Length == _relayed)
					bytes = With(bytes, Relay(BitConverter.ToInt32(bytes, 1)));
			}
		}
		catch (Exception)
		{
			// The position must go out untouched.
		}
		orig(toClient, bytes);
	}

	private static bool Wanted() => ModContent.GetInstance<VRConfig>()?.ShowArmsToOthers == true;

	private static Pair Mine()
	{
		lock (Gate)
			return Now - _myAt > 0.3 ? default : new Pair { Left = _myLeft, Right = _myRight, Head = _myHead, At = _myAt };
	}

	private static Pair Relay(int who)
	{
		lock (Gate)
			return Heard.TryGetValue(who, out Pair pair) && Now - pair.At <= Stale ? pair : default;
	}

	private static byte[] With(byte[] bytes, Pair hands) => hands.Left == null && hands.Right == null && hands.Head == null ? bytes : ArmWire.Add(bytes, hands.Left, hands.Right, hands.Head);

	// ---- on the way in ----

	private static void OnHandle(OrigHandle orig, byte[] bytes, int n, int whoAmI)
	{
		try
		{
			if (_linked && bytes != null && n > 0 && bytes[0] == (byte)NetMsg.PlayerState)
			{
				int length = Main.netMode == 2 ? _fromClient : Main.netMode == 1 ? _relayed : -1;
				if (length > 0 && n > length && bytes[length] == Marker)
				{
					int who = Main.netMode == 2 ? whoAmI : BitConverter.ToInt32(bytes, 1);
					Pair pair = Read(bytes, length + 1, n);
					lock (Gate)
						Heard[who] = pair;
					// What the game reads is exactly what it always read.
					byte[] plain = new byte[length];
					Array.Copy(bytes, plain, length);
					bytes = plain;
					n = length;
				}
			}
		}
		catch (Exception)
		{
			// Whatever came, the game still gets the message.
		}
		orig(bytes, n, whoAmI);
	}

	private static Pair Read(byte[] bytes, int at, int end)
	{
		ArmWire.Take(bytes, at, end, out Vector3? left, out Vector3? right, out Vector3? head);
		return new Pair { Left = left, Right = right, Head = head, At = Now };
	}

	// ---- drawing ----

	// Every time the game works out another player's pose, note which hands they have.
	private static PlayerBody.Pose OnGet(OrigGet orig, PlayerBody self, Player player, float walked, bool moving, bool onGround, bool hideItem)
	{
		PlayerBody.Pose pose = orig(self, player, walked, moving, onGround, hideItem);
		try
		{
			if (pose != null && player != null && player.whoAmI != Main.myPlayer)
				Follow(pose, player.whoAmI);
		}
		catch (Exception)
		{
			// The usual arms are fine.
		}
		return pose;
	}

	// In a mirror your own arms are where your hands are, too.
	public static void Own(PlayerBody.Pose pose)
	{
		if (pose == null)
			return;
		Pair mine = Mine();
		if (mine.Left == null && mine.Right == null && mine.Head == null)
		{
			Aims.Remove(pose);
			return;
		}
		Aim aim = Aims.GetOrCreateValue(pose);
		(aim.Left, aim.Right, aim.Head, aim.Stamp) = (mine.Left, mine.Right, mine.Head, Now);
	}

	private static void Follow(PlayerBody.Pose pose, int who)
	{
		Pair pair;
		lock (Gate)
		{
			if (!Heard.TryGetValue(who, out pair) || Now - pair.At > Stale)
			{
				Aims.Remove(pose);
				return;
			}
		}
		Aim aim = Aims.GetOrCreateValue(pose);
		double now = Now;
		float ease = aim.Stamp <= 0 ? 1f : 1f - MathF.Exp(-(float)Math.Clamp(now - aim.Stamp, 0, 0.1) * 22f);
		aim.Stamp = now;
		aim.Left = Ease(aim.Left, pair.Left, ease);
		aim.Right = Ease(aim.Right, pair.Right, ease);
		aim.Head = pair.Head == null ? null : aim.Head == null ? pair.Head : Vector3.Normalize(Vector3.Lerp(aim.Head.Value, pair.Head.Value, ease) + Vector3.UnitY * 1E-5f);
	}

	private static Vector3? Ease(Vector3? now, Vector3? goal, float by) =>
		goal == null ? null : now == null ? goal : Vector3.Lerp(now.Value, goal.Value, by);

	public static Matrix PlaceFor(PlayerPoses poses, PlayerSculpt.Piece piece, int bodyFrame, int legFrame, PlayerBody.Pose self)
	{
		Matrix usual = poses.Place(piece, bodyFrame, legFrame);
		try
		{
			bool near = piece.Name == "near arm";
			bool head = piece.Name == "head";
			if (!near && !head && piece.Name != "far arm" || self == null || self.LiesToward != Vector3.Zero || self.RideCard)
				return usual;
			if (!Aims.TryGetValue(self, out Aim aim))
				return usual;
			if (head)
				return aim.Head is { } look ? ArmMath.Turn(poses, bodyFrame, self, look) : usual;
			return (near ? aim.Right : aim.Left) is { } hand ? ArmMath.Reach(poses, piece, bodyFrame, self, hand) : usual;
		}
		catch (Exception)
		{
			return usual;
		}
	}
}
