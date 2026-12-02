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
        [AiSkillDescription("An Android phone running a Matrix Device build, over Wi-Fi with no cable or developer options: setup (LAN, tools, install QR, window), its console, FPS, a cold restart, the project's ads switch, one object's state and a Profiler capture.")]
        [AiSkillBody(SkillBody)]
        [Description("Matrix Device phone (no cable, no developer options). action = status | setup | lan-off | logs | stats | restart | ads | inspect | profile. " +
                     "setup: LAN on, device tools on, install QR saved as a PNG, Matrix Device window opened. logs / stats / restart / ads / inspect run on the linked phone. " +
                     "See skill matrix-phone.")]
        public ResponseCallTool Run
        (
            [Description("status | setup | lan-off | logs | stats | restart | ads | inspect | profile")]
            string action = "status",
            [Description("profile: seconds to record, 1-30. Default 5.")]
            int seconds = 5,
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
                    work = ct => DeviceProfile.RunAsync(Math.Max(1, Math.Min(30, seconds)), ct);
                    break;
                case "logs":
                    var logArgs = Json(("include", include), ("types", types), ("afterCursor", afterCursor), ("maxEntries", maxEntries.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                    work = ct => DeviceLink.CallAsync("device-logs", logArgs, ct);
                    break;
                case "stats":
                    work = ct => DeviceLink.CallAsync("device-profiler", "{\"action\":\"stats\",\"frames\":120}", ct);
                    break;
                case "restart":
                    work = RestartAsync;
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
                    return ResponseCallTool.Error($"Unknown action '{action}'. Use status, setup, lan-off, logs, stats, restart, ads, inspect or profile.");
            }
            // the phone answers over the network; the result always follows through the request id
            if (string.IsNullOrEmpty(requestId))
                return ResponseCallTool.Error("This call has no request id to answer later; call it through the Matrix server.");
            _ = DeliverAsync(work, requestId!);
            return ResponseCallTool.Processing(verb == "profile" ? $"Recording {seconds} s on the phone." : "Asking the phone.").SetRequestID(requestId!);
        }

        static async Task DeliverAsync(Func<CancellationToken, Task<string>> work, string requestId)
        {
            ResponseCallTool response;
            try { response = ResponseCallTool.Success(await work(CancellationToken.None)); }
            catch (Exception e) { response = ResponseCallTool.Error(Explain(e.Message)); }
            await MatrixPluginEditor.NotifyToolRequestCompleted(new RequestToolCompletedData { RequestId = requestId, Result = response.SetRequestID(requestId) });
        }

        // the phone is gone while another Android screen covers the app: say so instead of a bare "no player"
        internal static string Explain(string message) => message.IndexOf("No player is linked", StringComparison.OrdinalIgnoreCase) < 0
            ? message
            : message + " If the app is open, an Android screen may cover it (an ad, a consent or permission dialog): the game is paused " +
              "until the person closes it. Turn ads off in device builds (device action=ads on=false) and skip consent there (skill matrix-phone).";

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
        static async Task<string> RestartAsync(CancellationToken ct)
        {
            await DeviceLink.CallAsync("device-app", "{\"action\":\"restart\"}", ct);
            var started = DateTime.UtcNow;
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
            var linked = await DeviceLink.WaitLinkedAsync(TimeSpan.FromSeconds(60), ct);
            var seconds = (DateTime.UtcNow - started).TotalSeconds;
            return linked
                ? $"Restarted: the app linked again after {seconds:0} s and runs from its first scene."
                : $"Restart sent, but the app did not link again within {seconds:0} s. An Android screen may cover it (an ad, a dialog), or it did not reopen: ask the person to look at the phone.";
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
                .Select(m => m.key == "maxEntries" ? $"\"{m.key}\":{m.value}" : $"\"{m.key}\":\"{Escape(m.value!)}\"");
            return "{" + string.Join(",", parts) + "}";
        }

        static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t");

        const string SkillBody = @"The phone running a Matrix Device build (scripting define MATRIX_DEVICE), over Wi-Fi. The workflow is in skill matrix-phone.

- `setup`: turns LAN on (the server restarts after the answer), turns on `device`, `build-start`, `build-status` and `playtest`, saves the install QR as a PNG and opens the Matrix Device window.
- `status`: LAN, install page, newest APK, last device build and its time, and when the phone is linked its model, GPU and graphics API, screen, FPS and counters.
- `logs`: the phone's console (`include` regex, `types`, `afterCursor` = the nextCursor of an earlier call, `maxEntries`).
- `stats`: FPS, frame percentiles, hitches, main thread, GC, draw calls, memory over the last 120 frames.
- `restart`: cold restart of the app, answers once it linked again.
- `ads` + `on`: the project's ads switch (`MatrixDevice.AdsSwitch`), off by default in device builds, kept across restarts.
- `inspect` + `path` / `globals`: one object (active, shown or covered, its components; renderers with isVisible, shader and whether the GPU supports it) and shader globals.
- `profile` + `seconds`: Unity Profiler capture on the phone (Development Build), opened in the Profiler window, answered with frame times and the heaviest markers.
- `lan-off`: stop listening on the network.";
    }
}
