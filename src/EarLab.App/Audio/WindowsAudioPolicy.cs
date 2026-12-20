using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace EarLab.App.Audio;

/// <summary>
/// Windows 默认音频设备接管与还原工具（用户态 IPolicyConfig COM）。
/// 用于在启动「RLA 虚拟声卡」时一键设为系统默认输出，停止或退出时自动还原原物理 DAC。
/// </summary>
public static class WindowsAudioPolicy
{
    public static string? GetDefaultRenderDeviceId()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            using var dev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return dev?.ID;
        }
        catch { return null; }
    }

    public static string? GetDefaultRenderDeviceName()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            using var dev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return dev?.FriendlyName;
        }
        catch { return null; }
    }

    public static bool TrySetDefaultRenderDevice(string deviceId, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            error = "设备 ID 为空。";
            return false;
        }
        try
        {
            var policy = (IPolicyConfig)new PolicyConfigClient();
            try
            {
                foreach (ERole role in new[] { ERole.Console, ERole.Multimedia, ERole.Communications })
                {
                    int hr = policy.SetDefaultEndpoint(deviceId, role);
                    if (hr != 0)
                    {
                        error = $"系统切换默认输出返回错误码 0x{hr:X8}。";
                        return false;
                    }
                }
                return true;
            }
            finally
            {
                if (Marshal.IsComObject(policy)) Marshal.ReleaseComObject(policy);
            }
        }
        catch (Exception ex)
        {
            error = "无法切换 Windows 默认输出：" + ex.Message;
            return false;
        }
    }

    private enum ERole
    {
        Console = 0,
        Multimedia = 1,
        Communications = 2
    }

    [ComImport]
    [Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfigClient { }

    [ComImport]
    [Guid("f8679f50-850a-41cf-9c72-430f290290c8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(string pszDeviceName, IntPtr ppFormat);
        [PreserveSig] int GetDeviceFormat(string pszDeviceName, int bDefault, IntPtr ppFormat);
        [PreserveSig] int ResetDeviceFormat(string pszDeviceName);
        [PreserveSig] int SetDeviceFormat(string pszDeviceName, IntPtr pEndpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod(string pszDeviceName, int bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod);
        [PreserveSig] int SetProcessingPeriod(string pszDeviceName, IntPtr pmftPeriod);
        [PreserveSig] int GetShareMode(string pszDeviceName, IntPtr pMode);
        [PreserveSig] int SetShareMode(string pszDeviceName, IntPtr mode);
        [PreserveSig] int GetPropertyValue(string pszDeviceName, int bFxStore, IntPtr key, IntPtr pv);
        [PreserveSig] int SetPropertyValue(string pszDeviceName, int bFxStore, IntPtr key, IntPtr pv);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, ERole role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, [MarshalAs(UnmanagedType.Bool)] bool bVisible);
    }
}

/// <summary>P2 设备热插拔监听器：捕捉 DAC 插拔事件并通知会话刷新与自动路由。</summary>
public sealed class AudioDeviceWatcher : IDisposable
{
    private readonly MMDeviceEnumerator _enumerator;
    private readonly Client _client;
    private bool _disposed;

    public event Action<string, DeviceState>? DeviceStateChanged;
    public event Action<string>? DeviceAdded;
    public event Action<string>? DeviceRemoved;

    public AudioDeviceWatcher()
    {
        _enumerator = new MMDeviceEnumerator();
        _client = new Client(this);
        try { _enumerator.RegisterEndpointNotificationCallback(_client); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _enumerator.UnregisterEndpointNotificationCallback(_client); } catch { }
        try { _enumerator.Dispose(); } catch { }
    }

    private sealed class Client : IMMNotificationClient
    {
        private readonly AudioDeviceWatcher _owner;
        public Client(AudioDeviceWatcher owner) => _owner = owner;
        public void OnDeviceStateChanged(string deviceId, DeviceState newState) => _owner.DeviceStateChanged?.Invoke(deviceId, newState);
        public void OnDeviceAdded(string pwstrDeviceId) => _owner.DeviceAdded?.Invoke(pwstrDeviceId);
        public void OnDeviceRemoved(string deviceId) => _owner.DeviceRemoved?.Invoke(deviceId);
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) { }
        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
    }
}
