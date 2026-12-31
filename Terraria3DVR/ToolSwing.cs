using System;
using System.Reflection;
using Microsoft.Xna.Framework;
using TerraVoxel.Core;
using TerraVoxel.Physics;
using TerraVoxel.World;

namespace Terraria3DVR;

// Swinging a pickaxe, axe or hammer. It strikes the one block its head lands on, and nothing else, however
// the arm carries on moving afterwards.
public sealed class ToolSwing
{
	private const float Into = 0.8f;     // metres a second towards the block, so raising the arm doesn't count
	private const float Help = 0.45f;    // blocks: how much further than the picture the tool reaches
	private const float Longest = 0.9f;  // seconds to wait for the strikes to land

	private static readonly FieldInfo ClockField = typeof(VoxelGame).GetField("_toolClock", BindingFlags.Instance | BindingFlags.NonPublic);

	private bool _swung;         // already struck something this swing
	private float _left;
	private int _struck, _wanted;
	private byte _kind;
	private Vector3? _tipBefore;
	private (int X, int Y, int Z) _pointed;
	private float _steady, _sinceSteady = 99f;

	public bool Striking { get; private set; }
	public bool OnBlock { get; private set; }
	public RaycastHit Block { get; private set; }
	public Vector3 Spot { get; private set; }

	public void Reset()
	{
		Striking = false;
		_tipBefore = null;
		_swung = false;
		_sinceSteady = 99f;
		_steady = 0f;
	}

	// Remembers the block being pointed at while the hand is steady: that's the one you mean to hit.
	private void Point(VoxelWorld world, Vector3 hand, Vector3 way, float speed, float seconds)
	{
		_sinceSteady += seconds;
		if (speed > 0.9f || !VoxelRaycast.Cast(world, hand, way, 7f, out RaycastHit hit))
		{
			_steady = 0f;
			return;
		}
		(int, int, int) at = (hit.X, hit.Y, hit.Z);
		_steady = at == _pointed ? _steady + seconds : 0f;
		_pointed = at;
		if (_steady > 0.2f)
			_sinceSteady = 0f;
	}

	// Returns true the moment something is struck.
	public bool Update(VoxelGame game, Vector3 hand, Vector3 way, float length, Vector3 tipVelocity, float speed, float blocksPerMetre, int hits, float seconds)
	{
		VoxelWorld world = game.World;
		Vector3 tip = hand + way * length;
		Vector3 before = _tipBefore ?? tip;
		_tipBefore = tip;

		if (Striking)
		{
			_left -= seconds;
			bool gone = OnBlock && world.GetBlock(Block.X, Block.Y, Block.Z) != _kind;
			if (gone || _left <= 0f || Struck(game) - _struck >= _wanted)
				Striking = false;
		}
		if (!Striking)
			Point(world, hand, way, speed, seconds);
		if (speed < HandMath.SwingSpeed * 0.5f)
			_swung = false;
		if (_swung || Striking || speed < HandMath.SwingSpeed)
			return false;

		// Creatures first, then things like pots, then the block the head runs into.
		float reach = length + Help;
		float block = VoxelRaycast.Cast(world, hand, way, reach, out RaycastHit along) ? along.Distance : reach;
		if (game.Mobs.RayHit(hand, way, block, out _, out float mob))
			return Strike(game, hand + way * mob, hits: 1);
		if (world.TryFindObject(hand, way, block, out _, out float thing))
			return Strike(game, hand + way * thing, hits);

		Vector3 path = tip - before;
		float moved = path.Length();
		if (moved > 1e-3f && VoxelRaycast.Cast(world, before, path, moved + 0.12f, out RaycastHit head) && head.Distance > 0f && Faces(head, tipVelocity, blocksPerMetre))
			return Strike(game, world, head, before + path / moved * head.Distance, hits);
		if (block < reach && Faces(along, tipVelocity, blocksPerMetre))
			return Strike(game, world, along, hand + way * along.Distance, hits);
		return false;
	}

	private static bool Faces(in RaycastHit hit, Vector3 velocity, float blocksPerMetre)
		=> Vector3.Dot(velocity, new Vector3(hit.NormalX, hit.NormalY, hit.NormalZ)) < -Into * blocksPerMetre;

	private bool Strike(VoxelGame game, VoxelWorld world, RaycastHit hit, Vector3 at, int hits)
	{
		if (_sinceSteady < 1.2f && Choose((hit.X, hit.Y, hit.Z), _pointed) && Blocks.Targetable[world.GetBlock(_pointed.X, _pointed.Y, _pointed.Z)])
		{
			(hit.X, hit.Y, hit.Z) = _pointed;
			at = new Vector3(_pointed.X + 0.5f, _pointed.Y + 0.5f, _pointed.Z + 0.5f);
		}
		Block = hit;
		_kind = world.GetBlock(hit.X, hit.Y, hit.Z);
		Strike(game, at, hits);
		OnBlock = true;
		return true;
	}

	// The block that was pointed at wins if the tool landed on it or right beside it.
	public static bool Choose((int X, int Y, int Z) landed, (int X, int Y, int Z) pointed)
		=> Math.Abs(landed.X - pointed.X) <= 1 && Math.Abs(landed.Y - pointed.Y) <= 1 && Math.Abs(landed.Z - pointed.Z) <= 1;

	private bool Strike(VoxelGame game, Vector3 at, int hits)
	{
		Spot = at;
		OnBlock = false;
		Striking = _swung = true;
		_struck = Struck(game);
		_wanted = Math.Max(1, hits);
		_left = Math.Min(Longest, 0.15f + 0.3f * _wanted);
		return true;
	}

	private static int Struck(VoxelGame game) => (ClockField?.GetValue(game) as ToolClock)?.Struck ?? 0;
}
