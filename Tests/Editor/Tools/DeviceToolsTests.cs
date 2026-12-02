#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using Feeder.MCP.Device;
using Feeder.MCP.Editor.API;
using Feeder.MCP.Editor.Device;
using Feeder.MCP.Editor.Playtest;
using Feeder.MCP.Player;
using NUnit.Framework;
using UnityEngine;

namespace Feeder.MCP.Editor.Tests.Tools
{
    public sealed class DeviceToolsTests
    {
        const string AdsKey = "Feeder.Matrix.Device.Ads";
        bool _hadAds;
        int _ads;

        [SetUp]
        public void SaveAds()
        {
            _hadAds = PlayerPrefs.HasKey(AdsKey);
            _ads = PlayerPrefs.GetInt(AdsKey, 0);
        }

        [TearDown]
        public void RestoreAds()
        {
            MatrixDevice.AdsSwitch = null;
            if (_hadAds)
                PlayerPrefs.SetInt(AdsKey, _ads);
            else
                PlayerPrefs.DeleteKey(AdsKey);
        }

        [Test]
        public void PlayerTool_UnknownArgument_IsRefusedWithTheRightNames()
        {
            var tools = MatrixPlayerTools.Scan();

            var error = Assert.Throws<ToolException>(() => tools.Run("runtime-ping", Encoding.UTF8.GetBytes("{\"msg\":\"hello\"}")));

            StringAssert.Contains("'msg'", error!.Message);
            StringAssert.Contains("message", error.Message);
        }

        [Test]
        public void DeviceApp_IsARuntimeTool()
        {
            var snapshot = MatrixPlayerTools.Scan().Snapshot("p");

            CollectionAssert.Contains(snapshot.Tools.Select(t => t.Name).ToArray(), "device-app");
        }

        [Test]
        public void AdsSwitch_StartsOffAndFollowsTheStoredChoice()
        {
            PlayerPrefs.DeleteKey(AdsKey);
            bool? last = null;

            MatrixDevice.AdsSwitch = on => last = on;
            Assert.AreEqual(false, last, "a device build starts with ads off");

            StringAssert.Contains("ads on", MatrixDevice.Ads(true));
            Assert.AreEqual(true, last);
            Assert.IsTrue(MatrixDevice.AdsOn, "kept for the next start");
        }

        [Test]
        public void Ads_WithoutASwitch_SaysHowToRegisterOne()
        {
            MatrixDevice.AdsSwitch = null;

            StringAssert.Contains("MatrixDevice.AdsSwitch", MatrixDevice.Ads(false));
        }

        [Test]
        public void DeviceBuild_IsNotBuildingOutsideABuild_AndConsentOffIsHarmlessWithoutAppLovin()
        {
            Assert.IsFalse(MatrixDeviceBuild.IsBuilding);
            Assert.DoesNotThrow(() => DeviceBuildConsent.Off().Dispose());
        }

        [Test]
        public void Explain_NoPlayer_PointsAtAScreenInFront()
        {
            StringAssert.Contains("an ad", Tool_Device.Explain("[unity_unavailable] No player is linked to the matrix, so 'x' cannot run."));
            Assert.AreEqual("other failure", Tool_Device.Explain("other failure"));
        }

        [TestCase("- click-if /Canvas/Popup/Close 3")]
        [TestCase("- click-if \"Skip\"")]
        public void ClickIf_Parses(string line)
        {
            var path = Path.Combine(Path.GetTempPath(), "MxPlaytestClickIf_" + Guid.NewGuid().ToString("N") + ".md");
            File.WriteAllText(path, "## Flow: probe\n" + line);
            try
            {
                var file = PlaytestFile.Load(path);
                CollectionAssert.IsEmpty(file.Errors);
                Assert.AreEqual("click-if", file.Flows["probe"][0].Verb);
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}
