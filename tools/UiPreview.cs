using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using AudioFollow;

class UiPreview
{
    const int WmMouseWheel = 0x020A;
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);
    [STAThread]
    static int Main(string[] args)
    {
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        string folder = args.Length == 0 ? "build" : args[0]; Directory.CreateDirectory(folder);
        string usbContainer = "11111111-2222-3333-4444-555555555555", btContainer = "22222222-2222-3333-4444-555555555555";
        var state = new SwitchStatus { Mode = "Automatic", Link = "Disconnected", StableLink = "Disconnected", HotkeyToggleRegistered = true,
            HotkeyAutomaticRegistered = true, SwitchMicrophone = true,
            Trigger = new TriggerSettings { Kind = TriggerKind.Hid, DeviceId = "hid-a", DisplayName = "Barracuda X 2022" },
            DefaultNames = Enumerable.Repeat(Settings.MonitorName, 3).ToArray(), DefaultIds = Enumerable.Repeat("monitor", 3).ToArray(),
            CaptureDefaultNames = Enumerable.Repeat(Settings.FallbackMicrophoneName, 3).ToArray(), CaptureDefaultIds = Enumerable.Repeat("desktop-mic", 3).ToArray(),
            CaptureEndpoints = new[] { new Endpoint { Id = "headset-mic", Name = Settings.HeadsetMicrophoneName, Flow = 1, State = 1 },
                new Endpoint { Id = "desktop-mic", Name = Settings.FallbackMicrophoneName, Flow = 1, State = 1 },
                new Endpoint { Id = "usb-mic", Name = "USB 桌面声卡 · 麦克风", ContainerId = usbContainer, Transport = "USB", Flow = 1, State = 1 },
                new Endpoint { Id = "bt-mic", Name = "蓝牙耳机 · 通话麦克风", ContainerId = btContainer, Transport = "Bluetooth", Flow = 1, State = 8 } },
            Endpoints = new[] { new Endpoint { Id = "headset", Name = Settings.HeadsetName, State = 1 }, new Endpoint { Id = "monitor", Name = Settings.MonitorName, State = 1 },
                new Endpoint { Id = "reference", Name = Settings.ReferenceName, State = 1 },
                new Endpoint { Id = "usb-output", Name = "USB 桌面声卡 · 声音输出", ContainerId = usbContainer, Transport = "USB", State = 1 },
                new Endpoint { Id = "bt-output", Name = "蓝牙耳机 · 高质量声音输出", ContainerId = btContainer, Transport = "Bluetooth", State = 8 } } };
        var hid = new TriggerCandidate { Settings = state.Trigger, Status = "接收器在场" };
        var usb = new TriggerCandidate { Settings = new TriggerSettings { Kind = TriggerKind.UsbAudio, DeviceId = "usb:" + usbContainer, ContainerId = usbContainer, DisplayName = "USB 桌面声卡" }, Status = "音频可用" };
        var bt = new TriggerCandidate { Settings = new TriggerSettings { Kind = TriggerKind.Bluetooth, DeviceId = "bt-a", ContainerId = btContainer, ProtocolId = BluetoothIdentity.Classic,
            DisplayName = "我的蓝牙耳机 · 很长的设备名称用于检查窗口缩放与列表展示" }, Status = "已配对，未连接" };
        Settings saved = null; string chosen = null; int writes = 0, exports = 0;
        using (var form = new SettingsForm(delegate { return state; }, delegate(SwitchMode mode) { chosen = mode.ToString(); }, delegate { }, new Settings(),
            delegate(Settings value) { saved = value; writes++; }, true, delegate(TriggerKind kind) { return new[] { kind == TriggerKind.Hid ? hid : kind == TriggerKind.UsbAudio ? usb : bt }; },
            delegate { exports++; }))
        {
            form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-3000, -3000); form.Show(); Application.DoEvents();
            Capture(form, folder, "ui-monitor");
            var buttons = Descendants(form).OfType<Button>().Where(b => new[] { "自动跟随", "连接时设备", "断开时设备", "暂停切换" }.Contains(b.Text)).ToArray();
            Assert(buttons.Length == 4, "four mode controls");
            foreach (var button in buttons) { chosen = null; button.PerformClick(); Assert(chosen != null, "mode invokes action"); }
            state.Link = "Connected"; state.StableLink = "Connected"; state.DefaultNames = Enumerable.Repeat(Settings.HeadsetName, 3).ToArray();
            state.DefaultIds = Enumerable.Repeat("headset", 3).ToArray(); state.CaptureDefaultNames = Enumerable.Repeat(Settings.HeadsetMicrophoneName, 3).ToArray();
            state.CaptureDefaultIds = Enumerable.Repeat("headset-mic", 3).ToArray(); Capture(form, folder, "ui-headset");
            state.MicrophoneError = "目标麦克风暂不可用，已保留当前输入。"; Capture(form, folder, "ui-microphone-error"); state.MicrophoneError = null;
            form.ClientSize = new Size(860, 620); form.SetDevicesExpanded(true); Application.DoEvents();
            CheckWheelScrolling(form);
            form.ClientSize = new Size(860, 1100); Application.DoEvents();
            Assert(Descendants(form).OfType<ComboBox>().Count() == 7, "seven selectors including trigger type and identity");
            Capture(form, folder, "ui-settings-hid");
            CheckBox follow = Descendants(form).OfType<CheckBox>().Single(c => c.Text == "麦克风也自动跟随");
            follow.Checked = false; Assert(writes == 0, "microphone checkbox edits are drafts"); follow.Checked = true;
            ComboBox method = Selector(form, "连接方式"), trigger = Selector(form, "触发设备");
            method.SelectedIndex = 1; trigger.SelectedIndex = 0;
            Assert(writes == 0, "switching trigger only changes draft");
            Capture(form, folder, "ui-settings-usb-draft");
            Button(form, "检查选中设备").PerformClick(); Assert(writes == 0, "inspection never saves");
            Button(form, "导出报错报告").PerformClick(); Assert(exports == 1 && writes == 0, "export report invokes handler without saving");
            Button(form, "保存并应用").PerformClick();
            Assert(saved != null && saved.Trigger.Kind == TriggerKind.UsbAudio && saved.Connected.Output.EndpointId == "usb-output" &&
                saved.Connected.Microphone.EndpointId == "usb-mic", "unique output and microphone recommendations saved");
            Assert(saved.Disconnected.Output.EndpointId == "monitor" && saved.Disconnected.Microphone.EndpointId == "desktop-mic", "fallback group preserved on trigger change");
            method.SelectedIndex = 2; trigger.SelectedIndex = 0; Capture(form, folder, "ui-settings-bluetooth");
            Selector(form, "连接时麦克风").SelectedIndex = 0; Button(form, "保存并应用").PerformClick();
            Assert(saved.Trigger.Kind == TriggerKind.Bluetooth && saved.Connected.Microphone.KeepCurrent, "Bluetooth and Keep save explicitly");
            Assert(saved.Connected.Output.EndpointId == "bt-output", "unavailable selected output remains pinned");
            state.CaptureDefaultIds = new[] { "headset-mic", "headset-mic", "other-mic" }; Capture(form, folder, "ui-mixed-roles");
            Assert(Descendants(form).OfType<Label>().Any(l => l.Text == "默认设备角色不一致"), "role mismatch is based on identity");
            state.Link = "Unknown"; state.StableLink = "Unknown"; state.Evidence = "蓝牙连接属性暂不可用"; state.Error = "指定输出不可用，保留当前输出。";
            Capture(form, folder, "ui-unknown");
            state.Mode = "Paused"; state.Error = null; form.SetDevicesExpanded(false); form.ClientSize = new Size(750, 570); Capture(form, folder, "ui-small");
            form.ClientSize = new Size(860, 1100); form.SetDevicesExpanded(true); form.Scale(new SizeF(1.5F, 1.5F)); Capture(form, folder, "ui-scaled");
            form.Close(); Assert(!form.IsDisposed && !form.Visible, "close hides to tray"); form.AllowClose = true;
        }
        FirstSetup(state, folder);
        ReboundDropdown();
        Console.WriteLine("PASS UI: 11 layouts; all modes; draft isolation; read-only inspection; USB/Bluetooth recommendations; fallback preservation; Keep; long names; missing devices; 150% scaling; close-to-tray; first setup and second-headset option; rebound monitor dropdown.");
        return 0;
    }

    static void ReboundDropdown()
    {
        const string monitorContainer = "0216b3a6-6f73-59bc-9926-e1899d39ce2f";
        const string hdmiJack = "{D1B9CC2A-F519-417F-91C9-55FA65481001}";
        const string oldId = "{0.0.0.00000000}.{16f2a04a-2323-4ec7-94a9-3875d81c8140}";
        const string newId = "{0.0.0.00000000}.{2adb49f6-58be-4f26-825f-5d4ef35c7e64}";
        const string oldStableId = "{0.0.0.00000000}.{001.{F34722A1-79A4-4179-9A2D-5C56CEE819FA}}";
        const string newStableId = "{0.0.0.00000000}.{001.{ED03F0B1-3AA8-4987-A20F-B865B8B70458}}";
        var triggerSettings = new TriggerSettings { Kind = TriggerKind.Hid, DeviceId = "hid-a", DisplayName = "Barracuda X 2022" };
        var oldMonitor = new Endpoint {
            Id = oldId, Name = "XV271U M3 (NVIDIA High Definition Audio)", Flow = 0, State = 4,
            StableId = oldStableId, ContainerId = monitorContainer, FormFactor = 9, JackSubType = hdmiJack
        };
        var newMonitor = new Endpoint {
            Id = newId, Name = "XV271U M3 (NVIDIA High Definition Audio)", Flow = 0, State = 1,
            StableId = newStableId, ContainerId = monitorContainer, FormFactor = 9, JackSubType = hdmiJack
        };
        var headset = new Endpoint {
            Id = "headset-active", Name = Settings.ReferenceName, Flow = 0, State = 1,
            StableId = "stable-headset", ContainerId = "3fe43476-4a18-5228-a330-5080306ae4ee", FormFactor = 1
        };
        var state = new SwitchStatus {
            Mode = "Automatic", Link = "Disconnected", StableLink = "Disconnected",
            Trigger = triggerSettings,
            DefaultNames = Enumerable.Repeat(newMonitor.Name, 3).ToArray(),
            DefaultIds = Enumerable.Repeat(newId, 3).ToArray(),
            CaptureDefaultNames = new string[3], CaptureDefaultIds = new string[3],
            Endpoints = new[] { newMonitor, headset, oldMonitor },
            CaptureEndpoints = new Endpoint[0]
        };
        var settings = new Settings {
            SchemaVersion = 3,
            Trigger = triggerSettings,
            SwitchMicrophone = false,
            Connected = new RouteTargets { Output = EndpointTarget.For(headset), Microphone = EndpointTarget.Keep() },
            Disconnected = new RouteTargets {
                Output = new EndpointTarget { EndpointId = oldId, DisplayName = oldMonitor.Name, StableId = oldStableId },
                Microphone = EndpointTarget.Keep()
            },
            ReferenceTarget = EndpointTarget.For(headset)
        };
        Settings saved = null;
        using (var form = new SettingsForm(() => state, mode => { }, () => { }, settings, value => saved = value, false,
            kind => new[] { new TriggerCandidate { Settings = triggerSettings, Status = "接收器在场" } }))
        {
            form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-3000, -3000);
            form.ClientSize = new Size(860, 1100); form.Show(); form.SetDevicesExpanded(true); Application.DoEvents();
            ComboBox monitorCombo = Selector(form, "断开时声音输出");
            Assert(monitorCombo.Text == newMonitor.Name, "rebound monitor dropdown displays active endpoint name without NotPresent tag");
            for (int i = 0; i < monitorCombo.Items.Count; i++)
            {
                string itemText = monitorCombo.Items[i].ToString();
                Assert(!itemText.Contains("未找到") && !itemText.Contains("同名设备"),
                    "rebound monitor dropdown hides dead NotPresent duplicate: " + itemText);
            }
            Button(form, "保存并应用").PerformClick();
            Assert(saved != null && saved.Disconnected.Output.EndpointId == newId &&
                saved.Disconnected.Output.StableId == newStableId &&
                saved.Disconnected.Output.ContainerId == monitorContainer &&
                saved.Disconnected.Output.FormFactor == 9 &&
                saved.Disconnected.Output.JackSubType == hdmiJack,
                "saving rebound dropdown persists new active EndpointId and full identity metadata");

            // Verify SyncPersistedSettings updates clean form and does not clobber dirty draft
            var autoPersisted = saved.Copy();
            autoPersisted.Disconnected.Output = EndpointTarget.Keep();
            form.SyncPersistedSettings(autoPersisted);
            Application.DoEvents();
            Assert(monitorCombo.SelectedIndex == 0, "SyncPersistedSettings refreshes clean form");
            monitorCombo.SelectedIndex = 1;
            Application.DoEvents();
            var secondPersist = saved.Copy();
            secondPersist.Disconnected.Output = EndpointTarget.Keep();
            form.SyncPersistedSettings(secondPersist);
            Application.DoEvents();
            Assert(monitorCombo.SelectedIndex == 1, "SyncPersistedSettings does not overwrite unsaved dirty edits");
            form.AllowClose = true;
        }
    }
    static void FirstSetup(SwitchStatus state, string folder)
    {
        var wired = new Endpoint { Id = "setup-wired", Name = "有线耳机", State = 1 };
        var bluetooth = new Endpoint { Id = "setup-bluetooth", Name = "蓝牙耳机", State = 1 };
        var speaker = new Endpoint { Id = "setup-speaker", Name = "桌面扬声器", State = 1 };
        state.Mode = "Automatic"; state.Link = "Unknown"; state.StableLink = "Unknown";
        state.Endpoints = new[] { wired, bluetooth, speaker };
        state.SuggestedHeadset = wired; state.SuggestedSpeaker = speaker;
        Settings saved = null;
        using (var form = new SettingsForm(() => state, mode => { }, () => { }, Settings.Fresh(), value => saved = value, false))
        {
            form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-3000, -3000);
            form.ClientSize = new Size(860, 1100); form.Show(); Application.DoEvents();
            Capture(form, folder, "ui-first-setup");
            ComboBox selected = Selector(form, "连接时声音输出");
            CheckBox switchToNew = Descendants(form).OfType<CheckBox>().Single(control => control.Text == "连上另一副耳机时，自动换过去");
            Assert(selected.Visible && selected.Text == wired.Name && Selector(form, "断开时声音输出").Text == speaker.Name,
                "fresh setup opens and preselects headset and speaker suggestions");
            Assert(!Selector(form, "触发设备").Visible && switchToNew.Visible && !switchToNew.Checked &&
                !Descendants(form).OfType<CheckBox>().Single(control => control.Text == "麦克风也自动跟随").Checked && saved == null,
                "first setup keeps manual controls hidden and uses safe defaults without saving");
            state.SuggestedHeadset = bluetooth; form.RefreshStatus();
            Assert(selected.Text == bluetooth.Name, "same device list updates the recommendation when connection evidence changes");
            selected.SelectedIndex = Enumerable.Range(0, selected.Items.Count).Single(index => selected.Items[index].ToString() == wired.Name);
            state.SuggestedHeadset = null; form.RefreshStatus();
            state.SuggestedHeadset = bluetooth; form.RefreshStatus();
            Assert(selected.Text == wired.Name, "new recommendations do not overwrite a manual first-setup choice");
            switchToNew.Checked = true;
            Button(form, "保存并应用").PerformClick();
            Assert(saved != null && !saved.AutomaticSetupPending && saved.Trigger.Kind == TriggerKind.Automatic &&
                saved.Connected.Output.EndpointId == wired.Id && saved.Disconnected.Output.EndpointId == speaker.Id &&
                saved.SwitchToNewHeadset, "saving activates automatic mode and remembers both outputs and second-headset option");
            form.AllowClose = true;
        }
    }
    static void CheckWheelScrolling(SettingsForm form)
    {
        var scroll = (Panel)form.Controls[0];
        scroll.AutoScrollPosition = Point.Empty;
        Application.DoEvents();
        Assert(scroll.VerticalScroll.Visible, "expanded settings require vertical scrolling at default height");
        foreach (string name in new[] { "连接方式", "触发设备", "连接时声音输出", "连接时麦克风", "断开时声音输出", "断开时麦克风", "关联播放设备" })
        {
            ComboBox combo = Selector(form, name);
            int before = combo.SelectedIndex;
            combo.Focus();
            scroll.AutoScrollPosition = Point.Empty;
            SendMessage(combo.Handle, WmMouseWheel, (IntPtr)(-120 << 16), IntPtr.Zero);
            Application.DoEvents();
            Assert(combo.SelectedIndex == before, "wheel down on closed combo preserves selection: " + name);
            int scrolled = -scroll.AutoScrollPosition.Y;
            Assert(scrolled > 0, "wheel down on closed combo scrolls page: " + name);
            SendMessage(combo.Handle, WmMouseWheel, (IntPtr)(120 << 16), IntPtr.Zero);
            Application.DoEvents();
            Assert(combo.SelectedIndex == before, "wheel up on closed combo preserves selection: " + name);
            Assert(-scroll.AutoScrollPosition.Y < scrolled, "wheel up on closed combo scrolls page back: " + name);
        }
        Assert(!Descendants(form).OfType<Label>().Any(l => l.Text == "待保存"), "wheel scrolling over combos does not mark settings dirty");
        scroll.AutoScrollPosition = Point.Empty;
    }
    static void Assert(bool value, string name) { if (!value) throw new Exception("FAIL " + name); }
    static ComboBox Selector(Control root, string name) { return Descendants(root).OfType<ComboBox>().Single(c => c.AccessibleName == name); }
    static Button Button(Control root, string text) { return Descendants(root).OfType<Button>().Single(b => b.Text == text); }
    static System.Collections.Generic.IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls) { yield return child; foreach (Control descendant in Descendants(child)) yield return descendant; }
    }
    static void Capture(SettingsForm form, string folder, string name)
    {
        form.RefreshStatus(); form.PerformLayout(); Application.DoEvents(); Control content = form.Controls[0];
        using (var image = new Bitmap(content.Width, content.Height)) { content.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size)); image.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png); }
    }
}
