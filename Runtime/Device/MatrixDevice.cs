#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Feeder.MCP.Player;
using UnityEngine;

namespace Feeder.MCP.Device
{
    /// <summary>
    /// A device build (scripting define MATRIX_DEVICE) links itself to the Matrix server of the PC it was built on,
    /// over the LAN listener, with the address and token the build wrote into <see cref="ConfigResource"/>.
    /// </summary>
    public static class MatrixDevice
    {
        public const string ConfigResource = "MatrixDevice";
        const float WarnAfterSeconds = 10f;

        [Serializable]
        public sealed class Config
        {
            public string host = string.Empty;
            // every address the PC had at build time; when none answers the app asks the LAN (DeviceDiscovery on the server)
            public string[] hosts = Array.Empty<string>();
            public int port;
            public string token = string.Empty;
            public string project = string.Empty;
        }

        static Config? _config;
        // host:port found off the main thread; the status object links once it is set
        static volatile string? _found;
        static string _address = string.Empty;
        static Action<bool>? _adsSwitch;

        const string AdsKey = "Feeder.Matrix.Device.Ads";

        public static string Address => _address.Length > 0 ? _address : _config == null ? string.Empty : _config.host + ":" + _config.port;
        public static string Host => Address.Split(':')[0];

        /// <summary>
        /// The project's ads on/off, registered from a file under <c>#if MATRIX_DEVICE</c> as early as the ads code allows,
        /// for example <c>MatrixDevice.AdsSwitch = on =&gt; AdsOff.Set(!on);</c>. It is called at once with <see cref="AdsOn"/>,
        /// so a device build starts with ads off unless a test turned them on.
        /// </summary>
        public static Action<bool>? AdsSwitch
        {
            get => _adsSwitch;
            set
            {
                _adsSwitch = value;
                value?.Invoke(AdsOn);
            }
        }

        /// <summary>Whether the project's ads run in this device build; kept across restarts, off by default.</summary>
        public static bool AdsOn
        {
            get => PlayerPrefs.GetInt(AdsKey, 0) == 1;
            set
            {
                PlayerPrefs.SetInt(AdsKey, value ? 1 : 0);
                PlayerPrefs.Save();
                _adsSwitch?.Invoke(value);
            }
        }

        /// <summary>For a flow step: <c>call MatrixDevice.Ads false</c>.</summary>
        public static string Ads(bool on)
        {
            AdsOn = on;
            return AdsReport();
        }

        internal static string AdsReport() => _adsSwitch == null
            ? $"ads {(AdsOn ? "on" : "off")} (kept for the next start), but no ads switch is registered: set MatrixDevice.AdsSwitch in a file under #if MATRIX_DEVICE (skill matrix-phone)"
            : $"ads {(AdsOn ? "on" : "off")}; a running ad is not closed, restart the app to start clean";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AutoConnect()
        {
            // the Editor links play mode on its own (Server > Link Play Mode As Player)
            if (Application.isEditor || MatrixPlayer.IsConnected)
                return;
            var asset = Resources.Load<TextAsset>(ConfigResource);
            if (asset == null)
            {
                Debug.LogWarning("[Matrix device] no " + ConfigResource + " config in this build; build it from Matrix Device in Unity.");
                return;
            }
            _config = JsonUtility.FromJson<Config>(asset.text);
            // a phone whose screen times out stops the app, and Android then freezes it: the Matrix can no longer reach it
            Screen.sleepTimeout = SleepTimeout.NeverSleep;
            var config = _config;
            _ = Task.Run(() => _found = FindPc(config));
            var status = new GameObject("Matrix Device Status") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(status);
            status.AddComponent<MatrixDeviceStatus>();
        }

        // turns the warning on only while the PC cannot be reached: an enabled OnGUI costs the game an IMGUI pass and
        // garbage every frame
        sealed class MatrixDeviceStatus : MonoBehaviour
        {
            MatrixDeviceWarning? _warning;

            void Awake()
            {
                _warning = gameObject.AddComponent<MatrixDeviceWarning>();
                _warning.enabled = false;
            }

            void Update()
            {
                if (_address.Length == 0 && _found != null && _config != null)
                {
                    _address = _found;
                    var parts = _address.Split(':');
                    MatrixPlayer.Connect(parts[0], int.Parse(parts[1]), _config.token, _config.project);
                }
                _warning!.enabled = !MatrixPlayer.IsConnected && Time.realtimeSinceStartup >= WarnAfterSeconds;
            }
        }

        // the build's own addresses first, then a LAN broadcast the server answers; tries until the PC is back
        static string FindPc(Config config)
        {
            var hosts = new List<string>();
            foreach (var host in new[] { config.host }.Concat(config.hosts))
                if (host.Length > 0 && !hosts.Contains(host))
                    hosts.Add(host);
            for (var round = 1; ; round++)
            {
                foreach (var host in hosts)
                    if (Reachable(host, config.port))
                        return host + ":" + config.port;
                var asked = Discover(config.port);
                if (asked != null)
                {
                    Debug.Log("[Matrix device] the PC answered from a new address: " + asked);
                    return asked;
                }
                Thread.Sleep(Math.Min(15000, 2000 * round));
            }
        }

        static bool Reachable(string host, int port)
        {
            try
            {
                using var tcp = new TcpClient();
                return tcp.ConnectAsync(host, port).Wait(1500) && tcp.Connected;
            }
            catch (Exception)
            {
                return false;
            }
        }

        static string? Discover(int port)
        {
            try
            {
                using var udp = new UdpClient { EnableBroadcast = true };
                udp.Client.ReceiveTimeout = 2000;
                var ask = Encoding.UTF8.GetBytes("feeder-matrix?");
                udp.Send(ask, ask.Length, new IPEndPoint(IPAddress.Broadcast, port));
                var from = new IPEndPoint(IPAddress.Any, 0);
                var answer = Encoding.UTF8.GetString(udp.Receive(ref from));
                const string Prefix = "feeder-matrix ";
                return answer.StartsWith(Prefix, StringComparison.Ordinal) && int.TryParse(answer.Substring(Prefix.Length), out var found)
                    ? from.Address + ":" + found
                    : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // a line in the corner while the PC cannot be reached, so the tester knows to check the network
        sealed class MatrixDeviceWarning : MonoBehaviour
        {
            GUIStyle? _style;

            void OnGUI()
            {
                _style ??= new GUIStyle(GUI.skin.label)
                {
                    fontSize = Mathf.Max(14, Screen.height / 60),
                    normal = { textColor = new Color(1f, 0.4f, 0.4f), background = Texture2D.whiteTexture },
                };
                var text = "Matrix: cannot reach the PC at " + Address;
                var size = _style.CalcSize(new GUIContent(text));
                var previous = GUI.backgroundColor;
                GUI.backgroundColor = new Color(0f, 0f, 0f, 0.75f);
                GUI.Label(new Rect(8, 8, size.x + 8, size.y), text, _style);
                GUI.backgroundColor = previous;
            }
        }
    }
}
