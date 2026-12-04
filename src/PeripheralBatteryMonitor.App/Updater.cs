using System;
using System.ComponentModel;
using System.Threading;
using System.Windows.Forms;
using PeripheralBatteryMonitor.Diagnostics;

namespace PeripheralBatteryMonitor
{
    /// <summary>
    /// The tray's side of self-update: when to ask, what to tell the user, and the hand-off to
    /// the new version. <see cref="Release"/> in Core does the network and the file swap.
    ///
    /// Settings keeps what is genuinely its own -- the checkbox and its registry value, and the
    /// balloon, which every notification shares -- and reaches the rest only through
    /// <see cref="Schedule"/>, <see cref="ApplyStrings"/> and <see cref="Install"/>.
    /// </summary>
    internal sealed class Updater
    {
            //Not at startup itself: the tray, the first poll and the startup snapshot come first,
            //and a laptop resuming its Wi-Fi needs a moment before the network answers.
        private const int FirstCheckDelayMs = 60 * 1000;
        private const int CheckPeriodMs = 24 * 60 * 60 * 1000;

            //The previous version's file stays locked a moment after its process has exited.
        private const int LeftoverDeleteDelayMs = 10 * 1000;

        private static readonly Version CurrentVersion = typeof(Updater).Assembly.GetName().Version;

        private readonly ToolStripMenuItem menuItem;
        private readonly Action<Action> postFromWorker;
        private readonly Action<string, bool> showBalloon;
        private readonly Action exitApplication;
        private readonly System.Windows.Forms.Timer timer;

        private bool busy = false;
        private Release available = null;

        /// <param name="showBalloon">The message, and whether a click on it should <see cref="Install"/>.</param>
        public Updater(IContainer components, ToolStripMenuItem menuItem, Action<Action> postFromWorker,
                       Action<string, bool> showBalloon, Action exitApplication)
        {
            this.menuItem = menuItem;
            this.postFromWorker = postFromWorker;
            this.showBalloon = showBalloon;
            this.exitApplication = exitApplication;

            timer = new System.Windows.Forms.Timer(components);
            timer.Tick += Timer_Tick;
            menuItem.Click += MenuItem_Click;
        }

        public static void DeleteLeftoverLater()
        {
            string exe = Application.ExecutablePath;
            ThreadPool.QueueUserWorkItem(delegate
            {
                Thread.Sleep(LeftoverDeleteDelayMs);
                Release.DeleteLeftover(exe);
            });
        }

            //A local build is 0.0.0 and has no release to compare with, so it never asks.
        public void Schedule(bool enabled)
        {
            timer.Stop();
            timer.Interval = FirstCheckDelayMs;
            if (enabled && Release.IsReleaseBuild(CurrentVersion))
                timer.Start();
        }

        public void ApplyStrings()
        {
            menuItem.Text = available == null
                ? Strings.Get("tray.checkUpdates")
                : Strings.Format("tray.installUpdate", available.Version);
        }

        private void Timer_Tick(object sender, EventArgs e)
        {
            timer.Interval = CheckPeriodMs;
            Check(false);
        }

        private void MenuItem_Click(object sender, EventArgs e)
        {
            if (available != null)
                Install();
            else
                Check(true);
        }

        /// <summary>
        /// <paramref name="userAsked"/> decides who hears about it: an answer to a click gets a
        /// message box whatever it is, a scheduled check speaks up only when there is something
        /// to install, and its failures go to the log alone -- a machine offline for a day must
        /// not get a dialog for it.
        /// </summary>
        private void Check(bool userAsked)
        {
            if (busy)
                return;

            if (!Release.IsReleaseBuild(CurrentVersion))
            {
                if (userAsked)
                    ShowMessage(Strings.Get("update.devBuild"), MessageBoxIcon.Information);
                return;
            }

            SetBusy(true);
            ThreadPool.QueueUserWorkItem(delegate
            {
                Release found = null;
                Exception failure = null;
                try
                {
                    found = Release.FindNewer(CurrentVersion);
                }
                catch (Exception error)
                {
                    failure = error;
                    Log.Write("Update", "Check failed: " + error);
                }

                postFromWorker(() => CheckFinished(found, failure, userAsked));
            });
        }

        private void CheckFinished(Release found, Exception failure, bool userAsked)
        {
            SetBusy(false);

            if (failure != null)
            {
                if (userAsked)
                    ShowMessage(Strings.Format("update.checkFailed", Settings.DescribeFailure(failure)), MessageBoxIcon.Error);
                return;
            }

            if (found == null)
            {
                if (userAsked)
                    ShowMessage(Strings.Format("update.upToDate", CurrentVersion), MessageBoxIcon.Information);
                return;
            }

                //The daily check finds the same release every day until it is installed; one
                //balloon for it is enough, and the menu entry keeps offering it.
            bool alreadyOffered = available != null && available.Version == found.Version;
            available = found;
            ApplyStrings();

            if (userAsked)
                Install();
            else if (!alreadyOffered)
                showBalloon(Strings.Format("notify.update.available", found.Version), true);
        }

        public void Install()
        {
            Release release = available;
            if (busy || release == null)
                return;

            DialogResult answer = MessageBox.Show(
                Strings.Format("update.confirm", release.Version, CurrentVersion),
                Strings.Get("app.name"), MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes)
                return;

            string exe = Application.ExecutablePath;

            SetBusy(true);
            showBalloon(Strings.Format("notify.update.downloading", release.Version), false);

            ThreadPool.QueueUserWorkItem(delegate
            {
                Exception failure = null;
                try
                {
                    release.Install(exe);
                }
                catch (Exception error)
                {
                    failure = error;
                    Log.Write("Update", "Install failed: " + error);
                }

                postFromWorker(() => InstallFinished(release, exe, failure));
            });
        }

        /// <summary>
        /// The new version waits for this one's mutex (<see cref="Program.UpdatedArgument"/>),
        /// so it can be started before this one has finished exiting.
        /// </summary>
        private void InstallFinished(Release release, string exe, Exception failure)
        {
            SetBusy(false);

            if (failure != null)
            {
                    //Most often the exe sits where this user may not write, such as Program
                    //Files. The page is the way out that needs no rights.
                DialogResult answer = MessageBox.Show(
                    Strings.Format("update.installFailed", Settings.DescribeFailure(failure)),
                    Strings.Get("app.name"), MessageBoxButtons.YesNo, MessageBoxIcon.Error);
                if (answer == DialogResult.Yes)
                    OpenPage(release.PageUrl);
                return;
            }

            try
            {
                System.Diagnostics.Process.Start(exe, Program.UpdatedArgument);
            }
            catch (Exception error)
            {
                Log.Write("Update", "Restart failed: " + error);
                ShowMessage(Strings.Format("update.restartFailed", Settings.DescribeFailure(error)), MessageBoxIcon.Warning);
            }

            exitApplication();
        }

        private void SetBusy(bool value)
        {
            busy = value;
            menuItem.Enabled = !value;
        }

        private static void ShowMessage(string message, MessageBoxIcon icon)
        {
            MessageBox.Show(message, Strings.Get("app.name"), MessageBoxButtons.OK, icon);
        }

        private static void OpenPage(string url)
        {
            try
            {
                System.Diagnostics.Process.Start(url);
            }
            catch (Exception error)
            {
                ShowMessage(url + "\n\n" + error.Message, MessageBoxIcon.Information);
            }
        }
    }
}
