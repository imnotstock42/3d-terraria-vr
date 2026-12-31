using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Terraria3DVR;

// One picture per eye. They have to be separate: switching render targets wipes whatever was
// on the one you come back to, so drawing both eyes straight to the screen loses the first.
// A headset wants two separate pictures as well.
public sealed class EyeTargets : IDisposable
{
	private readonly RenderTarget2D[] _eyes = new RenderTarget2D[2];
	private SpriteBatch _batch;

	public RenderTarget2D this[int side] => _eyes[side];

	// Calls draw(0) and draw(1) with that eye's picture bound, then puts back whatever was bound before.
	public void Draw(GraphicsDevice device, int width, int height, Action<int> draw)
	{
		Viewport full = device.Viewport;
		Rectangle scissor = device.ScissorRectangle;
		RenderTargetBinding[] before = device.GetRenderTargets();
		try
		{
			for (int side = 0; side < 2; side++)
			{
				Prepare(device, side, width, height);
				device.SetRenderTarget(_eyes[side]);
				draw(side);
			}
		}
		finally
		{
			if (before.Length == 0)
				device.SetRenderTarget(null);
			else
				device.SetRenderTargets(before);
			device.Viewport = full;
			device.ScissorRectangle = scissor;
		}
	}

	public void ShowBoth(GraphicsDevice device)
	{
		int half = device.Viewport.Width / 2, height = device.Viewport.Height;
		Begin(device, SamplerState.PointClamp);
		for (int side = 0; side < 2; side++)
			_batch.Draw(_eyes[side], new Rectangle(side * half, 0, half, height), Color.White);
		_batch.End();
	}

	// One eye filling the window, trimmed rather than stretched.
	public void ShowOne(GraphicsDevice device, int side)
	{
		RenderTarget2D eye = _eyes[side];
		int width = device.Viewport.Width, height = device.Viewport.Height;
		Begin(device, SamplerState.LinearClamp);
		_batch.Draw(eye, new Rectangle(0, 0, width, height), Trim(eye.Width, eye.Height, width, height), Color.White);
		_batch.End();
	}

	public static Rectangle Trim(int width, int height, int windowWidth, int windowHeight)
	{
		float wanted = windowWidth / (float)Math.Max(1, windowHeight);
		if (width / (float)height > wanted)
		{
			int kept = Math.Max(1, (int)(height * wanted));
			return new Rectangle((width - kept) / 2, 0, kept, height);
		}
		int keptHigh = Math.Max(1, (int)(width / wanted));
		return new Rectangle(0, (height - keptHigh) / 2, width, keptHigh);
	}

	private void Begin(GraphicsDevice device, SamplerState sampler)
	{
		_batch ??= new SpriteBatch(device);
		_batch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, sampler, DepthStencilState.None, RasterizerState.CullNone);
	}

	private void Prepare(GraphicsDevice device, int side, int width, int height)
	{
		RenderTarget2D eye = _eyes[side];
		if (eye != null && !eye.IsDisposed && eye.Width == width && eye.Height == height)
			return;
		eye?.Dispose();
		_eyes[side] = new RenderTarget2D(device, width, height, false, SurfaceFormat.Color, DepthFormat.None);
	}

	public void Dispose()
	{
		_batch?.Dispose();
		_batch = null;
		for (int side = 0; side < 2; side++)
		{
			_eyes[side]?.Dispose();
			_eyes[side] = null;
		}
	}
}
