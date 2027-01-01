using System;
using System.Diagnostics;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using MonoMod.Cil;
using Terraria;
using Terraria.GameContent;
using Terraria.GameInput;
using Terraria.ID;
using Terraria.ModLoader;
using TerraVoxel.Core;
using TerraVoxel.Physics;
using TerraVoxel.Rendering;
using TerraVoxel.World;

namespace Terraria3DVR;

// The controllers as hands in the game: aiming, swinging, walking, buttons, menus, and drawing them.
[Autoload(Side = ModSide.Client)]
public sealed class Hands : ModSystem
{
	private const int Left = 0, Right = 1;
	private const float Reach = 60f;

	private delegate MouseState OrigMouse();
	private delegate bool OrigCast(VoxelWorld world, Vector3 origin, Vector3 direction, float maxDistance, out RaycastHit hit, bool[] stops, bool doors);
	private delegate void OrigMove(PlayerController self, VoxelWorld world, ref MoveInput input, float dt);
	private delegate void OrigHeld(HeldItemRenderer self, BasicEffect effect, int itemType, float aspect, ref HeldMotion motion, HeldHold hold);

	private static readonly Matrix[] Place = new Matrix[2]; // turned as in the game, positioned from the player's eyes
	private static readonly bool[] Seen = new bool[2];
	private static Controllers _controllers;
	private static float _blocksPerMetre = 1.5f, _walkYaw, _swingLeft, _scrollIn;
	private static bool _menu, _snapped, _picked, _swinging;

	// What the game should think the player's eyes are looking at.
	private static bool _aiming;
	private static Vector3 _look, _from, _way, _steady;

	private static readonly ToolSwing Tool = new();
	private static readonly BowString Bow = new();
	private static HeldHold _hold;          // how the game holds the item in hand
	private static int _holdOf, _strikes = 2;
	private static bool _swingAllowed, _pullBows, _headShots, _swung;
	private static Vector3? _blade;
	private static float _seconds;
	private static float _loosing, _sinceShot = 10f, _power = 1f, _powerLeft, _buzzed;
	private static Vector3 _loosedWay;      // in the room
	private static Matrix _bowPlace, _itemToEye;

	// The left hand in the world, for things thrown from it.
	public static Vector3? LeftHand(Vector3 playerEye) => _controllers != null && Seen[Left] ? playerEye + Place[Left].Translation : null;
	private static int _wheel, _lastAnimation;
	private static Vector2? _pointer;       // on the window, while pointing at the panel
	private static Point _realMouse;
	private static double _mouseUntil;
	private static readonly Stopwatch Clock = Stopwatch.StartNew();
	private static Vector3? _muzzle;        // the hand in the world, for shots to leave from
	private static Matrix _toEye;           // from beside the player's eyes to the eye being drawn
	private static BasicEffect _effect;
	private static readonly VertexPositionColor[] Corners = new VertexPositionColor[36 * 8];
	private static int _corners;

	// How hard a hand-drawn arrow hits, while one is being shot.
	public static float? ShotPower => _loosing > 0f || _powerLeft > 0f ? _power : null;

	private static bool BowInHand => Seen[Left] && _hold == HeldHold.Bow && Main.LocalPlayer.HeldItem.type == _holdOf;

	public static bool Holding(VRButton button) => _controllers != null && !_menu && _controllers.Down(button);

	public static Vector3 BuildFrom(Vector3 usual) => _aiming ? _from : usual;

	public static Vector3 BuildWay(Vector3 usual) => _aiming ? _way : usual;

	public static void Buzz(int hand) => _controllers?.Buzz(hand, 0.04f, 0.4f);

	public static bool Active => _controllers != null && Seen[Right];

	public override void Load()
	{
		if (Main.dedServ)
			return;
		MonoModHooks.Add(typeof(Mouse).GetMethod("GetState", BindingFlags.Public | BindingFlags.Static), (Func<OrigMouse, MouseState>)OnMouse);
		MonoModHooks.Add(StereoSystem.Find(typeof(PlayerController), "Update"), OnMove);
		MonoModHooks.Add(StereoSystem.Find(typeof(HeldItemRenderer), "Draw"), OnHeld);
		MonoModHooks.Modify(StereoSystem.Find(typeof(HeldItemRenderer), "Draw"), CameraEdits.HeldPlace);
		MonoModHooks.Modify(StereoSystem.Find(typeof(VoxelGame), "RunCombat"), CameraEdits.ShotStart);
		MonoModHooks.Modify(StereoSystem.Find(typeof(VoxelGame), "SwingAt"), CameraEdits.BladeAim);
		MonoModHooks.Add(StereoSystem.Find(typeof(VoxelRaycast), "Cast"), OnCast);
		On_PlayerInput.KeyboardInput += OnKeys;
	}

	public override void Unload()
	{
		Stop();
		Arrows.Clear();
		BasicEffect effect = _effect;
		_effect = null;
		if (effect != null)
			Main.QueueMainThreadAction(effect.Dispose);
	}

	public static void Start(Controllers controllers)
	{
		Stop();
		_controllers = controllers;
	}

	public static void Stop()
	{
		_controllers = null;
		System.Array.Clear(Controllers.Busy);
		Seen[Left] = Seen[Right] = false;
		_pointer = null;
		_muzzle = null;
		_blade = null;
		_swinging = _aiming = _swung = false;
		_swingLeft = _loosing = _powerLeft = 0f;
		Tool.Reset();
		Bow.Reset();
	}

	// Once a frame, whether or not the world is showing. Returns how far the stick turned the body.
	public static float Frame(Headset headset, bool menu, float seconds, VRConfig config)
	{
		if (_controllers == null)
			return 0f;
		_menu = menu;
		_blocksPerMetre = config.BlocksPerMetre;
		_seconds = seconds;
		_strikes = config.HitsPerSwing;
		_swingAllowed = config.SwingToAttack;
		_pullBows = config.PullBackBows;
		_headShots = config.SwordShotsFollowHead;
		Point(headset, config);
		return Stick(seconds, config);
	}

	// Works out where the hands are and what the right one is aimed at. The game then faces from the player's eyes to
	// that very spot, so everything it does (shots, mining, placing, hooks) goes where the hand points.
	public static bool Aim(VoxelGame game, Headset headset, Vector3 centre, Vector3 playerEye, float bodyYaw, out Vector3 aimed)
	{
		aimed = default;
		if (_controllers == null)
			return false;
		_walkYaw = bodyYaw + HeadMath.Yaw(headset.Head);
		for (int hand = 0; hand < 2; hand++)
		{
			Seen[hand] = _controllers.Hands[hand].Tracked;
			if (Seen[hand])
				Place[hand] = HandMath.InGame(_controllers.Hands[hand].Place, headset.Head, centre, bodyYaw, _blocksPerMetre);
		}
		// Other players see your arms where your hands are.
		ArmSync.Mine(Seen[Left] ? playerEye + Place[Left].Translation - game.Player.Position : null,
			Seen[Right] ? playerEye + Place[Right].Translation - game.Player.Position : null,
			Vector3.Normalize(HeadMath.Look(headset.Head, bodyYaw)));
		if (!Seen[Right])
		{
			_muzzle = null;
			_blade = null;
			_aiming = false;
			return false;
		}

		Matrix body = Matrix.CreateRotationY(-bodyYaw);
		Item item = Main.LocalPlayer.HeldItem;
		int hand_ = Right;
		Vector3 way = Vector3.Normalize(Place[Right].Forward);
		Shoot(body, ref hand_, ref way);
		way = _steady = BuildTools.On ? BuildTools.Steady(_steady, way, _seconds) : way;
		Vector3 from = playerEye + Place[hand_].Translation;
		_muzzle = from + way * 0.3f;

		bool struck = Swing(game, item, from, way, body);
		_blade = null;
		if (LooksToAim(item))
		{
			// A sweeping blade points anywhere by the time its shot leaves, but the head stays on the target. What the
			// blade itself cuts still goes by the blade.
			_blade = Vector3.Normalize(from + way * (0.45f * _blocksPerMetre) - playerEye);
			from = playerEye + HeadMath.Lean(headset.Head, centre, bodyYaw, _blocksPerMetre);
			way = Vector3.Normalize(HeadMath.Look(headset.Head, bodyYaw));
			aimed = from + way * MathF.Max(Along(game, from, way), 0.4f);
		}
		else if (Tool.Striking)
			aimed = Tool.Spot;
		else if (_swinging && !Stabs.Spear(item))
			aimed = from + way * (0.45f * _blocksPerMetre); // a sword goes where the blade is
		else
			aimed = from + way * MathF.Max(Along(game, from, way), 0.4f);
		if (struck)
			_controllers.Buzz(Right, 0.05f, 0.8f);

		Vector3 look = aimed - playerEye;
		if (look.LengthSquared() < 0.01f)
			look = way;
		(float yaw, float pitch) = HandMath.Angles(Vector3.Normalize(look));
		game.Player.Yaw = MathHelper.WrapAngle(yaw);
		game.Player.Pitch = Math.Clamp(pitch, -1.56f, 1.56f);
		_from = from;
		_way = way;
		_look = game.Player.LookDirection;
		_aiming = true;
		return true;
	}

	// How far along the hand's line the first thing is.
	private static float Along(VoxelGame game, Vector3 from, Vector3 way)
	{
		float far = VoxelRaycast.Cast(game.World, from, way, Reach, out RaycastHit block) ? block.Distance : Reach;
		if (game.World.TryFindObject(from, way, MathF.Min(far, 12f), out _, out float thing))
			far = MathF.Min(far, thing);
		if (game.Mobs.RayHit(from, way, far, out _, out float mob))
			far = MathF.Min(far, mob);
		return far;
	}

	// The game picks a block by looking from the player's eyes, which can catch the edge of a nearer one. When it does,
	// give it the block the hand is really on.
	private static bool OnCast(OrigCast orig, VoxelWorld world, Vector3 origin, Vector3 direction, float maxDistance, out RaycastHit hit, bool[] stops, bool doors)
	{
		if (!_aiming || Vector3.DistanceSquared(direction, _look) > 1e-10f || _controllers == null || VoxelSystem.Game is not { } game || game.World != world || origin != game.Player.EyePosition)
			return orig(world, origin, direction, maxDistance, out hit, stops, doors);

		if (Tool.Striking)
		{
			if (!Tool.OnBlock)
				return orig(world, origin, direction, maxDistance, out hit, stops, doors);
			hit = Tool.Block;
			hit.Distance = Vector3.Distance(origin, Tool.Spot);
			return (stops ?? Blocks.Targetable)[world.GetBlock(hit.X, hit.Y, hit.Z)] && hit.Distance <= maxDistance + 1f;
		}

		if (!orig(world, _from, _way, maxDistance + 2f, out hit, stops, doors))
			return false;
		hit.Distance = Vector3.Distance(origin, _from + _way * hit.Distance);
		if (hit.Distance <= maxDistance)
			return true;
		hit = default;
		return false;
	}

	// The bow goes in the left hand, and the right one pulls the string.
	private static void Shoot(Matrix body, ref int hand, ref Vector3 way)
	{
		Player player = Main.LocalPlayer;
		_sinceShot += _seconds;
		_powerLeft -= _seconds;
		if (!BowInHand || _menu)
		{
			Bow.Reset();
			_loosing = 0f;
			return;
		}

		Matrix bow = _controllers.Hands[Left].Place, right = _controllers.Hands[Right].Place;
		if (Bow.Update(bow, right, _controllers.Down(VRButton.Attack)) is { } pull && player.HasAmmo(player.HeldItem))
		{
			_loosedWay = Bow.Way;
			_loosing = 0.7f; // time for the bow to be ready
			_power = BowString.Power(pull, _sinceShot, player.HeldItem.useAnimation / 60f);
			_controllers.Buzz(Left, 0.06f, 0.4f + 0.6f * pull);
			_controllers.Buzz(Right, 0.03f, 0.3f);
		}
		_loosing -= _seconds;

		Vector3 room = Bow.Drawing ? Bow.Way : _loosing > 0f ? _loosedWay : Vector3.Normalize(bow.Forward);
		if (Bow.Drawing && MathF.Abs(Bow.Pull - _buzzed) > 0.1f)
		{
			_buzzed = Bow.Pull;
			_controllers.Buzz(Right, 0.015f, 0.1f + 0.4f * Bow.Pull);
		}
		hand = Left;
		way = Vector3.Normalize(Vector3.TransformNormal(room, body));
		_bowPlace = BowString.Turn(Place[Left], way);
	}

	// Called when the game starts using an item.
	private static void Used()
	{
		if (_loosing > 0f)
		{
			_loosing = 0f;
			_powerLeft = 0.1f; // the arrow itself can come a moment later
		}
		_sinceShot = 0f;
	}

	private static bool Swing(VoxelGame game, Item item, Vector3 from, Vector3 way, Matrix body)
	{
		_swingLeft -= _seconds;
		TrackedHand hand = _controllers.Hands[Right];
		float speed = HandMath.TipSpeed(hand);
		bool spear = Stabs.Spear(item) && !Stabs.Lance(item);
		bool tool = item is { IsAir: false } && (item.pick > 0 || item.axe > 0 || item.hammer > 0);
		if (!_swingAllowed || _menu || !(spear || Swings(item)) || Main.LocalPlayer.dead)
		{
			Tool.Reset();
			_swingLeft = 0f;
			_swinging = false;
			return false;
		}
		if (tool)
		{
			_swinging = false;
			if (_controllers.Down(VRButton.Attack)) // the trigger is for steady digging
			{
				Tool.Reset();
				return false;
			}
			Rectangle frame = Frame(item.type);
			Vector3 velocity = Vector3.TransformNormal(HandMath.TipVelocity(hand), body) * _blocksPerMetre;
			return Tool.Update(game, from, way, HandMath.SwungLength(frame.Width, frame.Height), velocity, speed, _blocksPerMetre, _strikes, _seconds);
		}

		Tool.Reset();
		if (spear ? HandMath.PushSpeed(hand) > HandMath.StabSpeed : speed > HandMath.SwingSpeed)
			_swingLeft = 0.15f; // long enough for the game to notice
		_swinging = _swingLeft > 0f;
		return false;
	}

	private static Rectangle Frame(int type)
	{
		Texture2D picture = TextureAssets.Item[type].Value;
		return Main.itemAnimations[type]?.GetFrame(picture) ?? picture.Bounds;
	}

	// Whether the game should think the attack button is down.
	private static bool Attacking
	{
		get
		{
			if (_menu)
				return _controllers.Down(VRButton.Attack);
			if (_loosing > 0f)
				return true;
			if (Bow.Drawing || (_pullBows && BowInHand && !BuildTools.On))
				return false;
			return _controllers.Down(VRButton.Attack) || _swinging || Tool.Striking;
		}
	}

	private static void Point(Headset headset, VRConfig config)
	{
		_pointer = null;
		TrackedHand hand = _controllers.Hands[Right];
		if (!_menu || !hand.Tracked)
			return;
		PresentationParameters window = Main.instance.GraphicsDevice.PresentationParameters;
		float height = config.PanelWidth * window.BackBufferHeight / window.BackBufferWidth;
		if (HandMath.OnPanel(hand.Place, headset.Panel.Place.Place(config.PanelDistance), config.PanelWidth, height, out Vector2 at))
			_pointer = new Vector2(at.X * (window.BackBufferWidth - 1), at.Y * (window.BackBufferHeight - 1));
	}

	// While a sword that shoots is being swung, until the game's own swing is over. Not in between, so that chests,
	// doors and hooks still go by the hand. The trigger always aims with the hand.
	private static bool LooksToAim(Item item)
	{
		if (_swinging)
			_swung = true;
		else if (Main.LocalPlayer.itemAnimation <= 0)
			_swung = false;
		return _headShots && _swung && ShootsOnSwing(item) && !_controllers.Down(VRButton.Attack) && !BuildTools.On;
	}

	public static bool ShootsOnSwing(Item item)
		=> Swings(item) && item.useStyle == ItemUseStyleID.Swing && item.pick <= 0 && item.axe <= 0 && item.hammer <= 0 && item.shoot > ProjectileID.None;

	// Which way the blade hits things, when its shots are going somewhere else.
	public static Vector3 BladeWay(Vector3 usual) => Active && _blade is { } blade ? blade : usual;

	// Where the blade in the hand is and which way it points.
	public static bool Blade(out Vector3 hand, out Vector3 way)
	{
		hand = _from;
		way = _way;
		return Active && _aiming;
	}

	private static bool Swings(Item item)
	{
		if (item == null || item.IsAir || item.createTile >= 0 || item.createWall >= 0)
			return false;
		bool tool = item.pick > 0 || item.axe > 0 || item.hammer > 0;
		return tool || (item.damage > 0 && item.useStyle is ItemUseStyleID.Swing or ItemUseStyleID.Thrust or ItemUseStyleID.Rapier);
	}

	private static float Stick(float seconds, VRConfig config)
	{
		Vector2 stick = _controllers.Turn;
		bool sideways = MathF.Abs(stick.X) > MathF.Abs(stick.Y);

		if (_menu)
		{
			// Scrolling lists, faster the further it's pushed.
			_scrollIn += MathF.Abs(stick.Y) > 0.4f && !sideways ? stick.Y * 10f * seconds : -_scrollIn;
			int steps = (int)_scrollIn;
			_scrollIn -= steps;
			_wheel += steps * 120;
			_snapped = _picked = true; // let go before it does anything else
			return 0f;
		}

		if (MathF.Abs(stick.Y) < 0.35f)
			_picked = false;
		else if (MathF.Abs(stick.Y) > 0.75f && !sideways && !_picked)
		{
			_picked = true;
			_wheel += stick.Y > 0f ? 120 : -120;
		}

		if (config.SmoothTurning)
			return sideways && MathF.Abs(stick.X) > 0.2f ? stick.X * MathHelper.ToRadians(130f) * seconds : 0f;
		if (MathF.Abs(stick.X) < 0.35f)
			_snapped = false;
		else if (MathF.Abs(stick.X) > 0.75f && sideways && !_snapped)
		{
			_snapped = true;
			return MathF.Sign(stick.X) * MathHelper.ToRadians(config.TurnDegrees);
		}
		return 0f;
	}

	// Everything that asks about the mouse asks here, so the hand works in every menu, including other mods'.
	private static MouseState OnMouse(OrigMouse orig)
	{
		MouseState mouse = orig();
		if (_controllers == null)
			return mouse;

		int x = mouse.X, y = mouse.Y;
		if (_pointer is { } at)
		{
			double now = Clock.Elapsed.TotalSeconds;
			if (Math.Abs(x - _realMouse.X) + Math.Abs(y - _realMouse.Y) > 3)
			{
				_realMouse = new Point(x, y);
				_mouseUntil = now + 2.0; // the real mouse takes over while it's moving
			}
			if (now > _mouseUntil || _controllers.Down(VRButton.Attack))
			{
				x = (int)at.X;
				y = (int)at.Y;
			}
		}
		else
		{
			_realMouse = new Point(x, y);
		}

		if (_menu && _pointer == null) // pointing past the menu shouldn't click whatever the real mouse was over
			return new MouseState(x, y, mouse.ScrollWheelValue + _wheel, mouse.LeftButton, mouse.MiddleButton, mouse.RightButton, mouse.XButton1, mouse.XButton2);

		bool left = Attacking, right = _controllers.Down(VRButton.Use);
		return new MouseState(x, y, mouse.ScrollWheelValue + _wheel,
			left ? ButtonState.Pressed : mouse.LeftButton, mouse.MiddleButton,
			right ? ButtonState.Pressed : mouse.RightButton, mouse.XButton1, mouse.XButton2);
	}

	// The buttons, put in alongside the keyboard so the game can't tell them apart.
	private static bool OnKeys(On_PlayerInput.orig_KeyboardInput orig)
	{
		bool any = orig();
		if (_controllers == null || Main.gameMenu || !Main.instance.IsActive || Main.drawingPlayerChat || Main.editSign || Main.editChest)
			return any;

		TriggersSet keys = PlayerInput.Triggers.Current;
		BuildTools.Tick(_controllers, _menu);
		bool building = BuildTools.On;
		keys.Inventory |= _controllers.Down(VRButton.Inventory);
		keys.MapFull |= BuildTools.Ready ? BuildTools.MapPressed(_menu) : _controllers.Down(VRButton.Map);
		if (!_menu)
		{
			Vector2 walk = _controllers.Move;
			keys.Up |= walk.Y > 0.3f;
			keys.Down |= walk.Y < -0.3f;
			keys.Left |= walk.X < -0.3f;
			keys.Right |= walk.X > 0.3f;
			keys.Jump |= _controllers.Down(VRButton.Jump);
			keys.QuickHeal |= !building && _controllers.Down(VRButton.Heal);
			keys.Grapple |= !building && _controllers.Down(VRButton.Grapple);
			keys.QuickMount |= !building && _controllers.Down(VRButton.Mount);
			Press(keys, "TerraVoxel/Crouch", _controllers.Down(VRButton.Crouch));
			Press(keys, "TerraVoxel/Dash", !building && _controllers.Down(VRButton.Dash));
		}

		int animation = Main.LocalPlayer.itemAnimation;
		if (animation > _lastAnimation && Seen[Right])
		{
			Used();
			if (!Tool.Striking)
				_controllers.Buzz(BowInHand ? Left : Right, 0.04f, _swinging ? 0.7f : 0.35f);
		}
		_lastAnimation = animation;
		return any;
	}

	private static void Press(TriggersSet keys, string name, bool down)
	{
		if (down && keys.KeyStatus.ContainsKey(name))
			keys.KeyStatus[name] = true;
	}

	// Walking goes where the head faces, at the speed the stick is pushed.
	private static void OnMove(OrigMove orig, PlayerController self, VoxelWorld world, ref MoveInput input, float dt)
	{
		if (!Active || VoxelSystem.Game?.Player != self)
		{
			orig(self, world, ref input, dt);
			return;
		}
		MoveInput turned = input;
		Vector2 walk = new(input.Strafe, input.Forward), stick = _controllers.Move;
		if (walk != Vector2.Zero && stick.Length() > 0.3f && !Main.LocalPlayer.confused)
			walk = stick.Length() > 1f ? Vector2.Normalize(stick) : stick;
		walk = HandMath.WalkFrom(walk, _walkYaw, self.Yaw);
		turned.Strafe = walk.X;
		turned.Forward = walk.Y;
		orig(self, world, ref turned, dt);
	}

	public static void BeginEye(HeadMath.EyeView eye) => _toEye = Matrix.CreateTranslation(-eye.Offset) * eye.View;

	public static Vector3 ShotFrom(Vector3 usual) => Active && _muzzle is { } hand ? hand : usual;

	// Puts the held item in the hand instead of the corner of the view.
	public static Matrix ItemPlace(Matrix usual, int type, HeldHold hold)
	{
		if (!StereoSystem.DrawingHeadsetEye || !Active)
			return usual;
		_hold = hold;
		_holdOf = type;
		Rectangle frame = Frame(type);
		Tweaks.Grip grip = Tweaks.GripOf(type);
		return _itemToEye = hold switch
		{
			_ when Stabs.Spear(Main.LocalPlayer.HeldItem) && Main.LocalPlayer.HeldItem.type == type => HandMath.HoldSpear(frame.Width, frame.Height, _blocksPerMetre) * Place[Right],
			HeldHold.Aimed => HandMath.HoldItem(hold, frame.Width, frame.Height, _blocksPerMetre, grip?.Gun) * Tweaks.Kick(_blocksPerMetre) * Place[Right],
			HeldHold.Bow => HandMath.HoldItem(hold, frame.Width, frame.Height, _blocksPerMetre, grip?.Bow) * (BowInHand ? _bowPlace : Place[Right]),
			_ => HandMath.HoldItem(hold, frame.Width, frame.Height, _blocksPerMetre) * Place[Right],
		} * _toEye;
	}

	private static void OnHeld(OrigHeld orig, HeldItemRenderer self, BasicEffect effect, int itemType, float aspect, ref HeldMotion motion, HeldHold hold)
	{
		if (Mirrors.Drawing)
			return; // nothing is held in front of a mirror's camera
		orig(self, effect, itemType, aspect, ref motion, hold);
		if (!StereoSystem.DrawingHeadsetEye || _controllers == null)
			return;

		Player player = Main.LocalPlayer;
		if (player.dead || player.ghost)
			return;
		GraphicsDevice device = Main.instance.GraphicsDevice;
		_effect ??= new BasicEffect(device) { VertexColorEnabled = true, View = Matrix.Identity };
		_effect.DiffuseColor = effect.DiffuseColor; // the light where the player is standing
		_effect.Projection = StereoSystem.NearLens;
		device.BlendState = BlendState.Opaque;
		device.DepthStencilState = DepthStencilState.Default;
		device.RasterizerState = RasterizerState.CullNone;
		for (int hand = 0; hand < 2; hand++)
		{
			if (!Seen[hand])
				continue;
			VertexPositionColor[] arm = Tweaks.Arm(player, hand);
			if (arm == null)
				Build(hand == Left ? -1f : 1f, player.skinColor, player.shirtColor);
			Matrix pose = hand == Left && itemType > 0 && BowInHand ? BowArm * _bowPlace : Place[hand];
			_effect.World = Matrix.CreateScale(_blocksPerMetre) * pose * _toEye;
			_effect.CurrentTechnique.Passes[0].Apply();
			if (arm != null)
				device.DrawUserPrimitives(PrimitiveType.TriangleList, arm, 0, arm.Length / 3);
			else
				device.DrawUserPrimitives(PrimitiveType.TriangleList, Corners, 0, _corners / 3);
		}
		if (itemType > 0 && hold == HeldHold.Aimed && Seen[Right])
			Tweaks.Fired(itemType, _itemToEye, DrawFlash);
		if (itemType > 0 && BowInHand && Seen[Right])
			DrawArrow(device, player, itemType);
	}

	private static void DrawFlash(VertexPositionColor[] made, bool bright)
	{
		if (made.Length == 0)
			return;
		Vector3 light = _effect.DiffuseColor;
		if (bright)
			_effect.DiffuseColor = Vector3.One;
		_effect.World = Matrix.Identity;
		_effect.CurrentTechnique.Passes[0].Apply();
		Main.instance.GraphicsDevice.DrawUserPrimitives(PrimitiveType.TriangleList, made, 0, made.Length / 3);
		_effect.DiffuseColor = light;
	}

	private static void DrawArrow(GraphicsDevice device, Player player, int bow)
	{
		Item ammo = player.ChooseAmmo(player.HeldItem);
		if (ammo is { IsAir: false, shoot: > 0 } && (_loosing <= 0f || Bow.Drawing))
		{
			VertexPositionColor[] arrow = Arrows.Of(ammo.shoot);
			if (arrow.Length > 0)
			{
				// On the string while drawing, otherwise ready in the hand.
				Matrix place = Bow.Drawing ? BowString.Turn(Place[Right], _bowPlace.Forward) : Place[Right];
				_effect.World = Matrix.CreateScale(_blocksPerMetre) * place * _toEye;
				_effect.CurrentTechnique.Passes[0].Apply();
				device.DrawUserPrimitives(PrimitiveType.TriangleList, arrow, 0, arrow.Length / 3);
			}
		}
		if (!Bow.Drawing)
			return;

		// The string, from both ends of the bow to the hand.
		Rectangle frame = Frame(bow);
		float pixels = MathF.Max(MathF.Max(frame.Width, frame.Height), 28f);
		Matrix item = HandMath.HoldItem(HeldHold.Bow, frame.Width, frame.Height, _blocksPerMetre, Tweaks.GripOf(bow)?.Bow) * _bowPlace;
		_corners = 0;
		Box(new Vector3(0f, 0f, -0.5f), Vector3.One, new Color(225, 220, 205));
		for (int end = -1; end <= 1; end += 2)
		{
			Vector3 tip = Vector3.Transform(new Vector3(-frame.Width * 0.38f, end * frame.Height * 0.44f, 0f) / pixels, item), to = Place[Right].Translation - tip;
			float length = to.Length();
			if (length < 0.01f)
				continue;
			_effect.World = Matrix.CreateScale(0.012f, 0.012f, length) * Matrix.CreateWorld(tip, to / length, MathF.Abs(to.Y) > length * 0.95f ? Vector3.Right : Vector3.Up) * _toEye;
			_effect.CurrentTechnique.Passes[0].Apply();
			device.DrawUserPrimitives(PrimitiveType.TriangleList, Corners, 0, _corners / 3);
		}
	}

	// Under the arrow with the elbow down, so the arrow rests on the hand instead of running through the arm.
	private static Matrix BowArm
	{
		get
		{
			Vector3 fist = new Vector3(0f, 0f, HandMath.HandBack) * _blocksPerMetre;
			return Matrix.CreateTranslation(-fist) * Matrix.CreateRotationX(0.75f) * Matrix.CreateTranslation(0f, -0.062f * _blocksPerMetre, 0f);
		}
	}

	// A blocky fist and sleeve in the player's own colours, in metres.
	private static void Build(float side, Color skin, Color sleeve)
	{
		_corners = 0;
		float back = HandMath.HandBack;
		Color knuckles = Color.Lerp(skin, Color.Black, 0.12f), cuff = Color.Lerp(sleeve, Color.White, 0.2f);
		Box(new Vector3(0f, 0f, back), new Vector3(0.075f, 0.085f, 0.085f), skin);
		Box(new Vector3(0f, -0.012f, back - 0.05f), new Vector3(0.071f, 0.055f, 0.022f), knuckles);
		Box(new Vector3(-side * 0.047f, 0.018f, back - 0.02f), new Vector3(0.03f, 0.028f, 0.055f), knuckles);
		Box(new Vector3(0f, -0.01f, back + 0.062f), new Vector3(0.082f, 0.082f, 0.035f), cuff);
		Box(new Vector3(0f, -0.015f, back + 0.172f), new Vector3(0.07f, 0.07f, 0.19f), sleeve);
	}

	private static void Box(Vector3 middle, Vector3 size, Color colour)
	{
		Vector3 half = size * 0.5f;
		Face(Vector3.Up, Vector3.Right, Vector3.Backward, 1f);
		Face(Vector3.Down, Vector3.Right, Vector3.Forward, 0.55f);
		Face(Vector3.Right, Vector3.Up, Vector3.Backward, 0.75f);
		Face(Vector3.Left, Vector3.Up, Vector3.Forward, 0.75f);
		Face(Vector3.Backward, Vector3.Up, Vector3.Left, 0.88f);
		Face(Vector3.Forward, Vector3.Up, Vector3.Right, 0.88f);

		void Face(Vector3 out_, Vector3 a, Vector3 b, float light)
		{
			Color lit = new(colour.ToVector3() * light);
			Vector3 o = middle + out_ * half, p = a * half, q = b * half;
			Add(o - p - q, lit); Add(o + p - q, lit); Add(o + p + q, lit);
			Add(o - p - q, lit); Add(o + p + q, lit); Add(o - p + q, lit);
		}
		static void Add(Vector3 at, Color colour) => Corners[_corners++] = new VertexPositionColor(at, colour);
	}
}
