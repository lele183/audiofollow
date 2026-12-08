using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AudioFollow
{
    static class UiTheme
    {
        public static readonly Color Ink = Color.FromArgb(26, 52, 69);
        public static readonly Color Muted = Color.FromArgb(88, 108, 121);
        public static readonly Color Paper = Color.FromArgb(242, 246, 248);
        public static readonly Color Line = Color.FromArgb(217, 227, 232);
        public static readonly Color Green = Color.FromArgb(30, 112, 81);
        public static GraphicsPath Round(Rectangle bounds, int radius)
        {
            int d = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
            var path = new GraphicsPath();
            path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure(); return path;
        }
    }

    sealed class ModeButton : Button
    {
        bool selected;
        public bool Selected { get { return selected; } set { if (selected != value) { selected = value; AccessibleDescription = value ? "当前模式" : "选择此模式"; Invalidate(); } } }
        public ModeButton()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
            FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; Cursor = Cursors.Hand;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent.BackColor); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle box = new Rectangle(1, 1, Width - 3, Height - 3);
            using (var path = UiTheme.Round(box, 9))
            using (var brush = new SolidBrush(selected ? UiTheme.Ink : Color.White))
            using (var pen = new Pen(selected ? UiTheme.Ink : UiTheme.Line))
            { e.Graphics.FillPath(brush, path); e.Graphics.DrawPath(pen, path); }
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, selected ? Color.White : UiTheme.Ink,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(box, -5, -5), selected ? Color.White : UiTheme.Ink, selected ? UiTheme.Ink : Color.White);
        }
    }

    sealed class RouteCard : Panel
    {
        readonly Label title, device, detail;
        readonly bool microphone;
        float glyphScale = 1;
        public RouteCard(bool microphone)
        {
            this.microphone = microphone; DoubleBuffered = true; BackColor = UiTheme.Paper;
            Height = 168; Dock = DockStyle.Fill; Padding = new Padding(20);
            title = new Label { Text = microphone ? "当前麦克风" : "当前声音输出", AutoSize = true, BackColor = Color.Transparent,
                ForeColor = UiTheme.Muted, Location = new Point(52, 22) };
            device = new Label { Text = "正在读取…", AutoSize = true, ForeColor = UiTheme.Ink, BackColor = Color.Transparent,
                Font = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold), Location = new Point(20, 60) };
            detail = new Label { AutoSize = true, ForeColor = UiTheme.Muted, BackColor = Color.Transparent, Location = new Point(20, 126) };
            Controls.AddRange(new Control[] { title, device, detail });
            Resize += delegate { device.MaximumSize = new Size(Math.Max(100, Width - device.Left * 2), detail.Top - device.Top - 6); detail.MaximumSize = new Size(Math.Max(100, Width - detail.Left * 2), Math.Max(20, Height - detail.Top - 12)); };
        }
        protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
        { glyphScale *= factor.Width; base.ScaleControl(factor, specified); }
        public void SetDevice(string[] names, string[] ids, bool follow, string problem)
        {
            device.Text = names != null && names.Length == 3 ? (names[1] ?? "未设置默认设备") : "正在读取…";
            if (problem != null) { detail.Text = "保留当前设备，请检查设置"; detail.ForeColor = Color.FromArgb(165, 72, 32); }
            else { detail.ForeColor = UiTheme.Muted; detail.Text = !follow ? (microphone ? "保持当前输入，不自动切换" : "保持当前输出，不自动切换") : ids != null && ids.Length == 3 && !string.IsNullOrEmpty(ids[1]) && ids.All(id => id == ids[1]) ? "系统、媒体、通话已统一" : "默认设备角色不一致"; }
            AccessibleName = (microphone ? "当前麦克风：" : "当前声音输出：") + device.Text;
        }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(UiTheme.Paper); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = UiTheme.Round(new Rectangle(1, 1, Width - 3, Height - 3), 14))
            using (var brush = new SolidBrush(Color.White))
            using (var pen = new Pen(UiTheme.Line))
            { e.Graphics.FillPath(brush, path); e.Graphics.DrawPath(pen, path); }
            GraphicsState state = e.Graphics.Save();
            e.Graphics.ScaleTransform(glyphScale, glyphScale);
            using (var pen = new Pen(UiTheme.Ink, 1.8F))
            {
                if (microphone)
                {
                    e.Graphics.DrawArc(pen, 22, 19, 10, 18, 180, 180);
                    e.Graphics.DrawArc(pen, 22, 19, 10, 18, 0, 180);
                    e.Graphics.DrawArc(pen, 18, 26, 18, 15, 0, 180);
                    e.Graphics.DrawLine(pen, 27, 41, 27, 46); e.Graphics.DrawLine(pen, 22, 46, 32, 46);
                }
                else
                {
                    e.Graphics.DrawRectangle(pen, 19, 26, 6, 11); e.Graphics.DrawLine(pen, 25, 26, 32, 20);
                    e.Graphics.DrawLine(pen, 32, 20, 32, 43); e.Graphics.DrawLine(pen, 32, 43, 25, 37);
                    e.Graphics.DrawArc(pen, 32, 23, 10, 17, -65, 130);
                }
            }
            e.Graphics.Restore(state);
        }
    }

    sealed class ScrollSafeComboBox : ComboBox
    {
        const int WmMouseWheel = 0x020A;
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmMouseWheel && !DroppedDown)
            {
                Control target = ScrollTarget();
                if (target != null && target.IsHandleCreated) SendMessage(target.Handle, m.Msg, m.WParam, m.LParam);
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }
        Control ScrollTarget()
        {
            for (Control current = Parent; current != null; current = current.Parent)
            {
                var scrollable = current as ScrollableControl;
                if (scrollable != null && scrollable.AutoScroll) return scrollable;
            }
            return Parent;
        }
    }

    sealed class SettingsForm : Form
    {
        readonly Func<SwitchStatus> read;
        readonly Action<Settings> save;
        readonly RouteCard output, input;
        readonly Label connection, hint, error, saved, inspection, methodHint, triggerLabel, recommendation;
        readonly Label connectedTitle, disconnectedTitle;
        readonly ComboBox method, trigger, headset, monitor, reference, headsetMic, fallbackMic;
        readonly ModeButton automatic, useHeadset, useMonitor, pause;
        readonly Button devicesToggle, check, refresh;
        readonly TableLayoutPanel modes, routes, devices, referenceRow;
        readonly CheckBox startup, microphoneFollow, switchToNewHeadset;
        readonly bool preview;
        readonly Func<TriggerKind, TriggerCandidate[]> previewCatalog;
        Settings initial;
        EndpointTarget headsetChoice, speakerChoice;
        bool headsetEdited, speakerEdited, dirty;
        bool populated, changing, expanded, listed;
        int catalogGeneration, checkGeneration;
        System.Threading.CancellationTokenSource catalogCancel, checkCancel;
        string deviceFingerprint;
        const string AutomaticInstructions = "连上或插上耳机，声随会帮你选好。保存后，耳机一连上就会自动切过去。";
        public bool AllowClose;

        public SettingsForm(SwitchEngine engine, Settings settings, HotkeyWindow hotkeys, Action<Settings> save, Action exportReport = null)
            : this(delegate { return engine.Status; }, engine.SetMode, engine.Reconnect, settings, save, null, null, exportReport) { }

        internal SettingsForm(Func<SwitchStatus> read, Action<SwitchMode> setMode, Action reconnect,
            Settings settings, Action<Settings> save, bool? previewStartup, Func<TriggerKind, TriggerCandidate[]> catalog = null,
            Action exportReport = null)
        {
            this.read = read; this.save = save; initial = settings.Copy(); preview = previewStartup.HasValue; previewCatalog = catalog;
            Text = "声随 AudioFollow · v1.3 预览版"; Font = new Font("Microsoft YaHei UI", 9F);
            AutoScaleDimensions = new SizeF(96F, 96F); AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(860, 620); MinimumSize = new Size(750, 570);
            StartPosition = FormStartPosition.CenterScreen; BackColor = UiTheme.Paper;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            var root = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1,
                Padding = new Padding(30, 24, 30, 22) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); scroll.Controls.Add(root); Controls.Add(scroll);
            var header = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0) };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60)); header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
            var brand = Label("AudioFollow", 23, UiTheme.Ink, FontStyle.Bold); brand.Font = new Font("Bahnschrift", 25F);
            header.Controls.Add(brand);
            connection = Label("正在确认连接", 9, UiTheme.Green); connection.TextAlign = ContentAlignment.MiddleRight;
            connection.Anchor = AnchorStyles.Right; connection.Margin = new Padding(4, 16, 2, 0); header.Controls.Add(connection);
            root.Controls.Add(header);
            root.Controls.Add(Label("声随，让声音和麦克风跟随你选择的设备。", 10, UiTheme.Muted));
            modes = new TableLayoutPanel { ColumnCount = 4, AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 16, 0, 5) };
            for (int i = 0; i < 4; i++) modes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            automatic = AddMode(modes, "自动跟随", delegate { setMode(SwitchMode.Automatic); });
            useHeadset = AddMode(modes, "连接时设备", delegate { setMode(SwitchMode.Headset); });
            useMonitor = AddMode(modes, "断开时设备", delegate { setMode(SwitchMode.Monitor); });
            pause = AddMode(modes, "暂停切换", delegate { setMode(SwitchMode.Paused); }); root.Controls.Add(modes);
            hint = Label("", 9, UiTheme.Muted); root.Controls.Add(hint);
            routes = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Top, Height = 174, Margin = new Padding(0, 14, 0, 12) };
            routes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); routes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            output = new RouteCard(false) { Margin = new Padding(0, 0, 7, 0) };
            input = new RouteCard(true) { Margin = new Padding(7, 0, 0, 0) };
            routes.Controls.Add(output); routes.Controls.Add(input); root.Controls.Add(routes);
            error = Label("", 9, Color.FromArgb(166, 53, 37)); root.Controls.Add(error);
            devicesToggle = new Button { Text = "配置设备  +", AutoSize = true, Anchor = AnchorStyles.Left, FlatStyle = FlatStyle.Flat,
                ForeColor = UiTheme.Ink, Padding = new Padding(2, 5, 8, 5), Margin = new Padding(0, 2, 0, 0), Cursor = Cursors.Hand };
            devicesToggle.FlatAppearance.BorderSize = 0; devicesToggle.Click += delegate { SetDevicesExpanded(!expanded); }; root.Controls.Add(devicesToggle);
            devices = new TableLayoutPanel { ColumnCount = 1, Dock = DockStyle.Top, AutoSize = true, Visible = false,
                Padding = new Padding(18), BackColor = Color.White, Margin = new Padding(0, 4, 0, 8) };
            devices.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            devices.Controls.Add(Label("跟随哪个设备", 11, UiTheme.Ink, FontStyle.Bold));
            devices.Controls.Add(Label("连接方式", 9, UiTheme.Muted)); method = Combo(devices, "连接方式");
            method.Items.AddRange(new object[] { "专用 2.4G 无线检测", "USB 音频设备可用性", "蓝牙实际连接", "自动识别耳机" });
            method.Enabled = false;
            triggerLabel = Label("触发设备", 9, UiTheme.Muted); devices.Controls.Add(triggerLabel); trigger = Combo(devices, "触发设备");
            methodHint = Label("", 9, UiTheme.Muted); devices.Controls.Add(methodHint);
            inspection = Label("选择设备后可检查连接状态；保存前继续执行原配置。", 9, UiTheme.Muted); devices.Controls.Add(inspection);
            recommendation = Label("", 9, UiTheme.Green); recommendation.Visible = false; devices.Controls.Add(recommendation);
            var groups = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Top, AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
            groups.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); groups.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            connectedTitle = Label("设备连接时", 10, UiTheme.Ink, FontStyle.Bold);
            var connected = Group(groups, connectedTitle, new Padding(0, 0, 12, 0));
            connected.Controls.Add(Label("声音输出", 9, UiTheme.Muted)); headset = Combo(connected, "连接时声音输出");
            connected.Controls.Add(Label("麦克风", 9, UiTheme.Muted)); headsetMic = Combo(connected, "连接时麦克风");
            disconnectedTitle = Label("设备断开时", 10, UiTheme.Ink, FontStyle.Bold);
            var disconnected = Group(groups, disconnectedTitle, new Padding(12, 0, 0, 0));
            disconnected.Controls.Add(Label("声音输出", 9, UiTheme.Muted)); monitor = Combo(disconnected, "断开时声音输出");
            disconnected.Controls.Add(Label("麦克风", 9, UiTheme.Muted)); fallbackMic = Combo(disconnected, "断开时麦克风"); devices.Controls.Add(groups);
            referenceRow = new TableLayoutPanel { ColumnCount = 1, Dock = DockStyle.Top, AutoSize = true, Margin = new Padding(0) };
            referenceRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            referenceRow.Controls.Add(Label("专用无线检测的关联播放设备", 9, UiTheme.Muted)); reference = Combo(referenceRow, "关联播放设备"); devices.Controls.Add(referenceRow);
            microphoneFollow = new CheckBox { Text = "麦克风也自动跟随", Checked = initial.SwitchMicrophone,
                AutoSize = true, ForeColor = UiTheme.Ink, Margin = new Padding(0, 6, 0, 7), AccessibleName = "麦克风也自动跟随" };
            devices.Controls.Add(microphoneFollow);
            switchToNewHeadset = new CheckBox { Text = "连上另一副耳机时，自动换过去", AccessibleName = "连上另一副耳机时，自动换过去",
                Checked = initial.SwitchToNewHeadset, Visible = false, AutoSize = true, ForeColor = UiTheme.Ink, Margin = new Padding(0, 0, 0, 7) };
            devices.Controls.Add(switchToNewHeadset);
            var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 12, 0, 0), WrapContents = true };
            check = ActionButton(actions, "检查选中设备", InspectSelection);
            refresh = ActionButton(actions, "刷新设备列表", LoadCandidates);
            ActionButton(actions, "保存并应用", SaveSelection);
            saved = Label("", 9, UiTheme.Green); actions.Controls.Add(saved); devices.Controls.Add(actions); root.Controls.Add(devices);
            method.SelectedIndexChanged += delegate {
                if (changing) return;
                UpdateMethodHint();
                if (AutomaticDevices) { catalogGeneration++; Cancel(ref catalogCancel); CancelCheck(); listed = false; }
                else LoadCandidates();
                RefreshStatus();
                Dirty();
            };
            trigger.SelectedIndexChanged += delegate { if (!changing) { CancelCheck(); Recommend(); Dirty(); } };
            headset.SelectionChangeCommitted += delegate { RememberOutput(headset); };
            monitor.SelectionChangeCommitted += delegate { RememberOutput(monitor); };
            foreach (var selector in new[] { headset, monitor })
                selector.SelectedIndexChanged += delegate(object sender, EventArgs args) { RememberOutput((ComboBox)sender); };
            foreach (var selector in new[] { headset, monitor, reference, headsetMic, fallbackMic })
                selector.DropDownClosed += delegate { if (!changing) RefreshStatus(); };
            foreach (var selector in new[] { reference, headsetMic, fallbackMic })
                selector.SelectedIndexChanged += delegate { if (!changing) Dirty(); };
            microphoneFollow.CheckedChanged += delegate { if (!changing) { UpdateMicrophoneSelectors(); Dirty(); } };
            switchToNewHeadset.CheckedChanged += delegate { if (!changing) Dirty(); };
            startup = new CheckBox { Text = "登录 Windows 后在后台启动", AutoSize = true, ForeColor = UiTheme.Ink,
                Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 0, 4), Checked = previewStartup ?? Startup.Enabled };
            startup.CheckedChanged += delegate {
                if (changing || preview) return;
                try { Startup.Set(startup.Checked); }
                catch (Exception ex) { changing = true; startup.Checked = !startup.Checked; changing = false; MessageBox.Show(this, ex.Message, "无法修改登录启动"); }
            };
            var export = new Button { Text = "导出报错报告", AutoSize = true, Anchor = AnchorStyles.Right, FlatStyle = FlatStyle.Flat,
                ForeColor = UiTheme.Ink, BackColor = Color.White, Padding = new Padding(8, 4, 8, 4), Margin = new Padding(0, 2, 0, 2),
                Cursor = Cursors.Hand, AccessibleName = "导出报错报告" };
            export.FlatAppearance.BorderColor = UiTheme.Line;
            export.Click += delegate {
                if (exportReport != null) exportReport();
                else if (!preview) DiagnosticReport.ExportAndReveal(this, read(), initial);
            };
            var footerBar = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 12, 0, 8) };
            footerBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
            footerBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
            footerBar.Controls.Add(startup, 0, 0);
            footerBar.Controls.Add(export, 1, 0);
            root.Controls.Add(footerBar);
            root.Controls.Add(Label("Ctrl + Alt + F10  切换设备    /    Ctrl + Alt + F11  恢复自动", 9, UiTheme.Muted));
            root.Controls.Add(Label("关闭窗口后留在托盘；只改变默认设备，不会录音。", 9, UiTheme.Muted));
            VisibleChanged += delegate { if (Visible) RefreshStatus(); };
            FormClosing += delegate(object sender, FormClosingEventArgs args) {
                if (!AllowClose && args.CloseReason == CloseReason.UserClosing) { args.Cancel = true; Hide(); }
            };
            RefreshStatus();
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { catalogGeneration++; checkGeneration++; Cancel(ref catalogCancel); Cancel(ref checkCancel); }
            base.Dispose(disposing);
        }
        static void Cancel(ref System.Threading.CancellationTokenSource source)
        { if (source != null) { source.Cancel(); source.Dispose(); source = null; } }
        void CancelCheck() { checkGeneration++; Cancel(ref checkCancel); check.Enabled = true; }
        void Dirty() { dirty = true; saved.Text = "待保存"; saved.ForeColor = Color.FromArgb(165, 102, 32); }
        public void SyncPersistedSettings(Settings updated)
        {
            if (dirty || updated == null) return;
            initial = updated.Copy();
            if (populated)
            {
                headsetChoice = initial.Connected.Output;
                speakerChoice = initial.Disconnected.Output;
                headsetEdited = speakerEdited = false;
                deviceFingerprint = null;
                if (Visible) RefreshStatus();
            }
        }
        internal void SetDevicesExpanded(bool value)
        {
            expanded = value; devices.Visible = value; devicesToggle.Text = value ? "配置设备  −" : "配置设备  +";
            devicesToggle.AccessibleDescription = value ? "设备设置已展开" : "设备设置已收起";
            if (value && !listed) LoadCandidates();
        }
        static TableLayoutPanel Group(TableLayoutPanel parent, Label title, Padding margin)
        {
            var group = new TableLayoutPanel { ColumnCount = 1, Dock = DockStyle.Top, AutoSize = true, Margin = margin };
            group.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); group.Controls.Add(title); parent.Controls.Add(group); return group;
        }
        static Label Label(string text, float size, Color color, FontStyle style = FontStyle.Regular)
        { return new Label { Text = text, AutoSize = true, Dock = DockStyle.Top, ForeColor = color, Font = new Font("Microsoft YaHei UI", size, style), Margin = new Padding(0, 4, 0, 5), UseMnemonic = false }; }
        static ComboBox Combo(TableLayoutPanel parent, string name)
        {
            var combo = new ScrollSafeComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top, DropDownWidth = 680, Margin = new Padding(0, 0, 0, 8), AccessibleName = name };
            parent.Controls.Add(combo); return combo;
        }
        static ModeButton AddMode(TableLayoutPanel parent, string text, Action action)
        {
            var button = new ModeButton { Text = text, AccessibleName = text, Dock = DockStyle.Fill, Height = 45, Margin = new Padding(0, 0, 6, 0) };
            button.Click += delegate { action(); }; parent.Controls.Add(button); return button;
        }
        static Button ActionButton(FlowLayoutPanel parent, string text, Action action)
        {
            var button = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, ForeColor = UiTheme.Ink,
                Padding = new Padding(8, 5, 8, 5), Margin = new Padding(0, 0, 10, 0) };
            button.FlatAppearance.BorderColor = UiTheme.Line; button.Click += delegate { action(); }; parent.Controls.Add(button); return button;
        }
        sealed class Choice
        {
            public EndpointTarget Target;
            public string Text;
            public bool Suggested;
            public override string ToString() { return Text; }
        }
        static void Fill(ComboBox combo, AudioSnapshot snapshot, EndpointTarget selected, int flow,
            string keepText = "保持当前", Endpoint suggested = null)
        {
            Endpoint original = snapshot.AllEndpoints.FirstOrDefault(e => e.Flow == flow && DeviceIdentity.Same(e.Id, selected.EndpointId));
            Endpoint resolved = selected.Resolve(snapshot, flow, true);
            Endpoint match = suggested ?? resolved ?? original;
            bool rebound = suggested == null && resolved != null && !DeviceIdentity.Same(resolved.Id, selected.EndpointId);
            Endpoint[] choices = snapshot.AllEndpoints.Where(e => e.Flow == flow && (e.State != 4 || (e == original && !rebound))).ToArray();
            var nameCounts = choices.GroupBy(e => e.Name ?? "").ToDictionary(g => g.Key, g => g.Count());
            var nameOrdinals = new Dictionary<string, int>();
            combo.BeginUpdate();
            try
            {
                combo.Items.Clear();
                if (keepText != null) combo.Items.Add(new Choice { Target = EndpointTarget.Keep(), Text = keepText });
                int selectedIndex = keepText != null && selected.KeepCurrent && suggested == null ? 0 : -1;
                foreach (Endpoint endpoint in choices.OrderBy(e => !e.Active).ThenBy(e => e.Name).ThenBy(e => e.Id))
                {
                    bool matches = endpoint == match;
                    string key = endpoint.Name ?? "";
                    string suffix = "";
                    if (nameCounts[key] > 1)
                    {
                        int ordinal;
                        nameOrdinals.TryGetValue(key, out ordinal);
                        nameOrdinals[key] = ++ordinal;
                        suffix = " · 同名设备 " + ordinal;
                    }
                    int index = combo.Items.Add(new Choice {
                        Target = matches && suggested == null
                            ? (rebound ? EndpointTarget.For(endpoint) : selected.WithMetadata(endpoint))
                            : EndpointTarget.For(endpoint),
                        Suggested = matches && suggested != null,
                        Text = EndpointText(endpoint) + suffix
                    });
                    if (matches) selectedIndex = index;
                }
                if (selectedIndex < 0)
                {
                    selectedIndex = combo.Items.Add(new Choice { Target = selected, Text = string.IsNullOrEmpty(selected.EndpointId) ?
                        (keepText == null ? "请选择设备" : "请选择设备或保持当前") :
                        "未找到：" + (string.IsNullOrEmpty(selected.DisplayName) ? "已选设备，请重新选择" : selected.DisplayName) });
                }
                combo.SelectedIndex = selectedIndex;
            }
            finally { combo.EndUpdate(); }
        }
        static string EndpointText(Endpoint endpoint)
        {
            switch (endpoint.State)
            {
                case 1: return endpoint.Name;
                case 2: return endpoint.Name + "（已停用）";
                case 4: return endpoint.Name + "（未找到）";
                case 8: return endpoint.Name + "（未连接）";
                default: return endpoint.Name + "（不可用）";
            }
        }
        static EndpointTarget Target(ComboBox combo)
        { return combo.SelectedItem == null ? new EndpointTarget() : ((Choice)combo.SelectedItem).Target; }
        static void SetSavedTarget(ComboBox selector, EndpointTarget target)
        {
            var choice = selector.SelectedItem as Choice;
            if (choice == null) return;
            choice.Target = target;
            choice.Suggested = false;
        }
        void RememberOutput(ComboBox selector)
        {
            if (changing || selector.SelectedItem == null) return;
            if (selector == headset) { headsetChoice = Target(headset); headsetEdited = true; }
            else { speakerChoice = Target(monitor); speakerEdited = true; }
            Dirty();
        }
        bool AutomaticDevices { get { return method.SelectedIndex == (int)TriggerKind.Automatic; } }
        TriggerSettings SelectedTrigger { get { var item = trigger.SelectedItem as TriggerCandidate; return item == null ? null : item.Settings; } }
        void UpdateMethodHint()
        {
            bool automaticDevices = AutomaticDevices;
            triggerLabel.Visible = trigger.Visible = inspection.Visible = check.Visible = refresh.Visible = !automaticDevices;
            recommendation.Visible = switchToNewHeadset.Visible = automaticDevices;
            connectedTitle.Text = automaticDevices ? "耳机连上时" : "设备连接时";
            disconnectedTitle.Text = automaticDevices ? "耳机断开时" : "设备断开时";
            referenceRow.Visible = method.SelectedIndex == (int)TriggerKind.Hid;
            methodHint.Text = automaticDevices ? AutomaticInstructions :
                method.SelectedIndex == 0 ? "读取已适配接收器的无线状态，可区分耳机关机和接收器在场。" : method.SelectedIndex == 1 ?
                "判断音频端点是否可用；不能判断常插接收器的无线耳机是否开机。" : "已配对仅用于列出设备；跟随所选蓝牙传输的实际连接。";
            UpdateMicrophoneSelectors();
        }
        void UpdateMicrophoneSelectors()
        {
            headsetMic.Enabled = fallbackMic.Enabled = !AutomaticDevices || microphoneFollow.Checked;
        }
        AudioSnapshot Snapshot(bool capture)
        { return Snapshot(read(), capture); }
        static AudioSnapshot Snapshot(SwitchStatus state, bool capture)
        {
            return new AudioSnapshot { Endpoints = ((capture ? state.CaptureEndpoints : state.Endpoints) ?? new Endpoint[0]).ToList() };
        }
        async void LoadCandidates()
        {
            if (!populated || method.SelectedIndex < 0 || AutomaticDevices) return;
            listed = true; Cancel(ref catalogCancel); CancelCheck(); int request = ++catalogGeneration;
            catalogCancel = new System.Threading.CancellationTokenSource(); var token = catalogCancel.Token;
            TriggerKind kind = (TriggerKind)method.SelectedIndex;
            TriggerSettings selected = SelectedTrigger;
            if (selected == null || selected.Kind != kind) selected = initial.Trigger.Kind == kind ? initial.Trigger : null;
            changing = true; trigger.Items.Clear(); changing = false;
            inspection.Text = "正在查找设备… 原配置继续运行。";
            try
            {
                AudioSnapshot playback = Snapshot(false), capture = Snapshot(true);
                TriggerCandidate[] items = preview ? (previewCatalog == null ? new TriggerCandidate[0] : previewCatalog(kind)) :
                    await System.Threading.Tasks.Task.Run(delegate { return TriggerInspection.List(kind, playback, capture, token); });
                if (IsDisposed || request != catalogGeneration || token.IsCancellationRequested) return;
                changing = true;
                trigger.BeginUpdate(); trigger.Items.Clear();
                foreach (var group in items.GroupBy(i => i.Settings.DisplayName).Where(g => g.Count() > 1))
                { int number = 0; foreach (var item in group.OrderBy(i => i.Settings.DeviceId)) item.Distinction = " · 同名设备 " + (++number); }
                foreach (TriggerCandidate item in items) trigger.Items.Add(item);
                trigger.SelectedIndex = -1;
                if (selected != null)
                {
                    for (int i = 0; i < trigger.Items.Count; i++)
                        if (DeviceIdentity.Same(((TriggerCandidate)trigger.Items[i]).Settings.DeviceId, selected.DeviceId)) trigger.SelectedIndex = i;
                    if (trigger.SelectedIndex < 0 && !string.IsNullOrEmpty(selected.DeviceId))
                    { trigger.Items.Add(new TriggerCandidate { Settings = selected, Status = "已保存，当前未枚举到" }); trigger.SelectedIndex = trigger.Items.Count - 1; }
                    if (trigger.SelectedIndex < 0 && kind == TriggerKind.Hid && trigger.Items.Count == 1) trigger.SelectedIndex = 0;
                }
                trigger.EndUpdate(); changing = false;
                inspection.Text = trigger.SelectedItem == null ? (items.Length == 0 ? "未找到设备；连接或配对后刷新列表。" : "请选择触发设备，然后检查连接状态。") : trigger.SelectedItem.ToString();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!IsDisposed && request == catalogGeneration) inspection.Text = "设备列表不可用：" + ex.Message; }
        }
        void Recommend()
        {
            TriggerSettings selected = SelectedTrigger;
            if (AutomaticDevices || selected == null) return;
            AudioSnapshot playback = Snapshot(false), capture = Snapshot(true);
            Endpoint recommendedOutput = TriggerCatalog.Recommend(selected, playback.Endpoints, 0);
            Endpoint recommendedInput = TriggerCatalog.Recommend(selected, capture.Endpoints, 1);
            headsetChoice = recommendedOutput == null ? new EndpointTarget() : EndpointTarget.For(recommendedOutput);
            headsetEdited = true;
            changing = true;
            Fill(headset, playback, headsetChoice, 0);
            Fill(headsetMic, capture, recommendedInput == null ? new EndpointTarget() : EndpointTarget.For(recommendedInput), 1);
            changing = false;
            inspection.Text = "已推荐唯一关联的设备；未能唯一确认的项目请手动选择。备用设备保持原选择。";
        }
        async void InspectSelection()
        {
            if (AutomaticDevices) return;
            TriggerSettings selected = SelectedTrigger;
            if (selected == null) { inspection.Text = "请先选择触发设备。"; return; }
            CancelCheck(); int request = ++checkGeneration;
            checkCancel = new System.Threading.CancellationTokenSource(); var token = checkCancel.Token;
            check.Enabled = false;
            try
            {
                SwitchStatus state = read();
                if (state.Trigger != null && state.Trigger.Kind == selected.Kind &&
                    (DeviceIdentity.Same(state.Trigger.DeviceId, selected.DeviceId) ||
                    (selected.Kind == TriggerKind.Hid && string.IsNullOrEmpty(state.Trigger.DeviceId))))
                    inspection.Text = TrayApp.LinkText(state.Link) + "：" + state.Evidence;
                else if (preview) inspection.Text = "预览：" + trigger.SelectedItem;
                else
                {
                    inspection.Text = "正在只读检查所选设备…";
                    AudioSnapshot playback = Snapshot(false), capture = Snapshot(true);
                    TriggerReading result = await System.Threading.Tasks.Task.Run(delegate { return TriggerInspection.Check(selected, playback, capture, token); });
                    if (IsDisposed || request != checkGeneration || token.IsCancellationRequested) return;
                    inspection.Text = TrayApp.LinkText(result.State.ToString()) + "：" + result.Reason;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!IsDisposed && request == checkGeneration) inspection.Text = "检查失败：" + ex.Message; }
            finally { if (!IsDisposed && request == checkGeneration) check.Enabled = true; }
        }
        void SaveSelection()
        {
            if (!populated) return;
            SwitchStatus state = read();
            if (AutomaticDevices) RefreshStatus(state);
            var value = initial.Copy();
            value.Trigger = AutomaticDevices ? new TriggerSettings { Kind = TriggerKind.Automatic, DisplayName = "自动识别耳机" } : SelectedTrigger;
            if (value.Trigger == null || (int)value.Trigger.Kind != method.SelectedIndex)
            { saved.Text = "未保存：请等待设备列表并选择触发设备。"; return; }
            EndpointTarget connectedOutput = OutputTarget(headset, state.Endpoints, headsetChoice, headsetEdited, state.SuggestedHeadset);
            EndpointTarget disconnectedOutput = OutputTarget(monitor, state.Endpoints, speakerChoice, speakerEdited, state.SuggestedSpeaker);
            if (AutomaticDevices && (connectedOutput.KeepCurrent || string.IsNullOrEmpty(connectedOutput.EndpointId)))
            {
                saved.Text = "请先连上耳机，或在「耳机连上时」选择一个声音输出。";
                saved.ForeColor = Color.FromArgb(166, 53, 37);
                return;
            }
            value.Connected = new RouteTargets {
                Output = WithIdentity(connectedOutput, state.Endpoints, 0),
                Microphone = WithIdentity(Target(headsetMic), state.CaptureEndpoints, 1)
            };
            value.Disconnected = new RouteTargets {
                Output = WithIdentity(disconnectedOutput, state.Endpoints, 0),
                Microphone = WithIdentity(Target(fallbackMic), state.CaptureEndpoints, 1)
            };
            if (value.Trigger.Kind == TriggerKind.Hid)
            {
                EndpointTarget selectedReference = WithIdentity(Target(reference), state.Endpoints, 0);
                value.ReferenceEndpointId = selectedReference.EndpointId;
                value.ReferenceTarget = value.ReferenceTarget != null || !string.IsNullOrEmpty(selectedReference.EndpointId) ? selectedReference : null;
            }
            if (AutomaticDevices) value.SwitchToNewHeadset = switchToNewHeadset.Checked;
            value.AutomaticSetupPending = false;
            value.SwitchMicrophone = microphoneFollow.Checked;
            // Keep these fields for old control scripts and a documented downgrade path.
            value.HeadsetEndpointId = value.Connected.Output.EndpointId; value.MonitorEndpointId = value.Disconnected.Output.EndpointId;
            value.HeadsetMicrophoneId = value.Connected.Microphone.EndpointId; value.FallbackMicrophoneId = value.Disconnected.Microphone.EndpointId;
            try
            {
                value.Validate(true); if (!preview) value.Save(); initial = value.Copy(); save(value);
                headsetChoice = initial.Connected.Output; speakerChoice = initial.Disconnected.Output;
                SetSavedTarget(headset, headsetChoice); SetSavedTarget(monitor, speakerChoice);
                SetSavedTarget(headsetMic, initial.Connected.Microphone); SetSavedTarget(fallbackMic, initial.Disconnected.Microphone);
                if (value.Trigger.Kind == TriggerKind.Hid && initial.ReferenceTarget != null) SetSavedTarget(reference, initial.ReferenceTarget);
                UpdateSetupVisibility();
                dirty = false;
                saved.Text = "已保存并应用"; saved.ForeColor = UiTheme.Green;
            }
            catch (Exception ex) { saved.Text = "未保存：" + ex.Message; saved.ForeColor = Color.FromArgb(166, 53, 37); }
        }
        EndpointTarget OutputTarget(ComboBox selector, Endpoint[] endpoints, EndpointTarget target, bool edited, Endpoint suggestion)
        {
            var choice = selector.SelectedItem as Choice;
            if (choice == null) return target;
            if (!choice.Suggested) return choice.Target;
            Endpoint recommended = DraftSuggestion(target, edited, ActiveSuggestion(endpoints, suggestion));
            return recommended != null && DeviceIdentity.Same(recommended.Id, choice.Target.EndpointId)
                ? EndpointTarget.For(recommended) : target;
        }
        static EndpointTarget WithIdentity(EndpointTarget target, Endpoint[] endpoints, int flow)
        {
            if (target.KeepCurrent || string.IsNullOrEmpty(target.EndpointId) || endpoints == null)
                return target;
            Endpoint exact = endpoints.FirstOrDefault(e => e.Flow == flow && DeviceIdentity.Same(e.Id, target.EndpointId));
            return exact == null ? target : target.WithMetadata(exact);
        }
        Endpoint DraftSuggestion(EndpointTarget target, bool edited, Endpoint suggestion)
        {
            return AutomaticDevices && initial.AutomaticSetupPending && !edited && string.IsNullOrEmpty(target.EndpointId) ? suggestion : null;
        }
        public void RefreshStatus() { RefreshStatus(read()); }
        void RefreshStatus(SwitchStatus state)
        {
            UpdateSetupVisibility();
            bool autoConfigured = initial.Trigger != null && initial.Trigger.Kind == TriggerKind.Automatic;
            bool waitingForDevice = state.WaitingForSavedDevice;
            connection.Text = initial.AutomaticSetupPending ? "等待设置" : waitingForDevice ? "等待设备连上" :
                autoConfigured ? AutomaticLinkText(state) :
                state.Mode == "Automatic" && state.StableLink == "Unknown" ? "正在确认连接" : TrayApp.LinkText(state.Link);
            connection.ForeColor = !initial.AutomaticSetupPending && !waitingForDevice &&
                (autoConfigured ? state.StableLink : state.Link) == "Connected" ? UiTheme.Green : UiTheme.Muted;
            string outputError = waitingForDevice ? null : state.Error;
            output.SetDevice(state.DefaultNames, state.DefaultIds, !state.OutputKeepCurrent, outputError);
            input.SetDevice(state.CaptureDefaultNames, state.CaptureDefaultIds, state.SwitchMicrophone && !state.MicrophoneKeepCurrent, state.MicrophoneError);
            automatic.Selected = state.Mode == "Automatic"; useHeadset.Selected = state.Mode == "Headset";
            useMonitor.Selected = state.Mode == "Monitor"; pause.Selected = state.Mode == "Paused";
            if (initial.AutomaticSetupPending) hint.Text = "在「配置设备」里选好耳机和断开时使用的设备。";
            else if (state.Mode == "Paused") hint.Text = "已暂停切换，连接检测仍在继续。";
            else if (waitingForDevice) hint.Text = "正在等你选好的设备连上，声音暂时保持原样。";
            else if (state.Mode != "Automatic") hint.Text = "已固定设备组。选择「自动跟随」恢复连接规则。";
            else if (autoConfigured) hint.Text = state.StableLink == "Unknown" ? "正在确认耳机连接，声音暂时保持原样。" : "声音会跟随你选好的耳机。";
            else if (AutomaticDevices) hint.Text = "保存后，声音会自动跟随你选好的耳机。";
            else hint.Text = state.Trigger == null ? "正在确认触发设备…" : "正在跟随：" + state.Trigger.DisplayName +
                (state.StableLink == "Unknown" ? "；正在确认：" + (state.Evidence ?? "等待连接信息") : "");
            error.Text = outputError ?? state.MicrophoneError ?? (!state.HotkeyToggleRegistered || !state.HotkeyAutomaticRegistered ? "部分快捷键不可用，可使用窗口或托盘菜单。" : ""); error.Visible = error.Text.Length > 0;
            bool automaticDevices = populated ? AutomaticDevices : autoConfigured;
            Endpoint suggestedHeadset = automaticDevices ? ActiveSuggestion(state.Endpoints, state.SuggestedHeadset) : null;
            Endpoint suggestedSpeaker = automaticDevices ? ActiveSuggestion(state.Endpoints, state.SuggestedSpeaker) : null;
            if (automaticDevices) recommendation.Text = (suggestedHeadset != null ? "识别到耳机：" + suggestedHeadset.Name :
                autoConfigured ? "还没识别到耳机。连上耳机，或从下面选一副。" : "从下面选一副耳机。") +
                (suggestedSpeaker == null ? "" : "\n断开后可用：" + suggestedSpeaker.Name);
            if ((!populated || !automaticDevices) && (state.Endpoints == null || state.CaptureEndpoints == null))
            {
                deviceFingerprint = null;
                return;
            }
            var playback = Snapshot(state, false);
            var capture = Snapshot(state, true);
            string fingerprint = automaticDevices + "|" + (suggestedHeadset == null ? "" : suggestedHeadset.Id) + "|" +
                (suggestedSpeaker == null ? "" : suggestedSpeaker.Id) + "|" +
                string.Join("|", playback.Endpoints.Concat(capture.Endpoints).Select(e =>
                    e.Id + ":" + e.State + ":" + e.Name + ":" + e.Flow + ":" + e.StableId + ":" + e.ContainerId + ":" + e.FormFactor + ":" + e.JackSubType));
            if (fingerprint == deviceFingerprint || new[] { headset, monitor, reference, headsetMic, fallbackMic }.Any(c => c.DroppedDown)) return;
            bool firstReady = !populated;
            changing = true;
            try
            {
                if (firstReady)
                {
                    initial = initial.Upgrade(playback, capture); method.SelectedIndex = (int)initial.Trigger.Kind;
                    method.Enabled = true;
                    if (initial.Trigger.Kind == TriggerKind.Hid && string.IsNullOrEmpty(initial.Trigger.DeviceId) &&
                        state.Trigger != null && state.Trigger.Kind == TriggerKind.Hid)
                        initial.Trigger = Json.Decode<TriggerSettings>(Json.Encode(state.Trigger));
                    if (!AutomaticDevices)
                    {
                        trigger.Items.Add(new TriggerCandidate { Settings = initial.Trigger, Status = "当前配置" });
                        trigger.SelectedIndex = 0;
                    }
                    headsetChoice = initial.Connected.Output; speakerChoice = initial.Disconnected.Output;
                    microphoneFollow.Checked = initial.SwitchMicrophone;
                    UpdateMethodHint();
                }
                Fill(headset, playback, headsetChoice, 0, AutomaticDevices ? null : "保持当前", DraftSuggestion(headsetChoice, headsetEdited, suggestedHeadset));
                Fill(monitor, playback, speakerChoice, 0, AutomaticDevices ? "保持当前（耳机断开时不切换声音）" : "保持当前",
                    DraftSuggestion(speakerChoice, speakerEdited, suggestedSpeaker));
                string keepMicrophone = AutomaticDevices ? "保持当前（不切换麦克风）" : "保持当前";
                Fill(headsetMic, capture, populated && dirty ? Target(headsetMic) : initial.Connected.Microphone, 1, keepMicrophone);
                Fill(fallbackMic, capture, populated && dirty ? Target(fallbackMic) : initial.Disconnected.Microphone, 1, keepMicrophone);
                Fill(reference, playback, populated && dirty ? Target(reference) : InitialReference(playback), 0, null);
                populated = true; deviceFingerprint = fingerprint;
            }
            finally { changing = false; }
            if (firstReady && initial.AutomaticSetupPending && AutomaticDevices) SetDevicesExpanded(true);
            else if (expanded && !listed && !AutomaticDevices) LoadCandidates();
        }
        void UpdateSetupVisibility()
        {
            modes.Visible = routes.Visible = !initial.AutomaticSetupPending;
        }
        EndpointTarget InitialReference(AudioSnapshot playback)
        {
            if (initial.ReferenceTarget != null) return initial.ReferenceTarget;
            Endpoint physical = initial.Resolve(playback, "reference");
            return physical == null ? new EndpointTarget { EndpointId = initial.ReferenceEndpointId, DisplayName = Settings.ReferenceName } : EndpointTarget.For(physical);
        }
        static Endpoint ActiveSuggestion(Endpoint[] endpoints, Endpoint suggestion)
        {
            if (endpoints == null || suggestion == null) return null;
            return endpoints.FirstOrDefault(e => e.Active && DeviceIdentity.Same(e.Id, suggestion.Id));
        }
        static string AutomaticLinkText(SwitchStatus state)
        {
            switch (state.StableLink)
            {
                case "Connected": return "耳机已连接";
                case "Disconnected": return "耳机未连接";
                default: return "正在确认耳机连接";
            }
        }
    }
}
