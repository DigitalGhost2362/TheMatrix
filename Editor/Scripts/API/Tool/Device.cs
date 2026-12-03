#nullable enable
using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Feeder.MCP.Editor.API.BuildRunner;
using Feeder.MCP.Editor.Device;
using Feeder.Reflect.Utils;
using Feeder.ToolHost;
using Feeder.ToolHost.Common.Model;
using UnityEngine;

namespace Feeder.MCP.Editor.API
{
    [AiToolType]
    public partial class Tool_Device
    {
        public const string DeviceToolId = "device";

        // the tools a phone test needs; setup turns them on with this one
        static readonly string[] Companions = { DeviceToolId, Tool_Build.BuildStartToolId, Tool_Build.BuildStatusToolId, Tool_Playtest.PlaytestToolId };

        [AiTool(DeviceToolId, Title = "Device / Phone", Enabled = false)]
        [AiSkillDescription("An Android phone running a Matrix Device build, over Wi-Fi with no cable or developer options: setup (LAN, tools, install QR, window), waiting for the app, its console and the previous run's black box, FPS, a cold restart (with start arguments such as -force-gles), saves (PlayerPrefs, files), any static setting, a screenshot, the project's ads switch, one object's state and a Profiler capture.")]
        [AiSkillBody(SkillBody)]
        [Description("Matrix Device phone (no cable, no developer options). action = status | setup | lan-off | wait | logs | stats | restart | ads | inspect | prefs | files | call | shot | profile. " +
                     "setup: LAN on, device tools on, install QR saved as a PNG, Matrix Device window opened. logs / stats / restart / ads / inspect run on the linked phone. " +
                     "See skill matrix-phone.")]
        public ResponseCallTool Run
        (
            [Description("status | setup | lan-off | wait | logs | stats | restart | ads | inspect | prefs | files | call | shot | profile")]
            string action = "status",
            [Description("profile: seconds to record, 1-30, default 5. wait: the longest wait, 10-840, default 600.")]
            int? seconds = null,
            [Description("ads: true = ads on, false = off (kept across restarts). Empty reports the state.")]
            bool? on = null,
            [Description("inspect: object path as in Playtest.md, such as /HubUI/Panel/Button.")]
            string? path = null,
            [Description("inspect: shader global names, comma separated, such as _Rain,_Time.")]
            string? globals = null,
            [Description("logs: only messages matching this regular expression.")]
            string? include = null,
            [Description("logs: comma-separated types: Error, Exception, Assert, Warning, Log. Empty = all.")]
            string? types = null,
            [Description("logs: the nextCursor of an earlier call, for only newer messages.")]
            string? afterCursor = null,
            [Description("logs: most recent entries to return. Default 50.")]
            int maxEntries = 50,
            [Description("logs: true reads the black box of the app's previous run (its console and link state every 5 s), for an app that froze, was killed or crashed.")]
            bool previous = false,
            [Description("restart: kill (default) or exit, how the app closes.")]
            string? mode = null,
            [Description("restart: Unity start arguments for the reopened app, such as -force-gles or -force-vulkan.")]
            string? args = null,
            [Description("prefs: list (default) | get | set | delete | clear. files: list (default) | delete | clear.")]
            string? op = null,
            [Description("prefs: the key.")]
            string? key = null,
            [Description("prefs set: the value. call: the arguments separated by '|' (one value sets a property or field).")]
            string? value = null,
            [Description("prefs set: int | float | string.")]
            string? kind = null,
            [Description("call: Type.Member, such as UnityEngine.Application.targetFrameRate or UnityEngine.QualitySettings.SetQualityLevel.")]
            string? target = null,
            [RequestID]
            string? requestId = null
        )
        {
            var verb = (action ?? "status").Trim().ToLowerInvariant();
            switch (verb)
            {
                case "setup":
                    return ResponseCallTool.Success(MainThread.Instance.Run(Setup));
                case "lan-off":
                    MainThread.Instance.Run(() => Activity.EditorEvents.NextTick(() => MatrixDeviceSettings.SetLan(false)));
                    return ResponseCallTool.Success("LAN turning off: the server restarts (the link drops for a few seconds) and the phone can no longer reach it.");
            }

            Func<CancellationToken, Task<string>> work;
            switch (verb)
            {
                case "status":
                    var head = MainThread.Instance.Run(StatusHead);
                    work = async ct => head + await PhoneAsync(ct);
                    break;
                case "profile":
                    work = ct => DeviceProfile.RunAsync(Math.Max(1, Math.Min(30, seconds ?? 5)), ct);
                    break;
                case "wait":
                    var limit = Math.Max(10, Math.Min(840, seconds ?? 600));
                    work = ct => WaitOpenedAsync(limit, ct);
                    break;
                case "logs":
                    var logArgs = Json(("include", include), ("types", types), ("afterCursor", afterCursor), ("maxEntries", maxEntries.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("previous", previous ? "true" : null));
                    work = ct => DeviceLink.CallAsync("device-logs", logArgs, ct);
                    break;
                case "stats":
                    work = ct => DeviceLink.CallAsync("device-profiler", "{\"action\":\"stats\",\"frames\":120}", ct);
                    break;
                case "restart":
                    var restartArgs = Json(("action", "restart"), ("mode", mode), ("args", args));
                    work = ct => RestartAsync(restartArgs, ct);
                    break;
                case "prefs":
                    var prefsArgs = Json(("action", "prefs"), ("op", op), ("key", key), ("value", value), ("kind", kind));
                    work = ct => DeviceLink.CallAsync("device-app", prefsArgs, ct);
                    break;
                case "files":
                    var filesArgs = Json(("action", "files"), ("op", op), ("path", path));
                    work = ct => DeviceLink.CallAsync("device-app", filesArgs, ct);
                    break;
                case "call":
                    var callArgs = Json(("action", "call"), ("target", target), ("value", value));
                    work = ct => DeviceLink.CallAsync("device-app", callArgs, ct);
                    break;
                case "shot":
                    work = ShotAsync;
                    break;
                case "ads":
                    var adsArgs = on.HasValue ? $"{{\"action\":\"ads\",\"on\":{(on.Value ? "true" : "false")}}}" : "{\"action\":\"ads\"}";
                    work = ct => DeviceLink.CallAsync("device-app", adsArgs, ct);
                    break;
                case "inspect":
                    var inspectArgs = Json(("action", "inspect"), ("path", path), ("globals", globals));
                    work = ct => DeviceLink.CallAsync("device-app", inspectArgs, ct);
                    break;
                default:
                    return ResponseCallTool.Error($"Unknown action '{action}'. Use status, setup, lan-off, wait, logs, stats, restart, ads, inspect, prefs, files, call, shot or profile.");
            }
            // the phone answers over the network; the result always follows through the request id
            if (string.IsNullOrEmpty(requestId))
                return ResponseCallTool.Error("This call has no request id to answer later; call it through the Matrix server.");
            _ = DeliverAsync(work, requestId!);
            return ResponseCallTool.Processing(verb == "profile" ? $"Recording {seconds ?? 5} s on the phone." : verb == "wait" ? "Waiting for the app to open on the phone." : "Asking the phone.").SetRequestID(requestId!);
        }

        static async Task DeliverAsync(Func<CancellationToken, Task<string>> work, string requestId)
        {
            ResponseCallTool response;
            try { response = ResponseCallTool.Success(await work(CancellationToken.None)); }
            catch (Exception e) { response = ResponseCallTool.Error(Explain(e.Message)); }
            await MatrixPluginEditor.NotifyToolRequestCompleted(new RequestToolCompletedData { RequestId = requestId, Result = response.SetRequestID(requestId) });
        }

        // the phone is gone, or linked but silent: say why instead of a bare "no player" or "timed out"
        internal static string Explain(string message)
        {
            if (message.IndexOf("No player is linked", StringComparison.OrdinalIgnoreCase) >= 0)
                return message + " If the app is open, an Android screen may cover it (an ad, a consent or permission dialog): the game is paused " +
                       "until the person closes it. Turn ads off in device builds (device action=ads on=false) and skip consent there (skill matrix-phone).";
            if (message.IndexOf("on the player", StringComparison.OrdinalIgnoreCase) >= 0)
                return message + " The app is linked but silent: Android freezes an app whose screen went off or that left the foreground. " +
                       "Ask the person to wake the phone and bring the app to the front, then call device action=wait.";
            return message;
        }

        // LAN on, the device tools on, the QR saved and the window opened; the server restart for LAN runs after this answer
        static string Setup()
        {
            var tools = MatrixPluginEditor.Instance.Tools ?? throw new InvalidOperationException("The tool manager is not ready yet; try again in a moment.");
            var enabled = Companions.Where(name => !tools.IsToolEnabled(name)).ToList();
            foreach (var name in enabled)
                tools.SetToolEnabled(name, true);
            if (enabled.Count > 0)
                MatrixPluginEditor.Instance.Save();

            var text = new StringBuilder();
            text.Append(enabled.Count == 0 ? "Device tools already on.\n" : $"Turned on: {string.Join(", ", enabled)}.\n");
            var lanWasOn = MatrixDeviceSettings.LanEnabled;
            if (!lanWasOn)
            {
                MatrixDeviceSettings.TurnLanOn();
                text.Append("LAN on: the server restarts right after this answer, so the link drops for a few seconds; call device action=status after that.\n");
            }
            var qr = MatrixDeviceWindow.SaveQr();
            Activity.EditorEvents.NextTick(() =>
            {
                MatrixDeviceWindow.ShowWindow();
                if (!lanWasOn)
                    MatrixDeviceSettings.RestartServer();
            });
            text.Append($"PC address: {MatrixDeviceSettings.Host}:{MatrixDeviceSettings.LanPort} (the phone must be on the same Wi-Fi).\n");
            text.Append($"Install page: {MatrixDeviceSettings.PageUrl}\n");
            text.Append($"Install QR: {qr} (also shown in the Matrix Device window, now open; keep it open while the person installs).\n");
            var job = BuildJobStore.Read();
            if (job != null && job.device && job.durationSec > 0)
                text.Append($"Last device build took {job.durationSec:0} s.\n");
            text.Append("First time on this PC: Windows asks to let matrix-server through the firewall; the person picks Private networks. Do not add a firewall rule yourself.\n");
            text.Append("Next: build-start device=true, then give the person the QR.");
            return text.ToString();
        }

        // cold restart, then wait until the app links again
        // the phone captures at the end of a frame, then the JPG comes back and lands in the project's playtest runs
        static async Task<string> ShotAsync(CancellationToken ct)
        {
            await DeviceLink.CallAsync("device-app", "{\"action\":\"shot\"}", ct);
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
            var answer = await DeviceLink.CallAsync("device-app", "{\"action\":\"shot-read\"}", ct);
            var newline = answer.IndexOf('\n');
            var bytes = Convert.FromBase64String(answer.Substring(newline + 1));
            var file = Path.Combine(MatrixPluginEditor.ProjectRootPath, "Docs", "Playtest_Runs", DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-shot-device.jpg");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, bytes);
            return $"Screenshot of the phone ({bytes.Length / 1024} KB, taken {answer.Substring(0, newline)} s ago): {file}";
        }

        static async Task<string> RestartAsync(string args, CancellationToken ct)
        {
            var sent = await DeviceLink.CallAsync("device-app", args, ct);
            var started = DateTime.UtcNow;
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
            var away = await DeviceLink.WaitLinkedAsync(TimeSpan.FromSeconds(45), ct);
            var seconds = (DateTime.UtcNow - started).TotalSeconds;
            return away == null
                ? $"Restarted ({sent}): the app linked again after {seconds:0} s and runs from its first scene."
                : $"Restart sent ({sent}), but the app did not answer within {seconds:0} s: {Explain(away)}";
        }

        [Serializable] sealed class Clock { public float time; }

        // answers once the phone is reachable through what the person did, so nobody has to say they are done: an app
        // that answered at the call must be replaced by one opened later (an install), a silent or absent one only has
        // to answer (opened, woken or brought to the front)
        static async Task<string> WaitOpenedAsync(int seconds, CancellationToken ct)
        {
            var started = DateTime.UtcNow;
            var deadline = started + TimeSpan.FromSeconds(seconds);
            var reason = "no app linked";
            bool? answeredAtStart = null;
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    var clock = JsonUtility.FromJson<Clock>(await DeviceLink.CallAsync("runtime-scene-info", "{}", ct));
                    var waited = (DateTime.UtcNow - started).TotalSeconds;
                    answeredAtStart ??= true;
                    if (answeredAtStart == false || clock.time < waited)
                        return $"The app answers (open for {clock.time:0} s, waited {waited:0} s).\n" + await PhoneAsync(ct);
                    reason = $"the app linked is the one already running before this call (open for {clock.time:0} s)";
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    answeredAtStart ??= false;
                    reason = Explain(e.Message);
                }
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
            return $"The phone did not become reachable within {seconds} s: {reason}";
        }

        static string StatusHead()
        {
            var text = new StringBuilder();
            text.Append(MatrixDeviceSettings.LanEnabled
                ? $"LAN on: {MatrixDeviceSettings.Host}:{MatrixDeviceSettings.LanPort}. Install page: {MatrixDeviceSettings.PageUrl}\n"
                : "LAN off: call device action=setup (or tick LAN on in Tools > Feeder > Matrix Bridge > Device).\n");
            var apk = Directory.Exists(MatrixDeviceSettings.Folder)
                ? new DirectoryInfo(MatrixDeviceSettings.Folder).GetFiles("*.apk").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()
                : null;
            text.Append(apk == null ? "APK: none yet (build-start device=true).\n" : $"APK: {apk.FullName} ({apk.Length / 1048576.0:0.0} MB, {apk.LastWriteTime:yyyy-MM-dd HH:mm})\n");
            var job = BuildJobStore.Read();
            if (job != null && job.device)
                text.Append($"Last device build: {job.state}{(job.durationSec > 0 ? $" in {job.durationSec:0} s" : string.Empty)}{(job.error.Length > 0 ? " - " + job.error : string.Empty)}\n");
            return text.ToString();
        }

        static async Task<string> PhoneAsync(CancellationToken ct)
        {
            try
            {
                var stats = await DeviceLink.CallAsync("device-profiler", "{\"action\":\"stats\",\"frames\":120}", ct);
                return "Phone: linked.\n" + stats + "\n";
            }
            catch (Exception e)
            {
                return "Phone: not linked (" + Explain(e.Message) + "). Open the app on the phone; same Wi-Fi as this PC.\n";
            }
        }

        // a JSON object of the given string members, empty ones left out (a number given as text stays text-free)
        static string Json(params (string key, string? value)[] members)
        {
            var parts = members.Where(m => !string.IsNullOrEmpty(m.value))
                .Select(m => m.key == "maxEntries" || m.key == "previous" ? $"\"{m.key}\":{m.value}" : $"\"{m.key}\":\"{Escape(m.value!)}\"");
            return "{" + string.Join(",", parts) + "}";
        }

        static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t");

        const string SkillBody = @"The phone running a Matrix Device build (scripting define MATRIX_DEVICE), over Wi-Fi. The workflow is in skill matrix-phone.

- `setup`: turns LAN on (the server restarts after the answer), turns on `device`, `build-start`, `build-status` and `playtest`, saves the install QR as a PNG and opens the Matrix Device window.
- `status`: LAN, install page, newest APK, last device build and its time, and when the phone is linked its model, GPU and graphics API, screen, FPS and counters.
- `logs`: the phone's console (`include` regex, `types`, `afterCursor` = the nextCursor of an earlier call, `maxEntries`). `previous=true`: the black box of the app's previous run, for an app that froze, was killed or crashed.
- `stats`: FPS, frame percentiles, hitches, main thread, GC, draw calls, memory over the last 120 frames.
- `wait` + `seconds`: answers once the phone is reachable through what the person did: an app opened after the call (an install), or a closed, silent or frozen app that answers again (opened, woken, brought to the front). Up to `seconds` (default 600; a client may cut a call after a few minutes, then call it again). Call it right after asking the person for a step instead of asking them to report back.
- `restart` (+ `mode` kill|exit, `args`): cold restart of the app, answers once it linked again, or with the reason it did not. `args` are Unity start arguments for the reopened app, such as `-force-gles` or `-force-vulkan` (the graphics API test on one install).
- `prefs` + `op` list|get|set|delete|clear (`key`, `value`, `kind`): the app's PlayerPrefs, to reset or prepare a state without a new install.
- `files` + `op` list|delete|clear (`path` under persistentDataPath): the app's save files; clear keeps the Matrix black box.
- `call` + `target` Type.Member (+ `value`, arguments separated by '|'): any static method, property or field, such as `UnityEngine.Application.targetFrameRate`, `UnityEngine.QualitySettings.SetQualityLevel`, or a hook of the game.
- `shot`: a screenshot of the phone saved in Docs/Playtest_Runs; read it instead of asking the person what the screen shows.
- `ads` + `on`: the project's ads switch (`MatrixDevice.AdsSwitch`), off by default in device builds, kept across restarts.
- `inspect` + `path` / `globals`: one object (active, shown or covered, its components; renderers with isVisible, shader and whether the GPU supports it) and shader globals.
- `profile` + `seconds`: Unity Profiler capture on the phone (Development Build), opened in the Profiler window, answered with frame times and the heaviest markers.
- `lan-off`: stop listening on the network.";
    }
}
