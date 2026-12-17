/* KeeChallenge--Provides Yubikey challenge-response capability to Keepass
*  Copyright (C) 2014  Ben Rush
*
*  This program is free software; you can redistribute it and/or
*  modify it under the terms of the GNU General Public License
*  as published by the Free Software Foundation; either version 3
*  of the License, or (at your option) any later version.
*
*  This program is distributed in the hope that it will be useful,
*  but WITHOUT ANY WARRANTY; without even the implied warranty of
*  MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
*  GNU General Public License for more details.
*
*  You should have received a copy of the GNU General Public License
*  along with this program; if not, write to the Free Software
*  Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.
*/

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace KeeChallenge
{
    /// <summary>
    /// YubiKey HMAC-SHA1 challenge-response over the OTP USB HID interface, using only
    /// Windows' own hid.dll, setupapi.dll and kernel32.dll. No bundled native code.
    /// </summary>
    public sealed class HidOtpProvider : IChallengeResponseProvider
    {
        internal const string ErrorNoDevice = "No YubiKey was found. Insert the key and check that its OTP interface is enabled.";
        internal const string ErrorMultipleDevices = "More than one YubiKey is connected. Connect only the key for this database.";
        internal const string ErrorOpenFailed = "The YubiKey could not be opened. Close other programs that may be using it and retry.";
        internal const string ErrorNoStatus = "The YubiKey did not respond. Remove and reinsert it, then retry.";
        internal const string ErrorNotOpen = "The YubiKey is not connected.";
        internal const string ErrorInvalidChallenge = "Invalid challenge length.";
        internal const string ErrorIo = "Communication with the YubiKey failed. Remove and reinsert it, then retry.";

        private readonly Func<IList<string>> enumerate;
        private readonly Func<string, IOtpHidTransport> open;
        private readonly object sync = new object();
        private IOtpHidTransport transport;
        private volatile bool cancelRequested;
        private volatile bool waitingForTouch;

        public HidOtpProvider() : this(Win32OtpHid.FindOtpInterfaces, Win32OtpHid.Open) { }

        /// <summary>Test seam: device enumeration and opening.</summary>
        internal HidOtpProvider(Func<IList<string>> enumerate, Func<string, IOtpHidTransport> open)
        {
            if (enumerate == null) throw new ArgumentNullException("enumerate");
            if (open == null) throw new ArgumentNullException("open");
            this.enumerate = enumerate;
            this.open = open;
        }

        public uint ResponseLength { get { return OtpHidProtocol.HmacResponseBytes; } }

        public string LastError { get; private set; }

        internal bool WaitingForTouch { get { return waitingForTouch; } }

        internal Version FirmwareVersion { get; private set; }

        public bool Init()
        {
            Close();
            LastError = null;
            cancelRequested = false;

            IList<string> paths;
            try { paths = enumerate(); }
            catch (Exception ex)
            {
                Diagnostics.TraceException("YubiKey enumeration failed.", ex);
                LastError = ErrorNoDevice;
                return false;
            }

            if (paths == null || paths.Count == 0) { LastError = ErrorNoDevice; return false; }
            if (paths.Count > 1) { LastError = ErrorMultipleDevices; return false; }

            IOtpHidTransport opened;
            try { opened = open(paths[0]); }
            catch (Exception ex)
            {
                Diagnostics.TraceException("YubiKey open failed.", ex);
                opened = null;
            }
            if (opened == null) { LastError = ErrorOpenFailed; return false; }

            try
            {
                FirmwareVersion = OtpHidProtocol.ReadFirmwareVersion(opened);
            }
            catch (Exception ex)
            {
                Diagnostics.TraceException("YubiKey status read failed.", ex);
                opened.Dispose();
                LastError = ErrorNoStatus;
                return false;
            }

            lock (sync) { transport = opened; }
            return true;
        }

        public bool ChallengeResponse(YubiSlot slot, byte[] challenge, out byte[] response, Func<bool> shouldCancel = null)
        {
            response = new byte[OtpHidProtocol.HmacResponseBytes];
            LastError = null;

            if (challenge == null || challenge.Length == 0 || challenge.Length > OtpHidProtocol.SlotDataSize)
            {
                LastError = ErrorInvalidChallenge;
                return false;
            }

            IOtpHidTransport t;
            lock (sync) { t = transport; }
            if (t == null) { LastError = ErrorNotOpen; return false; }

            byte slotCommand = slot == YubiSlot.SLOT1 ? OtpHidProtocol.SlotChalHmac1 : OtpHidProtocol.SlotChalHmac2;
            Func<bool> cancelled = () => cancelRequested || (shouldCancel != null && shouldCancel());

            try
            {
                string error;
                bool ok = OtpHidProtocol.TryChallengeResponse(t, slotCommand, challenge, cancelled,
                    touch => waitingForTouch = touch, response, out error);
                if (!ok)
                {
                    Array.Clear(response, 0, response.Length);
                    LastError = error;
                }
                return ok;
            }
            catch (Exception ex)
            {
                // Unplugged, closed during the operation, or transport failure: fail closed.
                Diagnostics.TraceException("YubiKey challenge-response transport failed.", ex);
                Array.Clear(response, 0, response.Length);
                LastError = ErrorIo;
                return false;
            }
            finally { waitingForTouch = false; }
        }

        public void RequestCancel()
        {
            // The protocol polls this flag; no cross-thread handle closing is needed.
            cancelRequested = true;
        }

        public void Close()
        {
            IOtpHidTransport t;
            lock (sync) { t = transport; transport = null; }
            if (t != null)
            {
                try { t.Dispose(); }
                catch (Exception ex) { Diagnostics.TraceException("YubiKey close failed.", ex); }
            }
        }

        public void Dispose() { Close(); }
    }

    /// <summary>Windows HID access for YubiKey OTP interfaces.</summary>
    internal static class Win32OtpHid
    {
        internal const ushort YubicoVendorId = 0x1050;
        internal const ushort UsagePageOtp = 0x0001;
        internal const ushort UsageOtp = 0x0006;
        private const int MaxInterfacePathBytes = 4096;

        internal static IList<string> FindOtpInterfaces()
        {
            List<string> result = new List<string>();
            Guid hidGuid;
            NativeMethods.HidD_GetHidGuid(out hidGuid);
            IntPtr set = NativeMethods.SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero,
                NativeMethods.DIGCF_PRESENT | NativeMethods.DIGCF_DEVICEINTERFACE);
            if (set == NativeMethods.INVALID_HANDLE_VALUE) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                NativeMethods.SP_DEVICE_INTERFACE_DATA iface = new NativeMethods.SP_DEVICE_INTERFACE_DATA();
                iface.cbSize = Marshal.SizeOf(iface);
                for (uint index = 0; NativeMethods.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, index, ref iface); ++index)
                {
                    string path = GetInterfacePath(set, ref iface);
                    if (path != null && IsYubicoOtpInterface(path)) result.Add(path);
                }
            }
            finally { NativeMethods.SetupDiDestroyDeviceInfoList(set); }
            return result;
        }

        internal static IOtpHidTransport Open(string path)
        {
            SafeFileHandle handle = OpenForFeatureReports(path);
            return handle == null ? null : new Transport(handle);
        }

        private static string GetInterfacePath(IntPtr set, ref NativeMethods.SP_DEVICE_INTERFACE_DATA iface)
        {
            int required;
            NativeMethods.SetupDiGetDeviceInterfaceDetail(set, ref iface, IntPtr.Zero, 0, out required, IntPtr.Zero);
            if (required <= 4 || required > MaxInterfacePathBytes) return null;
            IntPtr detail = Marshal.AllocHGlobal(required);
            try
            {
                // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W: 8 in 64-bit processes, 6 in 32-bit.
                Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                if (!NativeMethods.SetupDiGetDeviceInterfaceDetail(set, ref iface, detail, required, out required, IntPtr.Zero)) return null;
                return Marshal.PtrToStringUni(detail + 4);
            }
            finally { Marshal.FreeHGlobal(detail); }
        }

        private static bool IsYubicoOtpInterface(string path)
        {
            using (SafeFileHandle h = OpenForFeatureReports(path))
            {
                if (h == null) return false;
                NativeMethods.HIDD_ATTRIBUTES attrs = new NativeMethods.HIDD_ATTRIBUTES();
                attrs.Size = Marshal.SizeOf(attrs);
                if (!NativeMethods.HidD_GetAttributes(h, ref attrs) || attrs.VendorID != YubicoVendorId) return false;

                IntPtr preparsed;
                if (!NativeMethods.HidD_GetPreparsedData(h, out preparsed)) return false;
                try
                {
                    NativeMethods.HIDP_CAPS caps;
                    if (NativeMethods.HidP_GetCaps(preparsed, out caps) != NativeMethods.HIDP_STATUS_SUCCESS) return false;
                    return caps.UsagePage == UsagePageOtp && caps.Usage == UsageOtp &&
                        caps.FeatureReportByteLength == OtpHidProtocol.FeatureReportSize + 1;
                }
                finally { NativeMethods.HidD_FreePreparsedData(preparsed); }
            }
        }

        /// <summary>
        /// Zero access rights: feature reports only. Windows holds keyboard-class devices
        /// exclusively, and KeeChallenge needs nothing beyond feature reports.
        /// </summary>
        private static SafeFileHandle OpenForFeatureReports(string path)
        {
            SafeFileHandle h = NativeMethods.CreateFile(path, 0, NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE,
                IntPtr.Zero, NativeMethods.OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid) { h.Dispose(); return null; }
            return h;
        }

        private sealed class Transport : IOtpHidTransport
        {
            private readonly SafeFileHandle handle;

            internal Transport(SafeFileHandle handle) { this.handle = handle; }

            public byte[] Receive()
            {
                byte[] buf = new byte[OtpHidProtocol.FeatureReportSize + 1];
                if (!NativeMethods.HidD_GetFeature(handle, buf, buf.Length))
                    throw new OtpHidTransportException("Feature report read failed.", new Win32Exception(Marshal.GetLastWin32Error()));
                byte[] data = new byte[OtpHidProtocol.FeatureReportSize];
                Array.Copy(buf, 1, data, 0, data.Length);
                Array.Clear(buf, 0, buf.Length);
                return data;
            }

            public void Send(byte[] report)
            {
                byte[] buf = new byte[OtpHidProtocol.FeatureReportSize + 1];
                Array.Copy(report, 0, buf, 1, OtpHidProtocol.FeatureReportSize);
                try
                {
                    if (!NativeMethods.HidD_SetFeature(handle, buf, buf.Length))
                        throw new OtpHidTransportException("Feature report write failed.", new Win32Exception(Marshal.GetLastWin32Error()));
                }
                finally { Array.Clear(buf, 0, buf.Length); }
            }

            public void Dispose() { handle.Dispose(); }
        }

        private static class NativeMethods
        {
            internal const uint DIGCF_PRESENT = 0x02;
            internal const uint DIGCF_DEVICEINTERFACE = 0x10;
            internal const uint FILE_SHARE_READ = 0x01;
            internal const uint FILE_SHARE_WRITE = 0x02;
            internal const uint OPEN_EXISTING = 3;
            internal const int HIDP_STATUS_SUCCESS = 0x00110000;
            internal static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

            [StructLayout(LayoutKind.Sequential)]
            internal struct SP_DEVICE_INTERFACE_DATA
            {
                public int cbSize;
                public Guid InterfaceClassGuid;
                public int Flags;
                public IntPtr Reserved;
            }

            [StructLayout(LayoutKind.Sequential)]
            internal struct HIDD_ATTRIBUTES
            {
                public int Size;
                public ushort VendorID;
                public ushort ProductID;
                public ushort VersionNumber;
            }

            [StructLayout(LayoutKind.Sequential)]
            internal struct HIDP_CAPS
            {
                public ushort Usage;
                public ushort UsagePage;
                public ushort InputReportByteLength;
                public ushort OutputReportByteLength;
                public ushort FeatureReportByteLength;
                [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
                public ushort NumberLinkCollectionNodes;
                public ushort NumberInputButtonCaps;
                public ushort NumberInputValueCaps;
                public ushort NumberInputDataIndices;
                public ushort NumberOutputButtonCaps;
                public ushort NumberOutputValueCaps;
                public ushort NumberOutputDataIndices;
                public ushort NumberFeatureButtonCaps;
                public ushort NumberFeatureValueCaps;
                public ushort NumberFeatureDataIndices;
            }

            // All imports resolve from System32 only (assembly-level DefaultDllImportSearchPaths),
            // so a planted hid.dll beside KeePass.exe is never loaded.
            [DllImport("hid.dll")] internal static extern void HidD_GetHidGuid(out Guid hidGuid);
            [DllImport("hid.dll", SetLastError = true)] internal static extern bool HidD_GetAttributes(SafeFileHandle device, ref HIDD_ATTRIBUTES attributes);
            [DllImport("hid.dll", SetLastError = true)] internal static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr preparsed);
            [DllImport("hid.dll")] internal static extern bool HidD_FreePreparsedData(IntPtr preparsed);
            [DllImport("hid.dll")] internal static extern int HidP_GetCaps(IntPtr preparsed, out HIDP_CAPS caps);
            [DllImport("hid.dll", SetLastError = true)] internal static extern bool HidD_GetFeature(SafeFileHandle device, byte[] buffer, int length);
            [DllImport("hid.dll", SetLastError = true)] internal static extern bool HidD_SetFeature(SafeFileHandle device, byte[] buffer, int length);

            [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            internal static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr parent, uint flags);
            [DllImport("setupapi.dll", SetLastError = true)]
            internal static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid classGuid, uint index, ref SP_DEVICE_INTERFACE_DATA iface);
            [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            internal static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA iface, IntPtr detail, int detailSize, out int requiredSize, IntPtr devInfo);
            [DllImport("setupapi.dll")] internal static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            internal static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
        }
    }
}
