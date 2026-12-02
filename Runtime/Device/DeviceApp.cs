#nullable enable
using System;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text;
using Feeder.MCP.Editor.Playtest;
using Feeder.MCP.Player;
using UnityEngine;
using UnityEngine.Scripting;

namespace Feeder.MCP.Device
{
    // what a test on the phone needs from the app itself: a cold restart, the project's ads switch and a look at one
    // object, so neither a cable nor a rebuild with extra probes is needed
    static class DeviceApp
    {
        // the answer leaves the phone before the process ends
        const float RestartDelaySeconds = 0.5f;

        [Preserve]
        [MatrixRuntimeTool("device-app", Title = "Runtime / Device App", ReadOnly = false,
            Description = "The app on the phone of a device build. action=restart: cold restart (the link drops and comes back in a few " +
                          "seconds). action=ads: turn the project's ads on or off (kept across restarts, off by default). action=inspect: " +
                          "state of the object at 'path' and of the shader globals in 'globals'. The Editor tool 'device' calls these.")]
        static string Run(
            [Description("restart | ads | inspect")] string action = "inspect",
            [Description("ads: true turns ads on, false off; empty reports the state.")] bool? on = null,
            [Description("inspect: object path as in Playtest.md, such as /HubUI/Panel/Button.")] string? path = null,
            [Description("inspect: shader global names, comma separated, such as _Rain,_Time.")] string? globals = null)
        {
            switch ((action ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "restart":
                    return Restart();
                case "ads":
                    if (on.HasValue)
                        MatrixDevice.AdsOn = on.Value;
                    return MatrixDevice.AdsReport();
                case "inspect":
                    return Inspect(path ?? string.Empty, globals ?? string.Empty);
                default:
                    throw new ArgumentException($"Unknown action '{action}'. Use restart, ads or inspect.");
            }
        }

        static string Restart()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            var runner = new GameObject("Matrix Device Restart") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(runner);
            runner.AddComponent<Restarter>().Invoke(nameof(Restarter.Now), RestartDelaySeconds);
            return "restarting: the app closes and opens again; the link comes back in a few seconds";
#else
            throw new InvalidOperationException("restart works in an Android device build only");
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        sealed class Restarter : MonoBehaviour
        {
            public void Now()
            {
                Debug.Log("[Matrix device] cold restart");
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                using var packages = activity.Call<AndroidJavaObject>("getPackageManager");
                using var launch = packages.Call<AndroidJavaObject>("getLaunchIntentForPackage", activity.Call<string>("getPackageName"));
                using var component = launch.Call<AndroidJavaObject>("getComponent");
                using var intents = new AndroidJavaClass("android.content.Intent");
                using var restart = intents.CallStatic<AndroidJavaObject>("makeRestartActivityTask", component);
                activity.Call("startActivity", restart);
                using var runtime = new AndroidJavaClass("java.lang.Runtime");
                using var current = runtime.CallStatic<AndroidJavaObject>("getRuntime");
                current.Call("exit", 0);
            }
        }
#endif

        static string Inspect(string path, string globals)
        {
            var text = new StringBuilder();
            text.Append($"graphics: {SystemInfo.graphicsDeviceType}, {SystemInfo.graphicsDeviceName}\n");
            if (path.Length > 0)
            {
                var go = PlaytestScene.Find(path);
                if (go == null)
                    text.Append($"{path}: not found\n");
                else
                {
                    text.Append($"{PlaytestScene.PathOf(go)}: activeSelf {go.activeSelf}, activeInHierarchy {go.activeInHierarchy}, layer {go.layer}");
                    var hidden = PlaytestScene.Hidden(go) ?? PlaytestScene.CoveredBy(go);
                    text.Append(hidden == null ? ", shown\n" : $", {hidden}\n");
                    foreach (var component in go.GetComponents<UnityEngine.Component>())
                        text.Append("- ").Append(Describe(component)).Append('\n');
                }
            }
            foreach (var name in globals.Split(',').Select(n => n.Trim()).Where(n => n.Length > 0))
            {
                var vector = Shader.GetGlobalVector(name);
                text.Append(string.Format(CultureInfo.InvariantCulture, "global {0}: float {1:0.###}, vector ({2:0.###}, {3:0.###}, {4:0.###}, {5:0.###})\n",
                    name, Shader.GetGlobalFloat(name), vector.x, vector.y, vector.z, vector.w));
            }
            return text.ToString();
        }

        static string Describe(UnityEngine.Component? component)
        {
            if (component == null)
                return "missing script";
            var name = component.GetType().Name;
            switch (component)
            {
                case Renderer renderer:
                    var material = renderer.sharedMaterial;
                    var shader = material == null ? "no material" : material.shader == null ? "no shader" : $"shader {material.shader.name}, supported {material.shader.isSupported}";
                    return $"{name}: enabled {renderer.enabled}, isVisible {renderer.isVisible}, {shader}";
                case Behaviour behaviour:
                    return $"{name}: enabled {behaviour.enabled}";
                default:
                    return name;
            }
        }
    }
}
