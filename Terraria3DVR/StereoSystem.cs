using System;
using System.IO;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ModLoader;
using TerraVoxel.Core;
using TerraVoxel.Physics;
using TerraVoxel.Rendering;
using TerraVoxel.World;
using Valve.VR;

namespace Terraria3DVR;

public enum StereoMode
{
	Off,
	Monitor, // both eyes side by side on the screen, no headset needed
	Headset,
}

// Draws the 3D world twice a frame, once per eye.
[Autoload(Side = ModSide.Client)]
public sealed class StereoSystem : ModSystem
{
	private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
	private const float AimReach = 60f;
	private static readonly Color Good = new(140, 255, 170), Bad = new(255, 150, 120);

	public delegate void OrigDraw(VoxelRenderer self, VoxelWorld world, ref FrameView view, float opacity,
		Action<GraphicsDevice, RenderTarget2D> beforePresent, Action<SpriteBatch, Vector3> afterPresent);

	public static StereoMode Mode { get; private set; }

	private static Mod _mod;
	private static ModKeybind _toggleMonitor, _toggleHeadset, _recentre;
	private static EyeTargets _eyes;
	private static Headset _headset;
	private static Vector3 _centre;
	private static bool _centred;
	private static float _turned; // how much of the player's facing is down to the head or hand
	private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
	private static double _lastFrame;
	private static bool _submitFaultSaid, _panelFaultSaid;
	private static readonly InterfaceCapture _interface = new();
	private static Action<VoxelRenderer, Matrix> _setCamera;
	private static bool _drewWorld;

	// Set only while an eye is being drawn.
	private static bool _drawingEye;
	private static int _width, _height;
	private static Matrix? _turn;   // the eye's rotation, if a headset supplies it
	private static Vector4? _lens;  // the eye's lens, if a headset supplies it
	private static Matrix _hand = Matrix.Identity;
	private static Vector3? _look;  // where the head faces, in a headset

	public override void Load()
	{
		_mod = Mod;
		if (Main.dedServ)
			return;
		_toggleHeadset = KeybindLoader.RegisterKeybind(Mod, "ToggleHeadset", "Home");
		_toggleMonitor = KeybindLoader.RegisterKeybind(Mod, "ToggleStereo", "End");
		_recentre = KeybindLoader.RegisterKeybind(Mod, "Recentre", "PageUp");

		MonoModHooks.Modify(Find(typeof(VoxelRenderer), "Draw"), CameraEdits.PictureSize);
		MonoModHooks.Modify(Find(typeof(VoxelRenderer), "DrawScene"), CameraEdits.Scene);
		MonoModHooks.Modify(Find(typeof(SkyRenderer), "Draw"), CameraEdits.Lens);
		MonoModHooks.Modify(Find(typeof(SkyRenderer), "CoverWithHills"), CameraEdits.Lens);
		MonoModHooks.Modify(Find(typeof(HeldItemRenderer), "Draw"), CameraEdits.HeldItem);
		MonoModHooks.Add(Find(typeof(VoxelRenderer), "Draw"), OnDraw);

		_setCamera = typeof(VoxelRenderer).GetProperty("ViewProjection", Any)?.GetSetMethod(true)?.CreateDelegate<Action<VoxelRenderer, Matrix>>()
			?? throw new MissingMethodException("This version of 3D Terraria keeps its camera differently. Terraria3DVR needs updating.");
		On_Main.DoDraw += OnFrame;
	}

	public override void Unload()
	{
		Mode = StereoMode.Off;
		_drawingEye = false;
		_toggleMonitor = _toggleHeadset = _recentre = null;

		Headset headset = _headset;
		EyeTargets eyes = _eyes;
		_headset = null;
		_eyes = null;
		if (Main.dedServ)
			return;

		void Release()
		{
			headset?.Dispose();
			eyes?.Dispose();
			_interface.Dispose();
			FramePace.Restore(Main.instance.GraphicsDevice);
		}
		if (Program.IsMainThread)
			Release(); // waiting for ourselves would never end
		else
			Main.RunOnMainThread(Release).Wait(5000);
	}

	public override void PostUpdateInput()
	{
		// Keybinds can't be read until mods have finished loading, and the title screen has nothing to show in stereo.
		if (Main.gameMenu)
			return;
		if (_toggleHeadset?.JustPressed == true)
			Switch(StereoMode.Headset);
		else if (_toggleMonitor?.JustPressed == true)
			Switch(StereoMode.Monitor);
		if (_recentre?.JustPressed == true)
			Recentre();
	}

	// This can run on a loading thread, and SteamVR must be let go of on the thread that draws.
	public override void OnWorldUnload()
	{
		if (!Main.dedServ)
			Main.QueueMainThreadAction(StopHeadset);
	}

	// Turns a mode on, or off if it's already on.
	public static void Switch(StereoMode wanted)
	{
		StereoMode before = Mode;
		StopHeadset();
		Mode = StereoMode.Off;
		if (before == wanted)
		{
			Main.NewText("Stereo view off");
			return;
		}

		if (wanted == StereoMode.Monitor)
		{
			Mode = wanted;
			Main.NewText("Stereo view on (monitor)", Good);
			return;
		}

		try
		{
			PictureHandover.Find(Main.instance.GraphicsDevice);
			Unpack("Input/bindings_oculus_touch.json");
			_headset = new Headset(Unpack("Native/openvr_api.dll"), Unpack("Input/actions.json"));
			Hands.Start(_headset.Controllers);
			_centred = false;
			_turned = 0f;
			_submitFaultSaid = _panelFaultSaid = false;
			Mode = wanted;
			FramePace.Clear();
			_mod.Logger.Info($"Headset on: {_headset.Name}, {PictureHandover.Kind}, {_headset.EyeWidth}x{_headset.EyeHeight} per eye, lenses {_headset.Lens[0]} {_headset.Lens[1]}, eyes {_headset.EyeToHead[0].Translation} {_headset.EyeToHead[1].Translation}");
			Main.NewText($"VR on: {_headset.Name}. Type /vr recentre to reset the view.", Good);
			if (_headset.ControlsFault != null)
			{
				_mod.Logger.Error(_headset.ControlsFault);
				Main.NewText("The controllers won't work this time. " + _headset.ControlsFault, Bad);
			}
		}
		catch (Exception fault)
		{
			StopHeadset();
			_mod.Logger.Error("Couldn't start the headset", fault);
			Main.NewText("VR couldn't start. " + (fault is HeadsetException ? fault.Message : "See client.log."), Bad);
		}
	}

	public static (string[] Names, Matrix[] Places) Trackers() => _headset?.Trackers() ?? (System.Array.Empty<string>(), System.Array.Empty<Matrix>());

	public static void Recentre(bool quiet = false)
	{
		_centred = false;
		_headset?.Panel.Place.Reset();
		if (Mode == StereoMode.Headset && !quiet)
			Main.NewText("View centred");
	}

	public static void Speed()
	{
		string report = Mode == StereoMode.Headset && _headset != null ? FramePace.Report(_headset) : "Turn VR on first, with /vr.";
		_mod.Logger.Info("Speed: " + report);
		Main.NewText(report);
	}

	private static void StopHeadset()
	{
		if (Mode == StereoMode.Headset)
			Mode = StereoMode.Off;
		Hands.Stop();
		_headset?.Dispose();
		_headset = null;
	}

	// Windows and SteamVR can only read real files.
	private static string Unpack(string name)
	{
		// The folder keeps the mod's old name, so mirrors and changed controls carry over.
		string folder = Path.Combine(Main.SavePath, "VoxelVR");
		string path = Path.Combine(folder, Path.GetFileName(name));
		byte[] file = _mod.GetFileBytes(name)
			?? throw new HeadsetException("The addon is missing its file " + name + ".");
		if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(file))
		{
			Directory.CreateDirectory(folder);
			File.WriteAllBytes(path, file);
		}
		return path;
	}

	public static MethodInfo Find(Type type, string name)
	{
		// The mod updates often, so say exactly what went missing rather than failing somewhere odd.
		return type?.GetMethod(name, Any)
			?? throw new MissingMethodException($"This version of 3D Terraria has no {type?.Name ?? "(missing class)"}.{name}. Terraria3DVR needs updating.");
	}

	public static void OnDraw(OrigDraw orig, VoxelRenderer self, VoxelWorld world, ref FrameView view, float opacity,
		Action<GraphicsDevice, RenderTarget2D> beforePresent, Action<SpriteBatch, Vector3> afterPresent)
	{
		// The title screen uses the same renderer; leave that alone.
		VoxelGame game = VoxelSystem.Game;
		if (_drawingEye || game?.World != world)
		{
			orig(self, world, ref view, opacity, beforePresent, afterPresent);
			return;
		}
		if (Mode == StereoMode.Off)
		{
			_look = null;
			FrameView flat = view;
			Mirrors.Choose(game, in view, view.Eye, view.LookDirection);
			Mirrors.Ask(ref flat);
			orig(self, world, ref flat, opacity, beforePresent, afterPresent);
			return;
		}

		GraphicsDevice device = Main.instance.GraphicsDevice;
		VRConfig config = ModContent.GetInstance<VRConfig>();
		FrameView middle = view;
		middle.BehindWidth = 0; // no rear camera: it would be a third view of the world
		middle.Heat *= Math.Clamp(config.HeatShimmer, 0, 100) / 100f; // the underworld's wobble is far stronger up close in a headset
		float blocksPerMetre = config.BlocksPerMetre;
		float bodyYaw = 0f;
		Vector3? handAim = null;
		bool headset = Mode == StereoMode.Headset && BeginHeadset(game, ref middle, config, out bodyYaw, out handAim);
		if (Mode == StereoMode.Off) // SteamVR closed
		{
			orig(self, world, ref view, opacity, beforePresent, afterPresent);
			return;
		}

		int width, height;
		if (headset)
		{
			width = Scaled(_headset.EyeWidth, config.HeadsetResolution);
			height = Scaled(_headset.EyeHeight, config.HeadsetResolution);
			middle.ResolutionScale = 100;
			middle.BobAmount = 0f;
			middle.Upside = false; // the world never rolls over in a headset, even with gravity flipped
		}
		else
		{
			width = Math.Max(1, device.Viewport.Width / 2);
			height = Math.Max(1, device.Viewport.Height);
			if (config.TurnOffHeadBob)
				middle.BobAmount = 0f;
		}

		Vector3 head = headset ? view.Eye + HeadMath.Lean(_headset.Head, _centre, bodyYaw, blocksPerMetre) : view.Eye;
		Vector3 aimed = handAim ?? AimPoint(world, head, middle.LookDirection);
		bool crosshair = !Main.hideUI && !(headset && MenuOpen), hooks = crosshair && headset && Tweaks.HookReaches(game, aimed, game.Player.LookDirection);
		Vector3 right = EyeMath.Right(middle.LookDirection, middle.Upside);
		Vector3 playerEye = view.Eye;
		_look = headset ? middle.LookDirection : null;
		Mirrors.Choose(game, in middle, head, middle.LookDirection);

		_eyes ??= new EyeTargets();
		try
		{
			_drawingEye = true;
			_width = width;
			_height = height;
			if (headset)
				Tweaks.BeginEyes(Hands.LeftHand(playerEye));
			_eyes.Draw(device, width, height, side =>
			{
				Tweaks.BeforeEye();
				FrameView eyeView = middle;
				if (headset)
				{
					HeadMath.EyeView eye = HeadMath.Eye(_headset.Head, _headset.EyeToHead[side], _centre, bodyYaw, blocksPerMetre);
					Matrix toHead = _headset.EyeToHead[side];
					toHead.Translation *= blocksPerMetre;
					_turn = eye.View;
					_lens = _headset.Lens[side];
					_hand = Matrix.Invert(toHead);
					eyeView.Eye = playerEye + eye.Offset;
					Hands.BeginEye(eye);
					Vector4 lens = _headset.Lens[side];
					eyeView.FieldOfView = 2f * MathF.Atan(MathF.Max(MathF.Abs(lens.Z), MathF.Abs(lens.W)));
				}
				else
				{
					int eye = (side == 0) != config.SwapEyes ? -1 : 1;
					float offset = EyeMath.Offset(eye, config.EyeDistanceMm, blocksPerMetre);
					_hand = Matrix.CreateTranslation(-offset, 0f, 0f);
					eyeView.Eye += right * offset;
				}

				Mirrors.Ask(ref eyeView);
				orig(self, world, ref eyeView, opacity, side == 0 ? beforePresent : null, (batch, from) =>
				{
					afterPresent?.Invoke(batch, from);
					if (crosshair)
						DrawCrosshair(batch, self.ViewProjection, aimed - from, width, height, hooks);
				});
			});
		}
		finally
		{
			Tweaks.EndEyes();
			_drawingEye = false;
			_turn = null;
			_lens = null;
			_hand = Matrix.Identity;
		}

		if (headset)
		{
			SendToHeadset();
			_drewWorld = true;

			// Everything the game draws from here to the end of the frame goes on the panel.
			float across = config.PanelWidth, up = across * device.PresentationParameters.BackBufferHeight / device.PresentationParameters.BackBufferWidth;
			Matrix panel = _headset.Panel.Place.Camera(bodyYaw, config.PanelDistance, across, up);
			_setCamera(self, panel);
			BuildTools.MarkOnPanel(panel, playerEye);
			_interface.Begin(device);
		}
		else
		{
			_eyes.ShowBoth(device);
		}
	}

	// Reads the head and turns the player to match, so you aim, walk and mine where you look.
	private static bool BeginHeadset(VoxelGame game, ref FrameView view, VRConfig config, out float bodyYaw, out Vector3? aimed)
	{
		aimed = null;
		_headset.WaitForFrame();
		if (_headset.Closing)
		{
			StopHeadset();
			Main.NewText("SteamVR closed, so VR is off.");
			bodyYaw = 0f;
			return false;
		}

		Matrix head = _headset.Head;
		if (!_centred && _headset.Tracked)
		{
			_centre = head.Translation;
			_centred = true;
		}

		// Whatever turning the head and hand didn't do came from the mouse, and belongs to the body.
		bool menu = MenuOpen;
		float seconds = FrameTime();
		_headset.Panel.Follow(head, menu);
		bodyYaw = MathHelper.WrapAngle(game.Player.Yaw - _turned + Hands.Frame(_headset, menu, seconds, config));
		view.LookDirection = HeadMath.Look(head, bodyYaw);

		if (Hands.Aim(game, _headset, _centre, view.Eye, bodyYaw, out Vector3 spot))
		{
			aimed = spot;
		}
		else // no controllers: aim with the head
		{
			game.Player.Yaw = MathHelper.WrapAngle(bodyYaw + HeadMath.Yaw(head));
			game.Player.Pitch = Math.Clamp(HeadMath.Pitch(head), -1.56f, 1.56f);
		}
		_turned = MathHelper.WrapAngle(game.Player.Yaw - bodyYaw);
		return true;
	}

	private static float FrameTime()
	{
		double now = Clock.Elapsed.TotalSeconds;
		float seconds = (float)Math.Clamp(now - _lastFrame, 0.0, 0.1);
		_lastFrame = now;
		return seconds;
	}

	private static bool MenuOpen => Main.playerInventory || Main.inFancyUI || Main.ingameOptionsWindow || Main.mapFullscreen || Main.gameMenu
		|| Main.LocalPlayer.talkNPC >= 0 || Main.LocalPlayer.sign >= 0 || Main.editChest
		|| (Main.instance.IsActive && VoxelSystem.Game is { CursorLocked: false }); // another mod's window

	// Goes round the whole of a frame, whichever of its many ways through the game takes.
	private static void OnFrame(On_Main.orig_DoDraw orig, Main self, GameTime gameTime)
	{
		if (Mode != StereoMode.Headset)
		{
			FramePace.Restore(self.GraphicsDevice);
			Tweaks.Sleep(false);
			orig(self, gameTime);
			return;
		}

		FramePace.Free(self.GraphicsDevice);
		Tweaks.Sleep(true);
		FramePace.FrameStarts();
		StepInside();
		try
		{
			HeadsetFrame(orig, self, gameTime);
		}
		finally
		{
			FramePace.FrameEnds();
		}
	}

	// A camera behind you would be steered by your hand, which is sickening. Mirrors are for seeing yourself.
	private static void StepInside()
	{
		VoxelGame game = VoxelSystem.Game;
		for (int i = 0; i < 4 && game != null && !Main.gameMenu && game.Camera != VoxelGame.CameraMode.FirstPerson; i++)
			game.CycleCamera();
	}

	private static void HeadsetFrame(On_Main.orig_DoDraw orig, Main self, GameTime gameTime)
	{
		GraphicsDevice device = self.GraphicsDevice;
		VoxelConfig game = ModContent.GetInstance<VoxelConfig>();
		bool crosshair = game.ShowCrosshair;
		_drewWorld = false;
		Texture2D caught;
		try
		{
			game.ShowCrosshair = false; // each eye has its own
			orig(self, gameTime);
		}
		finally
		{
			game.ShowCrosshair = crosshair;
			caught = _interface.End(device);
			if (caught != null && _eyes?[0] != null)
			{
				_eyes.ShowOne(device, 0);
				_interface.DrawOver(device);
			}
		}

		if (Mode != StereoMode.Headset || _headset == null)
			return;
		if (_drewWorld)
		{
			ShowPanel(caught, solid: false);
			return;
		}

		// Something covered the world, such as the full map. Show that, in a dark room.
		_headset.WaitForFrame();
		if (_headset.Closing)
		{
			StopHeadset();
			return;
		}
		_headset.Panel.Follow(_headset.Head, menu: true);
		Hands.Frame(_headset, menu: true, FrameTime(), ModContent.GetInstance<VRConfig>());
		SendToHeadset(_interface.Dark(device));
		ShowPanel(_interface.CopyWindow(device), solid: true);
	}

	private static void ShowPanel(Texture2D picture, bool solid)
	{
		if (picture == null)
			return;
		VRConfig config = ModContent.GetInstance<VRConfig>();
		EVROverlayError error;
		try
		{
			PictureHandover.Begin(picture);
			error = _headset.Panel.Show(PictureHandover.Of(picture, 0), solid, config.PanelDistance, config.PanelWidth);
		}
		finally
		{
			PictureHandover.End();
		}
		if (error == EVROverlayError.None || _panelFaultSaid)
			return;
		_panelFaultSaid = true;
		_mod.Logger.Error($"SteamVR refused the interface panel: {error}");
		Main.NewText($"SteamVR refused the interface panel ({error}).", Bad);
	}

	private static void SendToHeadset(Texture2D both = null)
	{
		try
		{
			PictureHandover.Begin(both ?? _eyes[0], both ?? _eyes[1]);
			for (int side = 0; side < 2; side++)
			{
				EVRCompositorError error = _headset.Show(side, PictureHandover.Of(both ?? _eyes[side], side));
				if (error is EVRCompositorError.None or EVRCompositorError.DoNotHaveFocus or EVRCompositorError.AlreadySubmitted || _submitFaultSaid)
					continue;
				_submitFaultSaid = true;
				_mod.Logger.Error($"SteamVR refused the {(side == 0 ? "left" : "right")} picture: {error}");
				Main.NewText($"SteamVR refused the picture ({error}).", Bad);
			}
		}
		finally
		{
			PictureHandover.End();
		}
	}

	private static int Scaled(int size, int percent) => Math.Max(16, size * percent / 100);

	private static Vector3 AimPoint(VoxelWorld world, Vector3 from, Vector3 look)
	{
		float distance = VoxelRaycast.Cast(world, from, look, AimReach, out RaycastHit hit) ? Math.Max(hit.Distance, 1f) : AimReach;
		return from + look * distance;
	}

	// Drawn at the depth of what it's pointing at. A flat one in the middle would look double.
	private static void DrawCrosshair(SpriteBatch batch, Matrix viewProjection, Vector3 at, int width, int height, bool hooks)
	{
		Vector4 clip = Vector4.Transform(new Vector4(at, 1f), viewProjection);
		if (clip.W < 0.05f)
			return;
		int x = (int)((clip.X / clip.W * 0.5f + 0.5f) * width), y = (int)((0.5f - clip.Y / clip.W * 0.5f) * height);
		int arm = Math.Max(5, height / 150), thick = Math.Max(1, height / 700);
		Texture2D pixel = TextureAssets.MagicPixel.Value;
		Rectangle one = new(0, 0, 1, 1);
		Bar(arm + thick, thick * 2, Color.Black * 0.6f);
		Bar(arm, thick, Color.White);
		if (hooks) // a hook thrown now would catch
		{
			int off = arm * 2, leg = Math.Max(3, arm * 2 / 3);
			foreach ((int right, int down) in new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) })
			{
				int cornerX = x + right * off, cornerY = y + down * off;
				batch.Draw(pixel, new Rectangle(right > 0 ? cornerX - leg : cornerX, cornerY - thick, leg, thick * 2), one, Color.White * 0.8f);
				batch.Draw(pixel, new Rectangle(cornerX - thick, down > 0 ? cornerY - leg : cornerY, thick * 2, leg), one, Color.White * 0.8f);
			}
		}

		void Bar(int reach, int half, Color colour)
		{
			batch.Draw(pixel, new Rectangle(x - reach, y - half, reach * 2, half * 2), one, colour);
			batch.Draw(pixel, new Rectangle(x - half, y - reach, half * 2, reach * 2), one, colour);
		}
	}

	// Not while drawing what a mirror shows: that is the player from outside.
	public static bool DrawingHeadsetEye => _drawingEye && _lens != null && !Mirrors.Drawing;

	public static Vector3 LastLook(Vector3 usual) => _look ?? usual;

	public static Matrix NearLens => _lens is { } lens ? HeadMath.Projection(lens, 0.05f, 10f) : Matrix.Identity;

	// What CameraEdits asks for. All of them hand back the ordinary answer unless an eye is being drawn.
	public static int PictureWidth(int window) => _drawingEye ? _width : window;

	public static int PictureHeight(int window) => _drawingEye ? _height : window;

	public static Matrix EyeTurn(Matrix usual) => Mirrors.Drawing ? usual : _turn ?? usual;

	public static Matrix EyeLens(float fieldOfView, float aspect, float near, float far)
		=> Mirrors.Drawing ? Mirrors.Lens(far) : _lens is { } lens ? HeadMath.Projection(lens, near, far) : Matrix.CreatePerspectiveFieldOfView(fieldOfView, aspect, near, far);

	public static Matrix HandLens(Matrix usual)
		=> !_drawingEye ? usual : _lens == null ? _hand * usual : Hands.Active ? NearLens : _hand * NearLens; // in a hand, it's already in the right place
}
