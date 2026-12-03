#nullable enable
using System;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace Feeder.MCP.Editor.Device
{
    // a fresh install would stop a device test at a consent screen drawn by the ad SDK, outside the game, where no flow
    // can tap; the device build turns it off while it builds and puts the project's value back after, even on failure.
    // AppLovin MAX "Terms and Privacy Policy Flow" is handled when the package is there; other SDKs use
    // MatrixDeviceBuild.IsBuilding from the project's own build step
    internal static class DeviceBuildConsent
    {
        const string AppLovinSettings = "AppLovinMax.Scripts.IntegrationManager.Editor.AppLovinInternalSettings";

        public static IDisposable Off()
        {
            var type = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType(AppLovinSettings, false))
                .FirstOrDefault(t => t != null);
            if (type == null)
                return Nothing.Instance;
            var instance = type.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            // the field, not the property: the property setter rewrites tracking texts
            var flag = type.GetField("consentFlowEnabled", BindingFlags.Instance | BindingFlags.NonPublic);
            if (instance == null || flag == null || flag.FieldType != typeof(bool))
            {
                Debug.LogWarning("[Matrix device] AppLovin MAX settings changed shape; the device build keeps its consent screen");
                return Nothing.Instance;
            }
            if (!(bool)flag.GetValue(instance))
                return Nothing.Instance;
            flag.SetValue(instance, false);
            Debug.Log("[Matrix device] AppLovin MAX terms and privacy flow off for this device build only; the settings file is not touched");
            return new Restore(() => flag.SetValue(instance, true));
        }

        sealed class Restore : IDisposable
        {
            Action? _undo;
            public Restore(Action undo) => _undo = undo;
            public void Dispose()
            {
                _undo?.Invoke();
                _undo = null;
            }
        }

        sealed class Nothing : IDisposable
        {
            public static readonly Nothing Instance = new Nothing();
            public void Dispose() { }
        }
    }
}
