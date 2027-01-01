using System.Diagnostics;
using Microsoft.Xna.Framework.Graphics;
using Terraria;

namespace Terraria3DVR;

// Terraria always waits for the monitor, which would hold the headset back to a rate the monitor can show.
// The headset sets the pace in VR, so the monitor's is switched off meanwhile. This also times the frames for /vr speed.
public static class FramePace
{
	private static PresentInterval? _before;
	private static readonly Stopwatch Clock = Stopwatch.StartNew();
	private static double _frameStart, _windowStart, _drawing, _waiting;
	private static int _frames;
	private static double _fps, _drawMs, _waitMs, _restMs;

	// Call between frames, with nothing being drawn to. The game can switch the monitor back on, so this looks every time.
	public static void Free(GraphicsDevice device)
	{
		PresentInterval now = device.PresentationParameters.PresentationInterval;
		if (now == PresentInterval.Immediate)
			return;
		_before ??= now;
		Set(device, PresentInterval.Immediate);
	}

	public static void Restore(GraphicsDevice device)
	{
		if (_before is not PresentInterval before)
			return;
		_before = null;
		Set(device, before);
	}

	private static void Set(GraphicsDevice device, PresentInterval interval)
	{
		device.PresentationParameters.PresentationInterval = interval;
		device.Reset();
	}

	public static void Clear()
	{
		_frames = 0;
		_fps = _drawing = _waiting = 0;
		_windowStart = Now;
	}

	private static double Now => Clock.Elapsed.TotalMilliseconds;

	public static void FrameStarts()
	{
		_frameStart = Now;
		if (_frameStart - _windowStart < 2000 || _frames == 0)
			return;
		double each = (_frameStart - _windowStart) / _frames;
		_fps = 1000 / each;
		_waitMs = _waiting / _frames;
		_drawMs = _drawing / _frames - _waitMs;
		_restMs = each - _drawMs - _waitMs;
		_frames = 0;
		_drawing = _waiting = 0;
		_windowStart = _frameStart;
	}

	public static void FrameEnds()
	{
		_drawing += Now - _frameStart;
		_frames++;
	}

	public static double WaitStarts() => Now;
	public static void WaitEnds(double started) => _waiting += Now - started;

	public static string Report(Headset headset)
	{
		if (_fps == 0)
			return "Play in VR for a few seconds first, with this chat closed.";
		(float rate, float gpu) = headset.Speed();
		return $"Headset {rate:0} Hz, game {_fps:0} fps. {headset.EyeWidth}x{headset.EyeHeight} per eye before your resolution setting. "
			+ $"Each frame: {_drawMs:0.0} ms drawing, {_restMs:0.0} ms rest of the game, {_waitMs:0.0} ms waiting for SteamVR, {gpu:0.0} ms on the graphics card. "
			+ $"There are {1000 / rate:0.0} ms to spend. {PictureHandover.Kind}, monitor sync {(Main.instance.GraphicsDevice.PresentationParameters.PresentationInterval == PresentInterval.Immediate ? "off" : "on")}.";
	}
}
