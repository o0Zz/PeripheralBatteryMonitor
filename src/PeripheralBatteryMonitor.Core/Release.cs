using System;
using System.IO;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using PeripheralBatteryMonitor.Diagnostics;

namespace PeripheralBatteryMonitor
{
    /// <summary>
    /// A published release on GitHub newer than the running build. Every call here blocks on
    /// the network, so none of them may run on the UI thread.
    /// </summary>
    public sealed class Release
    {
        private const string LatestReleaseUrl = "https://api.github.com/repos/o0Zz/PeripheralBatteryMonitor/releases/latest";
        private const string AssetName = "PeripheralBatteryMonitor.exe";
        private const string Sha256DigestPrefix = "sha256:";

        private const int CheckTimeoutMs = 30 * 1000;
        private const int DownloadTimeoutMs = 5 * 60 * 1000;

        public Version Version { get; }
        public string PageUrl { get; }

        internal string DownloadUrl { get; }
        internal string Sha256 { get; }

        private Release(Version version, string pageUrl, string downloadUrl, string sha256)
        {
            Version = version;
            PageUrl = pageUrl;
            DownloadUrl = downloadUrl;
            Sha256 = sha256;
        }

        /// <summary>
        /// A local build is stamped 0.0.0 and has nothing to compare against; CI stamps a tag
        /// build with the tag's version.
        /// </summary>
        public static bool IsReleaseBuild(Version current)
        {
            return ThreeParts(current) != new Version(0, 0, 0);
        }

        /// <summary>The latest published release when it is newer than <paramref name="current"/>, else null.</summary>
        public static Release FindNewer(Version current)
        {
            if (!IsReleaseBuild(current))
                return null;

            string json;
            using (WebResponse response = Request(LatestReleaseUrl, CheckTimeoutMs).GetResponse())
            using (StreamReader reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                json = reader.ReadToEnd();

            Release release = Parse(json, current);
            Log.Write("Update", release == null
                ? "No release newer than " + current
                : "Release " + release.Version + " is available: " + release.PageUrl);
            return release;
        }

        internal static Release Parse(string json, Version current)
        {
            GitHubRelease latest;
            using (MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                latest = (GitHubRelease)new DataContractJsonSerializer(typeof(GitHubRelease)).ReadObject(stream);

            Version version = ParseTag(latest.TagName);
            if (version == null || version <= ThreeParts(current))
                return null;

            string downloadUrl = null;
            string sha256 = null;
            foreach (GitHubAsset asset in latest.Assets ?? new GitHubAsset[0])
            {
                if (!string.Equals(asset.Name, AssetName, StringComparison.OrdinalIgnoreCase))
                    continue;

                downloadUrl = asset.DownloadUrl;
                if (asset.Digest != null && asset.Digest.StartsWith(Sha256DigestPrefix, StringComparison.OrdinalIgnoreCase))
                    sha256 = asset.Digest.Substring(Sha256DigestPrefix.Length);
            }

            return new Release(version, latest.PageUrl, downloadUrl, sha256);
        }

        internal static Version ParseTag(string tag)
        {
            Version version;
            if (tag == null || !Version.TryParse(tag.TrimStart('v', 'V'), out version))
                return null;
            return ThreeParts(version);
        }

        /// <summary>
        /// The fourth part is the commit count CI appends, which a tag does not carry -- a build
        /// of tag v1.2.0 is 1.2.0.0 and must not read as older than release 1.2.0.
        /// </summary>
        private static Version ThreeParts(Version version)
        {
            return new Version(version.Major, version.Minor, Math.Max(version.Build, 0));
        }

        /// <summary>
        /// Puts this release in place of <paramref name="exe"/>. A running exe cannot be
        /// overwritten but can be renamed, so it moves aside to <c>.old</c>, which
        /// <see cref="DeleteLeftover"/> removes once the new version has started.
        /// </summary>
        public void Install(string exe)
        {
            if (DownloadUrl == null)
                throw new InvalidOperationException("Release " + Version + " has no " + AssetName + ".");

            string next = exe + ".new";
            string old = exe + ".old";

            Log.Write("Update", "Downloading " + DownloadUrl);
            try
            {
                using (WebResponse response = Request(DownloadUrl, DownloadTimeoutMs).GetResponse())
                using (Stream body = response.GetResponseStream())
                using (FileStream file = new FileStream(next, FileMode.Create, FileAccess.Write))
                    body.CopyTo(file);

                Verify(next);

                if (File.Exists(old))
                    File.Delete(old);
                File.Move(exe, old);
            }
            catch
            {
                TryDelete(next);
                throw;
            }

            try
            {
                File.Move(next, exe);
            }
            catch
            {
                File.Move(old, exe);
                TryDelete(next);
                throw;
            }

            Log.Write("Update", "Installed " + Version + " in place of " + exe);
        }

        /// <summary>
        /// GitHub publishes a SHA-256 per asset. A release from before it did has none, and then
        /// the PE header is the only check left -- enough to refuse an HTML error page.
        /// </summary>
        private void Verify(string file)
        {
            byte[] bytes = File.ReadAllBytes(file);

            if (bytes.Length < 2 || bytes[0] != 'M' || bytes[1] != 'Z')
                throw new InvalidDataException("The download is not an executable.");

            if (Sha256 == null)
                return;

            string actual;
            using (SHA256 sha = SHA256.Create())
                actual = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");

            if (!string.Equals(actual, Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The download does not match its published SHA-256.");
        }

        /// <summary>
        /// The previous version's file stays locked until its process is fully gone, which is a
        /// moment after the new one has started; a failure here is retried at the next start.
        /// </summary>
        public static void DeleteLeftover(string exe)
        {
            TryDelete(exe + ".old");
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static HttpWebRequest Request(string url, int timeoutMs)
        {
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.Timeout = timeoutMs;
            request.ReadWriteTimeout = timeoutMs;
                //GitHub refuses a request without one.
            request.UserAgent = "PeripheralBatteryMonitor";
            request.Accept = "application/vnd.github+json, application/octet-stream";
            return request;
        }

        [DataContract]
        private sealed class GitHubRelease
        {
            [DataMember(Name = "tag_name")] public string TagName = null;
            [DataMember(Name = "html_url")] public string PageUrl = null;
            [DataMember(Name = "assets")] public GitHubAsset[] Assets = null;
        }

        [DataContract]
        private sealed class GitHubAsset
        {
            [DataMember(Name = "name")] public string Name = null;
            [DataMember(Name = "browser_download_url")] public string DownloadUrl = null;
            [DataMember(Name = "digest")] public string Digest = null;
        }
    }
}
