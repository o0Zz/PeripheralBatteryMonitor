using System;
using System.IO;
using Xunit;

namespace PeripheralBatteryMonitor.Tests
{
    public class BatteryDischargeTests
    {
        private static readonly DateTime Start = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

        private static BatteryDischarge Drain(params (double hours, int level)[] readings)
        {
            BatteryDischarge discharge = new BatteryDischarge();
            foreach ((double hours, int level) in readings)
                discharge.Record(Start.AddHours(hours), level);
            return discharge;
        }

        [Fact]
        public void SteadyDrainProjectsToZero()
        {
                //Sat at 100% on the charger for 5 h, then lost 10 points every 2 h.
            BatteryDischarge discharge = Drain((0, 100), (5, 90), (7, 80), (9, 70));

            TimeSpan? left = discharge.EstimateRemaining(70);

            Assert.NotNull(left);
            Assert.Equal(14, left.Value.TotalHours, 3);
        }

        [Fact]
        public void NoEstimateBeforeTwoDrops()
        {
            Assert.Null(Drain((0, 100), (2, 90)).EstimateRemaining(90));
        }

        [Fact]
        public void NoEstimateOverLessThanAnHour()
        {
            Assert.Null(Drain((0, 100), (1, 99), (1.25, 98), (1.5, 97)).EstimateRemaining(97));
        }

        [Fact]
        public void NoEstimateFromASinglePointLost()
        {
            Assert.Null(Drain((0, 100), (2, 99), (4, 98)).EstimateRemaining(98));
        }

        [Fact]
        public void ChargingStartsOver()
        {
            BatteryDischarge discharge = Drain((0, 60), (2, 50), (4, 40), (6, 30), (7, 80));

            Assert.Null(discharge.EstimateRemaining(80));
        }

        [Fact]
        public void SmallReboundIsNotCharging()
        {
            BatteryDischarge discharge = Drain((0, 100), (5, 90), (6, 93), (7, 80), (9, 70));

            Assert.Equal(14, discharge.EstimateRemaining(70).Value.TotalHours, 3);
        }

        [Fact]
        public void LevelSeenAgainIsNotANewDrop()
        {
            BatteryDischarge discharge = new BatteryDischarge();
            discharge.Record(Start, 80);

            Assert.True(discharge.Record(Start.AddHours(1), 79));
            Assert.False(discharge.Record(Start.AddHours(2), 80));
            Assert.False(discharge.Record(Start.AddHours(3), 79));
        }

        [Fact]
        public void EmptyBatteryHasNoEstimate()
        {
            Assert.Null(Drain((0, 100), (5, 90), (7, 80), (9, 70)).EstimateRemaining(0));
        }

        [Fact]
        public void LineRoundTrips()
        {
            BatteryDischarge discharge = Drain((0, 100), (5, 90), (7, 80), (9, 70));

            string line = discharge.ToLine(@"\\?\hid#vid_046d&pid_c547#1");

            string id;
            BatteryDischarge parsed;
            Assert.True(BatteryDischarge.TryParse(line, out id, out parsed));
            Assert.Equal(@"\\?\hid#vid_046d&pid_c547#1", id);
            Assert.Equal(line, parsed.ToLine(id));
            Assert.Equal(14, parsed.EstimateRemaining(70).Value.TotalHours, 3);
        }

        [Theory]
        [InlineData("")]
        [InlineData("device-only")]
        [InlineData("device\tnot-a-time 50")]
        [InlineData("device\t2026-12-01T08:00:00Z fifty")]
        public void DamagedLineIsRejected(string line)
        {
            string id;
            BatteryDischarge parsed;
            Assert.False(BatteryDischarge.TryParse(line, out id, out parsed));
        }

        [Fact]
        public void HistorySurvivesARestart()
        {
            string folder = Path.Combine(Path.GetTempPath(), "PeripheralBatteryMonitor.Tests." + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(folder, "battery-history.txt");
            DateTime now = DateTime.UtcNow;
            try
            {
                BatteryHistory before = new BatteryHistory(path);
                before.Record("mouse", 100, now.AddHours(-9));
                before.Record("mouse", 90, now.AddHours(-4));
                before.Record("mouse", 80, now.AddHours(-2));
                before.Record("mouse", 70, now);

                BatteryHistory after = new BatteryHistory(path);

                Assert.Equal(14, after.EstimateRemaining("mouse", 70).Value.TotalHours, 3);
                Assert.Null(after.EstimateRemaining("keyboard", 70));
            }
            finally
            {
                if (Directory.Exists(folder))
                    Directory.Delete(folder, true);
            }
        }
    }
}
