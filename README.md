# 3D Terraria VR (Alpha)

> [!WARNING]
> **This mod is in alpha.** Expect bugs, unfinished parts and changes between versions. Back up any world or character you care about first.

Play [3D Terraria](https://steamcommunity.com/sharedfiles/filedetails/?id=3856027527) in a VR headset, using your own hands to aim, swing and mine. Free and open source.

## Download

**[Terraria3DVR.tmod](../../raw/HEAD/Download/Terraria3DVR.tmod)** (version 0.12.0, alpha)

This one file is the whole mod. Put it in your Mods folder and it works, with nothing to build or unzip. Older versions are under [Releases](../../releases).

You need Terraria, tModLoader, the [3D Terraria mod](https://steamcommunity.com/sharedfiles/filedetails/?id=3856027527), SteamVR and a headset.

## Install

1. Close Terraria.
2. Put `Terraria3DVR.tmod` in `Documents\My Games\Terraria\tModLoader\Mods`.
3. Start tModLoader, open **Workshop > Manage Mods**, turn it on and reload.

If you had this mod as `VoxelVR.tmod`, delete that file first. It is the same mod under its old name.

## Play

1. Start SteamVR and put your headset on.
2. In a 3D world, type `/vr`. Type it again to go back to the monitor.
3. Swing your arm to use tools and swords, push spears and shortswords forward to stab, or pull the trigger. Pull bows back to shoot.

| Command | What it does |
|---|---|
| `/vr` | Turns the headset on or off |
| `/vr recentre` | Resets the view |
| `/vr mirror` | Puts up a mirror where you point, or takes it down |
| `/vr speed` | Says how smoothly VR is running |
| `/vr monitor` | Shows both eyes side by side on the monitor, no headset needed |

## Controls

These are the defaults for Quest and other Oculus Touch controllers. You can change them in SteamVR. Other controllers may need their own binding there.

| | Left hand | Right hand |
|---|---|---|
| Stick | Move | Turn |
| Stick press | Dash | Mount |
| Trigger | Grapple | Attack or use the held item |
| Grip | Crouch | Interact |
| Lower button | X: heal | A: jump |
| Upper button | Y: map | B: inventory |

## Settings

Look under **Mod Configuration** for turning, resolution, how big the world feels, the floating interface, bows and mirrors. If VR stutters, lower **Headset resolution** first.

In multiplayer, other players with this mod see your arms and head move. The server needs it too for that.

## Other mods

- **3D Tweaks** works, both 2.2 and 2.83. Its flat-screen hands, thrusts and sword arcs turn off while you're in VR and come back when you leave.
- **Vulkan** works. If tModLoader runs on Vulkan, the picture is handed to SteamVR through it.

## What's new

### 0.12.0

- Spears stay in your hand and stab where you push them. Jousting lances use the trigger.
- Works with 3D Tweaks 2.83, including its solid flails. Its hook range marks show on the VR crosshair.
- VR always stays in first person. Use the mirror to see yourself.

### 0.10 and 0.11

- Shortswords stay in your hand instead of playing the flat-screen stab.
- Works when the game runs on Vulkan.
- The monitor's refresh rate no longer holds VR back. `/vr speed` shows how it's running.
- Shares body trackers with [Avatar to Terraria](https://github.com/imnotstock42/avatar-to-terraria), for full-body avatars.

## Something went wrong?

Open an [issue](../../issues) with your headset, a screenshot and `client.log` from tModLoader's Logs folder.

## Licence

[MIT](LICENSE). Valve's OpenVR keeps its own, see [THIRD-PARTY.md](THIRD-PARTY.md).

This is a fan-made project. It is not affiliated with or endorsed by Re-Logic, tModLoader, the makers of the 3D Terraria mod or Valve.
