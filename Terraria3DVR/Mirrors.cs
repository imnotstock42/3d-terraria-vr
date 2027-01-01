using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.Audio;
using Terraria.ID;
using Terraria.ModLoader;
using TerraVoxel.Core;
using TerraVoxel.Physics;
using TerraVoxel.Rendering;
using TerraVoxel.World;

namespace Terraria3DVR;

// Mirrors to see yourself in, in the headset and on a flat screen. They're only ever on your own computer: they're kept
// in a file beside the world and not in it, so nobody else needs the mod and worlds stay as they are.
//
// 3D Terraria can already draw a second view for its rear camera. A mirror borrows that, with a camera of its own.
// Only the nearest mirror in sight is live, since each one is another drawing of the world, twice in a headset.
[Autoload(Side = ModSide.Client)]
public sealed class Mirrors : ModSystem
{
	private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
	private const int Most = 8;
	private const float Reach = 10f;

	private delegate void OrigBehind(VoxelRenderer self, VoxelWorld world, ref FrameView view);
	private delegate void OrigScene(VoxelRenderer self, VoxelWorld world, ref FrameView view, float aspect);
	private delegate void OrigSearch(VisibilitySearch self, VoxelWorld world, int x, int y, int z);
	private delegate void OrigEntities(EntityRenderer self, Mobs mobs, Shots shots, PlayerBody.Pose body, VoxelWorld world, Vector3 eye, Vector3 hand,
		Matrix view, Matrix projection, Vector3 diffuse, Vector3 fogColour, float fogStart, float fogEnd);

	private static readonly List<Pane> Panes = new();
	private static string _world;
	private static ModKeybind _key;
	private static bool _ready, _failed;
	private static Func<VoxelRenderer, Texture2D> _behind;
	private static Func<VoxelRenderer, Exception> _fault;
	private static Func<VoxelGame, PlayerBody.Pose> _standing;
	private static FieldInfo _shade;

	private static Pane? _live;           // the one that shows something this frame
	private static bool _asked;           // the picture about to be drawn is for a mirror, not the rear camera
	private static MirrorEye _eye;
	private static PlayerBody.Pose _self;
	private static Texture2D _picture;    // for the eye being drawn
	private static double _rearUntil;
	private static BasicEffect _effect;
	private static readonly VertexPositionColor[] Frame = new VertexPositionColor[36 * 5];
	private static readonly VertexPositionTexture[] Glass = new VertexPositionTexture[6];
	private static int _corners;
	private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

	// Set only while what's in the mirror is being drawn.
	public static bool Drawing { get; private set; }

	public static Matrix Lens(float far) => HeadMath.Projection(_eye.Lens, _eye.Near, MathF.Max(far, _eye.Near + 10f));

	public override void Load()
	{
		_ready = _failed = false;
		if (Main.dedServ)
			return;
		_key = KeybindLoader.RegisterKeybind(Mod, "PlaceMirror", "P");
		try
		{
			_behind = Getter<Texture2D>("Behind");
			_fault = Getter<Exception>("BehindFailure");
			_standing = StereoSystem.Find(typeof(VoxelGame), "StandingPose").CreateDelegate<Func<VoxelGame, PlayerBody.Pose>>();
			_shade = typeof(FrameView).GetField("SelfShade", Any) ?? throw new MissingFieldException("FrameView.SelfShade");
			MonoModHooks.Add(StereoSystem.Find(typeof(VoxelRenderer), "DrawBehind"), OnBehind);
			MonoModHooks.Add(StereoSystem.Find(typeof(VoxelRenderer), "DrawScene"), OnScene);
			MonoModHooks.Add(StereoSystem.Find(typeof(VisibilitySearch), "Update"), OnSearch);
			MonoModHooks.Add(typeof(EntityRenderer).GetMethod("Draw", BindingFlags.Instance | BindingFlags.Public) ?? throw new MissingMethodException("EntityRenderer.Draw"), OnEntities);
			_ready = true;
		}
		catch (Exception fault)
		{
			Mod.Logger.Warn("Mirrors are off with this version of 3D Terraria. " + fault.Message);
		}
	}

	private static Func<VoxelRenderer, T> Getter<T>(string name) => (typeof(VoxelRenderer).GetProperty(name, Any)?.GetGetMethod(true)
		?? throw new MissingMemberException("VoxelRenderer." + name)).CreateDelegate<Func<VoxelRenderer, T>>();

	public override void Unload()
	{
		_ready = Drawing = _asked = false;
		_ahead = null;
		_key = null;
		_behind = null;
		_fault = null;
		_standing = null;
		_shade = null;
		_live = null;
		_self = null;
		_picture = null;
		_world = null;
		Panes.Clear();
		BasicEffect effect = _effect;
		_effect = null;
		if (effect != null)
			Main.QueueMainThreadAction(effect.Dispose);
	}

	public override void OnWorldUnload()
	{
		Panes.Clear();
		_world = null;
		_live = null;
		_self = null;
		_picture = null;
	}

	public override void PostUpdateInput()
	{
		if (!Main.gameMenu && _key?.JustPressed == true && !Main.drawingPlayerChat && !Main.inFancyUI && VoxelSystem.Active)
			Toggle(ahead: false);
	}

	// ---- putting them up ----

	// Hangs a mirror where the hand or the view points, or takes down the one there.
	// ahead: straight in front instead, for a button in a menu. That takes down whatever mirror is near.
	public static void Toggle(bool ahead)
	{
		if (!_ready || _failed || VoxelSystem.Game is not { World: { } world } game || !VoxelSystem.Active)
		{
			Main.NewText("Mirrors only work in the 3D world.", Color.Orange);
			return;
		}
		Read();
		Vector3 eye = game.Player.EyePosition;
		int old = ahead ? Nearest(eye) : Pointed(world, eye, game);
		if (old >= 0)
		{
			Panes.RemoveAt(old);
			Write();
			SoundEngine.PlaySound(SoundID.Shatter with { Volume = 0.5f });
			return;
		}
		if (Panes.Count >= Most)
		{
			Main.NewText($"There can be {Most} mirrors in a world. Take one down first.", Color.Orange);
			return;
		}
		Pane made = ahead ? Ahead(world, eye, StereoSystem.LastLook(game.Player.LookDirection)) : At(world, eye, game);
		Panes.Add(made);
		Write();
		SoundEngine.PlaySound(SoundID.Dig);
	}

	public static bool Near() => _ready && VoxelSystem.Game is { } game && Nearest(game.Player.EyePosition) >= 0;

	private static int Nearest(Vector3 eye)
	{
		int best = -1;
		float least = 10f * 10f;
		for (int i = 0; i < Panes.Count; i++)
		{
			float far = Vector3.DistanceSquared(Panes[i].Middle, eye);
			if (far < least)
				(best, least) = (i, far);
		}
		return best;
	}

	private static void Pointing(Vector3 eye, VoxelGame game, out Vector3 from, out Vector3 way)
	{
		from = Hands.BuildFrom(eye);
		way = Vector3.Normalize(Hands.BuildWay(game.Player.LookDirection));
	}

	private static int Pointed(VoxelWorld world, Vector3 eye, VoxelGame game)
	{
		Pointing(eye, game, out Vector3 from, out Vector3 way);
		float least = VoxelRaycast.Cast(world, from, way, Reach + 4f, out RaycastHit block) ? block.Distance + 0.3f : Reach + 4f;
		int best = -1;
		for (int i = 0; i < Panes.Count; i++)
			if (Panes[i].Hit(from, way, out float far) && far < least)
				(best, least) = (i, far);
		return best;
	}

	private static Pane At(VoxelWorld world, Vector3 eye, VoxelGame game)
	{
		Pointing(eye, game, out Vector3 from, out Vector3 way);
		if (!VoxelRaycast.Cast(world, from, way, Reach, out RaycastHit hit))
			return Ahead(world, eye, way);
		Vector3 spot = from + way * hit.Distance;
		return hit.NormalY == 0 ? OnWall(world, spot, hit) : Standing(world, spot, eye);
	}

	private static Pane Ahead(VoxelWorld world, Vector3 eye, Vector3 look)
	{
		look.Y = 0f;
		look = look.LengthSquared() > 1e-4f ? Vector3.Normalize(look) : Vector3.Forward;
		if (VoxelRaycast.Cast(world, eye, look, 4.5f, out RaycastHit hit) && hit.NormalY == 0)
			return OnWall(world, eye + look * hit.Distance, hit);
		return Standing(world, eye + look * 3.2f, eye);
	}

	private static Pane OnWall(VoxelWorld world, Vector3 spot, RaycastHit hit)
	{
		Vector3 away = new(hit.NormalX, 0f, hit.NormalZ);
		float floor = Floor(world, spot + away * 0.5f);
		// Down to the ground where that's near, since a mirror should show the feet too.
		spot.Y = spot.Y - floor < 4f ? floor + Pane.Tall * 0.5f + 0.06f : spot.Y;
		return new Pane(spot + away * 0.1f, away);
	}

	private static Pane Standing(VoxelWorld world, Vector3 spot, Vector3 eye)
	{
		Vector3 to = eye - spot;
		const float eighth = MathF.PI / 4f;
		float yaw = MathF.Round(MathF.Atan2(to.X, -to.Z) / eighth) * eighth;
		spot.Y = Floor(world, spot) + Pane.Tall * 0.5f + 0.06f;
		return Pane.Facing(spot, yaw);
	}

	private static float Floor(VoxelWorld world, Vector3 at)
	{
		int x = (int)MathF.Floor(at.X), z = (int)MathF.Floor(at.Z), y = (int)MathF.Floor(at.Y + 0.05f);
		for (int down = 0; down < 8; down++)
			if (world.IsSolid(x, y - down - 1, z))
				return y - down;
		return at.Y - Pane.Tall * 0.5f;
	}

	// ---- keeping them ----

	private static string Book => Path.Combine(Main.SavePath, "VoxelVR", "mirrors.txt");

	private static string ThisWorld => $"{Main.worldID} {Main.worldName?.Replace('|', ' ')}";

	private static void Read()
	{
		string world = ThisWorld;
		if (_world == world)
			return;
		_world = world;
		Panes.Clear();
		try
		{
			if (!File.Exists(Book))
				return;
			foreach (string line in File.ReadAllLines(Book))
			{
				string[] parts = line.Split('|');
				if (parts.Length != 5 || parts[0] != world)
					continue;
				float[] n = new float[4];
				bool good = true;
				for (int i = 0; i < 4; i++)
					good &= float.TryParse(parts[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out n[i]) && float.IsFinite(n[i]);
				if (good && Panes.Count < Most)
					Panes.Add(Pane.Facing(new Vector3(n[0], n[1], n[2]), n[3]));
			}
		}
		catch (Exception fault)
		{
			ModContent.GetInstance<Terraria3DVR>().Logger.Warn("The mirrors of this world couldn't be read: " + fault.Message);
		}
	}

	private static void Write()
	{
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(Book));
			IEnumerable<string> others = File.Exists(Book) ? File.ReadAllLines(Book).Where(line => line.Split('|')[0] != _world) : Array.Empty<string>();
			File.WriteAllLines(Book, others.Concat(Panes.Select(p => string.Join('|', _world,
				Number(p.Middle.X), Number(p.Middle.Y), Number(p.Middle.Z), Number(p.Yaw)))).ToArray());
		}
		catch (Exception fault)
		{
			ModContent.GetInstance<Terraria3DVR>().Logger.Warn("The mirrors couldn't be saved: " + fault.Message);
		}
		static string Number(float n) => n.ToString("R", CultureInfo.InvariantCulture);
	}

	// ---- looking into them ----

	// Once a frame, before any eye is drawn: which mirror is live.
	public static void Choose(VoxelGame game, in FrameView view, Vector3 eye, Vector3 look)
	{
		_live = null;
		_picture = null;
		if (!_ready || _failed)
			return;
		Read();
		VRConfig config = ModContent.GetInstance<VRConfig>();
		if (Panes.Count == 0 || config.MirrorDistance <= 0)
			return;
		if (view.BehindWidth > 0)
			_rearUntil = Clock.Elapsed.TotalSeconds + 0.5; // the rear camera has the only other view there is
		if (Clock.Elapsed.TotalSeconds < _rearUntil)
			return;
		float least = config.MirrorDistance;
		foreach (Pane pane in Panes)
		{
			Vector3 to = pane.Middle - eye;
			float far = to.Length();
			if (far < least && Vector3.Dot(eye - pane.Middle, pane.Out) > 0.04f && (far < 3f || Vector3.Dot(to / far, look) > 0.1f))
				(_live, least) = (pane, far);
		}
		if (_live == null)
			return;
		_self = view.Self;
		try
		{
			if (!Main.LocalPlayer.dead && (Main.LocalPlayer.mount.Active || game.Player.OnTrack))
				_self ??= _shade.GetValue(view) as PlayerBody.Pose ?? _standing(game);
			else if (game.Camera == VoxelGame.CameraMode.FirstPerson)
				_self = _standing(game);
			if (game.Camera == VoxelGame.CameraMode.FirstPerson)
				ArmSync.Own(_self);
		}
		catch (Exception fault)
		{
			Fail(fault);
		}
	}

	// Asks for the view in the mirror from this eye.
	public static void Ask(ref FrameView view)
	{
		_picture = null;
		_asked = _live is { } pane && MirrorEye.Of(pane, view.Eye, out _eye);
		if (!_asked)
			return;
		int tall = Math.Clamp(ModContent.GetInstance<VRConfig>().MirrorSharpness, 200, 2000);
		view.BehindHeight = tall;
		view.BehindWidth = (int)(tall * Pane.Wide / Pane.Tall);
		view.BehindEye = _eye.Eye;
		view.BehindLook = _eye.Look;
		view.BehindFieldOfView = _eye.FieldOfView;
	}

	private static void OnBehind(OrigBehind orig, VoxelRenderer self, VoxelWorld world, ref FrameView view)
	{
		if (!_asked)
		{
			orig(self, world, ref view);
			return;
		}
		_asked = false;
		Drawing = true;
		bool upside = view.Upside;
		object ahead = _ahead?.GetValue(null);
		try
		{
			view.Upside = false;
			_ahead?.SetValue(null, null);
			orig(self, world, ref view);
		}
		finally
		{
			view.Upside = upside;
			Drawing = false;
			if (ahead != null)
				_ahead.SetValue(null, ahead);
		}
		if (_fault(self) is { } fault)
			Fail(fault);
		else
			_picture = _behind(self);
	}

	// VoxelBoost starts looking for the land in view, on another core, at the first sky it sees. A mirror's sky comes first,
	// and would use that up for nothing. So it isn't told of a picture until the mirror is done.
	private static FieldInfo _ahead;

	public override void PostSetupContent()
	{
		_ahead = null;
		if (Main.dedServ || !ModLoader.TryGetMod("VoxelBoost", out Mod boost))
			return;
		FieldInfo field = boost.Code?.GetType("VoxelBoost.SightHelper")?.GetField("_drawing", Any);
		if (field is { IsStatic: true } && field.FieldType == typeof(VoxelRenderer))
			_ahead = field;
		Mod.Logger.Info($"VoxelBoost {boost.Version} found{(_ahead == null ? ", but it has changed: mirrors may slow it down" : "")}");
	}

	private static void Fail(Exception fault)
	{
		if (_failed)
			return;
		_failed = true;
		_live = null;
		ModContent.GetInstance<Terraria3DVR>().Logger.Error("Mirrors are off until the mods are reloaded", fault);
		Main.NewText("The mirror had an error and was turned off. client.log says what it was.", Color.OrangeRed);
	}

	// The rear camera leaves the player out. A mirror is for nothing else.
	private static void OnScene(OrigScene orig, VoxelRenderer self, VoxelWorld world, ref FrameView view, float aspect)
	{
		if (Drawing)
			view.Self = _self;
		orig(self, world, ref view, aspect);
	}

	// The camera is behind the glass, often inside a wall, where nothing is in sight. Look from in front of it instead.
	private static void OnSearch(OrigSearch orig, VisibilitySearch self, VoxelWorld world, int x, int y, int z)
	{
		if (Drawing && _live is { } pane)
		{
			Vector3 front = pane.Middle + pane.Out * 0.4f;
			(x, y, z) = ((int)MathF.Floor(front.X), (int)MathF.Floor(front.Y), (int)MathF.Floor(front.Z));
		}
		orig(self, world, x, y, z);
	}

	// ---- drawing them ----

	private static void OnEntities(OrigEntities orig, EntityRenderer self, Mobs mobs, Shots shots, PlayerBody.Pose body, VoxelWorld world, Vector3 eye, Vector3 hand,
		Matrix view, Matrix projection, Vector3 diffuse, Vector3 fogColour, float fogStart, float fogEnd)
	{
		orig(self, mobs, shots, body, world, eye, hand, view, projection, diffuse, fogColour, fogStart, fogEnd);
		if (Drawing || _failed || Panes.Count == 0 || VoxelSystem.Game?.World != world)
			return;
		GraphicsDevice device = Main.instance.GraphicsDevice;
		IndexBuffer indices = device.Indices;
		SamplerState sampler = device.SamplerStates[0];
		try
		{
			_effect ??= new BasicEffect(device);
			_effect.View = view;
			_effect.Projection = projection;
			_effect.FogEnabled = true;
			_effect.FogColor = fogColour;
			_effect.FogStart = fogStart;
			_effect.FogEnd = fogEnd;
			device.BlendState = BlendState.Opaque;
			device.DepthStencilState = DepthStencilState.Default;
			device.RasterizerState = RasterizerState.CullNone;
			device.SamplerStates[0] = SamplerState.LinearClamp;
			foreach (Pane pane in Panes)
				if (Vector3.DistanceSquared(pane.Middle, eye) < 80f * 80f)
					Draw(device, pane, eye, Vector3.Max(diffuse, new Vector3(0.25f)));
		}
		catch (Exception fault)
		{
			Fail(fault);
		}
		finally
		{
			device.SamplerStates[0] = sampler;
			device.Indices = indices;
			device.BlendState = BlendState.Opaque;
			device.DepthStencilState = DepthStencilState.Default;
			device.RasterizerState = RasterizerState.CullCounterClockwise;
		}
	}

	public static void Draw(GraphicsDevice device, in Pane pane, Vector3 eye, Vector3 light) =>
		Draw(device, _effect, pane, eye, light, _live == pane ? _picture : null);

	// Everything else to do with a mirror is worked out by now, so this can be checked outside the game.
	public static void Draw(GraphicsDevice device, BasicEffect effect, in Pane pane, Vector3 eye, Vector3 light, Texture2D picture)
	{
		// x across as seen from the front, y up, z out of the glass.
		Vector3 x = -pane.Across, at = pane.Middle - eye;
		effect.World = new Matrix(x.X, x.Y, x.Z, 0f, 0f, 1f, 0f, 0f, pane.Out.X, pane.Out.Y, pane.Out.Z, 0f, at.X, at.Y, at.Z, 1f);

		const float w = Pane.Wide * 0.5f, h = Pane.Tall * 0.5f, rim = 0.12f;
		Color wood = new(126, 84, 50), dark = new(84, 56, 36);
		_corners = 0;
		Box(new Vector3(-w, -h, -0.08f), new Vector3(w, h, -0.01f), dark);
		Box(new Vector3(-w - rim, -h - 0.05f, -0.08f), new Vector3(-w, h + rim, 0.05f), wood);
		Box(new Vector3(w, -h - 0.05f, -0.08f), new Vector3(w + rim, h + rim, 0.05f), wood);
		Box(new Vector3(-w, h, -0.08f), new Vector3(w, h + rim, 0.05f), wood);
		Box(new Vector3(-w, -h - 0.05f, -0.08f), new Vector3(w, -h, 0.05f), wood);
		effect.TextureEnabled = false;
		effect.VertexColorEnabled = true;
		effect.DiffuseColor = light;
		effect.CurrentTechnique.Passes[0].Apply();
		device.DrawUserPrimitives(PrimitiveType.TriangleList, Frame, 0, _corners / 3);

		// The picture was seen from behind, so its right is this side's left.
		Set(0, -w, h, 1f, 0f); Set(1, w, h, 0f, 0f); Set(2, w, -h, 0f, 1f);
		Set(3, -w, h, 1f, 0f); Set(4, w, -h, 0f, 1f); Set(5, -w, -h, 1f, 1f);
		effect.VertexColorEnabled = false;
		effect.TextureEnabled = picture != null;
		effect.Texture = picture;
		bool fog = effect.FogEnabled;
		effect.FogEnabled = fog && picture == null; // what's in it has its own
		effect.DiffuseColor = picture != null ? new Vector3(0.97f, 0.98f, 0.98f) : new Vector3(0.55f, 0.63f, 0.70f) * light;
		effect.CurrentTechnique.Passes[0].Apply();
		device.DrawUserPrimitives(PrimitiveType.TriangleList, Glass, 0, 2);
		effect.Texture = null;
		effect.TextureEnabled = false;
		effect.FogEnabled = fog;

		static void Set(int i, float px, float py, float u, float v) => Glass[i] = new VertexPositionTexture(new Vector3(px, py, 0f), new Vector2(u, v));
	}

	private static void Box(Vector3 low, Vector3 high, Color colour)
	{
		Vector3 middle = (low + high) * 0.5f, half = (high - low) * 0.5f;
		Face(Vector3.Up, Vector3.Right, Vector3.Backward, 1f);
		Face(Vector3.Down, Vector3.Right, Vector3.Backward, 0.55f);
		Face(Vector3.Right, Vector3.Up, Vector3.Backward, 0.75f);
		Face(Vector3.Left, Vector3.Up, Vector3.Backward, 0.75f);
		Face(Vector3.Backward, Vector3.Up, Vector3.Right, 0.9f);
		Face(Vector3.Forward, Vector3.Up, Vector3.Right, 0.7f);

		void Face(Vector3 out_, Vector3 a, Vector3 b, float light)
		{
			Color lit = new(colour.ToVector3() * light);
			Vector3 o = middle + out_ * half, p = a * half, q = b * half;
			Add(o - p - q, lit); Add(o + p - q, lit); Add(o + p + q, lit);
			Add(o - p - q, lit); Add(o + p + q, lit); Add(o - p + q, lit);
		}
		static void Add(Vector3 at, Color colour) => Frame[_corners++] = new VertexPositionColor(at, colour);
	}
}
