using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;

namespace QuickLauncher
{
    internal sealed class LaunchPlan
    {
        internal string Name;
        internal int Number;
        internal string DisplayName(int index) { return Name ?? UiText.F("方案 {0}", Number > 0 ? Number : index + 1); }
        internal readonly List<string> Paths = new List<string>();
        readonly Dictionary<string, int> delays = new Dictionary<string, int>(StringComparer.Ordinal);
        internal int Delay(string path) { int seconds; return delays.TryGetValue(path, out seconds) ? seconds : 0; }
        internal void SetDelay(string path, int seconds)
        {
            SetDelays(new[] { path }, seconds);
        }
        internal void SetDelays(IEnumerable<string> paths, int seconds)
        {
            if (seconds < 0 || seconds > 86400) throw new ArgumentOutOfRangeException("seconds");
            foreach (string path in paths) delays[path] = seconds;
            Sort();
        }
        internal void Sort()
        {
            // OrderBy is stable: edits and reloads retain the order within each delay group.
            string[] sorted = Paths.OrderBy(Delay).ToArray();
            Paths.Clear(); Paths.AddRange(sorted);
        }
        internal void Forget(string path) { delays.Remove(path); }
        internal XElement Items(string name)
        {
            var element = new XElement(name, Paths.Select(p => new XElement("item", new XAttribute("path", p), new XAttribute("delay", Delay(p)))));
            if (name == "plan")
            {
                element.Add(new XAttribute("number", Number));
                if (Name != null) element.Add(new XAttribute("name", Name));
            }
            return element;
        }
        internal static LaunchPlan Read(XElement source)
        {
            var plan = new LaunchPlan();
            plan.Name = ((string)source.Attribute("name") ?? "").Trim();
            if (plan.Name.Length == 0) plan.Name = null;
            if (plan.Name != null && (plan.Name.Length > 40 || plan.Name.Any(char.IsControl))) throw new InvalidDataException(UiText.T("列表格式无效"));
            int number;
            if (!int.TryParse((string)source.Attribute("number") ?? "0", out number) || number < 0 || number == int.MaxValue)
                throw new InvalidDataException(UiText.T("列表格式无效"));
            plan.Number = number;
            foreach (XElement item in source.Elements("item"))
            {
                string path = Launcher.Normalize((string)item.Attribute("path"));
                if (Launcher.Contains(plan.Paths, path)) continue;
                int seconds;
                if (!int.TryParse((string)item.Attribute("delay") ?? "0", out seconds) || seconds < 0 || seconds > 86400)
                    throw new InvalidDataException(UiText.T("列表格式无效"));
                plan.Paths.Add(path); plan.delays[path] = seconds;
            }
            plan.Sort();
            return plan;
        }
    }

    internal sealed class LaunchWorkspace
    {
        internal readonly List<LaunchPlan> Plans = new List<LaunchPlan> { new LaunchPlan { Number = 1 } };
        internal int Selected;
        internal bool Advanced;
        internal LaunchPlan Current { get { return Plans[Selected]; } }
        internal static LaunchWorkspace Load(string file)
        {
            var result = new LaunchWorkspace();
            if (!File.Exists(file)) return result;
            XElement root = XDocument.Load(file).Root;
            if (root == null || root.Name != "launcher") throw new InvalidDataException(UiText.T("列表格式无效"));
            XElement plans = root.Element("plans");
            if (plans == null) result.Plans[0] = LaunchPlan.Read(root);
            else
            {
                result.Plans.Clear();
                result.Plans.AddRange(plans.Elements("plan").Select(LaunchPlan.Read));
                int selected;
                if (result.Plans.Count == 0 || !int.TryParse((string)plans.Attribute("selected") ?? "0", out selected)
                    || selected < 0 || selected >= result.Plans.Count) throw new InvalidDataException(UiText.T("列表格式无效"));
                result.Selected = selected;
            }
            result.Advanced = (bool?)root.Attribute("advanced") == true;
            for (int index = 0; index < result.Plans.Count; index++)
                if (result.Plans[index].Number == 0) result.Plans[index].Number = index + 1;
            return result;
        }
        internal void Save(string file, bool autoOpen, string language)
        {
            // Mirror the active list at the original location so older readers can still open it.
            XElement root = Current.Items("launcher");
            root.Add(new XAttribute("autoOpen", autoOpen), new XAttribute("language", language), new XAttribute("advanced", Advanced));
            root.Add(new XElement("plans", new XAttribute("selected", Selected), Plans.Select(p => p.Items("plan"))));
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                new XDocument(root).Save(temp);
                if (File.Exists(file)) File.Replace(temp, file, file + ".bak");
                else File.Move(temp, file);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    internal static class LaunchTiming
    {
        internal static async Task WaitUntil(int seconds, Func<long> elapsedMilliseconds, Func<int, Task> wait)
        {
            long remaining = seconds * 1000L - elapsedMilliseconds();
            if (remaining > 0) await wait((int)remaining);
        }
    }

    public sealed partial class MainForm
    {
        LaunchWorkspace workspace = new LaunchWorkspace();
        List<string> paths { get { return workspace.Current.Paths; } }
        readonly FlowLayoutPanel planTabs = new FlowLayoutPanel();
        readonly Panel planBar = new Panel();
        Button advancedButton;
        CancellationTokenSource launchCancellation;
        Action fitPlanColumns;
        RoundedPanel plansListCard;
        readonly RoundedContextMenu planMenu = new RoundedContextMenu();
        int contextPlan = -1;

        void InitializePlans(Panel listHost, TableLayoutPanel footer, Action fitColumns)
        {
            fitPlanColumns = fitColumns;
            plansListCard = listHost.Controls.OfType<RoundedPanel>().First();
            planTabs.Name = "PlanTabs";
            planBar.Name = "PlanBar";
            planBar.Dock = DockStyle.Top; planBar.Height = 36;
            planBar.BackColor = Theme.Main;
            planTabs.Dock = DockStyle.Fill;
            planTabs.WrapContents = false; planTabs.AutoScroll = true;
            planTabs.BackColor = Theme.Main;
            planTabs.Resize += delegate { FitPlanBar(); };
            planBar.Controls.Add(planTabs);
            listHost.Controls.Add(planBar);
            advancedButton = MakeButton("切换到高级复杂界面", delegate { SetAdvanced(!workspace.Advanced); }, false, 170);
            advancedButton.Name = "AdvancedViewButton";
            advancedButton.Font = Theme.UiFont(9F);
            advancedButton.Dock = DockStyle.Fill;
            advancedButton.Margin = Padding.Empty;
            footer.Controls.Add(advancedButton, 2, 0);
            planMenu.Items.Add("重命名方案", null, delegate { EditPlanName(contextPlan); });
            planMenu.Items.Add("删除方案", null, delegate { ConfirmDeletePlan(contextPlan); });
            planMenu.Opening += delegate(object sender, System.ComponentModel.CancelEventArgs e) {
                Control source = planMenu.SourceControl;
                contextPlan = source != null && source.Tag is int ? (int)source.Tag : -1;
                e.Cancel = busy || contextPlan < 0 || contextPlan >= workspace.Plans.Count;
                UiText.ApplyMenu(planMenu);
            };
            var editDelay = listMenu.Items.Add("设置延迟…", null, delegate { EditDelay(); });
            listMenu.Opening += delegate { editDelay.Visible = workspace.Advanced; editDelay.Enabled = !busy && list.SelectedIndices.Count > 0; };
            list.MouseDoubleClick += delegate(object sender, MouseEventArgs e)
            {
                if (!workspace.Advanced || busy || e.Button != MouseButtons.Left) return;
                int left = list.Columns[0].Width + list.Columns[1].Width + list.Columns[2].Width;
                if (e.X >= left) EditDelay();
            };
            RefreshPlanView();
        }
        internal void SetAdvanced(bool advanced)
        {
            if (busy) return;
            workspace.Advanced = advanced;
            RefreshPlanView(); dirty = true; Persist();
        }
        internal void SelectPlan(int index)
        {
            if (busy || index < 0 || index >= workspace.Plans.Count || index == workspace.Selected) return;
            workspace.Selected = index;
            if (planTabs.Controls.Count == workspace.Plans.Count + 1)
            {
                for (int i = 0; i < workspace.Plans.Count; i++)
                {
                    var tab = (PlanTabButton)planTabs.Controls[i];
                    tab.Selected = i == index;
                    tab.AccessibleDescription = UiText.T(i == index ? "当前方案" : "点击切换方案");
                    tab.Invalidate();
                }
            }
            else RefreshPlanView();
            dirty = true; Persist(); RefreshList();
            SetStatus("已切换到{0}", workspace.Current.DisplayName(index));
            if (Visible) ShowAdditionToast(UiText.F("已切换到{0}", workspace.Current.DisplayName(index)));
        }
        internal void AddPlan()
        {
            if (busy) return;
            int number = workspace.Plans.Max(p => p.Number) + 1;
            while (workspace.Plans.Any(p => p.Name == "方案 " + number || p.Name == "Plan " + number)) number++;
            workspace.Plans.Add(new LaunchPlan { Number = number });
            SelectPlan(workspace.Plans.Count - 1);
        }
        string ValidatePlanName(int index, string input)
        {
            string name = (input ?? "").Trim();
            if (name.Length == 0 || name.Length > 40 || name.Any(char.IsControl)) return UiText.T("请输入 1–40 个字符的方案名称");
            try { System.Xml.XmlConvert.VerifyXmlChars(name); }
            catch { return UiText.T("方案名称包含无效字符"); }
            for (int i = 0; i < workspace.Plans.Count; i++)
            {
                if (i == index) continue;
                var other = workspace.Plans[i];
                if (string.Equals(name, other.Name, StringComparison.OrdinalIgnoreCase)
                    || (other.Name == null && (string.Equals(name, "方案 " + other.Number, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(name, "Plan " + other.Number, StringComparison.OrdinalIgnoreCase)))) return UiText.T("这个方案名称已被使用");
            }
            return "";
        }
        internal bool RenamePlan(int index, string name)
        {
            if (busy || index < 0 || index >= workspace.Plans.Count || ValidatePlanName(index, name).Length > 0) return false;
            workspace.Plans[index].Name = name.Trim();
            dirty = true; bool saved = Persist(); RefreshPlanView();
            return saved;
        }
        void EditPlanName(int index)
        {
            if (busy || index < 0 || index >= workspace.Plans.Count) return;
            using (var dialog = new PlanNameDialog(Font, Icon, workspace.Plans[index].DisplayName(index), name => ValidatePlanName(index, name)))
                if (dialog.ShowDialog(this) == DialogResult.OK) RenamePlan(index, dialog.PlanName);
        }
        internal void DeletePlan(int index)
        {
            if (busy || index < 0 || index >= workspace.Plans.Count) return;
            workspace.Plans.RemoveAt(index);
            if (workspace.Plans.Count == 0) workspace.Plans.Add(new LaunchPlan { Number = 1 });
            if (index < workspace.Selected) workspace.Selected--;
            workspace.Selected = Math.Min(workspace.Selected, workspace.Plans.Count - 1);
            dirty = true; Persist(); RefreshPlanView(); RefreshList();
        }
        void ConfirmDeletePlan(int index)
        {
            if (busy || index < 0 || index >= workspace.Plans.Count) return;
            string message = UiText.F("删除“{0}”？\n仅移除此方案的启动记录，原文件不会被删除。", workspace.Plans[index].DisplayName(index));
            if (AppMessageBox.Show(this, message, UiText.T("删除方案"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) DeletePlan(index);
        }
        void RefreshPlanView()
        {
            if (advancedButton == null) return;
            advancedButton.Text = UiText.T(workspace.Advanced ? "切换回简约界面" : "切换到高级复杂界面");
            planBar.Visible = workspace.Advanced;
            planTabs.SuspendLayout();
            foreach (Control child in planTabs.Controls.Cast<Control>().ToArray()) child.Dispose();
            for (int index = 0; index < workspace.Plans.Count; index++)
            {
                int selected = index;
                string name = workspace.Plans[index].DisplayName(index);
                int width = Math.Max(100, Math.Min(220, TextRenderer.MeasureText(name, Font).Width + 28));
                var tab = new PlanTabButton { Text = name, Selected = index == workspace.Selected,
                    Width = width, Height = 36, Margin = new Padding(0, 0, 4, 0), Tag = index, ContextMenuStrip = planMenu };
                tab.MouseClick += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.Left) SelectPlan(selected); };
                tab.MouseDoubleClick += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.Left) EditPlanName(selected); };
                tab.Name = "PlanTab" + (index + 1);
                if (DeviceScale != 1) tab.Scale(new SizeF(DeviceScale, DeviceScale));
                tab.AccessibleDescription = index == workspace.Selected ? UiText.T("当前方案") : UiText.T("点击切换方案");
                planTabs.Controls.Add(tab);
            }
            var add = MakeButton("＋", delegate { AddPlan(); }, false, 36);
            add.BackColor = Theme.Main;
            add.Name = "AddPlanButton"; add.AccessibleName = UiText.T("添加方案");
            add.Height = 30; add.Margin = new Padding(2, 3, 0, 0);
            if (DeviceScale != 1) add.Scale(new SizeF(DeviceScale, DeviceScale));
            planTabs.Controls.Add(add);
            planTabs.ResumeLayout(true);
            FitPlanBar();
            if (workspace.Selected < planTabs.Controls.Count) planTabs.ScrollControlIntoView(planTabs.Controls[workspace.Selected]);
            UpdatePlanPanel();
            if (fitPlanColumns != null) fitPlanColumns();
            foreach (ListViewItem item in list.Items)
                item.ToolTipText = item.SubItems[2].Text + (workspace.Advanced ? "\n" + UiText.T("双击延迟列，或右键设置延迟；仅相同延迟可拖动排序。") : "");
        }
        void FitPlanBar()
        {
            int neededWidth = planTabs.Controls.Cast<Control>().Sum(c => c.Width + c.Margin.Horizontal);
            int tabHeight = planTabs.Controls.Count == 0 ? (int)Math.Round(36 * DeviceScale) : planTabs.Controls[0].Height;
            int height = tabHeight + (neededWidth > planTabs.ClientSize.Width ? SystemInformation.HorizontalScrollBarHeight : 0);
            if (planBar.Height != height) planBar.Height = height;
            UpdatePlanPanel();
        }
        void UpdatePlanPanel()
        {
            if (plansListCard == null) return;
            plansListCard.HideTopBorder = workspace.Advanced;
            plansListCard.Invalidate();
        }
        internal bool CanMovePlanRow(int source, int target)
        {
            return !busy && source >= 0 && source < paths.Count && target >= 0 && target < paths.Count
                && workspace.Current.Delay(paths[source]) == workspace.Current.Delay(paths[target]);
        }
        internal void SetItemDelay(string path, int seconds)
        {
            if (busy || !paths.Contains(path)) return;
            workspace.Current.SetDelay(path, seconds);
            dirty = true; Persist(); RefreshList();
            int index = paths.IndexOf(path);
            list.Items[index].Selected = true;
            if (list.IsHandleCreated) list.EnsureVisible(index);
        }
        void EditDelay()
        {
            if (busy || !workspace.Advanced || list.SelectedIndices.Count == 0) return;
            string[] selected = list.SelectedIndices.Cast<int>().Select(i => paths[i]).ToArray();
            using (var dialog = new DelayDialog(Font, Icon, workspace.Current.Delay(selected[0])))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                workspace.Current.SetDelays(selected, dialog.Seconds);
                dirty = true; Persist(); RefreshList();
            }
        }
    }

    internal sealed class PlanTabButton : Button
    {
        internal bool Selected;
        bool hovered;
        internal PlanTabButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, true);
            FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
            ForeColor = Theme.Text; Cursor = Theme.SystemHand;
        }
        protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? Theme.Surface : Parent.BackColor);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            float radius = 9 * e.Graphics.DpiX / 96f;
            // The selected tab's lower edge belongs to the page, so its outline ends outside the viewport.
            using (var path = Theme.Round(new RectangleF(.5f, .5f, Width - 1, Height - 1 + (Selected ? 2 * radius + 1 : 0)), radius))
            using (var fill = new SolidBrush(Selected ? Theme.Surface : hovered ? Theme.Hover : Theme.Main))
            using (var border = new Pen(Theme.Border))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(border, path);
            }
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Selected ? Theme.Text : Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -5, -5));
        }
    }

    internal sealed class PlanNameDialog : RoundedForm
    {
        readonly TextBox nameInput;
        internal string PlanName { get { return nameInput.Text.Trim(); } }
        internal PlanNameDialog(Font font, Icon icon, string initial, Func<string, string> validate)
        {
            SuspendLayout();
            Font = font; Icon = icon; Text = UiText.T("重命名方案");
            AutoScaleDimensions = new SizeF(96F, 96F); AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(480, 290); MinimizeBox = MaximizeBox = false;
            StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24, 18, 24, 22), ColumnCount = 1, RowCount = 5 };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            layout.Controls.Add(new Label { Text = UiText.T("方案名称"), Dock = DockStyle.Fill, ForeColor = Theme.Muted }, 0, 0);
            var inputCard = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(14, 12, 14, 10), Margin = Padding.Empty };
            nameInput = new TextBox { Name = "PlanNameInput", Text = initial, MaxLength = 40, BorderStyle = BorderStyle.None,
                BackColor = Theme.Surface, ForeColor = Theme.Text, Dock = DockStyle.Fill, Font = Theme.UiFont(16f) };
            inputCard.Controls.Add(nameInput); layout.Controls.Add(inputCard, 0, 1);
            var error = new Label { Dock = DockStyle.Fill, ForeColor = Color.FromArgb(240, 146, 146), Font = Theme.UiFont(9f), TextAlign = ContentAlignment.MiddleLeft };
            layout.Controls.Add(error, 0, 2);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
            var ok = new RoundedButton { Text = UiText.T("保存"), Width = 100, Height = 36, Primary = true, Margin = new Padding(8, 0, 0, 0) };
            var cancel = new RoundedButton { Text = UiText.T("取消"), DialogResult = DialogResult.Cancel, Width = 100, Height = 36 };
            Action check = delegate { error.Text = validate(PlanName); ok.Enabled = error.Text.Length == 0; };
            nameInput.TextChanged += delegate { check(); };
            ok.Click += delegate { check(); if (ok.Enabled) DialogResult = DialogResult.OK; };
            actions.Controls.Add(ok); actions.Controls.Add(cancel); layout.Controls.Add(actions, 0, 4);
            Body.Controls.Add(layout); AcceptButton = ok; CancelButton = cancel; ActiveControl = nameInput;
            Shown += delegate { nameInput.SelectAll(); }; check();
            ResumeLayout(true);
        }
    }

    internal sealed class DelayDialog : RoundedForm
    {
        readonly TextBox seconds;
        internal int Seconds { get { int value; return TrySeconds(seconds.Text, out value) ? value : 0; } }
        internal static bool TrySeconds(string input, out int value)
        {
            return int.TryParse((input ?? "").Trim(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out value) && value >= 0 && value <= 86400;
        }
        internal DelayDialog(Font font, Icon icon, int initial)
        {
            SuspendLayout();
            Font = font; Icon = icon; Text = UiText.T("设置延迟…");
            AutoScaleDimensions = new SizeF(96F, 96F); AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(500, 380); MinimizeBox = MaximizeBox = false;
            StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24, 14, 24, 24), RowCount = 7, ColumnCount = 1 };
            foreach (int height in new[] { 34, 32, 66, 44, 30 }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            layout.Controls.Add(new Label { Text = UiText.T("启动延迟"), Dock = DockStyle.Fill, Font = Theme.UiFont(17f, FontStyle.Bold) }, 0, 0);
            layout.Controls.Add(new Label { Text = UiText.T("从点击启动开始计时，0 秒表示立即启动"), Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.UiFont(9f) }, 0, 1);
            var inputCard = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(16, 14, 16, 10), Margin = new Padding(0, 0, 0, 6) };
            seconds = new TextBox { Name = "DelaySecondsInput", Text = initial.ToString(System.Globalization.CultureInfo.InvariantCulture),
                MaxLength = 10, BorderStyle = BorderStyle.None, BackColor = Theme.Surface, ForeColor = Theme.Text,
                Dock = DockStyle.Fill, Font = Theme.UiFont(19f) };
            var unit = new Label { Text = UiText.T("秒"), Dock = DockStyle.Right, Width = 70, TextAlign = ContentAlignment.MiddleRight, ForeColor = Theme.Muted };
            inputCard.Controls.Add(seconds); inputCard.Controls.Add(unit); layout.Controls.Add(inputCard, 0, 2);
            var presets = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            foreach (int preset in new[] { 0, 5, 10, 30 })
            {
                int value = preset;
                var button = new RoundedButton { Text = preset == 0 ? UiText.T("立即启动") : UiText.F("{0} 秒", preset), Width = 96, Height = 32, Margin = new Padding(0, 2, 8, 0) };
                button.Click += delegate { seconds.Text = value.ToString(); seconds.Focus(); seconds.SelectAll(); };
                presets.Controls.Add(button);
            }
            layout.Controls.Add(presets, 0, 3);
            var error = new Label { Dock = DockStyle.Fill, Font = Theme.UiFont(9f), ForeColor = Color.FromArgb(240, 146, 146), TextAlign = ContentAlignment.MiddleLeft };
            layout.Controls.Add(error, 0, 4);
            layout.Controls.Add(new Label { Text = UiText.T("相同延迟按列表顺序启动，保存后自动排序"), Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.UiFont(9f) }, 0, 5);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
            var ok = new RoundedButton { Name = "SaveDelayButton", Text = UiText.T("保存"), Width = 106, Height = 36, Primary = true, Margin = new Padding(8, 0, 0, 0) };
            var cancel = new RoundedButton { Text = UiText.T("取消"), DialogResult = DialogResult.Cancel, Width = 100, Height = 36 };
            Action check = delegate {
                string digits = seconds.Text.Trim();
                if (digits.Length > 0 && digits.All(c => c >= '0' && c <= '9'))
                {
                    digits = digits.TrimStart('0');
                    if (digits.Length > 5 || (digits.Length == 5 && string.CompareOrdinal(digits, "86400") > 0))
                    {
                        seconds.Text = "86400";
                        seconds.SelectionStart = seconds.Text.Length;
                        return;
                    }
                }
                int value; bool valid = TrySeconds(seconds.Text, out value);
                ok.Enabled = valid; error.Text = valid ? "" : UiText.T("请输入 0–86400 之间的整数秒数");
            };
            seconds.TextChanged += delegate { check(); };
            ok.Click += delegate { check(); if (ok.Enabled) DialogResult = DialogResult.OK; };
            actions.Controls.Add(ok); actions.Controls.Add(cancel); layout.Controls.Add(actions, 0, 6);
            Body.Controls.Add(layout); AcceptButton = ok; CancelButton = cancel; ActiveControl = seconds;
            Shown += delegate { seconds.SelectAll(); }; check();
            ResumeLayout(true);
        }
    }
}
