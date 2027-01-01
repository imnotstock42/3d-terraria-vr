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

		PictureHandover.BeforeSteamVR();
		EVRInitError error = EVRInitError.None;
		OpenVR.Init(ref error, EVRApplicationType.VRApplication_Scene);
		if (error != EVRInitError.None)
			throw new HeadsetException("SteamVR wouldn't start: " + OpenVR.GetStringForHmdError(error));

		if (OpenVR.System == null || OpenVR.Compositor == null)
		{
			OpenVR.Shutdown();
			throw new HeadsetException("SteamVR started, but its display part didn't answer.");
		}
		string trouble = PictureHandover.Trouble();
		if (trouble != null)
		{
			OpenVR.Shutdown();
			throw new HeadsetException(trouble);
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

		PictureHandover.Wait();
		double started = FramePace.WaitStarts();
		EVRCompositorError error = OpenVR.Compositor.WaitGetPoses(_poses, _later);
		FramePace.WaitEnds(started);
		TrackedDevicePose_t head = _poses[OpenVR.k_unTrackedDeviceIndex_Hmd];
		Tracked = error == EVRCompositorError.None && head.bPoseIsValid;
		if (Tracked) // otherwise hold still where it last was
			Head = HeadMath.ToXna(head.mDeviceToAbsoluteTracking);
		Controllers?.Update();
	}

	public EVRCompositorError Show(int side, Texture_t picture)
	{
		VRTextureBounds_t whole = new() { uMin = 0f, vMin = 0f, uMax = 1f, vMax = 1f };
		return OpenVR.Compositor.Submit((EVREye)side, ref picture, ref whole, EVRSubmitFlags.Submit_Default);
	}

	// The headset's refresh rate, and how long the graphics card spent on a recent frame.
	public (float Rate, float GpuMs) Speed()
	{
		ETrackedPropertyError error = ETrackedPropertyError.TrackedProp_Success;
		float rate = OpenVR.System.GetFloatTrackedDeviceProperty(OpenVR.k_unTrackedDeviceIndex_Hmd, ETrackedDeviceProperty.Prop_DisplayFrequency_Float, ref error);
		Compositor_FrameTiming timing = new() { m_nSize = (uint)Marshal.SizeOf<Compositor_FrameTiming>() };
		bool known = OpenVR.Compositor.GetFrameTiming(ref timing, 1);
		return (rate > 0 ? rate : 90f, known ? timing.m_flTotalRenderGpuMs : 0f);
	}

	// Trackers worn on the body: their serial numbers, and where they are in the room, in metres.
	public (string[] Names, Matrix[] Places) Trackers()
	{
		System.Collections.Generic.List<string> names = new();
		System.Collections.Generic.List<Matrix> places = new();
		for (uint i = 1; i < _poses.Length; i++)
		{
			if (!_poses[i].bDeviceIsConnected || !_poses[i].bPoseIsValid || OpenVR.System.GetTrackedDeviceClass(i) != ETrackedDeviceClass.GenericTracker)
				continue;
			names.Add(_serials[i] ??= Text(ETrackedDeviceProperty.Prop_SerialNumber_String, i));
			places.Add(HeadMath.ToXna(_poses[i].mDeviceToAbsoluteTracking));
		}
		return (names.ToArray(), places.ToArray());
	}

	private readonly string[] _serials = new string[OpenVR.k_unMaxTrackedDeviceCount];

	private static string Text(ETrackedDeviceProperty property, uint device = OpenVR.k_unTrackedDeviceIndex_Hmd)
	{
		ETrackedPropertyError error = ETrackedPropertyError.TrackedProp_Success;
		System.Text.StringBuilder text = new(256);
		OpenVR.System.GetStringTrackedDeviceProperty(device, property, text, 256, ref error);
		return text.ToString();
	}

	public void Dispose()
	{
		PictureHandover.Wait();
		Panel.Dispose();
		OpenVR.Shutdown();
	}
}

public sealed class HeadsetException : Exception
{
	public HeadsetException(string message) : base(message) { }
}
