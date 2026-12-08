using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace AudioFollow
{
    public sealed class Settings
    {
        public const string HeadsetName = "扬声器 (7.1 Surround Sound)";
        public const string MonitorName = "XV271U M3 (NVIDIA High Definition Audio)";
        public const string ReferenceName = "扬声器 (Razer Barracuda X 2.4)";
        public const string HeadsetMicrophoneName = "麦克风 (Razer Barracuda X 2.4)";
        public const string FallbackMicrophoneName = "麦克风 (Realtek(R) Audio)";
        public string HeadsetEndpointId = "";
        public string MonitorEndpointId = "";
        public string ReferenceEndpointId = "";
        public bool SwitchMicrophone = true;
        public bool AutomaticSetupPending;
        public bool SwitchToNewHeadset;
        public string HeadsetMicrophoneId = "";
        public string FallbackMicrophoneId = "";
        public int SchemaVersion;
        public TriggerSettings Trigger;
        public RouteTargets Connected;
        public RouteTargets Disconnected;
        public EndpointTarget ReferenceTarget;

        public static Settings Fresh()
        {
            return new Settings {
                SchemaVersion = 3,
                Trigger = new TriggerSettings { Kind = TriggerKind.Automatic, DisplayName = "自动识别耳机" },
                AutomaticSetupPending = true,
                SwitchMicrophone = false,
                Connected = new RouteTargets { Output = new EndpointTarget() },
                Disconnected = new RouteTargets()
            };
        }

        public Settings Copy() { return Json.Decode<Settings>(Json.Encode(this)); }

        public Settings Upgrade(AudioSnapshot output, AudioSnapshot input)
        {
            Settings value = Copy();
            if (value.Trigger == null) value.Trigger = new TriggerSettings { Kind = TriggerKind.Hid, DisplayName = "Barracuda X 2022 · 专用无线检测" };
            if (value.Connected == null) value.Connected = new RouteTargets {
                Output = LegacyTarget(output, HeadsetEndpointId, HeadsetName, 0),
                Microphone = LegacyTarget(input, HeadsetMicrophoneId, HeadsetMicrophoneName, 1)
            };
            if (value.Disconnected == null) value.Disconnected = new RouteTargets {
                Output = LegacyTarget(output, MonitorEndpointId, MonitorName, 0),
                Microphone = LegacyTarget(input, FallbackMicrophoneId, FallbackMicrophoneName, 1)
            };
            if (value.Trigger.Kind == TriggerKind.Hid && value.ReferenceTarget == null)
            {
                Endpoint reference = ResolveDevice(output, value.ReferenceEndpointId, ReferenceName, 0);
                if (reference != null)
                {
                    value.ReferenceTarget = EndpointTarget.For(reference);
                    value.ReferenceEndpointId = reference.Id;
                }
            }
            value.EnrichTargets(output, input);
            value.SchemaVersion = 3;
            return value;
        }

        internal bool EnrichTargets(AudioSnapshot output, AudioSnapshot input)
        {
            bool changed = false;
            if (Connected != null)
            {
                EndpointTarget nextOut = EnrichTarget(Connected.Output, output, 0);
                if (!ReferenceEquals(nextOut, Connected.Output)) { Connected.Output = nextOut; changed = true; }
                EndpointTarget nextMic = EnrichTarget(Connected.Microphone, input, 1);
                if (!ReferenceEquals(nextMic, Connected.Microphone)) { Connected.Microphone = nextMic; changed = true; }
            }
            if (Disconnected != null)
            {
                EndpointTarget nextOut = EnrichTarget(Disconnected.Output, output, 0);
                if (!ReferenceEquals(nextOut, Disconnected.Output)) { Disconnected.Output = nextOut; changed = true; }
                EndpointTarget nextMic = EnrichTarget(Disconnected.Microphone, input, 1);
                if (!ReferenceEquals(nextMic, Disconnected.Microphone)) { Disconnected.Microphone = nextMic; changed = true; }
            }
            EndpointTarget nextRef = EnrichTarget(ReferenceTarget, output, 0);
            if (!ReferenceEquals(nextRef, ReferenceTarget)) { ReferenceTarget = nextRef; changed = true; }
            return changed;
        }

        internal void SyncLegacyIds()
        {
            if (Connected != null)
            {
                if (Connected.Output != null) HeadsetEndpointId = Connected.Output.EndpointId ?? "";
                if (Connected.Microphone != null) HeadsetMicrophoneId = Connected.Microphone.EndpointId ?? "";
            }
            if (Disconnected != null)
            {
                if (Disconnected.Output != null) MonitorEndpointId = Disconnected.Output.EndpointId ?? "";
                if (Disconnected.Microphone != null) FallbackMicrophoneId = Disconnected.Microphone.EndpointId ?? "";
            }
            if (ReferenceTarget != null) ReferenceEndpointId = ReferenceTarget.EndpointId ?? "";
        }

        static EndpointTarget EnrichTarget(EndpointTarget target, AudioSnapshot snapshot, int flow)
        {
            if (target == null || target.KeepCurrent || snapshot == null || string.IsNullOrEmpty(target.EndpointId))
                return target;
            Endpoint exact = snapshot.AllEndpoints.FirstOrDefault(e => e.Flow == flow && DeviceIdentity.Same(e.Id, target.EndpointId));
            return exact == null ? target : target.WithMetadata(exact);
        }

        static EndpointTarget LegacyTarget(AudioSnapshot snapshot, string id, string name, int flow)
        {
            Endpoint found = ResolveDevice(snapshot, id, name, flow);
            return found == null ? new EndpointTarget { EndpointId = id, DisplayName = name } : EndpointTarget.For(found);
        }

        public static Settings Load()
        {
            string source = File.Exists(AppFiles.SettingsFile) ? AppFiles.SettingsFile : AppFiles.LegacySettingsFile;
            if (!File.Exists(source)) return Fresh();
            try
            {
                Settings value = Json.Decode<Settings>(File.ReadAllText(source, Encoding.UTF8));
                if (value == null) throw new InvalidDataException("Settings must be a JSON object.");
                return value;
            }
            catch (Exception ex)
            {
                if (source == AppFiles.LegacySettingsFile) return Fresh();
                string backup = AppFiles.SettingsFile + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                try
                {
                    File.Move(AppFiles.SettingsFile, backup);
                    AppFiles.Log("SETTINGS invalid; moved to " + backup + ": " + ex.Message);
                }
                catch (Exception back) { AppFiles.Log("SETTINGS invalid and could not be preserved: " + back.Message); }
                return Fresh();
            }
        }

        public void Save()
        {
            Validate(true);
            PreserveLegacy(AppFiles.SettingsFile);
            AppFiles.WriteAtomic(AppFiles.SettingsFile, Json.Encode(this));
        }

        public static void PreserveLegacy(string path)
        {
            if (!File.Exists(path) || File.Exists(path + ".pre-v1.3.bak")) return;
            Settings old = Json.Decode<Settings>(File.ReadAllText(path, Encoding.UTF8));
            if (old != null && old.Trigger == null) File.Copy(path, path + ".pre-v1.3.bak");
        }

        public void Validate(bool requireTargets = false)
        {
            if (Trigger == null || !Enum.IsDefined(typeof(TriggerKind), Trigger.Kind))
                throw new InvalidDataException("请选择连接方式。");
            if (Trigger.Kind != TriggerKind.Hid && Trigger.Kind != TriggerKind.Automatic && string.IsNullOrEmpty(Trigger.DeviceId))
                throw new InvalidDataException("请选择触发设备。");
            if (Trigger.Kind == TriggerKind.UsbAudio && !DeviceIdentity.ValidContainer(Trigger.ContainerId))
                throw new InvalidDataException("设备没有可用的固定容器标识，请重新选择。");
            if (Trigger.Kind == TriggerKind.Bluetooth && !BluetoothIdentity.AudioProtocol(Trigger.ProtocolId))
                throw new InvalidDataException("蓝牙传输标识无效，请重新选择设备。");
            if (Connected == null || Disconnected == null || Connected.Output == null || Connected.Microphone == null ||
                Disconnected.Output == null || Disconnected.Microphone == null)
                throw new InvalidDataException("请为两组声音输出和麦克风选择设备或「保持当前」。");
            bool pendingAutomaticOutput = Trigger.Kind == TriggerKind.Automatic && AutomaticSetupPending;
            if (requireTargets && ((!pendingAutomaticOutput && MissingTarget(Connected.Output)) ||
                MissingTarget(Connected.Microphone) || MissingTarget(Disconnected.Output) || MissingTarget(Disconnected.Microphone)))
                throw new InvalidDataException("有设备尚未选择，请指定设备或明确选择「保持当前」。");
            SchemaVersion = 3;
        }

        static bool MissingTarget(EndpointTarget target)
        { return !target.KeepCurrent && string.IsNullOrEmpty(target.EndpointId); }

        public Endpoint Resolve(AudioSnapshot snapshot, string kind, bool allowRebind = false)
        {
            string recoveryKind;
            return Resolve(snapshot, kind, allowRebind, out recoveryKind);
        }

        internal Endpoint Resolve(AudioSnapshot snapshot, string kind, bool allowRebind, out string recoveryKind)
        {
            recoveryKind = null;
            if (kind == "reference" && ReferenceTarget != null)
                return ReferenceTarget.Resolve(snapshot, 0, allowRebind, out recoveryKind);
            if (kind != "reference" && Connected != null && Disconnected != null)
                return (kind == "headset" ? Connected : Disconnected).Output.Resolve(snapshot, 0, allowRebind, out recoveryKind);
            if (Trigger != null && Trigger.Kind == TriggerKind.Automatic) return null;
            string id = kind == "headset" ? HeadsetEndpointId : kind == "monitor" ? MonitorEndpointId : ReferenceEndpointId;
            string name = kind == "headset" ? HeadsetName : kind == "monitor" ? MonitorName : ReferenceName;
            return ResolveDevice(snapshot, id, name, 0);
        }

        public Endpoint ResolveMicrophone(AudioSnapshot snapshot, bool headset, bool allowRebind = false)
        {
            string recoveryKind;
            return ResolveMicrophone(snapshot, headset, allowRebind, out recoveryKind);
        }

        internal Endpoint ResolveMicrophone(AudioSnapshot snapshot, bool headset, bool allowRebind, out string recoveryKind)
        {
            recoveryKind = null;
            if (Connected != null && Disconnected != null)
                return (headset ? Connected : Disconnected).Microphone.Resolve(snapshot, 1, allowRebind, out recoveryKind);
            if (Trigger != null && Trigger.Kind == TriggerKind.Automatic) return null;
            return ResolveDevice(snapshot, headset ? HeadsetMicrophoneId : FallbackMicrophoneId,
                headset ? HeadsetMicrophoneName : FallbackMicrophoneName, 1);
        }

        static Endpoint ResolveDevice(AudioSnapshot snapshot, string id, string name, int flow)
        {
            if (snapshot == null) return null;
            if (!string.IsNullOrEmpty(id))
                return snapshot.Endpoints.FirstOrDefault(e => DeviceIdentity.Same(e.Id, id) && e.Active && e.Flow == flow);
            Endpoint[] matches = snapshot.Endpoints.Where(e => e.Active && e.Flow == flow && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }
    }

    public sealed class EndpointTarget
    {
        public bool KeepCurrent;
        public string EndpointId = "", DisplayName = "", StableId, ContainerId, JackSubType;
        public uint? FormFactor;

        internal string EffectiveStableId(Endpoint original)
        { return !string.IsNullOrEmpty(StableId) ? StableId : (original != null ? original.StableId : null); }

        internal string EffectiveContainerId(Endpoint original)
        { return DeviceIdentity.ValidContainer(ContainerId) ? ContainerId : (original != null && DeviceIdentity.ValidContainer(original.ContainerId) ? original.ContainerId : null); }

        internal uint? EffectiveFormFactor(Endpoint original)
        { return FormFactor ?? (original != null ? original.FormFactor : null); }

        internal string EffectiveJackSubType(Endpoint original)
        { return !string.IsNullOrEmpty(JackSubType) ? JackSubType : (original != null ? original.JackSubType : null); }

        public EndpointTarget WithMetadata(Endpoint endpoint)
        {
            if (KeepCurrent || endpoint == null) return this;
            string nextStable = !string.IsNullOrEmpty(StableId) ? StableId : endpoint.StableId;
            string nextContainer = DeviceIdentity.ValidContainer(ContainerId) ? ContainerId :
                (DeviceIdentity.ValidContainer(endpoint.ContainerId) ? endpoint.ContainerId : null);
            uint? nextForm = FormFactor ?? endpoint.FormFactor;
            string nextJack = !string.IsNullOrEmpty(JackSubType) ? JackSubType : endpoint.JackSubType;
            string nextName = !string.IsNullOrEmpty(DisplayName) ? DisplayName : (endpoint.Name ?? "");
            if (nextStable == StableId && nextContainer == ContainerId && nextForm == FormFactor &&
                nextJack == JackSubType && nextName == DisplayName)
                return this;
            return new EndpointTarget {
                EndpointId = EndpointId,
                DisplayName = nextName,
                StableId = nextStable,
                ContainerId = nextContainer,
                FormFactor = nextForm,
                JackSubType = nextJack
            };
        }

        public Endpoint Resolve(AudioSnapshot snapshot, int flow, bool allowRebind = false)
        {
            string recoveryKind;
            return Resolve(snapshot, flow, allowRebind, out recoveryKind);
        }

        internal Endpoint Resolve(AudioSnapshot snapshot, int flow, bool allowRebind, out string recoveryKind)
        {
            recoveryKind = null;
            if (KeepCurrent || snapshot == null || string.IsNullOrEmpty(EndpointId)) return null;
            Endpoint original = snapshot.AllEndpoints.FirstOrDefault(e => e.Flow == flow && DeviceIdentity.Same(e.Id, EndpointId));
            if (original != null && original.Active) return original;
            if (!allowRebind || (original != null && original.State != 4)) return null;

            string stableId = EffectiveStableId(original);
            if (!string.IsNullOrEmpty(stableId))
            {
                Endpoint[] stableMatches = snapshot.AllEndpoints.Where(e =>
                    e.Flow == flow && e.State != 4 && !DeviceIdentity.Same(e.Id, EndpointId) &&
                    string.Equals(e.StableId, stableId, StringComparison.Ordinal)).ToArray();
                if (stableMatches.Length > 1) return null;
                if (stableMatches.Length == 1)
                {
                    if (!stableMatches[0].Active || string.IsNullOrEmpty(stableMatches[0].Id)) return null;
                    recoveryKind = "StableId";
                    return stableMatches[0];
                }
            }

            string containerId = EffectiveContainerId(original);
            uint? formFactor = EffectiveFormFactor(original);
            string jackSubType = EffectiveJackSubType(original);
            if (!DeviceIdentity.ValidContainer(containerId) || !formFactor.HasValue) return null;

            Endpoint[] containerPresent = snapshot.AllEndpoints.Where(e =>
                e.Flow == flow && e.State != 4 && !DeviceIdentity.Same(e.Id, EndpointId) &&
                DeviceIdentity.Same(e.ContainerId, containerId)).ToArray();
            if (containerPresent.Length == 0 || containerPresent.Any(e => !e.FormFactor.HasValue)) return null;

            Endpoint[] sameForm = containerPresent.Where(e => e.FormFactor == formFactor).ToArray();
            if (sameForm.Length == 0) return null;
            if (!string.IsNullOrEmpty(jackSubType) && sameForm.Any(e => string.IsNullOrEmpty(e.JackSubType))) return null;

            Endpoint[] matches = string.IsNullOrEmpty(jackSubType)
                ? sameForm
                : sameForm.Where(e => DeviceIdentity.Same(e.JackSubType, jackSubType)).ToArray();
            if (matches.Length != 1 || !matches[0].Active || string.IsNullOrEmpty(matches[0].Id)) return null;
            recoveryKind = "Container";
            return matches[0];
        }
        public static EndpointTarget Keep() { return new EndpointTarget { KeepCurrent = true, DisplayName = "保持当前" }; }
        public static EndpointTarget For(Endpoint endpoint)
        {
            return new EndpointTarget {
                EndpointId = endpoint.Id,
                DisplayName = endpoint.Name,
                StableId = endpoint.StableId,
                ContainerId = DeviceIdentity.ValidContainer(endpoint.ContainerId) ? endpoint.ContainerId : null,
                FormFactor = endpoint.FormFactor,
                JackSubType = endpoint.JackSubType
            };
        }
    }

    public sealed class RouteTargets
    {
        public EndpointTarget Output = EndpointTarget.Keep();
        public EndpointTarget Microphone = EndpointTarget.Keep();
    }

    internal sealed class SettingsReconciler
    {
        public const int RebindConfirmMs = 1500;
        sealed class PendingRebind
        {
            public string EndpointId;
            public string RecoveryKind;
            public long FirstSeenMs;
            public int Observations;
        }

        readonly Dictionary<string, PendingRebind> pending = new Dictionary<string, PendingRebind>(StringComparer.Ordinal);

        public void Reset() { pending.Clear(); }

        public bool Reconcile(Settings settings, AudioSnapshot output, AudioSnapshot input, bool settling, long now,
            out int nextCheckMs, out string summary)
        {
            nextCheckMs = int.MaxValue;
            summary = null;
            if (settings == null || settings.AutomaticSetupPending || settings.Trigger == null ||
                settings.Connected == null || settings.Disconnected == null || settling)
            {
                if (settling) pending.Clear();
                return false;
            }

            var notes = new List<string>();
            if (settings.EnrichTargets(output, input)) notes.Add("enriched metadata");

            CheckSlot("Connected.Output", settings.Connected.Output, t => settings.Connected.Output = t, output, 0, now, ref nextCheckMs, notes);
            CheckSlot("Connected.Microphone", settings.Connected.Microphone, t => settings.Connected.Microphone = t, input, 1, now, ref nextCheckMs, notes);
            CheckSlot("Disconnected.Output", settings.Disconnected.Output, t => settings.Disconnected.Output = t, output, 0, now, ref nextCheckMs, notes);
            CheckSlot("Disconnected.Microphone", settings.Disconnected.Microphone, t => settings.Disconnected.Microphone = t, input, 1, now, ref nextCheckMs, notes);
            if (settings.Trigger.Kind == TriggerKind.Hid && settings.ReferenceTarget != null)
                CheckSlot("ReferenceTarget", settings.ReferenceTarget, t => settings.ReferenceTarget = t, output, 0, now, ref nextCheckMs, notes);
            else
                pending.Remove("ReferenceTarget");

            if (notes.Count == 0) return false;
            settings.SyncLegacyIds();
            summary = string.Join("; ", notes);
            return true;
        }

        void CheckSlot(string slot, EndpointTarget target, Action<EndpointTarget> assign, AudioSnapshot snapshot, int flow,
            long now, ref int nextCheckMs, List<string> notes)
        {
            if (target == null || target.KeepCurrent || string.IsNullOrEmpty(target.EndpointId) || snapshot == null)
            {
                pending.Remove(slot);
                return;
            }
            string recoveryKind;
            Endpoint resolved = target.Resolve(snapshot, flow, true, out recoveryKind);
            if (resolved == null || !resolved.Active || string.IsNullOrEmpty(recoveryKind) ||
                DeviceIdentity.Same(resolved.Id, target.EndpointId))
            {
                pending.Remove(slot);
                return;
            }

            PendingRebind state;
            if (!pending.TryGetValue(slot, out state) || !DeviceIdentity.Same(state.EndpointId, resolved.Id))
            {
                pending[slot] = new PendingRebind {
                    EndpointId = resolved.Id,
                    RecoveryKind = recoveryKind,
                    FirstSeenMs = now,
                    Observations = 1
                };
                nextCheckMs = Math.Min(nextCheckMs, RebindConfirmMs);
                return;
            }

            state.Observations++;
            long elapsed = now - state.FirstSeenMs;
            if (state.Observations >= 2 && elapsed >= RebindConfirmMs)
            {
                assign(EndpointTarget.For(resolved));
                pending.Remove(slot);
                notes.Add("rebound " + slot + "(" + recoveryKind + ")");
                return;
            }

            int remaining = (int)Math.Max(1, RebindConfirmMs - elapsed);
            nextCheckMs = Math.Min(nextCheckMs, remaining);
        }
    }

    public static class Json
    {
        public static string Encode(object value) { return new JavaScriptSerializer().Serialize(value); }
        public static T Decode<T>(string value) { return new JavaScriptSerializer().Deserialize<T>(value); }
    }

    public static class AppFiles
    {
        public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AudioFollow");
        public static readonly string LegacySettingsFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BarracudaSwitch", "settings.json");
        public static readonly string SettingsFile = Path.Combine(Folder, "settings.json");
        public static readonly string StatusFile = Path.Combine(Folder, "status.json");
        public static readonly string LogFile = Path.Combine(Folder, "switcher.log");
        public static readonly string ReportsFolder = Path.Combine(Folder, "reports");
        static readonly object logLock = new object();

        public static void WriteAtomic(string path, string text)
        {
            Directory.CreateDirectory(Folder);
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, text, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }

        public static void Log(string message)
        {
            lock (logLock)
            {
                Directory.CreateDirectory(Folder);
                if (File.Exists(LogFile) && new FileInfo(LogFile).Length > 512 * 1024)
                {
                    if (File.Exists(LogFile + ".1")) File.Delete(LogFile + ".1");
                    File.Move(LogFile, LogFile + ".1");
                }
                File.AppendAllText(LogFile, DateTimeOffset.Now.ToString("o") + " " + message + Environment.NewLine, Encoding.UTF8);
            }
        }
    }

    public static class Startup
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Value = "AudioFollow";
        public static string Command { get { return "\"" + Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AudioFollow.exe") + "\" --background"; } }
        public static bool Enabled
        {
            get
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(Key))
                    return key != null && string.Equals(key.GetValue(Value) as string, Command, StringComparison.OrdinalIgnoreCase);
            }
        }
        public static void Set(bool enabled)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Key))
            {
                if (enabled) key.SetValue(Value, Command, RegistryValueKind.String);
                else
                {
                    string existing = key.GetValue(Value) as string;
                    if (existing != null && !string.Equals(existing, Command, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("开机启动项指向另一份程序；请从那份程序中关闭。");
                    key.DeleteValue(Value, false);
                }
            }
        }
    }
}
