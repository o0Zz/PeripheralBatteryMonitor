using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using PeripheralBatteryMonitor.Diagnostics;

namespace PeripheralBatteryMonitor
{
    /// <summary>
    /// Every device's <see cref="BatteryDischarge"/>, kept in a file beside the log. A mouse
    /// loses a percent a day, so an estimate that forgot everything at each restart would never
    /// get one. The file is rewritten only when a device reaches a new lower level or charges,
    /// which is a few times a day, not every poll.
    /// </summary>
    internal sealed class BatteryHistory
    {
        internal static readonly BatteryHistory Shared =
            new BatteryHistory(Path.Combine(Log.DirectoryPath, "battery-history.txt"));

            //Nothing else ever removes a device that is gone for good, such as a dongle moved to
            //another port, which reads as a new device.
        private static readonly TimeSpan ForgetAfter = TimeSpan.FromDays(365);

        private const string Header = "# Battery history: device id, then the UTC time and level of each step down since it last charged.";

            //Poll tick and WinRT watcher threads both record.
        private readonly object gate = new object();
        private readonly string path;
        private Dictionary<string, BatteryDischarge> devices;

        internal BatteryHistory(string path)
        {
            this.path = path;
        }

        public void Record(string deviceId, int level, DateTime utcNow)
        {
            lock (gate)
            {
                EnsureLoaded();

                BatteryDischarge discharge;
                if (!devices.TryGetValue(deviceId, out discharge))
                    devices[deviceId] = discharge = new BatteryDischarge();

                if (discharge.Record(utcNow, level))
                    Save();
            }
        }

        public TimeSpan? EstimateRemaining(string deviceId, int level)
        {
            lock (gate)
            {
                EnsureLoaded();

                BatteryDischarge discharge;
                return devices.TryGetValue(deviceId, out discharge) ? discharge.EstimateRemaining(level) : null;
            }
        }

            //Never throws: a damaged or unreadable file costs the estimates, not the tray.
        private void EnsureLoaded()
        {
            if (devices != null)
                return;

            devices = new Dictionary<string, BatteryDischarge>(StringComparer.Ordinal);
            if (!File.Exists(path))
                return;

            try
            {
                DateTime forgetBefore = DateTime.UtcNow - ForgetAfter;
                foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string deviceId;
                    BatteryDischarge discharge;
                    if (line.StartsWith("#", StringComparison.Ordinal)
                        || !BatteryDischarge.TryParse(line, out deviceId, out discharge)
                        || discharge.LastChangeUtc < forgetBefore)
                        continue;

                    devices[deviceId] = discharge;
                }
            }
            catch (Exception error)
            {
                Log.Write("History", "Could not read " + path + ": " + error.Message);
            }
        }

            //Through a temporary file, so a crash mid-write leaves the previous history intact.
        private void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));

                List<string> lines = new List<string> { Header };
                foreach (KeyValuePair<string, BatteryDischarge> device in devices)
                    lines.Add(device.Value.ToLine(device.Key));

                string temporary = path + ".tmp";
                File.WriteAllLines(temporary, lines, new UTF8Encoding(false));
                if (File.Exists(path))
                    File.Replace(temporary, path, null);
                else
                    File.Move(temporary, path);
            }
            catch (Exception error)
            {
                Log.Write("History", "Could not write " + path + ": " + error.Message);
            }
        }
    }
}
