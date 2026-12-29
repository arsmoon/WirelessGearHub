using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using WirelessGearHub.Models;

namespace WirelessGearHub.Services.Backends;

/// <summary>
/// Event-driven WASAPI audio &amp; input monitor.
/// Keeps a single MMDeviceEnumerator + IMMNotificationClient and caches matched headset endpoints
/// so routine polls NEVER enumerate all system audio endpoints or call FriendlyName/OpenPropertyStore.
/// Eliminates the P0 ~90% CPU &amp; COM handle leak bug.
/// </summary>
public sealed class AudioAndUsageMonitor : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    private sealed class CachedEndpoint : IDisposable
    {
        public string Id { get; init; } = string.Empty;
        public string SlotKey { get; init; } = string.Empty;
        public string FriendlyName { get; init; } = string.Empty;
        public DataFlow Flow { get; init; }
        public MMDevice? Device { get; set; }

        public void Dispose()
        {
            try { Device?.Dispose(); } catch { }
            Device = null;
        }
    }

    private sealed class AudioNotificationClient : IMMNotificationClient
    {
        private readonly Action _onChanged;
        public AudioNotificationClient(Action onChanged) => _onChanged = onChanged;

        public void OnDeviceStateChanged(string deviceId, DeviceState newState) => _onChanged();
        public void OnDeviceAdded(string pwstrDeviceId) => _onChanged();
        public void OnDeviceRemoved(string deviceId) => _onChanged();
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) => _onChanged();
        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
        {
            // Only rebuild if friendly name changed
            if (key.formatId == PropertyKeys.PKEY_Device_FriendlyName.formatId &&
                key.propertyId == PropertyKeys.PKEY_Device_FriendlyName.propertyId)
            {
                _onChanged();
            }
        }
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    private readonly object _sync = new();
    private MMDeviceEnumerator? _enumerator;
    private AudioNotificationClient? _notificationClient;
    private readonly List<CachedEndpoint> _matchedRender = new();
    private readonly List<CachedEndpoint> _matchedCapture = new();
    private string? _defaultRenderId;
    private string? _defaultCaptureId;
    private volatile bool _topologyDirty = true;
    private bool _disposed;

    public double GetSystemInputIdleSeconds()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return 999.0;
        return (uint)(Environment.TickCount - info.dwTime) / 1000.0;
    }

    public bool HasMatchedHeadsetEndpoints
    {
        get
        {
            lock (_sync)
            {
                EnsureCacheFreshLocked();
                return _matchedRender.Count > 0 || _matchedCapture.Count > 0;
            }
        }
    }

    public Dictionary<string, AudioEndpointStatus> PollHeadsetAudioStatus()
    {
        var result = new Dictionary<string, AudioEndpointStatus>(StringComparer.OrdinalIgnoreCase);
        if (_disposed) return result;

        lock (_sync)
        {
            if (_disposed) return result;
            try
            {
                EnsureCacheFreshLocked();
                if (_matchedRender.Count == 0 && _matchedCapture.Count == 0)
                    return result;

                foreach (var ep in _matchedRender)
                {
                    var dev = ep.Device;
                    if (dev == null) continue;
                    float peak = 0f;
                    int volumePct = 0;
                    bool isMuted = false;

                    try { peak = dev.AudioMeterInformation.MasterPeakValue; } catch { }
                    try
                    {
                        volumePct = (int)Math.Round(dev.AudioEndpointVolume.MasterVolumeLevelScalar * 100f);
                        isMuted = dev.AudioEndpointVolume.Mute;
                    }
                    catch { }

                    bool isDefault = string.Equals(ep.Id, _defaultRenderId, StringComparison.OrdinalIgnoreCase);
                    bool isPlaying = peak > 0.004f;

                    if (!result.TryGetValue(ep.SlotKey, out var existing) || isPlaying || (isDefault && !existing.IsAudioPlaying))
                    {
                        result[ep.SlotKey] = new AudioEndpointStatus
                        {
                            IsPresent = true,
                            IsDefaultPlayback = isDefault || (existing?.IsDefaultPlayback ?? false),
                            IsDefaultCapture = existing?.IsDefaultCapture ?? false,
                            IsAudioPlaying = isPlaying || (existing?.IsAudioPlaying ?? false),
                            PeakLevel = Math.Max(peak, existing?.PeakLevel ?? 0f),
                            VolumePercent = volumePct,
                            IsMuted = isMuted,
                            EndpointName = ep.FriendlyName
                        };
                    }
                }

                foreach (var ep in _matchedCapture)
                {
                    bool isDefCap = string.Equals(ep.Id, _defaultCaptureId, StringComparison.OrdinalIgnoreCase);
                    if (result.TryGetValue(ep.SlotKey, out var status))
                    {
                        status.IsDefaultCapture |= isDefCap;
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Audio poll error, scheduling topology refresh: {ex.Message}");
                _topologyDirty = true;
            }
        }

        return result;
    }

    private void EnsureCacheFreshLocked()
    {
        if (_enumerator == null)
        {
            _enumerator = new MMDeviceEnumerator();
            _notificationClient = new AudioNotificationClient(() => _topologyDirty = true);
            try { _enumerator.RegisterEndpointNotificationCallback(_notificationClient); } catch { }
            _topologyDirty = true;
        }

        if (!_topologyDirty) return;
        _topologyDirty = false;

        ClearCachedEndpointsLocked();

        try
        {
            using var defRender = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            _defaultRenderId = defRender.ID;
        }
        catch { _defaultRenderId = null; }

        try
        {
            using var defCapture = _enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            _defaultCaptureId = defCapture.ID;
        }
        catch { _defaultCaptureId = null; }

        ScanFlowLocked(DataFlow.Render, _matchedRender, keepDevice: true);
        ScanFlowLocked(DataFlow.Capture, _matchedCapture, keepDevice: false);
    }

    private void ScanFlowLocked(DataFlow flow, List<CachedEndpoint> target, bool keepDevice)
    {
        if (_enumerator == null) return;
        MMDeviceCollection? collection = null;
        try
        {
            collection = _enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active);
            foreach (var dev in collection)
            {
                bool retained = false;
                try
                {
                    string name = dev.FriendlyName ?? string.Empty;
                    string? slotKey = MatchHeadsetSlot(name);
                    if (slotKey != null)
                    {
                        target.Add(new CachedEndpoint
                        {
                            Id = dev.ID,
                            SlotKey = slotKey,
                            FriendlyName = name,
                            Flow = flow,
                            Device = keepDevice ? dev : null
                        });
                        retained = keepDevice;
                    }
                }
                catch { }
                finally
                {
                    if (!retained)
                    {
                        try { dev.Dispose(); } catch { }
                    }
                }
            }
        }
        catch { }
        finally
        {
            collection = null;
        }
    }

    private void ClearCachedEndpointsLocked()
    {
        foreach (var e in _matchedRender) e.Dispose();
        foreach (var e in _matchedCapture) e.Dispose();
        _matchedRender.Clear();
        _matchedCapture.Clear();
    }

    private static string? MatchHeadsetSlot(string friendlyName)
    {
        if (string.IsNullOrWhiteSpace(friendlyName)) return null;
        string upper = friendlyName.ToUpperInvariant();
        if (upper.Contains("ROG ") || upper.Contains("ROG_") || upper.Contains("PELTA") ||
            upper.Contains("DELTA II") || upper.Contains("CETRA") || upper.Contains("STRIX GO") ||
            upper.Contains("GJALLAR"))
            return "rog_headset";
        if (upper.Contains("RAZER") || upper.Contains("BLACKSHARK") || upper.Contains("BARRACUDA") ||
            upper.Contains("KRAKEN") || upper.Contains("NARI") || upper.Contains("HAMMERHEAD"))
            return "razer_headset";
        if (upper.Contains("ATK ") || upper.Contains("ATK-") || upper.Contains("NEPTUNE N9") ||
            upper.Contains("MERCURY M1") || upper.Contains("VGN "))
            return "atk_headset";
        if (upper.Contains("INZONE") || upper.Contains("H9 II") || upper.Contains("H9II") || upper.Contains("WH-G9"))
            return "sony_h9ii";
        if (upper.Contains("GM01") || upper.Contains("MOONDROP") || upper.Contains("MAESTRO") ||
            upper.Contains("MD-HP-048") || friendlyName.Contains("水月雨"))
            return "moondrop_gm01pro";
        return null;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            ClearCachedEndpointsLocked();
            if (_enumerator != null)
            {
                if (_notificationClient != null)
                {
                    try { _enumerator.UnregisterEndpointNotificationCallback(_notificationClient); } catch { }
                }
                try { _enumerator.Dispose(); } catch { }
                _enumerator = null;
            }
        }
    }
}
