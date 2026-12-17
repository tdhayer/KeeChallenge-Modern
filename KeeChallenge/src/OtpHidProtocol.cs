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

// YubiKey OTP application transport over USB HID feature reports.
//
// Implemented from Yubico's published open-source reference implementation in
// yubikey-manager (Apache-2.0): yubikit/core/otp.py (API documentation copy, BSD-2-Clause
// header, Copyright (c) 2020 Yubico AB) and crates/yubikit/src/platform/hidapi.rs
// (Apache-2.0, Copyright 2026 Yubico AB).
// Constants and framing follow those sources. See THIRD_PARTY_NOTICES.md.

using System;
using System.Diagnostics;
using System.Threading;

namespace KeeChallenge
{
    /// <summary>One YubiKey OTP HID interface: 8-byte feature reports in both directions.</summary>
    internal interface IOtpHidTransport : IDisposable
    {
        /// <summary>Reads one 8-byte feature report (report ID removed).</summary>
        byte[] Receive();

        /// <summary>Writes one 8-byte feature report (report ID added by the transport).</summary>
        void Send(byte[] report);
    }

    /// <summary>Raised when the device cannot be reached or misbehaves at the transport level.</summary>
    internal sealed class OtpHidTransportException : Exception
    {
        internal OtpHidTransportException(string message) : base(message) { }
        internal OtpHidTransportException(string message, Exception inner) : base(message, inner) { }
    }

    internal static class OtpHidProtocol
    {
        internal const int FeatureReportSize = 8;
        internal const int FeatureReportDataSize = FeatureReportSize - 1;
        internal const int SlotDataSize = 64;
        internal const int FrameSize = SlotDataSize + 6;
        internal const byte RespPendingFlag = 0x40;
        internal const byte SlotWriteFlag = 0x80;
        internal const byte RespTimeoutWaitFlag = 0x20;
        internal const byte SequenceMask = 0x1F;
        internal const int StatusOffsetProgSeq = 4;
        internal const ushort CrcOkResidual = 0xF0B8;
        internal const byte SlotChalHmac1 = 0x30;
        internal const byte SlotChalHmac2 = 0x38;
        internal const int HmacResponseBytes = 20;

        private const int MaxResponseReports = 32;

        internal const string ErrorCancelled = "Cancelled.";
        internal const string ErrorTouchTimeout = "Timed out waiting for touch.";
        internal const string ErrorRejected = "The YubiKey rejected the challenge. Check that the selected slot is configured for HMAC-SHA1 challenge-response.";
        internal const string ErrorIncomplete = "Incomplete response from the YubiKey.";
        internal const string ErrorIntegrity = "The YubiKey response failed its integrity check.";
        internal const string ErrorDeadline = "The YubiKey did not finish the operation in time.";
        internal const string ErrorNotReady = "The YubiKey did not become ready to receive the challenge.";

        /// <summary>
        /// Touch-per-operation. A request sent while the previous touch is still in progress is
        /// answered without a new touch (observed on YubiKey 5, firmware 5.7.1, 1 ms after an
        /// answer; never 2 s after). Every request therefore waits this long after the last
        /// answer in this process. Internal and settable only so tests can shorten it.
        /// </summary>
        internal static TimeSpan TouchGap = TimeSpan.FromSeconds(2);

        /// <summary>Safety bound for one operation, beyond the key's own touch timeout.</summary>
        internal static TimeSpan OperationDeadline = TimeSpan.FromSeconds(30);

        private static readonly Stopwatch processClock = Stopwatch.StartNew();
        private static long lastAnswerTicks = long.MinValue;

        internal static void ResetTouchGapForTests()
        {
            Interlocked.Exchange(ref lastAnswerTicks, long.MinValue);
        }

        internal static ushort CalculateCrc(byte[] data, int length)
        {
            int crc = 0xFFFF;
            for (int i = 0; i < length; ++i)
            {
                crc ^= data[i];
                for (int bit = 0; bit < 8; ++bit)
                {
                    int j = crc & 1;
                    crc >>= 1;
                    if (j == 1) crc ^= 0x8408;
                }
            }
            return (ushort)(crc & 0xFFFF);
        }

        /// <summary>64-byte zero-padded payload, slot, CRC-16 little-endian, 3 zero bytes.</summary>
        internal static byte[] FormatFrame(byte slotCommand, byte[] data)
        {
            if (data == null || data.Length > SlotDataSize) throw new ArgumentException("Payload too large for an HID frame.");
            byte[] frame = new byte[FrameSize];
            Array.Copy(data, frame, data.Length);
            ushort crc = CalculateCrc(frame, SlotDataSize);
            frame[SlotDataSize] = slotCommand;
            frame[SlotDataSize + 1] = (byte)(crc & 0xFF);
            frame[SlotDataSize + 2] = (byte)(crc >> 8);
            return frame;
        }

        internal static Version ReadFirmwareVersion(IOtpHidTransport transport)
        {
            byte[] status = ReceiveChecked(transport);
            return new Version(status[1], status[2], status[3]);
        }

        /// <summary>
        /// Sends an HMAC-SHA1 challenge and reads the 20-byte response into <paramref name="response"/>.
        /// Returns false with a non-sensitive <paramref name="error"/> on any failure; never returns
        /// a partial response.
        /// </summary>
        internal static bool TryChallengeResponse(IOtpHidTransport transport, byte slotCommand, byte[] challenge,
            Func<bool> cancelled, Action<bool> touchState, byte[] response, out string error)
        {
            error = null;
            byte[] frame = null;
            byte[] received = null;
            try
            {
                if (!WaitForTouchGap(cancelled)) { error = ErrorCancelled; return false; }

                frame = FormatFrame(slotCommand, challenge);
                if (!SendFrame(transport, frame, cancelled, out error)) return false;

                received = ReadFrame(transport, cancelled, touchState, out error);
                if (received == null) return false;

                if (received.Length < HmacResponseBytes + 2 ||
                    CalculateCrc(received, HmacResponseBytes + 2) != CrcOkResidual)
                {
                    error = ErrorIntegrity;
                    return false;
                }

                Array.Copy(received, response, HmacResponseBytes);
                Interlocked.Exchange(ref lastAnswerTicks, processClock.Elapsed.Ticks);
                return true;
            }
            finally
            {
                if (touchState != null) touchState(false);
                if (frame != null) Array.Clear(frame, 0, frame.Length);
                if (received != null) Array.Clear(received, 0, received.Length);
            }
        }

        private static bool WaitForTouchGap(Func<bool> cancelled)
        {
            while (true)
            {
                long last = Interlocked.Read(ref lastAnswerTicks);
                if (last == long.MinValue) return true;
                TimeSpan remaining = TouchGap - (processClock.Elapsed - TimeSpan.FromTicks(last));
                if (remaining <= TimeSpan.Zero) return true;
                if (cancelled()) return false;
                Thread.Sleep((int)Math.Max(1, Math.Min(50, Math.Ceiling(remaining.TotalMilliseconds))));
            }
        }

        private static bool SendFrame(IOtpHidTransport transport, byte[] frame, Func<bool> cancelled, out string error)
        {
            error = null;
            byte[] report = new byte[FeatureReportSize];
            try
            {
                for (int seq = 0; seq * FeatureReportDataSize < FrameSize; ++seq)
                {
                    Array.Clear(report, 0, report.Length);
                    Array.Copy(frame, seq * FeatureReportDataSize, report, 0, FeatureReportDataSize);

                    // All-zero packets are skipped, except for the first and last.
                    bool allZero = true;
                    for (int i = 0; i < FeatureReportDataSize; ++i) if (report[i] != 0) { allZero = false; break; }
                    if (seq != 0 && seq != 9 && allZero) continue;

                    report[FeatureReportDataSize] = (byte)(0x80 | seq);
                    if (!AwaitReadyToWrite(transport, cancelled, out error)) return false;
                    transport.Send(report);
                }
                return true;
            }
            finally { Array.Clear(report, 0, report.Length); }
        }

        private static bool AwaitReadyToWrite(IOtpHidTransport transport, Func<bool> cancelled, out string error)
        {
            error = null;
            for (int i = 0; i < 20; ++i)
            {
                if ((ReceiveChecked(transport)[FeatureReportDataSize] & SlotWriteFlag) == 0) return true;
                if (cancelled()) { TryResetState(transport); error = ErrorCancelled; return false; }
                Thread.Sleep(50);
            }
            TryResetState(transport);
            error = ErrorNotReady;
            return false;
        }

        private static byte[] ReadFrame(IOtpHidTransport transport, Func<bool> cancelled, Action<bool> touchState, out string error)
        {
            error = null;
            byte[] buffer = new byte[MaxResponseReports * FeatureReportDataSize];
            int length = 0;
            int seq = 0;
            bool needsTouch = false;
            Stopwatch elapsed = Stopwatch.StartNew();

            try
            {
                while (true)
                {
                    byte[] report = ReceiveChecked(transport);
                    byte status = report[FeatureReportDataSize];

                    if ((status & RespPendingFlag) != 0)
                    {
                        if (touchState != null) touchState(false);
                        if (seq == (status & SequenceMask))
                        {
                            if (seq >= MaxResponseReports) { TryResetState(transport); error = ErrorIncomplete; return null; }
                            Array.Copy(report, 0, buffer, length, FeatureReportDataSize);
                            length += FeatureReportDataSize;
                            ++seq;
                        }
                        else if ((status & SequenceMask) == 0)
                        {
                            ResetState(transport);
                            byte[] result = new byte[length];
                            Array.Copy(buffer, result, length);
                            return result;
                        }
                    }
                    else if (status == 0)
                    {
                        if (length > 0) error = ErrorIncomplete;
                        else error = needsTouch ? ErrorTouchTimeout : ErrorRejected;
                        return null;
                    }
                    else
                    {
                        bool touch = (status & RespTimeoutWaitFlag) != 0;
                        needsTouch |= touch;
                        if (touchState != null) touchState(touch);
                        if (cancelled()) { TryResetState(transport); error = ErrorCancelled; return null; }
                        if (elapsed.Elapsed > OperationDeadline) { TryResetState(transport); error = ErrorDeadline; return null; }
                        Thread.Sleep(touch ? 100 : 20);
                    }
                }
            }
            finally { Array.Clear(buffer, 0, buffer.Length); }
        }

        private static byte[] ReceiveChecked(IOtpHidTransport transport)
        {
            byte[] report = transport.Receive();
            if (report == null || report.Length != FeatureReportSize)
                throw new OtpHidTransportException("Unexpected feature report size from the YubiKey.");
            return report;
        }

        private static void ResetState(IOtpHidTransport transport)
        {
            byte[] report = new byte[FeatureReportSize];
            report[FeatureReportSize - 1] = 0xFF;
            transport.Send(report);
        }

        private static void TryResetState(IOtpHidTransport transport)
        {
            try { ResetState(transport); }
            catch (Exception ex) { Diagnostics.TraceException("YubiKey reset after an aborted operation failed.", ex); }
        }
    }
}
