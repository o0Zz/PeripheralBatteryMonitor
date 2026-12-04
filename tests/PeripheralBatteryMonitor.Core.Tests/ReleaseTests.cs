using System;
using Xunit;

namespace PeripheralBatteryMonitor.Tests
{
    public class ReleaseTests
    {
        private const string LATEST = @"{
            ""tag_name"": ""v1.3.0"",
            ""html_url"": ""https://github.com/o0Zz/PeripheralBatteryMonitor/releases/tag/v1.3.0"",
            ""draft"": false,
            ""assets"": [
                { ""name"": ""notes.txt"", ""browser_download_url"": ""https://example.invalid/notes.txt"" },
                { ""name"": ""PeripheralBatteryMonitor.exe"",
                  ""browser_download_url"": ""https://example.invalid/PeripheralBatteryMonitor.exe"",
                  ""digest"": ""sha256:00ff"" }
            ]
        }";

        [Fact]
        public void NewerReleaseIsFound()
        {
            Release release = Release.Parse(LATEST, new Version(1, 2, 0, 17));

            Assert.NotNull(release);
            Assert.Equal(new Version(1, 3, 0), release.Version);
            Assert.Equal("https://github.com/o0Zz/PeripheralBatteryMonitor/releases/tag/v1.3.0", release.PageUrl);
            Assert.Equal("https://example.invalid/PeripheralBatteryMonitor.exe", release.DownloadUrl);
            Assert.Equal("00ff", release.Sha256);
        }

        [Fact]
        public void SameVersionIsNotNewerWhateverTheCommitCount()
        {
            Assert.Null(Release.Parse(LATEST, new Version(1, 3, 0, 0)));
            Assert.Null(Release.Parse(LATEST, new Version(1, 3, 0, 5)));
        }

        [Fact]
        public void OlderReleaseIsIgnored()
        {
            Assert.Null(Release.Parse(LATEST, new Version(2, 0, 0, 0)));
        }

        [Fact]
        public void ReleaseWithoutTheExeHasNoDownload()
        {
            const string json = @"{ ""tag_name"": ""v9.0.0"", ""html_url"": ""https://example.invalid/page"", ""assets"": [] }";

            Release release = Release.Parse(json, new Version(1, 0, 0, 0));

            Assert.NotNull(release);
            Assert.Null(release.DownloadUrl);
            Assert.Null(release.Sha256);
        }

        [Theory]
        [InlineData("v1.2.3", 1, 2, 3)]
        [InlineData("1.2", 1, 2, 0)]
        [InlineData("V10.0.1", 10, 0, 1)]
        public void TagIsParsedToThreeParts(string tag, int major, int minor, int build)
        {
            Assert.Equal(new Version(major, minor, build), Release.ParseTag(tag));
        }

        [Theory]
        [InlineData("latest")]
        [InlineData("")]
        [InlineData(null)]
        public void TagThatIsNotAVersionIsRejected(string tag)
        {
            Assert.Null(Release.ParseTag(tag));
        }

        [Fact]
        public void LocalBuildIsNotAReleaseBuild()
        {
            Assert.False(Release.IsReleaseBuild(new Version(0, 0, 0, 0)));
            Assert.True(Release.IsReleaseBuild(new Version(0, 0, 1, 0)));
        }
    }
}
