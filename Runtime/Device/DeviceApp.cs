#nullable enable
using System;
using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Feeder.MCP.Editor.Playtest;
using Feeder.MCP.Player;
using UnityEngine;
using UnityEngine.Scripting;

namespace Feeder.MCP.Device
{
    // everything a phone test drives inside the app, so a new need is met from the PC and never by a new install: a cold
    // restart (with start arguments), ads, one object, saves (PlayerPrefs and files), any static member, a screenshot
    static class DeviceApp
    {
        // the answer leaves the phone before the process ends
        const float RestartDelaySeconds = 0.5f;
        const string ShotFile = "matrix-device-shot.jpg";
        const int ShotLongSide = 1600;

        [Preserve]
        [MatrixRuntimeTool("device-app", Title = "Runtime / Device App", ReadOnly = false,
            Description = "The app on the phone of a device build; the Editor tool 'device' calls it. restart (mode kill|exit, args = Unity " +
                          "start arguments such as -force-gles), ads, inspect, prefs (op list|get|set|delete|clear), files (op list|delete|clear), " +
                          "call (a static method, property or field by type and name), shot (capture, then shot-read).")]
        static string Run(
            [Description("restart | ads | inspect | prefs | files | call | shot | shot-read")] string action = "inspect",
            [Description("ads: true turns ads on, false off; empty reports the state.")] bool? on = null,
            [Description("inspect: object path as in Playtest.md, such as /HubUI/Panel/Button. files: a path under persistentDataPath.")] string? path = null,
            [Description("inspect: shader global names, comma separated, such as _Rain,_Time.")] string? globals = null,
            [Description("restart: kill (default) or exit.")] string? mode = null,
            [Description("restart: Unity start arguments for the reopened app, such as -force-gles or -force-vulkan.")] string? args = null,
            [Description("prefs: list | get | set | delete | clear. files: list | delete | clear.")] string? op = null,
            [Description("prefs: the key.")] string? key = null,
            [Description("prefs set: the value. call: arguments separated by '|'.")] string? value = null,
            [Description("prefs: int | float | string (default: the stored kind, else string).")] string? kind = null,
            [Description("call: Type.Member, such as UnityEngine.QualitySettings.SetQualityLevel or UnityEngine.Application.targetFrameRate.")] string? target = null)
        {
            switch ((action ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "restart":
                    return Restart(mode, args);
                case "ads":
                    if (on.HasValue)
                        MatrixDevice.AdsOn = on.Value;
                    return MatrixDevice.AdsReport();
                case "inspect":
                    return Inspect(path ?? string.Empty, globals ?? string.Empty);
                case "prefs":
                    return Prefs(op, key, value, kind);
                case "files":
                    return Files(op, path);
                case "call":
                    return Call(target, value);
                case "shot":
                    return Shot();
                case "shot-read":
                    return ShotRead();
                default:
                    throw new ArgumentException($"Unknown action '{action}'. Use restart, ads, inspect, prefs, files, call, shot or shot-read.");
            }
        }

        static string Restart(string? mode, string? args)
        {
            var how = string.IsNullOrWhiteSpace(mode) ? "kill" : mode!.Trim().ToLowerInvariant();
            if (how != "kill" && how != "exit")
                throw new ArgumentException($"Unknown restart mode '{mode}'. Use kill or exit.");
#if UNITY_ANDROID && !UNITY_EDITOR
            var runner = new GameObject("Matrix Device Restart") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(runner);
            var restarter = runner.AddComponent<Restarter>();
            restarter.Mode = how;
            restarter.Args = args ?? string.Empty;
            restarter.Invoke(nameof(Restarter.Now), RestartDelaySeconds);
            return $"restarting ({how}{(string.IsNullOrEmpty(args) ? string.Empty : ", args " + args)}): the app closes and opens again";
#else
            throw new InvalidOperationException("restart works in an Android device build only");
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        sealed class Restarter : MonoBehaviour
        {
            public string Mode = "kill";
            public string Args = string.Empty;

            public void Now()
            {
                Debug.Log($"[Matrix device] cold restart ({Mode})");
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                using var packages = activity.Call<AndroidJavaObject>("getPackageManager");
                using var launch = packages.Call<AndroidJavaObject>("getLaunchIntentForPackage", activity.Call<string>("getPackageName"));
                using var component = launch.Call<AndroidJavaObject>("getComponent");
                using var intents = new AndroidJavaClass("android.content.Intent");
                using var restart = intents.CallStatic<AndroidJavaObject>("makeRestartActivityTask", component);
                // UnityPlayerActivity reads its command line from the "unity" extra
                if (Args.Length > 0)
                    restart.Call<AndroidJavaObject>("putExtra", "unity", Args).Dispose();
                activity.Call("startActivity", restart);
                if (Mode == "exit")
                {
                    using var runtime = new AndroidJavaClass("java.lang.Runtime");
                    using var current = runtime.CallStatic<AndroidJavaObject>("getRuntime");
                    current.Call("exit", 0);
                }
                else
                {
                    // killed at once: Runtime.exit runs shutdown hooks and can leave a half-dead process the app reopens into
                    using var process = new AndroidJavaClass("android.os.Process");
                    process.CallStatic("killProcess", process.CallStatic<int>("myPid"));
                }
            }
        }
#endif

        static string Prefs(string? op, string? key, string? value, string? kind)
        {
            switch ((op ?? "list").Trim().ToLowerInvariant())
            {
                case "list":
                    return ListPrefs();
                case "get":
                    return $"{Need(key, "key")} = {Read(key!)}";
                case "set":
                    var type = (kind ?? Kind(key!) ?? "string").Trim().ToLowerInvariant();
                    var text = value ?? string.Empty;
                    switch (type)
                    {
                        case "int": PlayerPrefs.SetInt(Need(key, "key"), int.Parse(text, CultureInfo.InvariantCulture)); break;
                        case "float": PlayerPrefs.SetFloat(Need(key, "key"), float.Parse(text, CultureInfo.InvariantCulture)); break;
                        case "string": PlayerPrefs.SetString(Need(key, "key"), text); break;
                        default: throw new ArgumentException($"Unknown kind '{kind}'. Use int, float or string.");
                    }
                    PlayerPrefs.Save();
                    return $"{key} = {Read(key!)}";
                case "delete":
                    PlayerPrefs.DeleteKey(Need(key, "key"));
                    PlayerPrefs.Save();
                    return $"{key} deleted";
                case "clear":
                    PlayerPrefs.DeleteAll();
                    PlayerPrefs.Save();
                    return "all PlayerPrefs deleted";
                default:
                    throw new ArgumentException($"Unknown prefs op '{op}'. Use list, get, set, delete or clear.");
            }
        }

        static string Need(string? text, string name) => string.IsNullOrEmpty(text) ? throw new ArgumentException($"'{name}' is needed.") : text!;

        // PlayerPrefs cannot tell a key's kind; the sentinels below can
        static string? Kind(string key)
        {
            if (!PlayerPrefs.HasKey(key))
                return null;
            if (PlayerPrefs.GetInt(key, int.MinValue) != int.MinValue || PlayerPrefs.GetInt(key, int.MaxValue) != int.MaxValue)
                return "int";
            if (!float.IsNaN(PlayerPrefs.GetFloat(key, float.NaN)))
                return "float";
            return "string";
        }

        static string Read(string key) => Kind(key) switch
        {
            null => "(none)",
            "int" => PlayerPrefs.GetInt(key).ToString(CultureInfo.InvariantCulture) + " (int)",
            "float" => PlayerPrefs.GetFloat(key).ToString("R", CultureInfo.InvariantCulture) + " (float)",
            _ => "\"" + PlayerPrefs.GetString(key) + "\" (string)",
        };

        static string ListPrefs()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            var name = activity.Call<string>("getPackageName") + ".v2.playerprefs";
            using var shared = activity.Call<AndroidJavaObject>("getSharedPreferences", name, 0);
            using var all = shared.Call<AndroidJavaObject>("getAll");
            using var keys = all.Call<AndroidJavaObject>("keySet");
            using var iterator = keys.Call<AndroidJavaObject>("iterator");
            var names = new System.Collections.Generic.List<string>();
            while (iterator.Call<bool>("hasNext"))
                using (var next = iterator.Call<AndroidJavaObject>("next"))
                    names.Add(Uri.UnescapeDataString(next.Call<string>("toString")));
            var text = new StringBuilder();
            foreach (var stored in names.OrderBy(k => k, StringComparer.Ordinal))
                text.Append(stored).Append(" = ").Append(Read(stored)).Append('\n');
            return text.Length == 0 ? "no PlayerPrefs" : text.ToString();
#else
            throw new InvalidOperationException("prefs list works in an Android device build; use get with a key here");
#endif
        }

        static string Files(string? op, string? path)
        {
            var root = Application.persistentDataPath;
            var target = Path.GetFullPath(Path.Combine(root, path ?? string.Empty));
            if (!target.StartsWith(Path.GetFullPath(root), StringComparison.Ordinal))
                throw new ArgumentException("path must stay under persistentDataPath");
            switch ((op ?? "list").Trim().ToLowerInvariant())
            {
                case "list":
                    if (!Directory.Exists(target))
                        return File.Exists(target) ? $"{target} {new FileInfo(target).Length} B" : $"{target}: missing";
                    var text = new StringBuilder(root).Append('\n');
                    foreach (var file in new DirectoryInfo(target).GetFiles("*", SearchOption.AllDirectories).OrderBy(f => f.FullName, StringComparer.Ordinal))
                        text.Append(file.FullName.Substring(root.Length).TrimStart('/', '\\')).Append(' ').Append(file.Length).Append(" B ")
                            .Append(file.LastWriteTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture)).Append('\n');
                    return text.ToString();
                case "delete":
                    if (string.IsNullOrEmpty(path))
                        throw new ArgumentException("'path' is needed; op clear empties the whole folder");
                    if (Directory.Exists(target))
                        Directory.Delete(target, true);
                    else if (File.Exists(target))
                        File.Delete(target);
                    else
                        return $"{path}: missing";
                    return $"{path} deleted";
                case "clear":
                    var removed = 0;
                    foreach (var file in new DirectoryInfo(root).GetFiles())
                        if (!file.Name.StartsWith("matrix-device", StringComparison.Ordinal))
                        {
                            file.Delete();
                            removed++;
                        }
                    // Unity extracts its own runtime files there (il2cpp metadata, Unity caches): they stay
                    foreach (var folder in new DirectoryInfo(root).GetDirectories())
                        if (folder.Name != "il2cpp" && folder.Name != "Unity")
                        {
                            folder.Delete(true);
                            removed++;
                        }
                    return $"{removed} file(s) and folder(s) deleted from {root} (the Matrix black box and Unity's own files kept)";
                default:
                    throw new ArgumentException($"Unknown files op '{op}'. Use list, delete or clear.");
            }
        }

        // a static method, property or field of any loaded type, so a setting or a game hook needs no new probe
        static string Call(string? target, string? value)
        {
            var name = Need(target, "target");
            var dot = name.LastIndexOf('.');
            if (dot <= 0)
                throw new ArgumentException("target is Type.Member, such as UnityEngine.Application.targetFrameRate");
            var typeName = name.Substring(0, dot);
            var member = name.Substring(dot + 1);
            var type = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType(typeName, false))
                .FirstOrDefault(t => t != null)
                ?? AppDomain.CurrentDomain.GetAssemblies().SelectMany(Types).FirstOrDefault(t => t.Name == typeName || t.FullName == typeName)
                ?? throw new ArgumentException($"type '{typeName}' not found");
            var values = string.IsNullOrEmpty(value) ? Array.Empty<string>() : value!.Split('|');
            const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            var property = type.GetProperty(member, Static);
            if (property != null)
            {
                if (values.Length == 1)
                    property.SetValue(null, Convert(values[0], property.PropertyType));
                return $"{name} = {Show(property.GetValue(null))}";
            }
            var field = type.GetField(member, Static);
            if (field != null)
            {
                if (values.Length == 1)
                    field.SetValue(null, Convert(values[0], field.FieldType));
                return $"{name} = {Show(field.GetValue(null))}";
            }
            var method = type.GetMethods(Static).FirstOrDefault(m => m.Name == member && m.GetParameters().Length == values.Length)
                ?? throw new ArgumentException($"no static {member} with {values.Length} argument(s) on {type.FullName}");
            var parameters = method.GetParameters();
            object? result;
            try { result = method.Invoke(null, values.Select((v, i) => Convert(v, parameters[i].ParameterType)).ToArray()); }
            catch (TargetInvocationException e) when (e.InnerException != null) { throw new InvalidOperationException($"{name} threw {e.InnerException.GetType().Name}: {e.InnerException.Message}"); }
            return method.ReturnType == typeof(void) ? $"{name} called" : $"{name} returned {Show(result)}";
        }

        static Type[] Types(Assembly assembly)
        {
            try { return assembly.GetTypes(); }
            catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null).ToArray()!; }
        }

        static object? Convert(string text, Type type)
        {
            var underlying = Nullable.GetUnderlyingType(type) ?? type;
            if (underlying == typeof(string))
                return text;
            if (underlying.IsEnum)
                return Enum.Parse(underlying, text, true);
            return System.Convert.ChangeType(text, underlying, CultureInfo.InvariantCulture);
        }

        static string Show(object? value) => value switch
        {
            null => "null",
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };

        // a capture needs the end of a frame: shot starts it, shot-read returns the JPG of the last one
        static string Shot()
        {
            var runner = new GameObject("Matrix Device Shot") { hideFlags = HideFlags.HideAndDontSave };
            runner.AddComponent<ShotTaker>();
            return "capturing";
        }

        sealed class ShotTaker : MonoBehaviour
        {
            IEnumerator Start()
            {
                yield return new WaitForEndOfFrame();
                var screen = ScreenCapture.CaptureScreenshotAsTexture();
                var scale = Mathf.Min(1f, (float)ShotLongSide / Mathf.Max(screen.width, screen.height));
                var width = Mathf.RoundToInt(screen.width * scale);
                var height = Mathf.RoundToInt(screen.height * scale);
                var scaled = RenderTexture.GetTemporary(width, height);
                Graphics.Blit(screen, scaled);
                var previous = RenderTexture.active;
                RenderTexture.active = scaled;
                var small = new Texture2D(width, height, TextureFormat.RGB24, false);
                small.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                small.Apply();
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(scaled);
                File.WriteAllBytes(Path.Combine(Application.persistentDataPath, ShotFile), small.EncodeToJPG(85));
                Destroy(screen);
                Destroy(small);
                Destroy(gameObject);
            }
        }

        static string ShotRead()
        {
            var file = Path.Combine(Application.persistentDataPath, ShotFile);
            if (!File.Exists(file))
                throw new InvalidOperationException("no screenshot yet: call action=shot first");
            var info = new FileInfo(file);
            var age = (DateTime.Now - info.LastWriteTime).TotalSeconds;
            return $"{age.ToString("0.0", CultureInfo.InvariantCulture)}\n" + System.Convert.ToBase64String(File.ReadAllBytes(file));
        }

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
