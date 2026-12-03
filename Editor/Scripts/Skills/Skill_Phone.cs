#nullable enable
using Feeder.ToolHost;

namespace Feeder.MCP.Editor.API
{
    [AiSkillType]
    public static class Skill_Phone
    {
        public const string SkillId = "matrix-phone";

        [AiSkill(SkillId,
@"Use for anything on a real Android phone: set up Matrix Device, give the person the install QR, run a Docs/Playtest.md flow with playtest device=true, read the phone's console or FPS, restart the app, turn ads off, look at one object, or a bug seen only on the phone (a phone screenshot, SRDebugger, ""lỗi trên mobile"", APK). Matrix Device works over Wi-Fi: never ask for developer options, USB or wireless debugging, or adb.")]
        public static string Markdown => @"
# Matrix Device

A Docs/Playtest.md flow runs on an Android phone exactly as in the Editor: same steps, cursor, report and contact
sheet. The phone joins the PC's Wi-Fi and links back to the Matrix server. It needs no cable, no developer options,
no USB or wireless debugging, no adb. Testers and borrowed phones work as they are.

## Rules

1. Never ask the person to turn on developer options, USB debugging or wireless debugging, and never use adb, even
   when it is on the PC. Something outside the game (an ad, a consent or permission dialog) is handled in the
   device build (sections 4 and 5), not by tapping from outside.
2. **At most two installs per bug.** Install 1 reproduces and measures; install 2 confirms the fix with the same
   flow and the same measure. Plan every probe before the first build (section 3). If a third install looks
   needed, stop and tell the person why before building.
3. Code added to the game only for phone tests (probes, the ads switch, anything that can close the app or change
   saves) sits under `#if MATRIX_DEVICE`, never under `DEVELOPMENT_BUILD`, so it ships in no other build. A build
   step in the Editor checks `Feeder.MCP.Editor.Device.MatrixDeviceBuild.IsBuilding` instead.
4. While the person scans the QR and installs, the Matrix Device window stays open on the Editor: it shows the QR
   and turns 'Player link' to 'linked' when the app connects. `device action=setup` and every successful device
   build open it.
5. Trust the shots, not the word PASS: open the screenshots of each run.

## 1. Setup (once per PC and project)

1. `device action=setup`. It turns on `device`, `build-start`, `build-status` and `playtest`, turns LAN on, saves
   the install QR as `Builds/MatrixDevice/install-qr.png`, opens the Matrix Device window, and answers with the PC
   address, the install link and how long the last device build took. When LAN was off the Matrix server restarts
   right after the answer: the link drops for a few seconds, then `device action=status`.
   The tools are off by default and listed under Device and Build in the Skills window; `tool-set-enabled-state`
   with `group:Device` turns them on too.
2. Tell the person once: the first time a phone connects, Windows asks to let `matrix-server` through the firewall;
   pick Private networks. Do not add a firewall rule yourself. The phone must be on the same Wi-Fi as the PC
   (some office Wi-Fi blocks devices from each other: a phone hotspot works).
3. Trying another Matrix branch in a project: change the `com.feeder.mcp` line of `Packages/manifest.json` locally,
   then `UnityEditor.PackageManager.Client.Add(""<git url>#<branch>"")` from script-execute. The Matrix link drops
   for 2-3 minutes while the package reinstalls; wait with `editor-health`. Do not put that manifest change in a
   merge request unless the person asks: it moves the whole team to that branch.

## 2. Build and install

1. `build-start device=true`. A device build is a Development Build by default (flows `call` test code, Profiler
   works). It runs as a job: poll `build-status` at its `retry_after_ms`, never a shell loop on the APK file. The
   answer says how long the last device build took.
2. When it succeeds the window opens with the QR. Give the person the QR (`Builds/MatrixDevice/install-qr.png`)
   and the steps: scan with the camera, open the link, Download APK (Chrome warns: Download anyway), open the file,
   Install (first time: Settings, Allow from this source, back; Play Protect: More details, Install without
   scanning), open the app. Installing over the old build keeps the game's data.
3. In the same turn, right after the steps, call `device action=wait`: it answers by itself once the new app links
   (or a closed or frozen one answers again), with the model, GPU, graphics API (Vulkan or OpenGL ES), screen and FPS.
   A device build keeps the phone's screen on while the app is in front: a screen that goes off lets Android freeze
   the app, and then nothing reaches it until the person wakes the phone.
   Never ask the person to say they are done, and never ask them to read the screen: read it with the tools.

## 3. Plan the probes before build 1

List what the bug needs measured, then make sure build 1 can answer all of it:

| Need | Already in every device build |
|---|---|
| console of the phone | `device action=logs` (`include` regex, `types=Error,Exception`, `afterCursor`) |
| FPS, frame times, memory | `device action=stats`; `device action=profile seconds=5` for a Profiler capture |
| is an object on, drawn, covered; does the GPU support its shader; a shader global | `device action=inspect path=... globals=...` |
| start from a cold app | `device action=restart` (answers once the app linked again) |
| a run with or without ads | `device action=ads on=false` / `on=true` (kept across restarts) |
| what the screen shows now | `device action=shot` (a JPG in Docs/Playtest_Runs) |
| a fresh-install state, or a prepared one | `device action=prefs op=clear` / `op=set key=... value=...`, `device action=files op=clear` |
| a setting or a game hook (quality, frame rate, culture, a cheat) | `device action=call target=Type.Member value=...` |
| Vulkan against OpenGL ES on the same install | `device action=restart args=-force-gles`, then `args=-force-vulkan` |
| why the app froze, was killed or crashed | `device action=logs previous=true` (black box of the previous run) |
| a value only the game knows | a static method of your own under `#if MATRIX_DEVICE`, called by `call` in the flow: write it **before** build 1 |

## 4. Ads

- Register the project's switch once, early, in a file under `#if MATRIX_DEVICE`:

  ```csharp
  #if MATRIX_DEVICE
  static class DeviceAdsSwitch
  {
      [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.AfterSceneLoad)]
      static void Register() => Feeder.MCP.Device.MatrixDevice.AdsSwitch = on => AdsOff.Set(!on);  // the project's own call
  }
  #endif
  ```

  The switch is called at once with the stored state, so a device build starts with ads **off** unless a test
  turned them on. Find the project's existing 'no ads' call (a remove-ads purchase, a debug toggle) and reuse it.
- Ads off for every flow that is not about ads. In a flow: `call MatrixDevice.Ads false`.
- A test about a real ad (its order, its timing): `device action=ads on=true`, `device action=restart`, then read
  the order from `device action=logs`. While an ad covers the app Android pauses the game, so Matrix cannot tap
  its close button; tools answer that the app may be covered. Ask the person to close it once, then go on.

## 5. Consent and first start

- A device build turns off the AppLovin MAX 'Terms and Privacy Policy Flow' for that build only (the project
  setting is put back right after; release builds keep it). Another SDK's consent screen: turn it off from the
  project's own build step when `MatrixDeviceBuild.IsBuilding` is true, and put the value back after the build.
- Screens only a fresh install shows (pick an avatar, a tutorial start, a daily popup): `click-if <path> <seconds>`
  clicks it when it comes and goes on when it does not, so one flow works on a fresh and a used install.
- Check that a screen is really in front with `expect-visible`: it fails with `covered by <path>` when another
  panel lies over it.

## 6. Run and read

1. `playtest action=run flow=<name> device=true`. It waits up to 30 s for the phone to link (after an install or a
   restart), the Editor does not enter play mode, shots are taken on the phone, console errors of the phone fail
   the run, saves are not restored (`## Side effects` says so).
2. Read the report and open the shots. Bugs seen only on the phone (graphics on Vulkan, ads, consent, permissions,
   performance) are proven only by a run on the phone.
3. 'No player is linked': the app is closed, or the phone left the Wi-Fi. 'The game has run no frame': it is in the
   background or behind an Android screen (an ad, a dialog). Ask the person for that one action (open the app, close
   the screen) and call `device action=wait` at once.
";
    }
}
