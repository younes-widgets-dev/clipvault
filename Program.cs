using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ClipVault
{
    internal static class Program
    {
        [STAThread]
        static void Main()
        {
            bool createdNew;
            using (var mutex = new Mutex(true, "ClipVaultSingleInstance", out createdNew))
            {
                if (!createdNew) return; // already running
                ApplicationConfiguration.Initialize();
                Application.Run(new TrayApp());
            }
        }
    }

    public class ClipEntry
    {
        public string Id { get; set; } = "";
        public DateTime Time { get; set; }
        public string Kind { get; set; } = "text"; // text | image | files
        public string Text { get; set; } = "";
        public string ImageFile { get; set; } = "";
        public bool Pinned { get; set; }
        public string Hash { get; set; } = "";
        public string Display
        {
            get
            {
                string t = Text.Replace("\r", " ").Replace("\n", " ");
                if (t.Length > 60) t = t.Substring(0, 60) + "...";
                string icon = Kind == "image" ? "[img] " : (Kind == "files" ? "[files] " : "");
                return (Pinned ? "* " : "") + icon + Time.ToString("MM-dd HH:mm") + "  " + t;
            }
        }
    }

    public static class Store
    {
        public static string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClipVault");
        public static string ImgDir = Path.Combine(Dir, "images");
        public static string DataFile = Path.Combine(Dir, "history.json");
        public static string SettingsFile = Path.Combine(Dir, "settings.json");
        public static List<ClipEntry> Entries = new List<ClipEntry>();
        public static int MaxItems = 500;

        public static void Load()
        {
            Directory.CreateDirectory(ImgDir);
            try
            {
                if (File.Exists(DataFile))
                    Entries = JsonSerializer.Deserialize<List<ClipEntry>>(File.ReadAllText(DataFile)) ?? new List<ClipEntry>();
            }
            catch { Entries = new List<ClipEntry>(); }
            try
            {
                if (File.Exists(SettingsFile))
                {
                    var s = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(SettingsFile));
                    if (s != null && s.ContainsKey("maxItems")) MaxItems = s["maxItems"].GetInt32();
                }
            }
            catch { }
        }

        public static void Save()
        {
            try
            {
                var tmp = DataFile + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Entries));
                File.Copy(tmp, DataFile, true);
                File.Delete(tmp);
            }
            catch { }
        }

        public static string HashText(string t)
        {
            using (var sha = SHA256.Create())
                return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(t)));
        }

        public static void Add(ClipEntry e)
        {
            // dedupe: identical to most recent entry -> just bump time
            var last = Entries.FirstOrDefault();
            if (last != null && last.Hash == e.Hash && last.Kind == e.Kind)
            {
                last.Time = e.Time;
                Save();
                return;
            }
            Entries.Insert(0, e);
            Trim();
            Save();
        }

        public static void Trim()
        {
            var unpinned = Entries.Where(x => !x.Pinned).ToList();
            if (unpinned.Count > MaxItems)
            {
                foreach (var old in unpinned.Skip(MaxItems))
                {
                    Entries.Remove(old);
                    if (old.Kind == "image" && old.ImageFile != "")
                    {
                        try { File.Delete(Path.Combine(ImgDir, old.ImageFile)); } catch { }
                    }
                }
            }
        }
    }

    // Hidden message-only window that receives WM_CLIPBOARDUPDATE
    public class ClipboardListener : NativeWindow
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool AddClipboardFormatListener(IntPtr hwnd);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
        private const int WM_CLIPBOARDUPDATE = 0x031D;
        public event Action? ClipboardChanged;

        public ClipboardListener()
        {
            CreateParams cp = new CreateParams();
            try { cp.Parent = new IntPtr(-3); } catch { } // HWND_MESSAGE
            CreateHandle(cp);
            AddClipboardFormatListener(Handle);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_CLIPBOARDUPDATE)
                ClipboardChanged?.Invoke();
            base.WndProc(ref m);
        }

        public void DisposeListener()
        {
            try { RemoveClipboardFormatListener(Handle); } catch { }
            DestroyHandle();
        }
    }

    public class TrayApp : ApplicationContext
    {
        private NotifyIcon tray;
        private ClipboardListener listener;
        private HistoryForm? historyForm;
        private ToolStripMenuItem startupItem;

        public TrayApp()
        {
            Store.Load();
            listener = new ClipboardListener();
            listener.ClipboardChanged += OnClipboard;

            var menu = new ContextMenuStrip();
            menu.Items.Add("Open history  (Ctrl+Shift+V)", null, (s, e) => ShowHistory());
            menu.Items.Add(new ToolStripSeparator());
            startupItem = new ToolStripMenuItem("Run at Windows startup") { Checked = IsStartupEnabled(), CheckOnClick = true };
            startupItem.CheckedChanged += (s, e) => SetStartup(startupItem.Checked);
            menu.Items.Add(startupItem);
            menu.Items.Add("Clear unpinned history", null, (s, e) =>
            {
                if (MessageBox.Show("Delete all unpinned items?", "ClipVault", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    Store.Entries = Store.Entries.Where(x => x.Pinned).ToList();
                    Store.Save();
                    historyForm?.RefreshList();
                }
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, (s, e) => ExitApp());

            tray = new NotifyIcon
            {
                Text = "ClipVault - clipboard history",
                Icon = SystemIcons.Application,
                ContextMenuStrip = menu,
                Visible = true
            };
            tray.DoubleClick += (s, e) => ShowHistory();

            // Pre-create the history window (hidden) so the global hotkey works immediately
            historyForm = new HistoryForm();
            var _ = historyForm.Handle; // force handle creation
            historyForm.FormClosed += (s, e) => { if (historyForm != null && !historyForm.IsDisposed) return; historyForm = null; };
        }

        private void OnClipboard()
        {
            try
            {
                IDataObject data = Clipboard.GetDataObject();
                if (data == null) return;
                if (data.GetDataPresent(DataFormats.UnicodeText))
                {
                    string? t = data.GetData(DataFormats.UnicodeText) as string;
                    if (!string.IsNullOrWhiteSpace(t))
                    {
                        Store.Add(new ClipEntry { Id = Guid.NewGuid().ToString("N"), Time = DateTime.Now, Kind = "text", Text = t!, Hash = Store.HashText(t!) });
                        historyForm?.RefreshList();
                    }
                }
                else if (data.GetDataPresent(DataFormats.FileDrop))
                {
                    var files = data.GetData(DataFormats.FileDrop) as string[];
                    if (files != null && files.Length > 0)
                    {
                        string t = string.Join(Environment.NewLine, files);
                        Store.Add(new ClipEntry { Id = Guid.NewGuid().ToString("N"), Time = DateTime.Now, Kind = "files", Text = t, Hash = Store.HashText(t) });
                        historyForm?.RefreshList();
                    }
                }
                else if (data.GetDataPresent(DataFormats.Bitmap))
                {
                    if (data.GetData(DataFormats.Bitmap) is Bitmap bmp)
                    {
                        string fname = Guid.NewGuid().ToString("N") + ".png";
                        bmp.Save(Path.Combine(Store.ImgDir, fname), System.Drawing.Imaging.ImageFormat.Png);
                        Store.Add(new ClipEntry { Id = Guid.NewGuid().ToString("N"), Time = DateTime.Now, Kind = "image", ImageFile = fname, Text = "[image]", Hash = fname });
                        historyForm?.RefreshList();
                    }
                }
            }
            catch { }
        }

        public void ShowHistory()
        {
            if (historyForm == null || historyForm.IsDisposed)
            {
                historyForm = new HistoryForm();
                historyForm.FormClosed += (s, e) => historyForm = null;
            }
            historyForm.Show();
            historyForm.WindowState = FormWindowState.Normal;
            historyForm.BringToFront();
            historyForm.Activate();
        }

        private bool IsStartupEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", false))
                    return key?.GetValue("ClipVault") != null;
            }
            catch { return false; }
        }

        private void SetStartup(bool enable)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (enable) key?.SetValue("ClipVault", "\"" + Application.ExecutablePath + "\"");
                    else key?.DeleteValue("ClipVault", false);
                }
            }
            catch { }
        }

        private void ExitApp()
        {
            tray.Visible = false;
            listener.DisposeListener();
            Application.Exit();
        }
    }

    public class HistoryForm : Form
    {
        private TextBox searchBox;
        private ListBox list;
        private TextBox preview;
        private PictureBox picPreview;
        private Button copyBtn, pinBtn, delBtn;

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        private const int HOTKEY_ID = 9001;
        private const uint MOD_CONTROL = 0x0002, MOD_SHIFT = 0x0004, MOD_NOREPEAT = 0x4000;

        public HistoryForm()
        {
            Text = "ClipVault - Clipboard History";
            Width = 720; Height = 520;
            StartPosition = FormStartPosition.CenterScreen;

            searchBox = new TextBox { Dock = DockStyle.Top, Font = new Font("Segoe UI", 11) };
            searchBox.PlaceholderText = "Search...";
            searchBox.TextChanged += (s, e) => RefreshList();

            list = new ListBox { Dock = DockStyle.Left, Width = 340, Font = new Font("Segoe UI", 10), IntegralHeight = false };
            list.SelectedIndexChanged += (s, e) => ShowPreview();

            var right = new Panel { Dock = DockStyle.Fill };
            preview = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, Font = new Font("Segoe UI", 11), ScrollBars = ScrollBars.Vertical };
            picPreview = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, Visible = false, BackColor = Color.White };

            var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 42 };
            copyBtn = new Button { Text = "Copy again", AutoSize = true };
            copyBtn.Click += (s, e) => CopySelected();
            pinBtn = new Button { Text = "Pin / Unpin", AutoSize = true };
            pinBtn.Click += (s, e) => { if (Selected() is ClipEntry ce) { ce.Pinned = !ce.Pinned; Store.Save(); RefreshList(); } };
            delBtn = new Button { Text = "Delete", AutoSize = true };
            delBtn.Click += (s, e) => { if (Selected() is ClipEntry ce) { Store.Entries.Remove(ce); Store.Save(); RefreshList(); } };
            btns.Controls.AddRange(new Control[] { copyBtn, pinBtn, delBtn });

            right.Controls.Add(preview);
            right.Controls.Add(picPreview);
            right.Controls.Add(btns);
            preview.BringToFront();

            Controls.Add(right);
            Controls.Add(list);
            Controls.Add(searchBox);

            list.DoubleClick += (s, e) => CopySelected();
            KeyPreview = true;
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { CopySelected(); e.SuppressKeyPress = true; } };

            RefreshList();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RegisterHotKey(Handle, HOTKEY_ID, MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT, (uint)Keys.V);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            UnregisterHotKey(Handle, HOTKEY_ID);
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_HOTKEY = 0x0312;
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HOTKEY_ID)
            {
                if (Visible && WindowState != FormWindowState.Minimized) Hide();
                else
                {
                    Show(); WindowState = FormWindowState.Normal; BringToFront(); Activate();
                }
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide(); // keep running in tray
                return;
            }
            base.OnFormClosing(e);
        }

        private ClipEntry? Selected() => list.SelectedItem as ClipEntry;

        public void RefreshList()
        {
            string q = searchBox.Text.Trim();
            IEnumerable<ClipEntry> items = Store.Entries;
            if (q.Length > 0)
                items = items.Where(x => x.Text.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
            items = items.OrderByDescending(x => x.Pinned).ThenByDescending(x => x.Time);
            list.DataSource = null;
            list.DataSource = items.ToList();
            list.DisplayMember = "Display";
        }

        private void ShowPreview()
        {
            var ce = Selected();
            if (ce == null) { preview.Text = ""; picPreview.Visible = false; return; }
            if (ce.Kind == "image")
            {
                preview.Visible = false;
                picPreview.Visible = true;
                try
                {
                    picPreview.Image?.Dispose();
                    picPreview.Image = Image.FromFile(Path.Combine(Store.ImgDir, ce.ImageFile));
                }
                catch { picPreview.Image = null; }
            }
            else
            {
                picPreview.Visible = false;
                preview.Visible = true;
                preview.Text = ce.Text;
                // Right-to-left for Arabic content
                bool rtl = ce.Text.Any(c => c >= '\u0600' && c <= '\u06FF');
                preview.RightToLeft = rtl ? RightToLeft.Yes : RightToLeft.No;
            }
        }

        private void CopySelected()
        {
            var ce = Selected();
            if (ce == null) return;
            try
            {
                if (ce.Kind == "image")
                    Clipboard.SetImage(Image.FromFile(Path.Combine(Store.ImgDir, ce.ImageFile)));
                else
                    Clipboard.SetText(ce.Text);
                ce.Time = DateTime.Now;
                Store.Save();
                Hide();
            }
            catch { }
        }
    }

}
