using System;
using System.Collections.Concurrent;
using System.Windows.Forms;

namespace PeripheralBatteryMonitor
{
    public partial class Info : Form
    {
        private DeviceManager deviceManager;
        private Func<bool> hideUnknownBattery;
        private Action refreshNow;

        private readonly ContextMenuStrip deviceMenu = new ContextMenuStrip();
        private readonly ToolStripMenuItem menuUnpair = new ToolStripMenuItem();
        private BatteryDevice menuTarget;

            //A message box takes activation from this window, and Deactivate would hide it
            //underneath its own dialog.
        private bool showingDialog;

            //This window renders battery state, it does not own it -- the same reason
            //hideUnknownBattery arrives as a callback rather than being read from the registry.
        public Info(DeviceManager deviceManager, Func<bool> hideUnknownBattery, Action refreshNow)
        {
            InitializeComponent();
            this.deviceManager = deviceManager;
            this.hideUnknownBattery = hideUnknownBattery;
            this.refreshNow = refreshNow;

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
            if (listView1.Columns.Count == 3)
            {
                listView1.Columns[0].Text = Strings.Get("info.column.device");
                listView1.Columns[1].Text = Strings.Get("info.column.state");
                listView1.Columns[2].Text = Strings.Get("info.column.battery");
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

            ApplyStrings();

                //Docking resizes the control but not its columns, so re-flow them whenever the
                //width changes: the initial layout and every drag of the window border.
            listView1.ClientSizeChanged += delegate { LayoutColumns(); };
            LayoutColumns();
        }

        /// <summary>
        /// The two fixed columns get a scaled width and the device name absorbs the remainder,
        /// so the list spans the window exactly.
        /// </summary>
        private void LayoutColumns()
        {
            if (listView1.Columns.Count != 3)
                return;

            int fixedColumn = Scale(100);

                //The extra pixel keeps the total just inside the client area: a device column
                //sized to the exact remainder produces a horizontal scrollbar.
            int device = listView1.ClientSize.Width - (2 * fixedColumn) - 1;

                //A window dragged narrow must not produce a negative width, which throws.
            int minimum = Scale(60);
            if (device < minimum)
                device = minimum;

            listView1.Columns[0].Width = device;
            listView1.Columns[1].Width = fixedColumn;
            listView1.Columns[2].Width = fixedColumn;
        }

            //96 is the DPI the designer laid this form out at -- see AutoScaleDimensions.
        private int Scale(int designPixels)
        {
            return (int)Math.Round(designPixels * (this.DeviceDpi / 96.0));
        }

        public new void Show()
        {
            base.Show();

            this.Left = Cursor.Position.X - this.Width;
            this.Top = Cursor.Position.Y - this.Height - 20;
            
            this.Activate();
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

            if (menuTarget == null || !menuTarget.CanUnpair())
            {
                e.Cancel = true;
                return;
            }

            item.Selected = true;
        }

        private void menuUnpair_Click(object sender, EventArgs e)
        {
            BatteryDevice device = menuTarget;
            if (device == null)
                return;

            showingDialog = true;
            try
            {
                DialogResult answer = MessageBox.Show(this,
                    Strings.Format("info.unpair.confirm", device.GetName()),
                    Strings.Get("app.name"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes)
                    return;

                Cursor previous = Cursor.Current;
                Cursor.Current = Cursors.WaitCursor;
                try
                {
                    deviceManager.Unpair(device);
                }
                catch (Exception ex)
                {
                    Cursor.Current = previous;
                    MessageBox.Show(this,
                        Strings.Format("info.unpair.failed", device.GetName(), DescribeFailure(ex)),
                        Strings.Get("app.name"),
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                finally
                {
                    Cursor.Current = previous;
                }
            }
            finally
            {
                showingDialog = false;
            }

            Populate();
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
                listView1.Items.Add(listViewItem);

            }

            listView1.EndUpdate();

            toolStripStatusLabel2.Text = lastUpdated.HasValue
                ? lastUpdated.Value.ToString()
                : Strings.Get("info.never");
        }
    }
}
