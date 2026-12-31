using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Valve.VR;

namespace Terraria3DVR;

// The connection to SteamVR: where the head is, what the lenses need, and handing over finished pictures.
public sealed class Headset : IDisposable
{
	private readonly TrackedDevicePose_t[] _poses = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];
	private readonly TrackedDevicePose_t[] _later = Array.Empty<TrackedDevicePose_t>();
	private static IntPtr _library;
	private static bool _resolving;

	public Matrix Head { get; private set; } = Matrix.Identity;
	public bool Tracked { get; private set; }
	public Matrix[] EyeToHead { get; } = new Matrix[2];
	public Vector4[] Lens { get; } = new Vector4[2]; // left, right, top, bottom slopes
	public int EyeWidth { get; private set; }
	public int EyeHeight { get; private set; }
	public string Name { get; private set; }
	public bool Closing { get; private set; }
	public Panel Panel { get; }
	public Controllers Controllers { get; }
	public string ControlsFault { get; }

	// Throws with a message fit to show the player.
	public Headset(string libraryPath, string actionsPath)
	{
		LoadLibrary(libraryPath);

		if (!OpenVR.IsRuntimeInstalled())
			throw new HeadsetException("SteamVR isn't installed.");

		EVRInitError error = EVRInitError.None;
		OpenVR.Init(ref error, EVRApplicationType.VRApplication_Scene);
		if (error != EVRInitError.None)
			throw new HeadsetException("SteamVR wouldn't start: " + OpenVR.GetStringForHmdError(error));

		if (OpenVR.System == null || OpenVR.Compositor == null)
		{
			OpenVR.Shutdown();
			throw new HeadsetException("SteamVR started, but its display part didn't answer.");
		}

		uint width = 0, height = 0;
		OpenVR.System.GetRecommendedRenderTargetSize(ref width, ref height);
		EyeWidth = (int)width;
		EyeHeight = (int)height;
		ReadLenses();

		OpenVR.Compositor.SetTrackingSpace(ETrackingUniverseOrigin.TrackingUniverseStanding);
		Name = Text(ETrackedDeviceProperty.Prop_ManufacturerName_String) + " " + Text(ETrackedDeviceProperty.Prop_ModelNumber_String);
		try
		{
			Panel = new Panel();
		}
		catch
		{
			OpenVR.Shutdown();
			throw;
		}
		try
		{
			Controllers = new Controllers(actionsPath);
		}
		catch (HeadsetException fault)
		{
			ControlsFault = fault.Message; // still playable with the head and a keyboard
		}
	}

	private static void LoadLibrary(string path)
	{
		if (_library == IntPtr.Zero)
			_library = NativeLibrary.Load(path);
		if (_resolving)
			return;
		NativeLibrary.SetDllImportResolver(typeof(Headset).Assembly, (name, _, _) => name == "openvr_api" ? _library : IntPtr.Zero);
		_resolving = true;
	}

	private void ReadLenses()
	{
		for (int side = 0; side < 2; side++)
		{
			EVREye eye = (EVREye)side;
			float left = 0, right = 0, top = 0, bottom = 0;
			OpenVR.System.GetProjectionRaw(eye, ref left, ref right, ref top, ref bottom);
			Lens[side] = new Vector4(left, right, top, bottom);
			EyeToHead[side] = HeadMath.ToXna(OpenVR.System.GetEyeToHeadTransform(eye));
		}
	}

	// Waits for the headset's next frame, which is what keeps the game in step with it.
	public void WaitForFrame()
	{
		VREvent_t e = default;
		while (OpenVR.System.PollNextEvent(ref e, (uint)Marshal.SizeOf<VREvent_t>()))
		{
			switch ((EVREventType)e.eventType)
			{
				case EVREventType.VREvent_Quit:
					OpenVR.System.AcknowledgeQuit_Exiting();
					Closing = true;
					return;
				case EVREventType.VREvent_IpdChanged:
				case EVREventType.VREvent_LensDistortionChanged:
					ReadLenses();
					break;
			}
		}

		EVRCompositorError error = OpenVR.Compositor.WaitGetPoses(_poses, _later);
		TrackedDevicePose_t head = _poses[OpenVR.k_unTrackedDeviceIndex_Hmd];
		Tracked = error == EVRCompositorError.None && head.bPoseIsValid;
		if (Tracked) // otherwise hold still where it last was
			Head = HeadMath.ToXna(head.mDeviceToAbsoluteTracking);
		Controllers?.Update();
	}

	public EVRCompositorError Show(int side, IntPtr texture)
	{
		Texture_t picture = new() { handle = texture, eType = ETextureType.DirectX, eColorSpace = EColorSpace.Gamma };
		VRTextureBounds_t whole = new() { uMin = 0f, vMin = 0f, uMax = 1f, vMax = 1f };
		return OpenVR.Compositor.Submit((EVREye)side, ref picture, ref whole, EVRSubmitFlags.Submit_Default);
	}

	private static string Text(ETrackedDeviceProperty property)
	{
		ETrackedPropertyError error = ETrackedPropertyError.TrackedProp_Success;
		System.Text.StringBuilder text = new(256);
		OpenVR.System.GetStringTrackedDeviceProperty(OpenVR.k_unTrackedDeviceIndex_Hmd, property, text, 256, ref error);
		return text.ToString();
	}

	public void Dispose()
	{
		Panel.Dispose();
		OpenVR.Shutdown();
	}
}

public sealed class HeadsetException : Exception
{
	public HeadsetException(string message) : base(message) { }
}

// Reaching the Direct3D texture inside a Terraria one.
public static class NativeTextures
{
	private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
	private const int Direct3D11 = 2;

	private static readonly FieldInfo TextureField = typeof(Texture).GetField("texture", Hidden);
	private static readonly FieldInfo DeviceField = typeof(GraphicsDevice).GetField("GLDevice", Hidden);

	[DllImport("kernel32", CharSet = CharSet.Unicode, ExactSpelling = true)]
	private static extern IntPtr GetModuleHandleW(string name);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate void GetSysRenderer(IntPtr device, IntPtr renderer);

	// Only Direct3D 11 is laid out the way Direct3DTexture reads it, so ask before touching anything.
	public static bool UsesDirect3D11(GraphicsDevice device)
	{
		if (!OperatingSystem.IsWindows() || TextureField == null || DeviceField == null)
			return false;
		IntPtr fna3d = GetModuleHandleW("FNA3D.dll");
		if (fna3d == IntPtr.Zero || !NativeLibrary.TryGetExport(fna3d, "FNA3D_GetSysRendererEXT", out IntPtr ask))
			return false;

		IntPtr answer = Marshal.AllocHGlobal(128);
		try
		{
			Marshal.Copy(new byte[128], 0, answer, 128);
			Marshal.WriteInt32(answer, 4, -1);
			Marshal.GetDelegateForFunctionPointer<GetSysRenderer>(ask)((IntPtr)DeviceField.GetValue(device), answer);
			return Marshal.ReadInt32(answer, 4) == Direct3D11;
		}
		finally
		{
			Marshal.FreeHGlobal(answer);
		}
	}

	// FNA3D's D3D11Texture starts with its ID3D11Resource pointer.
	public static IntPtr Direct3DTexture(Texture2D texture)
	{
		IntPtr inner = (IntPtr)TextureField.GetValue(texture);
		return inner == IntPtr.Zero ? IntPtr.Zero : Marshal.ReadIntPtr(inner);
	}
}
