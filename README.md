# Moonlight for Windows 10 Mobile

Play your PC's games and control its desktop from a Windows 10 phone. It connects to
[Sunshine](https://github.com/LizardByte/Sunshine) and uses the official Moonlight streaming core,
[moonlight-common-c](https://github.com/moonlight-stream/moonlight-common-c).

**[Download the latest version](https://github.com/jamoijyt/Moonlight-W10M/releases/latest)**

![The touch controller over a game](docs/controller.png)

<img src="docs/games.png" width="300" alt="The games page, with live tiles and a moon"> <img src="docs/menu.png" width="500" alt="The menu during a stream">

The games in these pictures are made up, for testing.

Streaming, pairing and HEVC have been tried on a real phone. Gyro, vibration, Bluetooth controllers, Continuum and the Start tiles
haven't been yet, so [tell me](https://github.com/jamoijyt/Moonlight-W10M/issues) how they go.

This is an unofficial app. It isn't made or supported by the Moonlight or Sunshine teams.

## What it does

- **Live tiles.** PCs and games are Start-style tiles with box art. They tilt where you press, turn over, and can be resized.
- **Touch controller.** A full Xbox layout with multi-touch, floating sticks and analog triggers. There are four ready-made
  layouts, and you can move, resize and hide every control and keep a different layout for each game.
- **Desktop control.** Real multi-touch, or a trackpad with scrolling and pinch to zoom, plus a keyboard with Ctrl, Alt, Win and the F keys.
- **Gyro aiming.** Turn the phone to move the right stick or the mouse, always or only while aiming.
- **Bluetooth and USB gamepads,** with rumble. Without one, the phone itself buzzes.
- **Animated tiles on Start.** Pin a PC or a game, and its tile opens straight into it. Moonlight's own tile and the pinned ones drift
  across the last screens you saw, then turn to show what you played and when.
- **Where you left off.** When a stream ends, its last picture goes on the tiles. It never leaves the phone, and you can turn it off.
  Needs build 15063 or later.
- **Monitors.** Switch between the PC's monitors from the stream menu, or choose one for each PC.
- **Big screen.** Show the picture through Continuum or a wireless display while the phone stays the controller.
- **Your colours.** Follows the phone's accent colour, or pick one of the Windows Phone colours.

Needs Windows 10 Mobile build 14393 or later. 480p to 1440p, 30 or 60 fps, H.264 or HEVC.

## Set up the PC

1. Install [Sunshine](https://github.com/LizardByte/Sunshine/releases/latest). If the installer offers ViGEmBus, accept it, because
   game controllers need it. Restart the PC afterwards.
2. Open `https://localhost:47990` on the PC. The browser warns about the certificate, which is normal for Sunshine. Choose a
   username and password.
3. Add games on Sunshine's Applications page if you want more than the desktop.

## Install on the phone

1. On the phone: Settings > Update & security > For developers > **Developer mode**. Turn on **Device discovery** and **Device Portal** too.
2. On the PC, download the zip from the [latest release](https://github.com/jamoijyt/Moonlight-W10M/releases/latest) and unpack it.
3. Open the address Device Portal shows in the PC's browser, then go to **Apps**. Choose `Moonlight.appx`, add the three Microsoft
   `.appx` files from the same folder as dependencies, and press **Go**.

To update, install the new version over the old one. Your PCs and settings stay.

If the phone refuses the certificate, copy `Moonlight.cer` to the phone, open it there, and try again.

## Connect

Put the phone on the same network as the PC and open Moonlight. The PC appears by itself, or add it by its IP address. Tap it, then
type the four numbers into Sunshine's **PIN** page.

During a stream, tap the three dots at the bottom, or press Back, for the menu.

| Trackpad | |
| --- | --- |
| Tap | Left click |
| Two-finger tap | Right click |
| Three-finger tap | Keyboard |
| Tap, then drag | Drag |
| Two fingers | Scroll |
| Pinch | Zoom in on the picture |

## If something's wrong

- **Picture breaks up:** lower the bitrate, then the resolution. 5 GHz Wi-Fi helps a lot.
- **No picture:** the connecting screen shows what it's waiting for. Moonlight goes from HEVC to H.264 by itself if the phone needs it.
- **Stutters:** set timing to "smoothest motion", or the frame rate to 30.
- **Feels slow:** check that timing is set to "quickest response". "Details" in the stream menu shows where the time goes.

## Build it

Needs Visual Studio 2022 with the UWP workload, the C++ ARM tools (v143) and Windows SDK 19041, the last one with 32-bit ARM.

```powershell
.\tools\Build-Phone.ps1
```

The package ends up in `build\phone`, signed with a key the script makes for you. Windows won't install it over a version signed with
another key, so uninstall the downloaded one first. To work on it, open `Moonlight.sln`. Debug builds have a pretend PC inside: add `127.0.0.1:57989` as a
PC and you can pair and stream without a real one.

| Folder | |
| --- | --- |
| `app` | The app, in C# and XAML |
| `native` | Video timing, sound, pairing and the link to the streaming core, in C++ |
| `third_party` | Libraries, unmodified. See [THIRD-PARTY.md](THIRD-PARTY.md) |
| `test` | The pretend PC and the self-test |
| `tools` | Build and test scripts |

`tools/run-tests.sh --native` runs the self-test on a build made with the phone's compiler. `tools/api-check` finds Windows calls the
phone doesn't have.

Licensed under the [GNU GPL, version 3](LICENSE).
