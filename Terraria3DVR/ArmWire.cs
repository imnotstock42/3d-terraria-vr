using System;
using System.IO;
using Microsoft.Xna.Framework;

namespace Terraria3DVR;

// How the hands ride along on a position message: a marker, which hands, then each hand as three 1/256-block steps.
public static class ArmWire
{
	public const byte Marker = 0x56;
	private const float Steps = 256f;
	private const float Look = 8192f; // a direction is sent as a unit vector in 1/8192ths

	public static byte[] Add(byte[] message, Vector3? left, Vector3? right, Vector3? head = null)
	{
		using MemoryStream stream = new();
		using BinaryWriter writer = new(stream);
		writer.Write(message);
		writer.Write(Marker);
		writer.Write((byte)((right != null ? 1 : 0) | (left != null ? 2 : 0) | (head != null ? 4 : 0)));
		if (right is { } r)
			Put(writer, r);
		if (left is { } l)
			Put(writer, l);
		if (head is { } h)
			Put(writer, h * (Look / Steps));
		writer.Flush();
		return stream.ToArray();
	}

	// Reads the hands that follow the marker, which sits at `at`. False if the message is cut short or has none.
	public static bool Take(byte[] bytes, int at, int end, out Vector3? left, out Vector3? right) => Take(bytes, at, end, out left, out right, out _);

	public static bool Take(byte[] bytes, int at, int end, out Vector3? left, out Vector3? right, out Vector3? head)
	{
		left = right = head = null;
		if (at >= end)
			return false;
		byte flags = bytes[at++];
		if ((flags & 1) != 0 && at + 6 <= end)
		{
			right = Get(bytes, at);
			at += 6;
		}
		if ((flags & 2) != 0 && at + 6 <= end)
		{
			left = Get(bytes, at);
			at += 6;
		}
		if ((flags & 4) != 0 && at + 6 <= end)
		{
			Vector3 look = Get(bytes, at) * (Steps / Look);
			if (look.LengthSquared() > 0.25f)
				head = Vector3.Normalize(look);
		}
		return left != null || right != null || head != null;
	}

	private static void Put(BinaryWriter writer, Vector3 at)
	{
		writer.Write(Quantise(at.X));
		writer.Write(Quantise(at.Y));
		writer.Write(Quantise(at.Z));
	}

	private static short Quantise(float blocks) => (short)Math.Clamp((int)MathF.Round(blocks * Steps), short.MinValue, short.MaxValue);

	private static Vector3 Get(byte[] b, int at) => new(BitConverter.ToInt16(b, at) / Steps, BitConverter.ToInt16(b, at + 2) / Steps, BitConverter.ToInt16(b, at + 4) / Steps);
}
