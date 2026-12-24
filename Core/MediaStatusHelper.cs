using System;
using System.Runtime.InteropServices;

namespace AuraWindows.Core
{
    /// <summary>
    /// Zero-dependency Windows Core Audio detector (IAudioMeterInformation + IAudioSessionManager2)
    /// reporting whether audio/media is currently playing ("SPIELT GERADE") or idle ("PAUSIERT").
    /// </summary>
    public static class MediaStatusHelper
    {
        private const int ERender = 0;
        private const int EMultimedia = 1;
        private const uint ClsCtxAll = 0x17;
        private const int AudioSessionStateActive = 1;

        private static readonly Guid ClsidMmDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly Guid IidIAudioMeterInformation = new("C02216F6-8C67-4B5B-9D00-D008E73E0064");
        private static readonly Guid IidIAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IntPtr ppDevices);

            [PreserveSig]
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? ppEndpoint);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? ppInterface);
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation
        {
            [PreserveSig]
            int GetPeakValue(out float pfPeak);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            [PreserveSig]
            int GetAudioSessionControl(IntPtr audioSessionGuid, uint streamFlags, out IntPtr sessionControl);

            [PreserveSig]
            int GetSimpleAudioVolume(IntPtr audioSessionGuid, uint streamFlags, out IntPtr audioVolume);

            [PreserveSig]
            int GetSessionEnumerator(out IAudioSessionEnumerator? sessionEnum);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            [PreserveSig]
            int GetCount(out int sessionCount);

            [PreserveSig]
            int GetSession(int sessionCount, out IAudioSessionControl? session);
        }

        [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl
        {
            [PreserveSig]
            int GetState(out int pRetVal);
        }

        public static string GetMediaStatus()
        {
            return IsAudioPlaying() ? "SPIELT GERADE" : "PAUSIERT";
        }

        public static bool IsAudioPlaying()
        {
            object? rawEnum = null;
            IMMDevice? device = null;
            object? rawMeter = null;
            object? rawMgr = null;
            IAudioSessionEnumerator? sessionEnum = null;

            try
            {
                Type? enumType = Type.GetTypeFromCLSID(ClsidMmDeviceEnumerator);
                if (enumType == null) return false;

                rawEnum = Activator.CreateInstance(enumType);
                if (rawEnum is not IMMDeviceEnumerator enumerator) return false;

                if (enumerator.GetDefaultAudioEndpoint(ERender, EMultimedia, out device) != 0 || device == null)
                    return false;

                // 1. Fast peak-meter check (instant true if live audio signal is outputting)
                Guid meterGuid = IidIAudioMeterInformation;
                if (device.Activate(ref meterGuid, ClsCtxAll, IntPtr.Zero, out rawMeter) == 0
                    && rawMeter is IAudioMeterInformation meter
                    && meter.GetPeakValue(out float peak) == 0
                    && peak > 0.0005f)
                {
                    return true;
                }

                // 2. Fallback session-state check (catches soft/quiet passages in active playback)
                Guid mgrGuid = IidIAudioSessionManager2;
                if (device.Activate(ref mgrGuid, ClsCtxAll, IntPtr.Zero, out rawMgr) == 0
                    && rawMgr is IAudioSessionManager2 mgr
                    && mgr.GetSessionEnumerator(out sessionEnum) == 0
                    && sessionEnum != null
                    && sessionEnum.GetCount(out int count) == 0)
                {
                    int limit = Math.Min(count, 32);
                    for (int i = 0; i < limit; i++)
                    {
                        IAudioSessionControl? ctrl = null;
                        try
                        {
                            if (sessionEnum.GetSession(i, out ctrl) == 0 && ctrl != null
                                && ctrl.GetState(out int state) == 0
                                && state == AudioSessionStateActive)
                            {
                                return true;
                            }
                        }
                        finally
                        {
                            if (ctrl != null) Marshal.ReleaseComObject(ctrl);
                        }
                    }
                }

                return false;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (sessionEnum != null) try { Marshal.ReleaseComObject(sessionEnum); } catch { }
                if (rawMgr != null) try { Marshal.ReleaseComObject(rawMgr); } catch { }
                if (rawMeter != null) try { Marshal.ReleaseComObject(rawMeter); } catch { }
                if (device != null) try { Marshal.ReleaseComObject(device); } catch { }
                if (rawEnum != null) try { Marshal.ReleaseComObject(rawEnum); } catch { }
            }
        }
    }
}
