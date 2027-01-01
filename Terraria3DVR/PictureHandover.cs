using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Xna.Framework.Graphics;
using Valve.VR;

namespace Terraria3DVR;

public enum PictureKind { None, Direct3D11, Vulkan }

// Giving finished pictures to SteamVR, which wants the graphics card's own idea of a picture and not Terraria's.
//
// Direct3D 11 is what Terraria runs on in Windows. There a picture can be handed over as it is.
//
// Vulkan is what it runs on with the VoxelVulkan mod. SteamVR then works on the game's own queue, which nothing else may
// use meanwhile, and it wants pictures made ready to be copied from. VoxelVulkan 0.3 has functions for both:
// Begin makes pictures ready and sends off everything drawn so far, and End puts them back so they can be drawn with again.
public static class PictureHandover
{
	private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

	private static readonly FieldInfo TextureField = typeof(Texture).GetField("texture", Hidden);
	private static readonly FieldInfo DeviceField = typeof(GraphicsDevice).GetField("GLDevice", Hidden);

	[DllImport("kernel32", CharSet = CharSet.Unicode, ExactSpelling = true)]
	private static extern IntPtr GetModuleHandleW(string name);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void GetSysRenderer(IntPtr device, IntPtr renderer);
	[UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Plain();
	[UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int OnTexture(IntPtr texture);
	[UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int About(IntPtr texture, out VRVulkanTextureData_t data);
	[UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Has([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
	[UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Wants([MarshalAs(UnmanagedType.LPUTF8Str)] string names);

	private static Plain _wait, _send, _done;
	private static OnTexture _prepare;
	private static About _about;
	private static Has _has;
	private static Wants _wants;
	private static readonly IntPtr[] Notes = new IntPtr[2]; // what SteamVR reads about a Vulkan picture, one for each eye

	public static PictureKind Kind { get; private set; }

	// Finds out what the game draws with. Throws with a message fit to show the player.
	public static void Find(GraphicsDevice device)
	{
		Kind = PictureKind.None;
		if (!OperatingSystem.IsWindows())
			throw new HeadsetException("VR only works on Windows.");
		IntPtr library = GetModuleHandleW("FNA3D.dll");
		if (TextureField == null || DeviceField == null || library == IntPtr.Zero)
			throw new HeadsetException("This version of tModLoader draws differently. The VR mod needs updating.");
		Find(device, library);
	}

	internal static void Find(GraphicsDevice device, IntPtr library)
	{
		switch (Renderer(library, (IntPtr)DeviceField.GetValue(device)))
		{
			case 2:
				Kind = PictureKind.Direct3D11;
				return;
			case 1:
				if (!(Get(library, "VrWait", out _wait) && Get(library, "VrPrepare", out _prepare) && Get(library, "VrSend", out _send) && Get(library, "VrPicture", out _about)
					&& Get(library, "VrDone", out _done) && Get(library, "VrHas", out _has) && Get(library, "VrWants", out _wants)))
					throw new HeadsetException("The game runs on Vulkan. VR needs VoxelVulkan 0.3 or later for that, or turn Vulkan off.");
				Kind = PictureKind.Vulkan;
				return;
			default:
				throw new HeadsetException("The game runs on neither Direct3D 11 nor Vulkan, and the headset needs one of them.");
		}
	}

	private static bool Get<T>(IntPtr library, string name, out T function) where T : Delegate
	{
		bool there = NativeLibrary.TryGetExport(library, "VoxelVulkan_" + name, out IntPtr at);
		function = there ? Marshal.GetDelegateForFunctionPointer<T>(at) : null;
		return there;
	}

	private static int Renderer(IntPtr library, IntPtr device)
	{
		if (!NativeLibrary.TryGetExport(library, "FNA3D_GetSysRendererEXT", out IntPtr ask))
			return -1;
		IntPtr answer = Marshal.AllocHGlobal(128);
		try
		{
			Marshal.Copy(new byte[128], 0, answer, 128);
			Marshal.WriteInt32(answer, 4, -1);
			Marshal.GetDelegateForFunctionPointer<GetSysRenderer>(ask)(device, answer);
			return Marshal.ReadInt32(answer, 4);
		}
		finally
		{
			Marshal.FreeHGlobal(answer);
		}
	}

	// SteamVR may look at the graphics card while it starts.
	public static void BeforeSteamVR() => Wait();

	// Before SteamVR does anything with the queue outside of Begin and End.
	public static void Wait()
	{
		if (Kind == PictureKind.Vulkan)
			_wait();
	}

	// What stands in the way now that SteamVR runs, or null. SteamVR needs parts of Vulkan that can only be switched on when
	// the game starts. The usual ones always are. If it wants others, they're noted down for the next start.
	public static string Trouble()
	{
		if (Kind != PictureKind.Vulkan)
			return null;
		_about(IntPtr.Zero, out VRVulkanTextureData_t card);

		ulong wanted = 0;
		OpenVR.System.GetOutputDevice(ref wanted, ETextureType.Vulkan, card.m_pInstance);
		if (wanted != 0 && (IntPtr)(long)wanted != card.m_pPhysicalDevice)
			return "The headset is on another graphics card than the game.";

		StringBuilder instance = new(4096), device = new(4096);
		OpenVR.Compositor.GetVulkanInstanceExtensionsRequired(instance, 4096);
		OpenVR.Compositor.GetVulkanDeviceExtensionsRequired(card.m_pPhysicalDevice, device, 4096);
		string[] missing = Missing(instance.ToString() + " " + device);
		if (missing.Length == 0)
			return null;
		string list = string.Join(' ', missing);
		Terraria.ModLoader.ModContent.GetInstance<Terraria3DVR>().Logger.Warn("SteamVR needs these for Vulkan, which are not on: " + list);
		_wants(list);
		return "SteamVR needs more of Vulkan switched on. That's set up now: restart the game once and try again. If this keeps coming up, client.log says what is missing.";
	}

	internal static string[] Missing(string names) => names.Split(new[] { ' ', '\0' }, StringSplitOptions.RemoveEmptyEntries).Distinct().Where(name => _has(name) == 0).ToArray();

	// Makes pictures ready to be handed over. Always follow with End, also when something went wrong.
	public static void Begin(params Texture2D[] pictures)
	{
		if (Kind != PictureKind.Vulkan)
			return;
		foreach (Texture2D picture in pictures)
			if (_prepare(Inner(picture)) == 0)
				throw new InvalidOperationException("The Vulkan driver didn't take the picture");
		_send();
	}

	// What SteamVR is given for a picture, between Begin and End. The slot is 0 or 1, for two that are in use at once.
	public static Texture_t Of(Texture2D picture, int slot)
	{
		Texture_t given = new() { eColorSpace = EColorSpace.Gamma };
		if (Kind != PictureKind.Vulkan)
		{
			// FNA3D's D3D11Texture starts with its ID3D11Resource pointer.
			IntPtr inner = Inner(picture);
			given.eType = ETextureType.DirectX;
			given.handle = inner == IntPtr.Zero ? IntPtr.Zero : Marshal.ReadIntPtr(inner);
			return given;
		}
		_about(Inner(picture), out VRVulkanTextureData_t data);
		if (Notes[slot] == IntPtr.Zero)
			Notes[slot] = Marshal.AllocHGlobal(Marshal.SizeOf<VRVulkanTextureData_t>());
		Marshal.StructureToPtr(data, Notes[slot], false);
		given.eType = ETextureType.Vulkan;
		given.handle = Notes[slot];
		return given;
	}

	public static void End()
	{
		if (Kind == PictureKind.Vulkan)
			_done();
	}

	private static IntPtr Inner(Texture2D picture) => (IntPtr)TextureField.GetValue(picture);
}
