using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Threading;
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
                if (!createdNew) return;
                Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
                Settings.Load();
                if (!Settings.Current.StartupInit) { TrayApp.SetStartup(true); Settings.Current.StartupInit = true; Settings.Save(); }
                else if (TrayApp.StartupOn()) TrayApp.SetStartup(true);
                Common.Slim.Start();
                Application.Run(new TrayApp());
            }
        }
    }


    public static class Js
    {
        static JavaScriptSerializer S() { var j = new JavaScriptSerializer(); j.MaxJsonLength = int.MaxValue; j.RecursionLimit = 64; return j; }
        static object Conv(object v, Type t)
        {
            if (v == null) return null;
            if (t == typeof(DateTime)) return DateTime.Parse(v.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            if (t == typeof(int)) return Convert.ToInt32(v, CultureInfo.InvariantCulture);
            if (t == typeof(bool)) return Convert.ToBoolean(v);
            return Convert.ChangeType(v, t, CultureInfo.InvariantCulture);
        }
        static T Make<T>(Dictionary<string, object> d) where T : new()
        {
            T o = new T();
            foreach (var pi in typeof(T).GetProperties())
            {
                object v; if (!d.TryGetValue(pi.Name, out v)) { foreach (var kv in d) if (string.Equals(kv.Key, pi.Name, StringComparison.OrdinalIgnoreCase)) { v = kv.Value; break; } }
                if (v == null) continue;
                try { pi.SetValue(o, Conv(v, pi.PropertyType), null); } catch { }
            }
            return o;
        }
        static Dictionary<string, object> Dict(object o)
        {
            var d = new Dictionary<string, object>();
            foreach (var pi in o.GetType().GetProperties())
            {
                if (!pi.CanWrite) continue;
                object v = pi.GetValue(o, null);
                if (v is DateTime) v = ((DateTime)v).ToString("o", CultureInfo.InvariantCulture);
                d[pi.Name] = v;
            }
            return d;
        }
        public static T Read<T>(string json) where T : new() { var d = S().DeserializeObject(json) as Dictionary<string, object>; return d == null ? default(T) : Make<T>(d); }
        public static string Write(object o) { return S().Serialize(Dict(o)); }
        public static List<T> ReadList<T>(string json) where T : new()
        {
            var r = new List<T>(); var a = S().DeserializeObject(json) as object[]; if (a == null) return r;
            foreach (var x in a) { var d = x as Dictionary<string, object>; if (d != null) r.Add(Make<T>(d)); }
            return r;
        }
        public static string WriteList<T>(List<T> l) { var a = new List<object>(); foreach (var e in l) a.Add(Dict(e)); return S().Serialize(a); }
    }

    public class AppSettings
    {
        public string Theme { get; set; } = "Dark";            // Dark | Light
        public string AccentColor { get; set; } = "#4DA3FF";   // hex
        public int OpacityPct { get; set; } = 100;             // 50-100
        public int FontSize { get; set; } = 10;                // 8-20
        public int WindowWidth { get; set; } = 720;
        public int WindowHeight { get; set; } = 520;
        public int ListWidth { get; set; } = 340;
        public bool AlwaysOnTop { get; set; } = false;
        public bool RememberPosition { get; set; } = true;
        public int LastX { get; set; } = -1;
        public int LastY { get; set; } = -1;
        public int MaxItems { get; set; } = 500;
        public bool ShowTimestamps { get; set; } = true;
        public bool StartupInit { get; set; } = false;
        public bool PauseCapture { get; set; } = false;
        public bool SkipSensitive { get; set; } = true;
        public int MaxTextLen { get; set; } = 0;
        public bool ClearOnExit { get; set; } = false;
        public bool SaveImages { get; set; } = true;
    }

    public static class Settings
    {
        public static string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClipVault");
        public static string FilePath = Path.Combine(Dir, "settings.json");
        public static AppSettings Current = new AppSettings();

        public static void Load()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                if (File.Exists(FilePath))
                    Current = Js.Read<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
            }
            catch { Current = new AppSettings(); }
        }

        public static void Save()
        {
            try
            {
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, Js.Write(Current));
                File.Copy(tmp, FilePath, true);
                File.Delete(tmp);
            }
            catch { }
        }

        public static Color BackColor() => Current.Theme == "Light" ? Color.FromArgb(245, 245, 245) : Color.FromArgb(30, 30, 30);
        public static Color PanelColor() => Current.Theme == "Light" ? Color.White : Color.FromArgb(45, 45, 48);
        public static Color ForeColor() => Current.Theme == "Light" ? Color.Black : Color.FromArgb(230, 230, 230);
        public static Color Accent()
        {
            try { return ColorTranslator.FromHtml(Current.AccentColor); } catch { return Color.FromArgb(77, 163, 255); }
        }
    }

    public class ClipEntry
    {
        public string Id { get; set; } = "";
        public DateTime Time { get; set; }
        public string Kind { get; set; } = "text";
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
                string stamp = Settings.Current.ShowTimestamps ? Time.ToString("MM-dd HH:mm") + "  " : "";
                return (Pinned ? "* " : "") + icon + stamp + t;
            }
        }
    }

    public static class Store
    {
        public static string Dir => Settings.Dir;
        public static string ImgDir = Path.Combine(Dir, "images");
        public static string DataFile = Path.Combine(Dir, "history.json");
        public static List<ClipEntry> Entries = new List<ClipEntry>();

        public static void Load()
        {
            Directory.CreateDirectory(ImgDir);
            try
            {
                if (File.Exists(DataFile))
                    Entries = Js.ReadList<ClipEntry>(File.ReadAllText(DataFile));
            }
            catch { Entries = new List<ClipEntry>(); }
        }

        public static void Save()
        {
            try
            {
                var tmp = DataFile + ".tmp";
                File.WriteAllText(tmp, Js.WriteList(Entries));
                File.Copy(tmp, DataFile, true);
                File.Delete(tmp);
            }
            catch { }
        }

        public static string HashText(string t)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(t))).Replace("-", "");
        }

        public static void Add(ClipEntry e)
        {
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
            if (unpinned.Count > Settings.Current.MaxItems)
            {
                foreach (var old in unpinned.Skip(Settings.Current.MaxItems))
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
            try { cp.Parent = new IntPtr(-3); } catch { }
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
            Settings.Load();
            Store.Load();
            listener = new ClipboardListener();
            listener.ClipboardChanged += OnClipboard;

            var menu = new ContextMenuStrip();
            menu.Items.Add("Open history  (Ctrl+Shift+V)", null, (s, e) => ShowHistory());
            menu.Items.Add("Settings...", null, (s, e) => OpenSettings());
            var pauseItem = new ToolStripMenuItem("Pause capturing") { Checked = Settings.Current.PauseCapture, CheckOnClick = true };
            pauseItem.CheckedChanged += (s, e) => { Settings.Current.PauseCapture = pauseItem.Checked; Settings.Save(); };
            menu.Items.Add(pauseItem);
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
                Icon = Common.AppIcon.Get(),
                ContextMenuStrip = menu,
                Visible = true
            };
            tray.DoubleClick += (s, e) => ShowHistory();

            historyForm = new HistoryForm();
            var _ = historyForm.Handle;
        }

        private void OnClipboard()
        {
            try
            {
                if (Settings.Current.PauseCapture) return;
                IDataObject data = Clipboard.GetDataObject();
                if (data == null) return;
                if (Settings.Current.SkipSensitive && (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") || data.GetDataPresent("Clipboard Viewer Ignore"))) return;
                if (data.GetDataPresent(DataFormats.UnicodeText))
                {
                    string? t = data.GetData(DataFormats.UnicodeText) as string;
                    if (!string.IsNullOrWhiteSpace(t) && (Settings.Current.MaxTextLen <= 0 || t.Length <= Settings.Current.MaxTextLen))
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
                    if (Settings.Current.SaveImages && data.GetData(DataFormats.Bitmap) is Bitmap bmp)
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
            historyForm.ApplySettings();
            historyForm.Show();
            historyForm.WindowState = FormWindowState.Normal;
            historyForm.BringToFront();
            historyForm.Activate();
        }

        private void OpenSettings()
        {
            var f = new SettingsForm();
            f.SettingsSaved += () => { historyForm?.ApplySettings(); historyForm?.RefreshList(); };
            f.ShowDialog();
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

        public static bool StartupOn()
        {
            try { using (var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", false)) return key != null && key.GetValue("ClipVault") != null; }
            catch { return false; }
        }

        public static void SetStartup(bool enable)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"))
                {
                    if (enable) key.SetValue("ClipVault", "\"" + Application.ExecutablePath + "\"");
                    else key.DeleteValue("ClipVault", false);
                }
                if (enable)
                {
                    using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"))
                        k.SetValue("ClipVault", new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
                    using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize"))
                        k.SetValue("StartupDelayInMSec", 0, RegistryValueKind.DWord);
                    string exe = Application.ExecutablePath;
                    using (var k = Registry.CurrentUser.CreateSubKey(@"Software\ClipVault"))
                    {
                        if ((k.GetValue("TaskFor") as string) != exe)
                        {
                            k.SetValue("TaskFor", exe);
                            ThreadPool.QueueUserWorkItem(_ =>
                            {
                                try
                                {
                                    var q = new System.Diagnostics.ProcessStartInfo("schtasks.exe", "/create /tn \"ClipVault_Logon\" /tr \"\\\"" + exe + "\\\"\" /sc onlogon /delay 0000:00 /rl limited /f");
                                    q.CreateNoWindow = true; q.UseShellExecute = false; System.Diagnostics.Process.Start(q);
                                }
                                catch { }
                            });
                        }
                    }
                }
            }
            catch { }
        }

        private void ExitApp()
        {
            if (Settings.Current.ClearOnExit) { try { Store.Entries = Store.Entries.Where(x => x.Pinned).ToList(); Store.Save(); } catch { } }
            tray.Visible = false;
            listener.DisposeListener();
            Application.Exit();
        }
    }

    public class SettingsForm : Form
    {
        static int Cl(int v, int a, int b) { return v < a ? a : (v > b ? b : v); }
        public event Action? SettingsSaved;
        private ComboBox themeBox, accentBox;
        private NumericUpDown opacityNum, fontNum, widthNum, heightNum, listWidthNum, maxItemsNum;
        private CheckBox topMostChk, rememberPosChk, startupChk, timestampsChk, pauseChk, sensChk, clearExitChk, imagesChk;
        private NumericUpDown maxLenNum;

        private static readonly (string Name, string Hex)[] Accents = new[]
        {
            ("Blue", "#4DA3FF"), ("Green", "#3FB96B"), ("Orange", "#F28C28"), ("Purple", "#9B6BD3"),
            ("Red", "#E05050"), ("Teal", "#2EB8B8"), ("Pink", "#E06BA8"), ("Yellow", "#D9B800")
        };

        public SettingsForm()
        {
            Text = "ClipVault Settings";
            Width = 440; Height = 760; AutoScroll = true;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;

            var s = Settings.Current;
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 19, Padding = new Padding(12), AutoSize = true };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));

            int row = 0;
            Func<string, Control, Control> addRow = (label, ctrl) =>
            {
                var l = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 3, 3) };
                ctrl.Anchor = AnchorStyles.Left | AnchorStyles.Right;
                panel.Controls.Add(l, 0, row);
                panel.Controls.Add(ctrl, 1, row);
                row++;
                return ctrl;
            };

            themeBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            themeBox.Items.AddRange(new object[] { "Dark", "Light" });
            themeBox.SelectedItem = s.Theme;
            addRow("Theme", themeBox);

            accentBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            foreach (var a in Accents) accentBox.Items.Add(a.Name + "  " + a.Hex);
            var match = Array.FindIndex(Accents, a => a.Hex.Equals(s.AccentColor, StringComparison.OrdinalIgnoreCase));
            accentBox.SelectedIndex = match >= 0 ? match : 0;
            addRow("Accent color", accentBox);

            opacityNum = new NumericUpDown { Minimum = 50, Maximum = 100, Value = Cl(s.OpacityPct, 50, 100) };
            addRow("Window opacity %", opacityNum);

            fontNum = new NumericUpDown { Minimum = 8, Maximum = 20, Value = Cl(s.FontSize, 8, 20) };
            addRow("Font size", fontNum);

            widthNum = new NumericUpDown { Minimum = 400, Maximum = 2000, Value = Cl(s.WindowWidth, 400, 2000) };
            addRow("Window width (px)", widthNum);

            heightNum = new NumericUpDown { Minimum = 300, Maximum = 1400, Value = Cl(s.WindowHeight, 300, 1400) };
            addRow("Window height (px)", heightNum);

            listWidthNum = new NumericUpDown { Minimum = 200, Maximum = 1000, Value = Cl(s.ListWidth, 200, 1000) };
            addRow("List width (px)", listWidthNum);

            maxItemsNum = new NumericUpDown { Minimum = 50, Maximum = 5000, Increment = 50, Value = Cl(s.MaxItems, 50, 5000) };
            addRow("History limit (items)", maxItemsNum);

            topMostChk = new CheckBox { Text = "Always on top", Checked = s.AlwaysOnTop, AutoSize = true };
            panel.Controls.Add(topMostChk, 1, row); row++;

            rememberPosChk = new CheckBox { Text = "Remember window position", Checked = s.RememberPosition, AutoSize = true };
            panel.Controls.Add(rememberPosChk, 1, row); row++;

            timestampsChk = new CheckBox { Text = "Show timestamps in list", Checked = s.ShowTimestamps, AutoSize = true };
            panel.Controls.Add(timestampsChk, 1, row); row++;

            startupChk = new CheckBox { Text = "Run at Windows startup", Checked = IsStartupEnabled(), AutoSize = true };
            panel.Controls.Add(startupChk, 1, row); row++;

            maxLenNum = new NumericUpDown { Minimum = 0, Maximum = 10000000, Increment = 1000, Value = Cl(s.MaxTextLen, 0, 10000000) };
            addRow("Skip copies longer than (chars, 0 = no limit)", maxLenNum);
            pauseChk = new CheckBox { Text = "Pause capturing", Checked = s.PauseCapture, AutoSize = true };
            panel.Controls.Add(pauseChk, 1, row); row++;
            sensChk = new CheckBox { Text = "Skip copies from password managers", Checked = s.SkipSensitive, AutoSize = true };
            panel.Controls.Add(sensChk, 1, row); row++;
            imagesChk = new CheckBox { Text = "Save copied images", Checked = s.SaveImages, AutoSize = true };
            panel.Controls.Add(imagesChk, 1, row); row++;
            clearExitChk = new CheckBox { Text = "Clear unpinned history when ClipVault exits", Checked = s.ClearOnExit, AutoSize = true };
            panel.Controls.Add(clearExitChk, 1, row); row++;

            var saveBtn = new Button { Text = "Save", Width = 110, Height = 32 };
            saveBtn.Click += (sender, e) =>
            {
                s.Theme = themeBox.SelectedItem?.ToString() ?? "Dark";
                s.AccentColor = Accents[Math.Max(0, accentBox.SelectedIndex)].Hex;
                s.OpacityPct = (int)opacityNum.Value;
                s.FontSize = (int)fontNum.Value;
                s.WindowWidth = (int)widthNum.Value;
                s.WindowHeight = (int)heightNum.Value;
                s.ListWidth = (int)listWidthNum.Value;
                s.MaxItems = (int)maxItemsNum.Value;
                s.AlwaysOnTop = topMostChk.Checked;
                s.RememberPosition = rememberPosChk.Checked;
                s.ShowTimestamps = timestampsChk.Checked;
                s.MaxTextLen = (int)maxLenNum.Value; s.PauseCapture = pauseChk.Checked; s.SkipSensitive = sensChk.Checked; s.SaveImages = imagesChk.Checked; s.ClearOnExit = clearExitChk.Checked;
                TrayApp.SetStartup(startupChk.Checked);
                Settings.Save();
                SettingsSaved?.Invoke();
                Close();
            };
            panel.Controls.Add(saveBtn, 1, row); row++;

            Controls.Add(panel);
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
    }

    public class HistoryForm : Form
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, string l);
        private TextBox searchBox;
        private ListBox list;
        private TextBox preview;
        private PictureBox picPreview;
        private Panel right;
        private FlowLayoutPanel btns;
        private Button copyBtn, pinBtn, delBtn, settingsBtn;

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        private const int HOTKEY_ID = 9001;
        private const uint MOD_CONTROL = 0x0002, MOD_SHIFT = 0x0004, MOD_NOREPEAT = 0x4000;

        public HistoryForm()
        {
            Text = "ClipVault - Clipboard History";

            searchBox = new TextBox { Dock = DockStyle.Top };
            searchBox.TextChanged += (s, e) => RefreshList();

            list = new ListBox { Dock = DockStyle.Left, IntegralHeight = false };
            list.SelectedIndexChanged += (s, e) => ShowPreview();

            right = new Panel { Dock = DockStyle.Fill };
            preview = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
            picPreview = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, Visible = false };

            btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 42 };
            copyBtn = new Button { Text = "Copy again", AutoSize = true };
            copyBtn.Click += (s, e) => CopySelected();
            pinBtn = new Button { Text = "Pin / Unpin", AutoSize = true };
            pinBtn.Click += (s, e) => { if (Selected() is ClipEntry ce) { ce.Pinned = !ce.Pinned; Store.Save(); RefreshList(); } };
            delBtn = new Button { Text = "Delete", AutoSize = true };
            delBtn.Click += (s, e) => { if (Selected() is ClipEntry ce) { Store.Entries.Remove(ce); Store.Save(); RefreshList(); } };
            settingsBtn = new Button { Text = "Settings", AutoSize = true };
            settingsBtn.Click += (s, e) =>
            {
                var f = new SettingsForm();
                f.SettingsSaved += () => { ApplySettings(); RefreshList(); };
                f.ShowDialog(this);
            };
            btns.Controls.AddRange(new Control[] { copyBtn, pinBtn, delBtn, settingsBtn });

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

            ApplySettings();
            RefreshList();
        }

        public void ApplySettings()
        {
            var s = Settings.Current;
            float fs = s.FontSize;
            searchBox.Font = new Font("Segoe UI", fs + 1);
            SendMessage(searchBox.Handle, 0x1501, (IntPtr)1, "Search...");
            list.Font = new Font("Segoe UI", fs);
            list.Width = s.ListWidth;
            preview.Font = new Font("Segoe UI", fs + 1);
            if (!Visible || WindowState == FormWindowState.Minimized)
                StartPosition = FormStartPosition.CenterScreen;
            Width = s.WindowWidth;
            Height = s.WindowHeight;
            if (s.RememberPosition && s.LastX >= 0 && s.LastY >= 0)
            {
                StartPosition = FormStartPosition.Manual;
                Location = new Point(s.LastX, s.LastY);
                try { Location = Common.Arrange.Clamp(this, Location); } catch { }
            }
            TopMost = s.AlwaysOnTop;
            Opacity = s.OpacityPct / 100.0;

            Color back = Settings.BackColor(), panel = Settings.PanelColor(), fore = Settings.ForeColor(), accent = Settings.Accent();
            BackColor = back; ForeColor = fore;
            searchBox.BackColor = panel; searchBox.ForeColor = fore;
            list.BackColor = panel; list.ForeColor = fore;
            right.BackColor = back;
            preview.BackColor = panel; preview.ForeColor = fore;
            picPreview.BackColor = panel;
            btns.BackColor = back;
            foreach (Button b in new[] { copyBtn, pinBtn, delBtn, settingsBtn })
            {
                b.BackColor = accent; b.ForeColor = Color.White; b.FlatStyle = FlatStyle.Flat;
            }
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
                    ApplySettings();
                    Show(); WindowState = FormWindowState.Normal; BringToFront(); Activate();
                }
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnMove(EventArgs e)
        {
            base.OnMove(e);
            if (Settings.Current.RememberPosition && WindowState == FormWindowState.Normal && Visible)
            {
                Settings.Current.LastX = Location.X;
                Settings.Current.LastY = Location.Y;
                Settings.Save();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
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
                bool rtl = ce.Text.Any(c => c >= '؀' && c <= 'ۿ');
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
