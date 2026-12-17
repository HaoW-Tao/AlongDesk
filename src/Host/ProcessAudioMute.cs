using System.Runtime.InteropServices;

namespace AlongDesk;

internal static class ProcessAudioMute
{
    private static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidIAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

    public static int SetProcessMute(int processId, bool muted)
    {
        IMMDeviceEnumerator? enumerator = null;
        int updated = 0;
        try
        {
            Type? type = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator);
            if (type is null) return 0;
            enumerator = (IMMDeviceEnumerator?)Activator.CreateInstance(type);
            if (enumerator is null) return 0;
            HashSet<string> seenDevices = new(StringComparer.OrdinalIgnoreCase);
            foreach (int role in new[] { 1, 0 })
            {
                IMMDevice? device = null;
                object? managerObj = null;
                IAudioSessionEnumerator? sessions = null;
                try
                {
                    if (enumerator.GetDefaultAudioEndpoint(0, role, out device) != 0 || device is null) continue;
                    string? devId = null;
                    if (device.GetId(out devId) == 0 && devId is not null && !seenDevices.Add(devId)) continue;
                    Guid iid = IidIAudioSessionManager2;
                    if (device.Activate(ref iid, 23, IntPtr.Zero, out managerObj) != 0 || managerObj is not IAudioSessionManager2 manager)
                        continue;

                    if (manager.GetSimpleAudioVolume(IntPtr.Zero, 0, out IntPtr defaultVolPtr) == 0 && defaultVolPtr != IntPtr.Zero)
                    {
                        try
                        {
                            if (Marshal.GetObjectForIUnknown(defaultVolPtr) is ISimpleAudioVolume defaultVol)
                            {
                                Guid context = Guid.Empty;
                                if (defaultVol.SetMute(muted, ref context) == 0) updated++;
                            }
                        }
                        finally { Marshal.Release(defaultVolPtr); }
                    }

                    if (manager.GetSessionEnumerator(out sessions) != 0 || sessions is null) continue;
                    if (sessions.GetCount(out int count) != 0) continue;
                    for (int i = 0; i < count; i++)
                    {
                        if (sessions.GetSession(i, out IAudioSessionControl? control) != 0 || control is null) continue;
                        try
                        {
                            if (control is IAudioSessionControl2 control2 &&
                                control2.GetProcessId(out uint pid) == 0 && pid == (uint)processId &&
                                control is ISimpleAudioVolume volume)
                            {
                                if (volume.GetMute(out bool currentMute) == 0 && currentMute != muted)
                                {
                                    Guid context = Guid.Empty;
                                    if (volume.SetMute(muted, ref context) == 0) updated++;
                                }
                                else updated++;
                            }
                        }
                        finally { Marshal.FinalReleaseComObject(control); }
                    }
                }
                catch (COMException) { }
                catch (InvalidCastException) { }
                finally
                {
                    if (sessions is not null) Marshal.FinalReleaseComObject(sessions);
                    if (managerObj is not null) Marshal.FinalReleaseComObject(managerObj);
                    if (device is not null) Marshal.FinalReleaseComObject(device);
                }
            }
        }
        catch (COMException) { }
        finally
        {
            if (enumerator is not null) Marshal.FinalReleaseComObject(enumerator);
        }
        return updated;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? endpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice? device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? iface);
        [PreserveSig] int OpenPropertyStore(uint access, out IntPtr properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr audioSessionGuid, uint streamFlags, out IntPtr sessionControl);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr audioSessionGuid, uint streamFlags, out IntPtr audioVolume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator? sessionList);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int sessionCount);
        [PreserveSig] int GetSession(int sessionCount, out IAudioSessionControl? session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string value);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string value);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        [PreserveSig] int GetGroupingParam(out Guid groupingParam);
        [PreserveSig] int SetGroupingParam(ref Guid groupingParam, ref Guid eventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr notifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr notifications);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string value);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string value);
        [PreserveSig] int GetProcessId(out uint processId);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid eventContext);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
