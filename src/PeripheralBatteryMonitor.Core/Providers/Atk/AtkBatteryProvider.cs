using System;
using System.Diagnostics;
using PeripheralBatteryMonitor.Contracts;
using PeripheralBatteryMonitor.Diagnostics;
using PeripheralBatteryMonitor.Hid;

namespace PeripheralBatteryMonitor.Providers.Atk
{
    /// <summary>
    /// Battery for mice speaking the ATK protocol: ATK / VXE dongles (vendor id 0x373B), and
    /// ATK wired mice, Pulsar, Kysona and VXE on vendor id 0x3554.
    /// See <c>Providers/Atk/CLAUDE.md</c> for the protocol and what was verified on hardware.
    /// </summary>
    public class AtkBatteryProvider : IBatteryProvider
    {
            //Named as the Linux hid-pulsar driver names them. 0x3554 is shared with Pulsar and
            //Kysona; 0x373B is where ATK's own dongles sit.
        private const ushort ATK_VENDOR_ID = 0x3554;
        private const ushort ATK_ALT_VENDOR_ID = 0x373B;
        private const ushort ATK_USAGE_PAGE = 0xFF02;
        private const ushort ATK_USAGE = 0x0002;

        internal const int FRAME_SIZE = 17;
        internal const byte REPORT_ID = 0x08;
        internal const byte COMMAND_MOUSE_ONLINE = 0x03;
        internal const byte COMMAND_BATTERY = 0x04;

        private const int CHECKSUM_INDEX = 16;
        private const byte CHECKSUM_BASE = 0x55;
        private const int PAYLOAD_INDEX = 6;
        private const int CHARGING_INDEX = 7;
        private const int VOLTAGE_INDEX = 8;

        private const int TIMEOUT_MS = 500;

            //The collection also carries unsolicited event frames (command 0x0A), so the answer
            //is not always the first frame read.
        private const int MAX_FRAMES_PER_REQUEST = 4;

        public static readonly HidDeviceSpec AltHidSpec = new HidDeviceSpec(
            ATK_ALT_VENDOR_ID, null, ATK_USAGE_PAGE, ATK_USAGE, "ATK Wireless Mouse");

        public static readonly HidDeviceSpec HidSpec = new HidDeviceSpec(
            ATK_VENDOR_ID, null, ATK_USAGE_PAGE, ATK_USAGE, "Wireless Mouse");

        public int? ReadBattery(IBatteryDeviceContext ctx)
        {
            if (ctx == null || ctx.Transport != DeviceTransport.UsbHid)
                return null;

            int vendorId;
            if (!ProviderHid.TryGetInt(ctx, DeviceProperties.PROP_HID_VENDOR_ID, out vendorId) ||
                (vendorId != ATK_ALT_VENDOR_ID && vendorId != ATK_VENDOR_ID))
                return null;

            HidInterfaceInfo info = ProviderHid.DescribeFromProperties(ctx);
            if (info == null || info.UsagePage != ATK_USAGE_PAGE
                || info.OutputReportByteLength != FRAME_SIZE || info.InputReportByteLength != FRAME_SIZE)
                return null;

            try
            {
                using (HidDevice hid = HidDevice.Open(info))
                {
                    if (hid == null)
                        return null;

                        //A switched-off mouse leaves the battery command unanswered, which would
                        //cost the whole timeout on the UI thread every poll. The dongle answers
                        //the online query itself, at once, either way.
                    byte[] online = Transact(hid, COMMAND_MOUSE_ONLINE);
                    if (online == null)
                        return null;
                    if (!DecodeOnline(online))
                    {
                        Log.Write("Atk", "dongle reports the mouse offline");
                        return null;
                    }

                    byte[] battery = Transact(hid, COMMAND_BATTERY);
                    if (battery == null)
                        return null;

                    int? level = DecodeBattery(battery);
                    Log.Write("Atk", level.HasValue
                        ? level.Value + "%" + (battery[CHARGING_INDEX] == 1 ? " charging" : "")
                          + ", " + ((battery[VOLTAGE_INDEX] << 8) | battery[VOLTAGE_INDEX + 1]) + " mV"
                        : "battery byte 0x" + battery[PAYLOAD_INDEX].ToString("X2") + " out of range");
                    return level;
                }
            }
            catch (Exception e)
            {
                Log.Write("Atk", "read failed: " + e.Message);
                return null;
            }
        }

        private static byte[] Transact(HidDevice hid, byte command)
        {
            if (!hid.Write(BuildRequest(command), TIMEOUT_MS))
                return null;

                //Bound the whole exchange, not each read, so a chatty dongle cannot hold the
                //poll tick for MAX_FRAMES_PER_REQUEST * TIMEOUT_MS.
            Stopwatch budget = Stopwatch.StartNew();

            for (int frame = 0; frame < MAX_FRAMES_PER_REQUEST; frame++)
            {
                int remaining = TIMEOUT_MS - (int)budget.ElapsedMilliseconds;
                if (remaining <= 0)
                    break;

                byte[] reply = new byte[FRAME_SIZE];
                int read;
                if (!hid.Read(reply, remaining, out read))
                    break;

                if (IsReplyTo(reply, read, command))
                    return reply;
                Log.WriteHex("Atk", "<- ignored", reply, read);
            }

            Log.Write("Atk", "no reply to command 0x" + command.ToString("X2") + " within " + TIMEOUT_MS + " ms");
            return null;
        }

        internal static byte[] BuildRequest(byte command)
        {
            byte[] request = new byte[FRAME_SIZE];
            request[0] = REPORT_ID;
            request[1] = command;
            request[CHECKSUM_INDEX] = Checksum(request);
            return request;
        }

            //The report id counts: the sum runs over bytes 0..15, id included.
        internal static byte Checksum(byte[] frame)
        {
            int sum = 0;
            for (int i = 0; i < CHECKSUM_INDEX; i++)
                sum += frame[i];
            return (byte)(CHECKSUM_BASE - sum);
        }

        internal static bool IsReplyTo(byte[] frame, int read, byte command)
        {
            return frame != null
                && read >= FRAME_SIZE
                && frame[0] == REPORT_ID
                && frame[1] == command
                && frame[CHECKSUM_INDEX] == Checksum(frame);
        }

        internal static bool DecodeOnline(byte[] frame)
        {
            return frame[PAYLOAD_INDEX] == 1;
        }

        internal static int? DecodeBattery(byte[] frame)
        {
            int level = frame[PAYLOAD_INDEX];
            return level <= 100 ? level : (int?)null;
        }
    }
}
