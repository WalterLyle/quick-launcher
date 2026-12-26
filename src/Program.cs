using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;

namespace QuickLauncher
{
    internal static class StartupRegistration
    {
        internal const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        internal static string Command(string executable, bool portable)
        {
            return "\"" + Path.GetFullPath(executable) + "\"" + (portable ? " --portable" : "");
        }
        const string Marker = " --autostart";

        internal static void UpgradeLegacy(string executable, string keyPath = RunKey)
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(keyPath, true))
                {
                    if (key == null) return;
                    string current = key.GetValue("QuickLauncher") as string;
                    if (string.Equals(current, Command(executable, false), StringComparison.OrdinalIgnoreCase)
                        || string.Equals(current, Command(executable, true), StringComparison.OrdinalIgnoreCase))
                    {
                        if (current.Length + Marker.Length <= 260)
                            key.SetValue("QuickLauncher", current + Marker);
                    }
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
            catch (IOException) { }
        }

        internal static bool IsEnabled(string command, string keyPath = RunKey)
        {
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(keyPath))
            {
                string current = key == null ? null : key.GetValue("QuickLauncher") as string;
                return string.Equals(current, command, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(current, command + Marker, StringComparison.OrdinalIgnoreCase);
            }
        }
        internal static void SetEnabled(bool enabled, string command, string keyPath = RunKey)
        {
            command += Marker;
            if (enabled && command.Length > 260) throw new InvalidOperationException(UiText.T("程序路径太长，请将软件放到较短的路径后再启用开机自启。"));
            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(keyPath))
            {
                if (enabled) key.SetValue("QuickLauncher", command, Microsoft.Win32.RegistryValueKind.String);
                else key.DeleteValue("QuickLauncher", false);
            }
        }
    }

    internal sealed class SingleInstance : IDisposable
    {
        internal const string Name = "Local\\QuickLauncher.SingleInstance";
        internal static readonly int ActivateMessage = RegisterWindowMessage("QuickLauncher.ActivateExistingWindow");
        readonly Mutex mutex;
        internal readonly bool IsOwner;

        internal SingleInstance(string name)
        {
            mutex = new Mutex(false, name);
            try { IsOwner = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { IsOwner = true; }
        }

        internal static void ActivateExisting()
        {
            PostMessage(new IntPtr(0xffff), ActivateMessage, IntPtr.Zero, IntPtr.Zero);
        }

        public void Dispose()
        {
            if (IsOwner) mutex.ReleaseMutex();
            mutex.Dispose();
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int RegisterWindowMessage(string message);
        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    }

    public static class Launcher
    {
        sealed class TargetComparer : IEqualityComparer<string>
        {
            public bool Equals(string first, string second)
            {
                return string.Equals(first, second, IsWebsite(first) || IsWebsite(second) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
            }
            public int GetHashCode(string value)
            {
                return (IsWebsite(value) ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase).GetHashCode(value);
            }
        }
        static readonly IEqualityComparer<string> Comparer = new TargetComparer();
        public static string ConfigPath(string baseDirectory, string localAppData, bool portable)
        {
            return Path.Combine(localAppData, "QuickLauncher", "items.xml");
        }
        internal static bool IsPortableEdition(string baseDirectory, bool portable)
        {
            // Edition still controls update packages, but no longer selects a separate launch list.
            return portable || File.Exists(Path.Combine(baseDirectory, "portable.flag"));
        }
        internal static string PrepareConfig(string baseDirectory, string localAppData, bool portable)
        {
            string config = ConfigPath(baseDirectory, localAppData, portable);
            string legacy = Path.Combine(baseDirectory, "data", "items.xml");
            // An existing shared list is authoritative, including an intentionally empty list.
            if (File.Exists(config) || !IsPortableEdition(baseDirectory, portable) || !File.Exists(legacy)) return config;
            Directory.CreateDirectory(Path.GetDirectoryName(config));
            string temp = config + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.Copy(legacy, temp);
                LaunchWorkspace.Load(temp);
                LoadAutoOpen(temp);
                // Preserve all settings byte-for-byte and never overwrite an existing shared list.
                File.Move(temp, config);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return config;
        }
        public static bool IsWebsite(string value)
        {
            Uri uri;
            if (IsLocalPage(value)) return true;
            return Uri.TryCreate(value, UriKind.Absolute, out uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                && !string.IsNullOrEmpty(uri.Host);
        }
        internal static bool IsLocalPage(string value)
        {
            Uri uri;
            if (value == null || !value.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)
                || !Uri.TryCreate(value, UriKind.Absolute, out uri) || !uri.IsFile || uri.IsUnc || uri.Host.Length != 0)
                return false;
            string path = uri.LocalPath;
            return path.Length > 3 && path[1] == ':' && path[2] == '\\'
                && path.IndexOf(':', 2) < 0 && path.IndexOfAny(Path.GetInvalidPathChars()) < 0
                && (path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".htm", StringComparison.OrdinalIgnoreCase));
        }
        public static string NormalizeWebsite(string input)
        {
            string value = (input ?? "").Trim();
            if (IsLocalPage(value)) return new Uri(value).AbsoluteUri;
            if (value.Length == 0 || value.Any(char.IsWhiteSpace)) throw new FormatException(UiText.T("请输入有效网址，例如 https://www.example.com。"));
            if (value.IndexOf("://", StringComparison.Ordinal) < 0) value = "https://" + value;
            if (!IsWebsite(value)) throw new FormatException(UiText.T("请输入 HTTP、HTTPS 网址或本地 HTML 网页的 file:/// 地址。"));
            return new Uri(value).AbsoluteUri;
        }
        public static string Normalize(string path) { return IsWebsite(path) ? new Uri(path).AbsoluteUri : Path.GetFullPath(path); }
        public static bool Exists(string path) { return IsLocalPage(path) ? File.Exists(new Uri(path).LocalPath) : IsWebsite(path) || File.Exists(path) || Directory.Exists(path); }
        public static string DisplayName(string path)
        {
            if (IsLocalPage(path)) return Path.GetFileName(new Uri(path).LocalPath);
            return IsWebsite(path) ? new Uri(path).Host : Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
        }
        public static ProcessStartInfo StartInfo(string path)
        {
            if (IsLocalPage(path))
            {
                if (!Exists(path)) throw new FileNotFoundException(UiText.T("文件已移动或删除"), path);
                return WebsiteLaunch.LocalPageInfo(path);
            }
            if (IsWebsite(path)) return new ProcessStartInfo { FileName = Normalize(path), UseShellExecute = true };
            if (!Exists(path)) throw new FileNotFoundException(UiText.T("文件已移动或删除"), path);
            return new ProcessStartInfo { FileName = path, UseShellExecute = true,
                WorkingDirectory = Directory.Exists(path) ? path : Path.GetDirectoryName(path) };
        }
        public static void Open(string path)
        {
            // Let Windows resolve .lnk arguments and file associations; never parse as a command.
            using (Process process = Process.Start(StartInfo(path))) { }
        }
        public static bool IsRunningApplication(string path)
        {
            if (IsWebsite(path)) return false;
            if (!File.Exists(path)) return false;
            string target = path;
            if (string.Equals(Path.GetExtension(path), ".lnk", StringComparison.OrdinalIgnoreCase))
            {
                object shell = null;
                object link = null;
                try
                {
                    Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                    shell = Activator.CreateInstance(shellType);
                    link = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { path });
                    target = (string)link.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, link, null);
                    target = Environment.ExpandEnvironmentVariables(target);
                }
                catch { return false; }
                finally
                {
                    if (link != null) Marshal.FinalReleaseComObject(link);
                    if (shell != null) Marshal.FinalReleaseComObject(shell);
                }
            }
            if (!string.Equals(Path.GetExtension(target), ".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(target)) return false;
            target = Normalize(target);
            bool running = false;
            foreach (Process process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(target)))
            {
                using (process)
                {
                    try
                    {
                        if (string.Equals(Normalize(process.MainModule.FileName), target, StringComparison.OrdinalIgnoreCase)) running = true;
                    }
                    catch (System.ComponentModel.Win32Exception) { }
                    catch (InvalidOperationException) { }
                    catch (NotSupportedException) { }
                }
            }
            return running;
        }
        public static List<string> Load(string file)
        {
            if (!File.Exists(file)) return new List<string>();
            XElement root = XDocument.Load(file).Root;
            if (root == null || root.Name != "launcher") throw new InvalidDataException(UiText.T("列表格式无效"));
            return root.Elements("item").Select(x => Normalize((string)x.Attribute("path")))
                .Distinct(Comparer).ToList();
        }
        public static bool Contains(IEnumerable<string> paths, string path) { return paths.Contains(path, Comparer); }
        public static bool LoadAutoOpen(string file)
        {
            return File.Exists(file) && (bool?)XDocument.Load(file).Root.Attribute("autoOpen") == true;
        }
        public static string LoadLanguage(string file)
        {
            try { return File.Exists(file) && (string)XDocument.Load(file).Root.Attribute("language") == "en" ? "en" : "zh-CN"; }
            catch { return "zh-CN"; }
        }
        public static void Save(string file, IEnumerable<string> paths, bool autoOpen = false, string language = null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                new XDocument(new XElement("launcher", new XAttribute("autoOpen", autoOpen), new XAttribute("language", language ?? LoadLanguage(file)),
                    paths.Select(p => new XElement("item", new XAttribute("path", p))))).Save(temp);
                if (File.Exists(file)) File.Replace(temp, file, file + ".bak");
                else File.Move(temp, file);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    internal sealed class WebsiteDialog : RoundedForm
    {
        internal string Website { get; private set; }

        internal WebsiteDialog(Font font, Icon icon)
        {
            SuspendLayout();
            Text = "添加网站";
            Font = font;
            Icon = icon;
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(510, 255);
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 4 };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            layout.Controls.Add(new Label { Text = "网站地址", AutoSize = true }, 0, 0);
            var address = new TextBox { Dock = DockStyle.Fill, Name = "WebsiteAddress", MaxLength = 8192,
                BackColor = Theme.Surface, ForeColor = Theme.Text, BorderStyle = BorderStyle.None };
            var inputPanel = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(10, 7, 10, 5), Margin = new Padding(0, 0, 0, 4) };
            inputPanel.Controls.Add(address);
            layout.Controls.Add(inputPanel, 0, 1);
            layout.Controls.Add(new Label { Text = "例如 www.example.com，未填协议时自动使用 https。", AutoSize = true, ForeColor = Theme.Muted }, 0, 2);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
            var cancel = new RoundedButton { Text = "取消", DialogResult = DialogResult.Cancel, Width = 86, Height = 32, Margin = new Padding(8, 0, 0, 0) };
            var add = new RoundedButton { Text = "添加", Width = 86, Height = 32, Primary = true, BackColor = Theme.Main, Margin = new Padding(8, 0, 0, 0) };
            add.Click += delegate
            {
                try { Website = Launcher.NormalizeWebsite(address.Text); DialogResult = DialogResult.OK; }
                catch (FormatException ex)
                {
                    AppMessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    address.Focus();
                }
            };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(add);
            layout.Controls.Add(buttons, 0, 3);
            Body.Controls.Add(layout);
            AcceptButton = add;
            CancelButton = cancel;
            ActiveControl = address;
            UiText.Apply(this);
            ResumeLayout(true);
        }
    }

    internal sealed class UpdateDialog : RoundedForm
    {
        internal UpdateDialog(ReleaseUpdate update, Font font, Icon icon)
        {
            SuspendLayout();
            Text = UiText.T("更新内容");
            Font = font;
            Icon = icon;
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(640, 480);
            MinimumSize = new Size(520, 400);
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 4 };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            layout.Controls.Add(new Label { Text = UiText.F("发现新版本 v{0}", update.Version.ToString(3)), AutoSize = true, ForeColor = Theme.Text }, 0, 0);
            // Display release text without interpreting HTML, scripts, or remote images.
            var notes = new TextBox { Name = "ReleaseNotes", Dock = DockStyle.Fill, Multiline = true,
                ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true, BorderStyle = BorderStyle.None,
                BackColor = Theme.Surface, ForeColor = Theme.Text,
                Text = string.IsNullOrWhiteSpace(update.Notes) ? UiText.T("暂未提供更新内容，可在 GitHub 查看此版本的发布页面。")
                    : update.Notes.Replace("\r\n", "\n").Replace("\n", Environment.NewLine) };
            var content = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(12), Margin = Padding.Empty };
            content.Controls.Add(notes);
            layout.Controls.Add(content, 0, 1);
            var releaseLink = new LinkLabel { Text = UiText.T("在 GitHub 查看完整说明"), AutoSize = true,
                LinkColor = Theme.Text, ActiveLinkColor = Theme.Muted, Margin = new Padding(0, 8, 0, 0) };
            releaseLink.LinkClicked += delegate
            {
                try { Process.Start(new ProcessStartInfo(update.DownloadUrl) { UseShellExecute = true }); }
                catch (Exception ex) { AppMessageBox.Show(this, UiText.T("无法打开发布页面：") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };
            layout.Controls.Add(releaseLink, 0, 2);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
            var install = new RoundedButton { Name = "InstallUpdateButton", Text = UiText.T("立即更新"), DialogResult = DialogResult.OK,
                Width = 130, Height = 34, Primary = true, BackColor = Theme.Main, Margin = new Padding(8, 0, 0, 0) };
            var later = new RoundedButton { Name = "LaterUpdateButton", Text = UiText.T("稍后再说"), DialogResult = DialogResult.Cancel,
                Width = 130, Height = 34, Margin = new Padding(8, 0, 0, 0) };
            buttons.Controls.Add(install);
            buttons.Controls.Add(later);
            layout.Controls.Add(buttons, 0, 3);
            Body.Controls.Add(layout);
            CancelButton = later;
            ActiveControl = notes;
            Shown += delegate { notes.Select(0, 0); };
            ResumeLayout(true);
        }
    }

    public sealed partial class MainForm : RoundedForm
    {
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == SingleInstance.ActivateMessage)
            {
                ShowMainWindow();
            }
            base.WndProc(ref message);
        }

        readonly string config;
        readonly DarkListView list = new DarkListView();
        readonly Label status = new Label();
        readonly Button openAll;
        readonly Button openExit;
        readonly Button updateButton;
        readonly CheckBox autoOpen = new ClearCheckBox();
        readonly CheckBox startWithWindows = new ClearCheckBox();
        NotifyIcon trayIcon;
        Icon updateTrayIcon;
        ContextMenuStrip trayMenu;
        readonly RoundedContextMenu listMenu = new RoundedContextMenu();
        CapsuleToast additionToast;
        bool startupHandled;
        bool initialVisibilityHandled;
        bool initializationStarted;
        readonly bool startHidden;
        readonly bool automaticStartup;
        readonly bool checkForUpdates;
        ReleaseUpdate availableUpdate;
        bool checkingForUpdates;
        bool installingUpdate;
        bool busy;
        bool dirty;

        public MainForm(string configPath, bool checkForUpdates = true, bool automaticStartup = true)
        {
            this.automaticStartup = automaticStartup;
            this.checkForUpdates = checkForUpdates;
            SuspendLayout();
            config = configPath;
            UiText.SetLanguage(Launcher.LoadLanguage(config) == "en");
            using (Stream iconStream = typeof(MainForm).Assembly.GetManifestResourceStream("QuickLauncher.AppIcon"))
            using (var appIcon = new Icon(iconStream, new Size(32, 32)))
                Icon = (Icon)appIcon.Clone();
            Text = "快捷启动器";
            Font = Theme.UiFont(10.5F);
            // Keep the default and minimum frame close to the golden ratio without reducing list height.
            ClientSize = new Size(1120, 692);
            MinimumSize = new Size(936, 578);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Main;
            ForeColor = Theme.Text;
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(44, 28, 44, 16), ColumnCount = 1, RowCount = 5 };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 88));
            Body.Controls.Add(layout);
            var header = new Panel { Dock = DockStyle.Fill };
            header.Controls.Add(new Label { Text = "你的常用项目，一键就绪", AutoSize = true, Location = new Point(0, 0),
                Font = Theme.UiFont(20F, FontStyle.Bold), ForeColor = Theme.Text });
            header.Controls.Add(new Label { Text = "可直接拖入文件（包括快捷方式）或文件夹，也可直接添加网站。", AutoSize = true,
                Location = new Point(2, 47), ForeColor = Theme.Muted });
            updateButton = MakeButton("有新版本", delegate { OpenUpdate(); }, false, 150);
            updateButton.Name = "UpdateButton";
            updateButton.Visible = false;
            updateButton.Height = 32;
            header.Controls.Add(updateButton);
            header.Resize += delegate { updateButton.Location = new Point(Math.Max(0, header.ClientSize.Width - updateButton.Width), 3); };
            layout.Controls.Add(header, 0, 0);
            var toolbar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(3) };
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var addButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            var addFilesButton = MakeButton("添加文件", delegate { AddFiles(); }, false, 105);
            addFilesButton.Name = "AddFilesButton";
            addButtons.Controls.Add(addFilesButton);
            addButtons.Controls.Add(MakeButton("添加文件夹", delegate { AddFolder(); }, false, 120));
            addButtons.Controls.Add(MakeButton("添加网站", delegate { AddWebsiteFromDialog(); }, false, 110));
            var removeButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            removeButtons.Controls.Add(MakeButton("移除选中", delegate { RemoveSelected(); }, false, 110));
            var clearButton = MakeButton("清空列表", delegate { ClearItems(); }, false, 110);
            clearButton.Name = "ClearListButton";
            clearButton.Margin = Padding.Empty;
            removeButtons.Controls.Add(clearButton);
            toolbar.Controls.Add(addButtons, 0, 0);
            toolbar.Controls.Add(removeButtons, 2, 0);
            layout.Controls.Add(toolbar, 0, 1);
            list.Dock = DockStyle.Fill;
            list.Name = "ItemsList";
            list.View = View.Details;
            list.HeaderStyle = ColumnHeaderStyle.None;
            list.FullRowSelect = true;
            list.HideSelection = false;
            list.MultiSelect = true;
            list.CanReorder = delegate { return !busy; };
            list.RowReordered += MoveItem;
            list.ShowItemToolTips = true;
            list.BorderStyle = BorderStyle.None;
            list.Columns.Add("名称", 210);
            list.Columns.Add("类型", 90);
            list.Columns.Add("路径 / 网址", 430);
            list.Columns.Add("延迟（秒）", 0);
            list.KeyDown += delegate(object sender, KeyEventArgs e) { if (e.KeyCode == Keys.Delete) RemoveSelected(); };
            var openSelected = listMenu.Items.Add("仅打开选中的文件", null, async delegate { await OpenSelectedItems(); });
            listMenu.Opening += delegate { openSelected.Enabled = !busy && list.SelectedIndices.Count > 0; };
            list.ContextMenuStrip = listMenu;
            var rowHeight = new ImageList { ImageSize = new Size(1, 38), ColorDepth = ColorDepth.Depth32Bit };
            rowHeight.Images.Add(new Bitmap(1, 38));
            list.SmallImageList = rowHeight;
            Disposed += delegate { rowHeight.Dispose(); };
            var listCard = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(8), Margin = new Padding(3, 4, 3, 0) };
            var listViewport = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
            var scrollBar = new RoundedScrollBar { Name = "ItemsScrollBar", Dock = DockStyle.Right, Width = 14, Visible = false };
            listViewport.Controls.Add(list);
            listViewport.Controls.Add(scrollBar);
            list.AttachScrollBar(scrollBar);
            listCard.Controls.Add(listViewport);
            var listHeader = new Panel { Name = "ItemsHeader", Dock = DockStyle.Top, Height = 34, BackColor = Theme.Surface, Margin = Padding.Empty };
            listHeader.Paint += delegate(object sender, PaintEventArgs e)
            {
                int left = listViewport.Left + list.Left - listHeader.Left;
                foreach (ColumnHeader column in list.Columns)
                {
                    DarkListView.DrawCellText(e.Graphics, column.Text, list.Font,
                        new Rectangle(left, 0, column.Width, listHeader.ClientSize.Height), Theme.Muted);
                    left += column.Width;
                }
            };
            listCard.Controls.Add(listHeader);
            EventHandler fitColumns = delegate
            {
                if (list.Columns.Count < 3) return;
                float scale = list.IsHandleCreated ? list.DeviceDpi / 96f : 1f;
                int first = (int)Math.Round(210 * scale), second = (int)Math.Round(90 * scale);
                int delayWidth = workspace.Advanced ? (int)Math.Round(110 * scale) : 0;
                int third = Math.Max(1, list.ClientSize.Width - first - second - delayWidth - 1);
                if (list.Columns[0].Width != first) list.Columns[0].Width = first;
                if (list.Columns[1].Width != second) list.Columns[1].Width = second;
                if (list.Columns[2].Width != third) list.Columns[2].Width = third;
                if (list.Columns[3].Width != delayWidth) list.Columns[3].Width = delayWidth;
                listHeader.Invalidate();
            };
            list.Resize += fitColumns;
            list.DpiChangedAfterParent += fitColumns;
            list.ColumnWidthChanged += delegate { listHeader.Invalidate(); };
            var listHost = new Panel { Name = "ItemsHost", Dock = DockStyle.Fill, Margin = listCard.Margin };
            listCard.Margin = Padding.Empty;
            listHost.Controls.Add(listCard);
            layout.Controls.Add(listHost, 0, 2);
            status.Dock = DockStyle.Fill;
            status.TextAlign = ContentAlignment.MiddleLeft;
            status.ForeColor = Theme.Muted;
            status.Font = Theme.UiFont(9F);
            layout.Controls.Add(status, 0, 3);
            var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(3) };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 495));
            bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var settings = new TableLayoutPanel { Name = "LaunchSettings", Dock = DockStyle.Bottom, Height = 76, ColumnCount = 1, RowCount = 2, Margin = new Padding(0, 0, 14, 0) };
            settings.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            settings.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            var launchArea = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 76, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
            launchArea.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
            launchArea.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
            bottom.Controls.Add(settings, 0, 0);
            bottom.Controls.Add(launchArea, 1, 0);
            var launchButtons = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Padding = new Padding(0, 4, 0, 0), Margin = Padding.Empty };
            launchButtons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            launchButtons.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 155));
            launchButtons.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 340));
            openExit = MakeButton("全部打开并退出本软件（Space）", async delegate { await OpenItems(true); }, true, 340);
            openExit.Name = "OpenAllAndExitButton";
            openExit.Margin = Padding.Empty;
            openExit.Height = 48;
            openExit.Font = Theme.UiFont(12F);
            openAll = MakeButton("全部打开", async delegate {
                if (busy && launchCancellation != null) launchCancellation.Cancel();
                else await OpenItems(false);
            }, false, 145);
            openExit.Anchor = AnchorStyles.Right;
            openAll.Anchor = AnchorStyles.Right;
            launchButtons.Controls.Add(openAll, 1, 0);
            launchButtons.Controls.Add(openExit, 2, 0);
            launchArea.Controls.Add(launchButtons, 0, 0);
            launchArea.Controls.Add(new Label {
                Text = "已运行的软件不会重复打开；已打开的文件、文件夹和网站仍会打开。",
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight,
                Font = Theme.UiFont(9F), ForeColor = Theme.Muted,
                Margin = Padding.Empty
            }, 0, 1);
            autoOpen.Name = "AutoOpenCheckBox";
            autoOpen.Text = "启动本软件后自动打开全部项目，不显示本窗口，仅保留右下角托盘图标（建议开启）";
            autoOpen.AutoSize = false;
            autoOpen.Dock = DockStyle.Fill;
            ((ClearCheckBox)autoOpen).WrapText = true;
            autoOpen.Margin = new Padding(0, 0, 0, 2);
            autoOpen.ForeColor = Theme.Muted;
            autoOpen.Font = Theme.UiFont(9F);
            autoOpen.Cursor = Theme.SystemHand;
            settings.Controls.Add(autoOpen, 0, 0);
            startWithWindows.Name = "StartWithWindowsCheckBox";
            startWithWindows.Text = "开机自启（建议开启）";
            startWithWindows.AutoSize = true;
            startWithWindows.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            startWithWindows.Margin = Padding.Empty;
            startWithWindows.ForeColor = Theme.Muted;
            startWithWindows.Font = Theme.UiFont(9F);
            startWithWindows.Cursor = Theme.SystemHand;
            bool portable = Launcher.IsPortableEdition(AppDomain.CurrentDomain.BaseDirectory,
                Environment.GetCommandLineArgs().Any(arg => string.Equals(arg, "--portable", StringComparison.OrdinalIgnoreCase)));
            string startupCommand = StartupRegistration.Command(Application.ExecutablePath, portable);
            try { startWithWindows.Checked = StartupRegistration.IsEnabled(startupCommand); }
            catch { startWithWindows.Enabled = false; }
            bool updatingStartup = false;
            startWithWindows.CheckedChanged += delegate
            {
                if (updatingStartup) return;
                try { StartupRegistration.SetEnabled(startWithWindows.Checked, startupCommand); }
                catch (Exception ex)
                {
                    updatingStartup = true;
                    startWithWindows.Checked = !startWithWindows.Checked;
                    updatingStartup = false;
                    AppMessageBox.Show(this, UiText.T("设置开机自启失败：") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            settings.Controls.Add(startWithWindows, 0, 1);
            const string authorName = "B站 · 每日DeepSeek消息";
            const string authorUrl = "https://space.bilibili.com/504149815/upload/video";
            string creditText = "作者：" + authorName;
            Color creditColor = Color.FromArgb(145, 150, 154);
            var credit = new SystemHandLinkLabel {
                Name = "AuthorCredit", Text = creditText, Dock = DockStyle.Fill, TextAlign = ContentAlignment.BottomRight,
                Font = Theme.UiFont(8F), ForeColor = creditColor, LinkColor = creditColor, VisitedLinkColor = creditColor,
                ActiveLinkColor = Theme.Muted, Margin = Padding.Empty
            };
            credit.Links.Clear();
            credit.Links.Add(creditText.IndexOf(authorName, StringComparison.Ordinal), authorName.Length, authorUrl);
            credit.LinkClicked += delegate(object sender, LinkLabelLinkClickedEventArgs e)
            {
                try { Launcher.Open((string)e.Link.LinkData); }
                catch (Exception ex) { AppMessageBox.Show(this, UiText.T("无法打开作者主页：") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };
            var creditFooter = new TableLayoutPanel { Name = "CreditFooter", Dock = DockStyle.Bottom, Height = 54,
                ColumnCount = 4, RowCount = 1, Padding = new Padding(47, 0, 47, 20), BackColor = Theme.Main };
            creditFooter.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            creditFooter.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 10));
            creditFooter.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
            creditFooter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            creditFooter.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            const string projectUrl = "https://github.com/WalterLyle/quick-launcher";
            var projectLink = new SystemHandLinkLabel {
                Name = "ProjectLink", Text = "免费开源软件，Github链接：Quick Launcher", Dock = DockStyle.Bottom, Height = 17, TextAlign = ContentAlignment.BottomRight,
                Font = Theme.UiFont(8F), ForeColor = creditColor, LinkColor = creditColor, VisitedLinkColor = creditColor,
                ActiveLinkColor = Theme.Muted, Margin = Padding.Empty
            };
            projectLink.Links.Clear();
            projectLink.Links.Add(projectLink.Text.Length - "Quick Launcher".Length, "Quick Launcher".Length, projectUrl);
            projectLink.LinkClicked += delegate
            {
                try { Launcher.Open(projectUrl); }
                catch (Exception ex) { AppMessageBox.Show(this, UiText.T("无法打开项目主页：") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };
            var footerLinks = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Main, Margin = Padding.Empty };
            footerLinks.Controls.Add(credit);
            footerLinks.Controls.Add(projectLink);
            creditFooter.Controls.Add(footerLinks, 3, 0);
            languageButton = MakeButton("Switch to English", delegate { ToggleLanguage(); }, false, 150);
            languageButton.Name = "LanguageSwitchButton";
            languageButton.Font = Theme.UiFont(9F);
            languageButton.Dock = DockStyle.Fill;
            languageButton.Margin = Padding.Empty;
            creditFooter.Controls.Add(languageButton, 0, 0);
            Body.Controls.Add(creditFooter);
            layout.Controls.Add(bottom, 0, 4);
            try { workspace = LaunchWorkspace.Load(config); autoOpen.Checked = Launcher.LoadAutoOpen(config); }
            catch (Exception ex)
            {
                AppMessageBox.Show(this, UiText.T("无法读取已保存的列表：") + ex.Message + UiText.T("\n原文件将保留。"), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                try { File.Copy(config, config + ".unreadable-" + DateTime.Now.ToString("yyyyMMddHHmmss"), false); }
                catch { Enabled = false; }
            }
            InitializePlans(listHost, creditFooter, delegate { fitColumns(list, EventArgs.Empty); });
            RefreshList();
            autoOpen.CheckedChanged += delegate { dirty = true; Persist(); RefreshList(); };
            startHidden = automaticStartup && autoOpen.Checked && paths.Count > 0;
            Shown += delegate { InitializeStartup(); };
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (busy) { e.Cancel = true; return; }
                if (dirty && !Persist()) e.Cancel = true;
            };
            EnableFileDrop(this);
            ApplyLanguage();
            ResumeLayout(true);
        }

        protected override void SetVisibleCore(bool value)
        {
            if (value && !initialVisibilityHandled)
            {
                initialVisibilityHandled = true;
                if (startHidden)
                {
                    // Application.Run requests Show once. Create only the hidden handle so
                    // startup can run on the message loop without ever showing the form.
                    if (!IsHandleCreated) CreateHandle();
                    base.SetVisibleCore(false);
                    EnsureTrayIcon();
                    BeginInvoke(new Action(InitializeStartup));
                    return;
                }
            }
            base.SetVisibleCore(value);
        }

        async void InitializeStartup()
        {
            if (initializationStarted || IsDisposed || Disposing) return;
            initializationStarted = true;
            EnsureTrayIcon();
            // Start the update check independently, as on a normal visible startup.
            Task updateCheck = checkForUpdates ? CheckForUpdates() : Task.FromResult(0);
            if (automaticStartup) await RunStartup();
            await updateCheck;
        }

        void EnsureTrayIcon()
        {
            if (trayIcon != null) return;
            trayMenu = new RoundedContextMenu();
            trayMenu.Items.Add("打开编辑窗口", null, delegate { ShowMainWindow(); });
            trayMenu.Items.Add(new ToolStripSeparator());
            var exitItem = trayMenu.Items.Add("退出", null, delegate { Close(); });
            trayMenu.Opening += delegate { exitItem.Enabled = !busy; };
            UiText.ApplyMenu(trayMenu);
            trayIcon = new NotifyIcon { Icon = Icon, Text = UiText.T("快捷启动器"), ContextMenuStrip = trayMenu, Visible = true };
            trayIcon.MouseClick += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowMainWindow(); };
            RefreshTrayUpdateIndicator();
        }

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr icon);

        internal static Icon CreateUpdateTrayIcon(Icon original, int size)
        {
            using (var bitmap = new Bitmap(size, size))
            using (var scaled = new Icon(original, new Size(size, size)))
            {
                using (Graphics graphics = Graphics.FromImage(bitmap))
                {
                    graphics.Clear(Color.Transparent);
                    graphics.DrawIcon(scaled, new Rectangle(0, 0, size, size));
                    graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    float diameter = size * .34f, border = Math.Max(1f, size / 24f);
                    var dot = new RectangleF(size - diameter - border, size - diameter - border, diameter, diameter);
                    using (var fill = new SolidBrush(Color.FromArgb(48, 151, 255))) graphics.FillEllipse(fill, dot);
                    using (var outline = new Pen(Color.FromArgb(30, 36, 43), border)) graphics.DrawEllipse(outline, dot);
                }
                IntPtr handle = bitmap.GetHicon();
                try { using (var borrowed = Icon.FromHandle(handle)) return (Icon)borrowed.Clone(); }
                finally { DestroyIcon(handle); }
            }
        }

        internal string TrayToolTip
        {
            get
            {
                string text = UiText.T("快捷启动器");
                if (availableUpdate != null) text += " · " + UiText.F("更新 v{0}", availableUpdate.Version.ToString(3));
                return text.Length > 63 ? text.Substring(0, 63) : text;
            }
        }
        void RefreshTrayUpdateIndicator()
        {
            if (availableUpdate != null && updateTrayIcon == null)
                updateTrayIcon = CreateUpdateTrayIcon(Icon, Math.Max(32, SystemInformation.SmallIconSize.Width));
            if (trayIcon != null)
            {
                trayIcon.Icon = availableUpdate == null ? Icon : updateTrayIcon;
                trayIcon.Text = TrayToolTip;
            }
            if (availableUpdate == null && updateTrayIcon != null) { updateTrayIcon.Dispose(); updateTrayIcon = null; }
        }

        internal void ShowMainWindow()
        {
            if (IsDisposed || Disposing) return;
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        internal async Task RunStartup(Action<string> launch = null, bool showErrors = true)
        {
            if (startupHandled) return;
            startupHandled = true;
            if (!autoOpen.Checked || paths.Count == 0) return;
            if (await OpenItems(false, launch, showErrors) && !IsDisposed && !Disposing)
            {
                Hide();
            }
            else if (!IsDisposed && !Disposing) ShowMainWindow();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (additionToast != null) { additionToast.Dispose(); additionToast = null; }
                if (trayIcon != null) { trayIcon.Visible = false; trayIcon.Dispose(); trayIcon = null; }
                if (updateTrayIcon != null) { updateTrayIcon.Dispose(); updateTrayIcon = null; }
                if (trayMenu != null) { trayMenu.Dispose(); trayMenu = null; }
                listMenu.Dispose();
                planMenu.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.V))
            {
                PasteFiles();
                return true;
            }
            if (keyData == Keys.Space && openExit != null)
            {
                if (openExit.Enabled) openExit.PerformClick();
                return true;
            }
            return base.ProcessCmdKey(ref message, keyData);
        }

        internal void PasteFiles(IDataObject source = null)
        {
            if (busy) return;
            try
            {
                IDataObject data = source ?? Clipboard.GetDataObject();
                if (data != null && data.GetDataPresent(DataFormats.FileDrop))
                {
                    var files = data.GetData(DataFormats.FileDrop) as string[];
                    if (files != null) AddPaths(files, true);
                }
            }
            catch (ExternalException) { ShowAdditionToast(UiText.T("剪贴板暂时无法读取，请重试。")); }
        }

        internal async Task CheckForUpdates(Func<Task<ReleaseUpdate>> fetch = null)
        {
            if (checkingForUpdates || installingUpdate || IsDisposed || Disposing) return;
            checkingForUpdates = true;
            try
            {
                ReleaseUpdate update = await (fetch != null ? fetch() : UpdateChecker.Check(typeof(MainForm).Assembly.GetName().Version));
                if (IsDisposed || Disposing) return;
                availableUpdate = update;
                updateButton.Text = update == null ? UiText.T("有新版本") : UiText.F("更新 v{0}", update.Version.ToString(3));
                updateButton.Visible = update != null;
                RefreshTrayUpdateIndicator();
            }
            catch
            {
                // Offline, rate-limited or invalid responses must not interrupt launching.
            }
            finally { checkingForUpdates = false; }
        }
        async void OpenUpdate()
        {
            if (availableUpdate == null || busy || installingUpdate) return;
            using (var dialog = new UpdateDialog(availableUpdate, Font, Icon))
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
            await InstallUpdate();
        }

        internal async Task<bool> InstallUpdate(Func<ReleaseUpdate, string, bool, IProgress<int>, Task<string>> prepare = null,
            Action<string> handoff = null, bool showErrors = true)
        {
            if (availableUpdate == null || busy || installingUpdate) return false;
            if (dirty && !Persist()) return false;
            installingUpdate = true; busy = true;
            Body.Enabled = false;
            updateButton.Text = UiText.T("正在下载…");
            try
            {
                bool portable = Launcher.IsPortableEdition(AppDomain.CurrentDomain.BaseDirectory,
                    Environment.GetCommandLineArgs().Any(arg => string.Equals(arg, "--portable", StringComparison.OrdinalIgnoreCase)));
                var progress = new Progress<int>(percent => {
                    if (!IsDisposed && !Disposing && installingUpdate) updateButton.Text = UiText.F("下载 {0}%", percent);
                });
                string plan = await (prepare ?? AutoUpdater.Prepare)(availableUpdate, AppDomain.CurrentDomain.BaseDirectory, portable, progress);
                updateButton.Text = UiText.T("正在安装…");
                (handoff ?? AutoUpdater.StartHelper)(plan);
                busy = false;
                Close();
                return true;
            }
            catch (Exception ex)
            {
                if (showErrors) AppMessageBox.Show(this, UiText.T("更新失败，原列表和设置已保留：") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            finally
            {
                installingUpdate = false; busy = false;
                if (!IsDisposed && !Disposing)
                {
                    Body.Enabled = true;
                    updateButton.Text = UiText.F("更新 v{0}", availableUpdate.Version.ToString(3));
                    RefreshList();
                }
            }
        }

        Button MakeButton(string text, EventHandler action, bool primary, int width)
        {
            var button = new RoundedButton { Text = text, Width = width, Height = 36, Margin = new Padding(0, 0, 10, 0),
                Primary = primary, BackColor = primary ? Theme.Main : Theme.Surface, ForeColor = Theme.Text };
            button.Click += action;
            return button;
        }
        void EnableFileDrop(Control control)
        {
            // WinForms drag events do not bubble from child controls to their parent.
            control.AllowDrop = true;
            control.DragEnter += OnDragEnter;
            control.DragDrop += OnDragDrop;
            control.ControlAdded += delegate(object sender, ControlEventArgs e) { EnableFileDrop(e.Control); };
            foreach (Control child in control.Controls) EnableFileDrop(child);
        }

        void OnDragEnter(object sender, DragEventArgs e)
        {
            e.Effect = !busy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        }
        void ShowAdditionToast(string message)
        {
            if (additionToast != null) additionToast.Dispose();
            additionToast = new CapsuleToast(this, message);
            additionToast.Present();
        }
        void OnDragDrop(object sender, DragEventArgs e)
        {
            if (!busy && e.Data.GetDataPresent(DataFormats.FileDrop)) AddPaths((string[])e.Data.GetData(DataFormats.FileDrop), true);
        }
        public void AddPaths(IEnumerable<string> incoming, bool showFeedback = false)
        {
            if (busy) return;
            int added = 0;
            var addedNames = new List<string>();
            var duplicateNames = new List<string>();
            foreach (string raw in incoming)
            {
                string path;
                try { path = Launcher.Normalize(raw); } catch { continue; }
                if (!Launcher.Exists(path)) continue;
                if (Launcher.Contains(paths, path))
                {
                    duplicateNames.Add(Launcher.DisplayName(path));
                    continue;
                }
                paths.Add(path);
                workspace.Current.SetDelay(path, 0);
                added++;
                addedNames.Add(Launcher.DisplayName(path));
            }
            if (added > 0) { dirty = true; Persist(); }
            RefreshList();
            if (showFeedback && (addedNames.Count > 0 || duplicateNames.Count > 0))
                ShowAdditionToast(AdditionFeedback(addedNames, duplicateNames));
        }
        internal static string AdditionFeedback(IEnumerable<string> added, IEnumerable<string> duplicates)
        {
            var messages = new List<string>();
            string names = string.Join(UiText.English ? ", " : "、", added);
            if (names.Length > 0) messages.Add(UiText.F("添加 {0} 成功！", names));
            names = string.Join(UiText.English ? ", " : "、", duplicates.Distinct());
            if (names.Length > 0) messages.Add(UiText.F("{0} 已添加过啦！", names));
            return string.Join("\n", messages);
        }
        void AddFiles()
        {
            if (busy) return;
            using (var dialog = new OpenFileDialog { Title = UiText.T("选择文件或快捷方式"), Multiselect = true, Filter = UiText.T("所有文件|*.*"), DereferenceLinks = false })
                if (dialog.ShowDialog(this) == DialogResult.OK) AddPaths(dialog.FileNames, true);
        }
        public bool AddWebsite(string input, bool showFeedback = false)
        {
            if (busy) return false;
            string website = Launcher.NormalizeWebsite(input);
            if (Launcher.Contains(paths, website))
            {
                if (showFeedback) ShowAdditionToast(UiText.F("{0} 已添加过啦！", website));
                return false;
            }
            paths.Add(website);
            workspace.Current.SetDelay(website, 0);
            dirty = true;
            Persist();
            RefreshList();
            if (showFeedback) ShowAdditionToast(UiText.F("添加 {0} 成功！", website));
            return true;
        }
        void AddWebsiteFromDialog()
        {
            if (busy) return;
            using (var dialog = new WebsiteDialog(Font, Icon))
                if (dialog.ShowDialog(this) == DialogResult.OK) AddWebsite(dialog.Website, true);
        }
        void AddFolder()
        {
            if (busy) return;
            using (var dialog = new FolderBrowserDialog { Description = UiText.T("选择要添加的文件夹"), ShowNewFolderButton = false })
                if (dialog.ShowDialog(this) == DialogResult.OK) AddPaths(new[] { dialog.SelectedPath }, true);
        }
        void RemoveSelected()
        {
            if (busy || list.SelectedIndices.Count == 0) return;
            var removedNames = list.SelectedIndices.Cast<int>().OrderBy(x => x).Select(index => Launcher.DisplayName(paths[index])).ToArray();
            foreach (int index in list.SelectedIndices.Cast<int>().OrderByDescending(x => x))
            {
                workspace.Current.Forget(paths[index]); paths.RemoveAt(index);
            }
            dirty = true; Persist(); RefreshList();
            ShowAdditionToast(UiText.F("移除 {0} 成功！", string.Join(UiText.English ? ", " : "、", removedNames)));
        }
        void ClearItems()
        {
            if (busy || paths.Count == 0) return;
            if (AppMessageBox.Show(this, UiText.T("清空启动列表？原文件不会被删除。"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            foreach (string path in paths) workspace.Current.Forget(path);
            paths.Clear(); dirty = true; Persist(); RefreshList();
        }
        bool Persist()
        {
            try { workspace.Save(config, autoOpen.Checked, UiText.LanguageCode); dirty = false; return true; }
            catch (Exception ex)
            {
                AppMessageBox.Show(this, UiText.T("保存列表失败：") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }
        internal void MoveItem(int source, int target)
        {
            if (busy || source < 0 || source >= paths.Count || target < 0 || target >= paths.Count || source == target) return;
            if (!CanMovePlanRow(source, target))
            {
                int sourceDelay = workspace.Current.Delay(paths[source]), targetDelay = workspace.Current.Delay(paths[target]);
                string reason = UiText.F(sourceDelay > targetDelay
                    ? "该项目延迟 {0} 秒，高于目标项目的 {1} 秒，无法前移"
                    : "两项延迟不同（{0} 秒 / {1} 秒），无法调整顺序", sourceDelay, targetDelay);
                string hint = UiText.T(workspace.Advanced ? "请在当前高级界面设置延迟后重试" : "请前往高级界面设置延迟后重试");
                SetStatus("{0} · {1}", reason, hint);
                if (Visible) ShowAdditionToast(reason + "\n" + hint);
                return;
            }
            string path = paths[source];
            paths.RemoveAt(source); paths.Insert(target, path);
            dirty = true; Persist(); RefreshList();
            list.Items[target].Selected = true; list.Items[target].Focused = true;
            if (list.IsHandleCreated) list.EnsureVisible(target);
        }
        void RefreshList()
        {
            list.BeginUpdate(); list.Items.Clear();
            foreach (string path in paths)
            {
                bool exists = Launcher.Exists(path);
                string type = Launcher.IsWebsite(path) ? "网站" : Directory.Exists(path) ? "文件夹" : Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase) ? "快捷方式" : "文件";
                var item = new ListViewItem(Launcher.DisplayName(path));
                item.SubItems.Add(UiText.T(exists ? type : "已失效")); item.SubItems.Add(path);
                item.SubItems.Add(workspace.Current.Delay(path).ToString());
                item.ToolTipText = path + (workspace.Advanced ? "\n" + UiText.T("双击延迟列，或右键设置延迟；仅相同延迟可拖动排序。") : "");
                item.ForeColor = exists ? Theme.Text : Color.FromArgb(240, 146, 146);
                list.Items.Add(item);
            }
            list.EndUpdate();
            openExit.Enabled = !busy && paths.Count > 0;
            openAll.Enabled = launchCancellation != null || (!busy && paths.Count > 0);
            openAll.Text = UiText.T(launchCancellation != null ? "取消启动" : "全部打开");
            if (paths.Count == 0) SetStatus("拖入文件，或点击“添加文件”“添加网站”开始。");
            else SetStatus("共 {0} 项 · {1}", paths.Count, UiText.T(dirty ? "尚未保存" : "已保存"));
        }
        public async Task<bool> OpenItems(bool exit, Action<string> launch = null, bool showErrors = true,
            Func<string[], bool> launchWebsites = null)
        {
            return await OpenSnapshot(paths.ToArray(), exit, launch, showErrors, launchWebsites);
        }
        internal async Task<bool> OpenSelectedItems(Action<string> launch = null, bool showErrors = true)
        {
            var selected = list.SelectedIndices.Cast<int>().OrderBy(index => index).Select(index => paths[index]).ToArray();
            return await OpenSnapshot(selected, false, launch, showErrors);
        }
        async Task<bool> OpenSnapshot(string[] snapshot, bool exit, Action<string> launch, bool showErrors,
            Func<string[], bool> launchWebsites = null)
        {
            if (busy || snapshot.Length == 0) return false;
            if (dirty && !Persist()) return false;
            busy = true; openAll.Enabled = openExit.Enabled = false;
            launchCancellation = new System.Threading.CancellationTokenSource();
            openAll.Text = UiText.T("取消启动"); openAll.Enabled = true;
            int[] delays = snapshot.Select(workspace.Current.Delay).ToArray();
            var clock = Stopwatch.StartNew();
            var errors = new List<string>();
            int skipped = 0;
            int sent = 0;
            bool cancelled = false;
            Action<string> opener = launch ?? Launcher.Open;
            int websiteFallbackUntil = 0;
            Func<string[], bool> websiteOpener = launchWebsites ?? (launch == null ? WebsiteLaunch.TryOpen : (Func<string[], bool>)null);
            try
            {
                for (int i = 0; i < snapshot.Length; i++)
                {
                    launchCancellation.Token.ThrowIfCancellationRequested();
                    if (delays[i] * 1000L > clock.ElapsedMilliseconds)
                        SetStatus("等待延迟 {0} 秒的项目…", delays[i]);
                    await LaunchTiming.WaitUntil(delays[i], () => clock.ElapsedMilliseconds,
                        milliseconds => Task.Delay(milliseconds, launchCancellation.Token));
                    SetStatus("正在打开 {0} / {1}…", i + 1, snapshot.Length);
                    string path = snapshot[i];
                    int groupLength = websiteOpener != null && i >= websiteFallbackUntil
                        ? WebsiteLaunch.GroupLength(snapshot, delays, i) : 1;
                    if (groupLength > 1)
                    {
                        var websites = snapshot.Skip(i).Take(groupLength).ToArray();
                        bool opened = false;
                        try { opened = await Task.Run(() => websiteOpener(websites)); }
                        catch (Exception) { /* Retry each URL through the Shell below. */ }
                        if (opened) { sent += groupLength; i += groupLength - 1; continue; }
                        websiteFallbackUntil = i + groupLength;
                    }
                    try
                    {
                        if (await Task.Run(() => Launcher.IsRunningApplication(path))) { skipped++; continue; }
                        launchCancellation.Token.ThrowIfCancellationRequested();
                        await Task.Run(() => opener(path));
                        sent++;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { errors.Add(path + (UiText.English ? ": " : "：") + UiText.T(ex.Message)); }
                }
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            finally
            {
                busy = false; launchCancellation.Dispose(); launchCancellation = null;
                openAll.Text = UiText.T("全部打开"); RefreshList();
            }
            if (errors.Count > 0)
            {
                ShowMainWindow();
                if (showErrors) AppMessageBox.Show(this, UiText.T("以下项目未能打开，请检查路径、网址或默认应用：\n\n") + string.Join("\n", errors), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                SetStatus("已发出 {0} 个打开请求，跳过已运行 {1} 项，失败 {2} 项。", sent, skipped, errors.Count);
                return false;
            }
            if (cancelled) { SetStatus("已取消尚未发出的启动请求。"); return false; }
            SetStatus("已发出 {0} 个打开请求，跳过已运行 {1} 项。", sent, skipped);
            if (exit) Close();
            return true;
        }
    }

    static class Program
    {
        internal static bool ShouldActivateExisting(string[] args)
        {
            return !args.Any(arg => string.Equals(arg, "--autostart", StringComparison.OrdinalIgnoreCase));
        }

        internal static MainForm CreateMainForm(string config, string[] args, bool checkForUpdates = true)
        {
            return new MainForm(config, checkForUpdates,
                !args.Any(arg => string.Equals(arg, "--updated", StringComparison.OrdinalIgnoreCase)));
        }

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--self-test")
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length > 0 && args[0] == "--self-test-background") return LauncherTests.RunBackground();
            if (args.Length == 2 && args[0] == "--apply-update") return AutoUpdater.RunHelper(args[1]);
            if (args.Length > 0 && args[0] == "--self-test") return LauncherTests.Run();
            using (var updating = new SingleInstance(AutoUpdater.MutexName))
                if (!updating.IsOwner)
                {
                    MessageBox.Show("正在更新，请稍候。 / Update in progress. Please wait.", "QuickLauncher");
                    return 0;
                }
            using (var instance = new SingleInstance(SingleInstance.Name))
            {
                if (!instance.IsOwner)
                {
                    if (ShouldActivateExisting(args)) SingleInstance.ActivateExisting();
                    return 0;
                }
                string config;
                try
                {
                    config = Launcher.PrepareConfig(AppDomain.CurrentDomain.BaseDirectory,
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        args.Any(arg => string.Equals(arg, "--portable", StringComparison.OrdinalIgnoreCase)));
                }
                catch (Exception ex)
                {
                    MessageBox.Show("无法迁移旧版便携列表，原文件已保留。请检查配置文件或目录权限后重试。\n"
                        + "Could not migrate the legacy portable list. The original is preserved. Check the configuration or folder permissions and retry.\n\n"
                        + ex.Message, "QuickLauncher", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return 1;
                }
                StartupRegistration.UpgradeLegacy(Application.ExecutablePath);
                Application.Run(CreateMainForm(config, args));
            }
            return 0;
        }
    }
}
