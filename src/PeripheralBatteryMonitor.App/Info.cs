using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PeripheralBatteryMonitor
{
    public partial class Info : Form
    {
            //Device, state, battery level, time left.
        private const int ColumnCount = 4;

        private const int PointerGap = 20;

        private DeviceManager deviceManager;
        private Func<bool> hideUnknownBattery;
        private Action refreshNow;

        private readonly ContextMenuStrip deviceMenu = new ContextMenuStrip();
        private readonly ToolStripMenuItem menuUnpair = new ToolStripMenuItem();
        private BatteryDevice menuTarget;

            //A message box takes activation from this window, and Deactivate would hide it
            //underneath its own dialog.
        private bool showingDialog;
        private bool unpairing;

            //This window renders battery state, it does not own it -- the same reason
            //hideUnknownBattery arrives as a callback rather than being read from the registry.
        public Info(DeviceManager deviceManager, Func<bool> hideUnknownBattery, Action refreshNow)
        {
            InitializeComponent();
            this.deviceManager = deviceManager;
            this.hideUnknownBattery = hideUnknownBattery;
            this.refreshNow = refreshNow;

            toolStripVersion.Text = "v" + GetType().Assembly.GetName().Version.ToString(3);

            menuUnpair.Click += menuUnpair_Click;
            deviceMenu.Items.Add(menuUnpair);
            deviceMenu.Opening += deviceMenu_Opening;
            listView1.ContextMenuStrip = deviceMenu;
        }

        /// <summary>
        /// Called by Settings when the picker changes, because this popup is created once and
        /// kept for the session. The rows are rebuilt on every Activated, so only the chrome
        /// needs this.
        /// </summary>
        internal void ApplyStrings()
        {
            if (listView1.Columns.Count == ColumnCount)
            {
                listView1.Columns[0].Text = Strings.Get("info.column.device");
                listView1.Columns[1].Text = Strings.Get("info.column.state");
                listView1.Columns[2].Text = Strings.Get("info.column.battery");
                listView1.Columns[3].Text = Strings.Get("info.column.timeLeft");
            }
            toolStripStatusLabel1.Text = Strings.Get("info.lastUpdated") + " ";
            toolStripRefresh.Text = Strings.Get("button.refresh");
            menuUnpair.Text = Strings.Get("info.menu.unpair");
        }

            //Here rather than in the constructor: ListView column widths are plain integers
            //AutoScaleMode.Font never touches, and by OnLoad the form has been auto-scaled, so
            //ClientSize and DeviceDpi are the real ones.
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            if (listView1.Columns.Count != 0)
                return;

            int fixedColumn = Scale(100);
            listView1.Columns.Add(Strings.Get("info.column.device"), fixedColumn);
            listView1.Columns.Add(Strings.Get("info.column.state"), fixedColumn);
            listView1.Columns.Add(Strings.Get("info.column.battery"), fixedColumn);
            listView1.Columns.Add(Strings.Get("info.column.timeLeft"), fixedColumn);

            ApplyStrings();

                //Docking resizes the control but not its columns, so re-flow them whenever the
                //width changes: the initial layout and every drag of the window border.
            listView1.ClientSizeChanged += delegate { LayoutColumns(); };
            LayoutColumns();
        }

        /// <summary>
        /// The fixed columns get a scaled width and the device name absorbs the remainder, so
        /// the list spans the window exactly.
        /// </summary>
        private void LayoutColumns()
        {
            if (listView1.Columns.Count != ColumnCount)
                return;

            int fixedColumn = Scale(100);

                //The extra pixel keeps the total just inside the client area: a device column
                //sized to the exact remainder produces a horizontal scrollbar.
            int device = listView1.ClientSize.Width - ((ColumnCount - 1) * fixedColumn) - 1;

                //A window dragged narrow must not produce a negative width, which throws.
            int minimum = Scale(60);
            if (device < minimum)
                device = minimum;

            listView1.Columns[0].Width = device;
            for (int i = 1; i < ColumnCount; i++)
                listView1.Columns[i].Width = fixedColumn;
        }

            //96 is the DPI the designer laid this form out at -- see AutoScaleDimensions.
        private int Scale(int designPixels)
        {
            return (int)Math.Round(designPixels * (this.DeviceDpi / 96.0));
        }

            //The pointer is on the taskbar when this opens, so placing the window by the pointer
            //alone left its bottom, status strip included, under the taskbar.
        public new void Show()
        {
            base.Show();

            Point pointer = Cursor.Position;
            Rectangle workArea = Screen.FromPoint(pointer).WorkingArea;
            Left = Clamp(pointer.X - Width, workArea.Left, workArea.Right - Width);
            Top = Clamp(pointer.Y - Height - PointerGap, workArea.Top, workArea.Bottom - Height);

            Activate();
        }

            //A window larger than the work area keeps its top-left corner on screen.
        private static int Clamp(int value, int min, int max)
        {
            return Math.Max(min, Math.Min(value, max));
        }

        private void Info_Deactivate(object sender, EventArgs e)
        {
            if (!showingDialog)
                Hide();
        }

            //The row under the pointer, not the selection: a right-click on empty space below
            //the rows would otherwise act on whichever row was selected last.
        private void deviceMenu_Opening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            ListViewItem item = listView1.HitTest(listView1.PointToClient(Cursor.Position)).Item;
            menuTarget = item == null ? null : item.Tag as BatteryDevice;

            if (unpairing || menuTarget == null || !menuTarget.CanUnpair())
            {
                e.Cancel = true;
                return;
            }

            item.Selected = true;
        }

            //Posted, not run here: Click fires while the menu is still tearing down, and a modal
            //dialog opened inside that left the list deaf to the mouse until the window was
            //closed and reopened.
        private void menuUnpair_Click(object sender, EventArgs e)
        {
            BatteryDevice device = menuTarget;
            if (device != null)
                BeginInvoke((Action)(() => ConfirmAndUnpair(device)));
        }

        private void ConfirmAndUnpair(BatteryDevice device)
        {
            DialogResult answer = ShowMessage(
                Strings.Format("info.unpair.confirm", device.GetName()),
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes)
            {
                RestoreFocus();
                return;
            }

                //Off the UI thread: the stack can take seconds over a device out of range, and
                //the removal triggers a poll of every device. UpdateIcon marshals itself back.
            unpairing = true;
            UseWaitCursor = true;
            Task.Run(() => deviceManager.Unpair(device)).ContinueWith(
                task => UnpairFinished(device, task.Exception),
                TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void UnpairFinished(BatteryDevice device, Exception failure)
        {
            unpairing = false;
            UseWaitCursor = false;

            if (failure != null)
                ShowMessage(Strings.Format("info.unpair.failed", device.GetName(), DescribeFailure(failure)),
                    MessageBoxButtons.OK, MessageBoxIcon.Error, MessageBoxDefaultButton.Button1);

            Populate();
            RestoreFocus();
        }

        private DialogResult ShowMessage(string text, MessageBoxButtons buttons, MessageBoxIcon icon,
                                         MessageBoxDefaultButton defaultButton)
        {
            showingDialog = true;
            try
            {
                return MessageBox.Show(this, text, Strings.Get("app.name"), buttons, icon, defaultButton);
            }
            finally
            {
                showingDialog = false;
            }
        }

            //Only if still shown: the user may have clicked away while the unpairing ran, and
            //that hides the window.
        private void RestoreFocus()
        {
            if (!Visible)
                return;
            Activate();
            listView1.Focus();
        }

            //A faulted WinRT task arrives wrapped, and the wrapper's own message names nothing.
        private static string DescribeFailure(Exception ex)
        {
            AggregateException aggregate = ex as AggregateException;
            if (aggregate != null && aggregate.InnerExceptions.Count > 0)
                ex = aggregate.InnerExceptions[0];
            return ex.Message;
        }

        private void Info_Activated(object sender, EventArgs e)
        {
            Populate();
        }

                //Clicking a ToolStripItem does not deactivate the form, so the Deactivate
                //handler above does not fight this button.
        private void toolStripRefresh_Click(object sender, EventArgs e)
        {
            RefreshDevices();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.F5)
            {
                RefreshDevices();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

            //The poll runs on this thread and can take seconds, so the list is painted with
            //"Refreshing..." before it starts: nothing would repaint until it ended.
        private void RefreshDevices()
        {
            foreach (ListViewItem item in listView1.Items)
                item.SubItems[1].Text = Strings.Get("info.state.refreshing");
            listView1.Update();

            if (refreshNow != null)
                refreshNow();

            Populate();
        }

        /// <summary>
        /// Reads cached state only -- polling is RefreshNow's job. Runs on every Activated.
        /// </summary>
        private void Populate()
        {
            DateTime ?lastUpdated = null;

            listView1.BeginUpdate();
            listView1.Items.Clear();

            ConcurrentDictionary<string, BatteryDevice> deviceDict = deviceManager.getDeviceList();

            foreach (BatteryDevice device in deviceDict.Values)
            {
                int theBatteryLevel = device.GetBatteryLevel();
                lastUpdated = device.GetLastUpdatedTime();

                if (theBatteryLevel < 0 && hideUnknownBattery != null && hideUnknownBattery())
                    continue;

                ListViewItem listViewItem = new ListViewItem
                {
                    Text = device.GetName(),
                    Tag = device
                };
                listViewItem.SubItems.Add(Strings.Get(device.IsConnected()
                    ? "info.state.connected" : "info.state.disconnected"));
                listViewItem.SubItems.Add(theBatteryLevel < 0
                    ? "?" : theBatteryLevel + "%");
                listViewItem.SubItems.Add(FormatTimeLeft(device.GetEstimatedTimeLeft()));
                listView1.Items.Add(listViewItem);

            }

            listView1.EndUpdate();

            toolStripStatusLabel2.Text = lastUpdated.HasValue
                ? lastUpdated.Value.ToString()
                : Strings.Get("info.never");
        }

            //Under two days in hours: "~30 h" says more than "~1 day" about whether it lasts
            //the evening.
        private static string FormatTimeLeft(TimeSpan? left)
        {
            if (!left.HasValue)
                return "—";

            TimeSpan time = left.Value;
            if (time.TotalHours < 1)
                return Strings.Format("info.timeLeft.minutes", Math.Max(1, (int)Math.Round(time.TotalMinutes)));
            if (time.TotalHours < 48)
                return Strings.Format("info.timeLeft.hours", (int)Math.Round(time.TotalHours));
            return Strings.Format("info.timeLeft.days", (int)Math.Round(time.TotalDays));
        }
    }
}
