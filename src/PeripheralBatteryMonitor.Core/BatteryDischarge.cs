using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PeripheralBatteryMonitor
{
    /// <summary>
    /// One device's discharge since it last charged: the level it was first seen at, then the
    /// moment it was first seen at each lower level. A line through those moments says how
    /// fast it drains, and the list stays small enough to keep on disk.
    /// </summary>
    internal sealed class BatteryDischarge
    {
            //Some devices derive the level from the cell voltage, which recovers a few points
            //once a load stops. A smaller rise is that, not a charger.
        private const int ChargingRise = 5;

        private const int MinimumDrops = 2;
        private const int MinimumLevelsLost = 2;
        private static readonly TimeSpan MinimumSpan = TimeSpan.FromHours(1);

            //Past this the line is too flat to mean anything.
        private static readonly TimeSpan LongestEstimate = TimeSpan.FromDays(365);

        private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

        private readonly List<Sample> samples = new List<Sample>();

        private struct Sample
        {
            public readonly DateTime Utc;
            public readonly int Level;

            public Sample(DateTime utc, int level)
            {
                Utc = utc;
                Level = level;
            }
        }

        internal DateTime LastChangeUtc
        {
            get { return samples.Count == 0 ? DateTime.MinValue : samples[samples.Count - 1].Utc; }
        }

        /// <returns>Whether anything changed, which is when the history needs saving.</returns>
        public bool Record(DateTime utc, int level)
        {
            if (level < 0 || level > 100)
                return false;

            if (samples.Count == 0 || level >= Lowest + ChargingRise)
            {
                samples.Clear();
                samples.Add(new Sample(utc, level));
                return true;
            }

            if (level >= Lowest)
                return false;

            samples.Add(new Sample(utc, level));
            return true;
        }

        private int Lowest
        {
            get { return samples[samples.Count - 1].Level; }
        }

        /// <summary>
        /// The first sample is left out of the fit: it is when the app first saw the level, not
        /// when the device reached it. A device sits at 100% for hours on its charger, and
        /// counting that would make it look as if it drained slower than it does.
        /// </summary>
        public TimeSpan? EstimateRemaining(int level)
        {
            int drops = samples.Count - 1;
            if (level <= 0 || drops < MinimumDrops)
                return null;

            Sample first = samples[1];
            Sample last = samples[samples.Count - 1];
            if (last.Utc - first.Utc < MinimumSpan || first.Level - last.Level < MinimumLevelsLost)
                return null;

                //Least squares of level against hours since the first drop.
            double sumX = 0, sumY = 0, sumXX = 0, sumXY = 0;
            for (int i = 1; i < samples.Count; i++)
            {
                double x = (samples[i].Utc - first.Utc).TotalHours;
                double y = samples[i].Level;
                sumX += x;
                sumY += y;
                sumXX += x * x;
                sumXY += x * y;
            }

            double slope = (drops * sumXY - sumX * sumY) / (drops * sumXX - sumX * sumX);
            if (!(slope < 0))
                return null;

            double hours = level / -slope;
            if (hours > LongestEstimate.TotalHours)
                return null;

            return TimeSpan.FromHours(hours);
        }

        /// <summary>The device id, then one tab-separated <c>time level</c> pair per sample.</summary>
        public string ToLine(string deviceId)
        {
            StringBuilder line = new StringBuilder(deviceId);
            foreach (Sample sample in samples)
            {
                line.Append('\t')
                    .Append(sample.Utc.ToString(TimeFormat, CultureInfo.InvariantCulture))
                    .Append(' ')
                    .Append(sample.Level.ToString(CultureInfo.InvariantCulture));
            }
            return line.ToString();
        }

        public static bool TryParse(string line, out string deviceId, out BatteryDischarge discharge)
        {
            deviceId = null;
            discharge = null;

            string[] fields = line.Split('\t');
            if (fields.Length < 2 || fields[0].Length == 0)
                return false;

            BatteryDischarge parsed = new BatteryDischarge();
            for (int i = 1; i < fields.Length; i++)
            {
                string[] pair = fields[i].Split(' ');
                DateTime utc;
                int level;
                if (pair.Length != 2
                    || !DateTime.TryParseExact(pair[0], TimeFormat, CultureInfo.InvariantCulture,
                           DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out utc)
                    || !Int32.TryParse(pair[1], NumberStyles.None, CultureInfo.InvariantCulture, out level))
                    return false;

                parsed.Record(utc, level);
            }

            deviceId = fields[0];
            discharge = parsed;
            return true;
        }
    }
}
