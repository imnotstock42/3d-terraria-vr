using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Terraria3DVR;

// Catches what the game draws over the world in a see-through picture, instead of on the window.
public sealed class InterfaceCapture : IDisposable
{
	private RenderTarget2D _picture;
	private Texture2D _flat, _dark;
	private Color[] _pixels;
	private SpriteBatch _batch;
	private RenderTargetBinding[] _before;
	private Viewport _view;

	public bool Running { get; private set; }

	public void Begin(GraphicsDevice device)
	{
		if (Running)
			return;
		_before = device.GetRenderTargets();
		_view = device.Viewport;
		int width = device.PresentationParameters.BackBufferWidth, height = device.PresentationParameters.BackBufferHeight;
		if (_picture == null || _picture.IsDisposed || _picture.Width != width || _picture.Height != height)
		{
			_picture?.Dispose();
			// Kept when switched away from, because blur effects do that half way through the interface.
			_picture = new RenderTarget2D(device, width, height, false, SurfaceFormat.Color, DepthFormat.Depth24Stencil8, 0, RenderTargetUsage.PreserveContents);
		}
		device.SetRenderTarget(_picture);
		device.Clear(Color.Transparent);
		Running = true;
	}

	// Goes back to the window and returns what was caught. The window needs drawing again after this.
	public Texture2D End(GraphicsDevice device)
	{
		if (!Running)
			return null;
		Running = false;
		if (_before.Length == 0)
			device.SetRenderTarget(null);
		else
			device.SetRenderTargets(_before);
		device.Viewport = _view;
		return _picture;
	}

	public void DrawOver(GraphicsDevice device)
	{
		_batch ??= new SpriteBatch(device);
		_batch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone);
		_batch.Draw(_picture, new Rectangle(0, 0, device.Viewport.Width, device.Viewport.Height), Color.White);
		_batch.End();
	}

	// A copy of the whole window, for screens that replace the world, such as the full map. Slow, but nothing is moving.
	public Texture2D CopyWindow(GraphicsDevice device)
	{
		int width = device.PresentationParameters.BackBufferWidth, height = device.PresentationParameters.BackBufferHeight;
		if (_flat == null || _flat.IsDisposed || _flat.Width != width || _flat.Height != height)
		{
			_flat?.Dispose();
			_flat = new Texture2D(device, width, height);
			_pixels = new Color[width * height];
		}
		device.GetBackBufferData(_pixels);
		_flat.SetData(_pixels);
		return _flat;
	}

	public Texture2D Dark(GraphicsDevice device)
	{
		if (_dark == null || _dark.IsDisposed)
		{
			Color[] pixels = new Color[64 * 64];
			Array.Fill(pixels, new Color(10, 12, 20));
			_dark = new Texture2D(device, 64, 64);
			_dark.SetData(pixels);
		}
		return _dark;
	}

	public void Dispose()
	{
		_picture?.Dispose();
		_flat?.Dispose();
		_dark?.Dispose();
		_batch?.Dispose();
		_picture = null;
		_flat = _dark = null;
		_batch = null;
		_pixels = null;
	}
}
