using System;
using System.Collections.Generic;
using WinUIMusicPlayer.Model;

namespace WinUIMusicPlayer.Helper;

/// <summary>Projects the advanced output routes into one choice per Windows endpoint.</summary>
internal static class OutputDeviceChoices
{
    internal static bool IsDefault(BassOutputDevice device)
        => device.Name == "DefaultDevice" && string.IsNullOrEmpty(device.EndpointId);

    internal static IReadOnlyList<BassOutputDevice> Build(IEnumerable<BassOutputDevice> devices, BassOutputDevice? selected)
    {
        string mode = selected?.OutputMode.StartsWith("Wasapi", StringComparison.Ordinal) == true
            ? selected.OutputMode : "WasapiShared";
        string defaultMode = selected?.OutputMode == "DirectSound" ? "DirectSound" : mode;
        BassOutputDevice? defaultDevice = null;
        var endpoints = new Dictionary<string, BassOutputDevice>(StringComparer.OrdinalIgnoreCase);
        foreach (var device in devices)
        {
            if (IsDefault(device))
            {
                if (defaultDevice is null || device.OutputMode == defaultMode)
                    defaultDevice = device;
                continue;
            }
            if (!device.OutputMode.StartsWith("Wasapi", StringComparison.Ordinal) || string.IsNullOrEmpty(device.EndpointId))
                continue;
            if (!endpoints.TryGetValue(device.EndpointId, out var existing) ||
                (existing.OutputMode != mode && (device.OutputMode == mode || device.OutputMode == "WasapiShared")))
                endpoints[device.EndpointId] = device;
        }
        var choices = new List<BassOutputDevice>(endpoints.Count + 1);
        if (defaultDevice is not null) choices.Add(defaultDevice);
        choices.AddRange(endpoints.Values);
        return choices;
    }
}
