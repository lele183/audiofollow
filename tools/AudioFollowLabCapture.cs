using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;
using Windows.Devices.Enumeration;

namespace AudioFollowLab
{
    sealed class Aliases
    {
        readonly byte[] salt;

        public Aliases(string saltPath)
        {
            if (!File.Exists(saltPath))
            {
                var fresh = new byte[32];
                using (RandomNumberGenerator random = RandomNumberGenerator.Create()) random.GetBytes(fresh);
                try { using (var file = new FileStream(saltPath, FileMode.CreateNew, FileAccess.Write, FileShare.None)) file.Write(fresh, 0, fresh.Length); }
                catch (IOException) { if (!File.Exists(saltPath)) throw; }
            }
            salt = File.ReadAllBytes(saltPath);
            if (salt.Length != 32) throw new InvalidDataException("Invalid alias salt.");
        }

        byte[] Hash(string kind, string value)
        {
            char[] characters = (kind + "\0" + value).ToCharArray();
            var bytes = new byte[characters.Length * sizeof(char)];
            Buffer.BlockCopy(characters, 0, bytes, 0, bytes.Length);
            using (var hmac = new HMACSHA256(salt)) return hmac.ComputeHash(bytes);
        }

        public string Id(string kind, string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            string input = kind == "stable" ? value : value.ToUpperInvariant();
            return kind + "-" + BitConverter.ToString(Hash(kind, input), 0, 12).Replace("-", "").ToLowerInvariant();
        }

        public string Container(string raw)
        {
            Guid value;
            if (!Guid.TryParse(raw, out value)) return null;
            string normalized = value.ToString();
            if (value == Guid.Empty || normalized == DeviceIdentity.BaseContainer) return normalized;
            byte[] data = Hash("container", normalized).Take(16).ToArray();
            data[7] = (byte)((data[7] & 0x0f) | 0x40);
            data[8] = (byte)((data[8] & 0x3f) | 0x80);
            return new Guid(data).ToString();
        }
    }

    sealed class Capture
    {
        const int EventLimit = 2048;
        const string Connected = "System.Devices.Aep.IsConnected", Paired = "System.Devices.Aep.IsPaired";
        const string Protocol = "System.Devices.Aep.ProtocolId", Container = "System.Devices.Aep.ContainerId";
        const string BaseProperty = "1da5d803-d492-4edd-8c23-e0c0ffee7f0e";
        const string HeadphoneTerminal = "dff21ce2-f70f-11d0-b917-00a0c9223196", HeadsetTerminal = "dff21de2-f70f-11d0-b917-00a0c9223196";
        const string SpeakerTerminal = "dff21ce1-f70f-11d0-b917-00a0c9223196", MicrophoneTerminal = "dff21be1-f70f-11d0-b917-00a0c9223196";
        const int Missing = unchecked((int)0x80070490);
        static readonly Regex EndpointPattern = new Regex(@"\{0\.0\.[01]\.00000000\}\.\{[0-9a-fA-F-]{36}\}", RegexOptions.CultureInvariant);
        static readonly Regex PhysicalUsb = new Regex(@"^USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}(?:&REV_[0-9A-F]{4})?\\", RegexOptions.CultureInvariant);

        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly object gate = new object();
        readonly Aliases aliases;
        readonly Scenario scene = new Scenario { Name = "observed-session", Source = "Observed", Phase = "CollectorColdStart" };
        readonly Dictionary<string, AepFact> aep = new Dictionary<string, AepFact>();
        readonly List<string> failures = new List<string>();
        readonly List<LookupRequest> requests = new List<LookupRequest>();
        readonly Dictionary<string, string> jackKinds = new Dictionary<string, string>();
        IMMDeviceEnumerator enumerator;
        DeviceWatcher watcher;
        bool closing;
        int dropped, aepDropped, sequence;
        string aepStatus = "NotStarted";
        string[] lastUsb;
        string settingsStatus, logStatus, olderLogStatus;
        History history = new History();
        SwitchStatus initialStatus, finalStatus;
        string initialIpc, finalIpc;
        string powerStatus;

        sealed class LookupRequest
        {
            public string Raw, Kind;
        }

        sealed class History
        {
            public int Lines, OutputUnavailable, InputUnavailable, OutputSwitchFailure, InputSwitchFailure, ResumeTagged;
            public int Error, SettingsInvalid, ModeTransitions, DistinctEndpointTokens;
            public int SavedEndpointTokenLines;
            public string FirstUtc, LastUtc;
        }

        Capture(Aliases aliases) { this.aliases = aliases; }

        public static Trace Run(int seconds, string saltPath)
        {
            if (seconds < 2 || seconds > 120) throw new ArgumentOutOfRangeException("seconds");
            var capture = new Capture(new Aliases(saltPath));
            capture.Run(seconds);
            return new Trace { Scenarios = { capture.scene } };
        }

        void Run(int seconds)
        {
            Settings settings = ReadSettings();
            initialStatus = ReadStatus(out initialIpc);
            ReadConfiguration(settings, initialStatus);
            ReadHistory();
            StartAep();
            StartPower();
            Notification notification = new Notification(this);
            bool registered = false;
            try
            {
                try
                {
                    enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                    int hr = enumerator.RegisterEndpointNotificationCallback(notification);
                    registered = hr >= 0;
                    if (!registered) failures.Add("RegisterNotification/" + Hex(hr));
                }
                catch (Exception error) { failures.Add("StartAudio/" + Hex(error.HResult)); }
                long end = clock.ElapsedMilliseconds + seconds * 1000L;
                Sample(initialStatus);
                do
                {
                    Thread.Sleep((int)Math.Min(250, Math.Max(0, end - clock.ElapsedMilliseconds)));
                    if (clock.ElapsedMilliseconds >= end) break;
                    if (scene.Frames.Count < 239) Sample(null);
                }
                while (clock.ElapsedMilliseconds < end);
                finalStatus = initialIpc == "Available" || TrayPresent()
                    ? ReadStatus(out finalIpc) : null;
                if (finalIpc == null) finalIpc = "NoTray";
                Sample(finalStatus);
            }
            finally
            {
                lock (gate) { closing = true; }
                if (registered)
                {
                    int hr = enumerator.UnregisterEndpointNotificationCallback(notification);
                    if (hr < 0) failures.Add("UnregisterNotification/" + Hex(hr));
                }
                Release(enumerator);
                StopAep();
                StopPower();
            }
            scene.Inspection = new
            {
                SettingsStatus = settingsStatus, LogStatus = logStatus, OlderLogStatus = olderLogStatus,
                History = history, StartupStatus = SafeStatus(initialStatus, initialIpc),
                FinalStatus = SafeStatus(finalStatus, finalIpc), PowerSubscription = powerStatus,
                ResumeObserved = scene.Events.Any(item => item.Kind == "Power" && item.Status == "Resume"),
                MmNotificationsRegistered = registered, DroppedEvents = dropped, DroppedAepRecords = aepDropped, Failures = failures
            };
            Console.WriteLine("Captured {0} snapshots and {1} events. Settings={2}, logs={3}/{4}, IPC={5}/{6}.",
                scene.Frames.Count, scene.Events.Count, settingsStatus, logStatus, olderLogStatus, initialIpc, finalIpc);
        }

        static string Hex(int value) { return unchecked((uint)value).ToString("X8", CultureInfo.InvariantCulture); }
        static string Hex(uint value) { return value.ToString("X8", CultureInfo.InvariantCulture); }
        static string Utc() { return DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture); }

        void Sample(SwitchStatus status)
        {
            var frame = new Frame { TriggerPower = status == null ? null : MatchingPower(status) };
            if (enumerator != null)
            {
                for (int flow = 0; flow < 2; flow++) ReadFlow(frame, flow);
                foreach (LookupRequest request in requests.ToArray()) ReadLookup(frame, request);
            }
            frame.UsbPresent = ReadUsb(frame.Errors);
            lock (gate)
            {
                if (frame.UsbPresent != null && lastUsb != null)
                {
                    foreach (string id in frame.UsbPresent.Except(lastUsb)) Emit(new Signal { Kind = "UsbInserted", Id = id, Status = "PresentDevnodeDiff" });
                    foreach (string id in lastUsb.Except(frame.UsbPresent)) Emit(new Signal { Kind = "UsbRemoved", Id = id, Status = "PresentDevnodeDiff" });
                }
                lastUsb = frame.UsbPresent;
                frame.AepStatus = aepStatus;
                frame.Aep.AddRange(aep.Values);
                frame.MonoMs = clock.ElapsedMilliseconds;
                frame.UtcIso = Utc();
                frame.Sequence = ++sequence;
                scene.Frames.Add(frame);
            }
        }

        void Emit(Signal signal)
        {
            lock (gate)
            {
                if (closing) return;
                if (scene.Events.Count >= EventLimit) { dropped++; return; }
                signal.MonoMs = clock.ElapsedMilliseconds;
                signal.UtcIso = Utc();
                signal.Sequence = ++sequence;
                scene.Events.Add(signal);
            }
        }

        void ReadFlow(Frame frame, int flow)
        {
            IMMDeviceCollection collection = null;
            try
            {
                Check(enumerator.EnumAudioEndpoints(flow, 0x0f, out collection));
                uint count;
                Check(collection.GetCount(out count));
                bool complete = true;
                for (uint index = 0; index < count; index++)
                {
                    IMMDevice device = null;
                    try
                    {
                        Check(collection.Item(index, out device));
                        frame.Endpoints.Add(ReadEndpoint(device, flow));
                    }
                    catch (Exception error) { complete = false; frame.Errors.Add("Endpoint/" + flow + "/" + Hex(error.HResult)); }
                    finally { Release(device); }
                }
                frame.AudioComplete[flow] = complete;
            }
            catch (Exception error) { frame.Errors.Add("Enumerate/" + flow + "/" + Hex(error.HResult)); }
            finally { Release(collection); }
            for (int role = 0; role < 3; role++)
            {
                IMMDevice device = null;
                var value = new DefaultFact { Role = role, Flow = flow };
                try
                {
                    int hr = enumerator.GetDefaultAudioEndpoint(flow, role, out device);
                    if (hr != Missing)
                    {
                        Check(hr);
                        string raw;
                        Check(device.GetId(out raw));
                        value.Id = aliases.Id("endpoint", raw);
                    }
                }
                catch (Exception error) { frame.Errors.Add("Default/" + flow + "/" + role + "/" + Hex(error.HResult)); }
                finally { Release(device); }
                frame.Defaults.Add(value);
            }
        }

        EndpointFact ReadEndpoint(IMMDevice device, int flow)
        {
            string raw;
            uint state;
            Check(device.GetId(out raw));
            Check(device.GetState(out state));
            var endpoint = new EndpointFact { Id = aliases.Id("endpoint", raw), Flow = flow, State = state, StableStatus = "StoreUnavailable" };
            IPropertyStore store = null;
            string instance = null, container = null;
            try
            {
                int hr = device.OpenPropertyStore(0, out store);
                if (hr < 0) endpoint.Errors.Add("Store/" + Hex(hr));
                else
                {
                    string ignored;
                    string stable = Value(store, BaseProperty, 12, 31, out endpoint.StableStatus) as string;
                    endpoint.StableId = aliases.Id("stable", stable);
                    if (stable != null && endpoint.State == 1 && requests.Any(request => request.Kind == "EndpointId" && DeviceIdentity.Same(request.Raw, raw)) &&
                        !requests.Any(request => request.Kind == "StableId" && string.Equals(request.Raw, stable, StringComparison.Ordinal)) &&
                        requests.Count < 16) requests.Add(new LookupRequest { Raw = stable, Kind = "StableId" });
                    instance = Value(store, "78c34fc8-104a-4aca-9ea4-524d52996e57", 256, 31, out ignored) as string;
                    NoteProperty(endpoint, "Instance", ignored);
                    container = Convert.ToString(Value(store, "8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c", 2, 72, out ignored), CultureInfo.InvariantCulture);
                    if (container == "") container = null;
                    NoteProperty(endpoint, "Container", ignored);
                    endpoint.ContainerSource = container == null ? null : "EndpointStore";
                    endpoint.FormFactor = Value(store, BaseProperty, 0, 19, out ignored) as uint?;
                    NoteProperty(endpoint, "FormFactor", ignored);
                    endpoint.NameTag = aliases.Id("name", Value(store, "a45c254e-df1c-4efd-8020-67d146a850e0", 14, 31, out ignored) as string);
                    NoteProperty(endpoint, "FriendlyName", ignored);
                    endpoint.Association = Terminal(Value(store, BaseProperty, 2, 31, out ignored) as string);
                    NoteProperty(endpoint, "Association", ignored);
                    endpoint.JackSubType = Terminal(Value(store, BaseProperty, 8, 31, out ignored) as string);
                    NoteProperty(endpoint, "JackSubType", ignored);
                }
            }
            finally { Release(store); }
            endpoint.Instance = aliases.Id("instance", instance);
            ReadAncestors(endpoint, instance ?? (@"SWD\MMDEVAPI\" + raw), ref container);
            endpoint.Container = aliases.Container(container);
            endpoint.BaseContainer = endpoint.Container == null ? (bool?)null : !DeviceIdentity.ValidContainer(endpoint.Container);
            Decorate(endpoint);
            return endpoint;
        }

        static void NoteProperty(EndpointFact endpoint, string name, string status)
        {
            if (status != "Available" && status != "Empty") endpoint.Errors.Add(name + "/" + status);
        }

        static object Value(IPropertyStore store, string format, uint property, ushort expected, out string status)
        {
            var key = new PropertyKey(new Guid(format), property);
            PropVariant value;
            int hr = store.GetValue(ref key, out value);
            try
            {
                if (hr < 0) { status = "Error/" + Hex(hr); return null; }
                if (value.Type == 0) { status = "Empty"; return null; }
                if (value.Type != expected) { status = "UnexpectedVT/" + value.Type; return null; }
                if (value.Type == 19) { status = "Available"; return value.UnsignedValue; }
                if (value.Pointer == IntPtr.Zero) { status = "NullPointer"; return null; }
                status = "Available";
                if (value.Type == 72) return (Guid)Marshal.PtrToStructure(value.Pointer, typeof(Guid));
                string text = Marshal.PtrToStringUni(value.Pointer);
                if (string.IsNullOrEmpty(text)) status = "Empty";
                return text;
            }
            finally { PropVariantClear(ref value); }
        }

        static string Terminal(string raw)
        {
            Guid id;
            if (!Guid.TryParse(raw, out id)) return null;
            string guid = id.ToString();
            return guid == HeadphoneTerminal || guid == HeadsetTerminal || guid == SpeakerTerminal || guid == MicrophoneTerminal ? guid : null;
        }

        void Decorate(EndpointFact endpoint)
        {
            string terminal = endpoint.JackSubType ?? endpoint.Association;
            bool headphone = terminal == HeadphoneTerminal || terminal == HeadsetTerminal;
            endpoint.DescriptionRole = headphone ? "HeadphoneTerminal" :
                terminal == SpeakerTerminal ? "SpeakerTerminal" : terminal == MicrophoneTerminal ? "MicrophoneTerminal" : null;
            if (headphone) endpoint.HeadphoneEvidence = "KsTerminal";
            else if (endpoint.FormFactor == 3 || endpoint.FormFactor == 5) endpoint.HeadphoneEvidence = "FormFactor";
            if (endpoint.Transport == "HDAudio" && (headphone || endpoint.FormFactor == 3 || endpoint.FormFactor == 5))
            {
                endpoint.Transport = "Analog";
                if (endpoint.JackSubType == HeadphoneTerminal || endpoint.JackSubType == HeadsetTerminal)
                    jackKinds[endpoint.Id] = "AnalogHeadphoneSubtype";
                string evidence;
                if (jackKinds.TryGetValue(endpoint.Id, out evidence)) endpoint.DedicatedJackEvidence = evidence;
            }
            if (endpoint.Transport != null && endpoint.DescriptionRole != null && endpoint.FormFactor.HasValue &&
                (endpoint.Transport != "Bluetooth" || endpoint.Profile != null))
            {
                endpoint.Feature = endpoint.Transport + "/" + endpoint.DescriptionRole + "/" + endpoint.FormFactor +
                    (endpoint.Profile == null ? "" : "/" + endpoint.Profile);
                endpoint.FeatureVerified = endpoint.ContainerSource == "EndpointStore";
            }
        }

        void ReadAncestors(EndpointFact endpoint, string lookup, ref string container)
        {
            endpoint.LookupInstance = aliases.Id("instance", lookup);
            uint node;
            uint code = CM_Locate_DevNodeW(out node, lookup, 0);
            if (code != 0) code = CM_Locate_DevNodeW(out node, lookup, 1);
            if (code != 0) { endpoint.Errors.Add("LocateInstance/" + Hex(code)); return; }
            var ancestors = new List<string>();
            for (int depth = 0; depth < 24; depth++)
            {
                var buffer = new StringBuilder(512);
                code = CM_Get_Device_IDW(node, buffer, buffer.Capacity, 0);
                if (code != 0) { endpoint.Errors.Add("AncestorId/" + Hex(code)); break; }
                string id = buffer.ToString().ToUpperInvariant();
                ancestors.Add(aliases.Id("instance", id));
                string transport = Bus(id);
                if (endpoint.Transport == null && transport != null)
                {
                    endpoint.Transport = transport;
                    if (container == null && (transport == "USB" || transport == "Bluetooth" || transport == "BluetoothLE"))
                    {
                        var key = new PropertyKey(new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);
                        uint type, size = 16;
                        var data = new byte[16];
                        if (CM_Get_DevNode_PropertyW(node, ref key, out type, data, ref size, 0) == 0 && type == 13 && size == 16)
                        {
                            container = new Guid(data).ToString();
                            endpoint.ContainerSource = "BusDevnode";
                        }
                    }
                }
                if (endpoint.Transport == "USB" && endpoint.UsbAnchor == null && PhysicalUsb.IsMatch(id))
                    endpoint.UsbAnchor = aliases.Id("instance", id);
                if (endpoint.Transport == "Bluetooth" && endpoint.Profile == null) endpoint.Profile = Profile(id);
                uint parent;
                code = CM_Get_Parent(out parent, node, 0);
                if (code != 0)
                {
                    if (code != 0x0d) endpoint.Errors.Add("AncestorParent/" + Hex(code));
                    break;
                }
                if (depth == 23) endpoint.Errors.Add("AncestorDepthLimit");
                node = parent;
            }
            endpoint.Ancestors = ancestors.ToArray();
        }

        static string Bus(string id)
        {
            if (id.StartsWith(@"BTHHFENUM\") || id.StartsWith(@"BTHENUM\")) return "Bluetooth";
            if (id.StartsWith(@"BTHLEDEVICE\") || id.StartsWith(@"BTHLE\")) return "BluetoothLE";
            if (id.StartsWith(@"USB\VID_")) return "USB";
            if (id.StartsWith(@"HDAUDIO\") || id.StartsWith(@"INTELAUDIO\")) return "HDAudio";
            return null;
        }

        static string Profile(string id)
        {
            if (id.StartsWith(@"BTHHFENUM\") || id.StartsWith(@"BTHENUM\{0000111E-0000-1000-8000-00805F9B34FB}") ||
                id.StartsWith(@"BTHENUM\{00001108-0000-1000-8000-00805F9B34FB}")) return "HFP";
            if (id.StartsWith(@"BTHENUM\{0000110B-0000-1000-8000-00805F9B34FB}")) return "A2DP";
            return null;
        }

        string[] ReadUsb(List<string> errors)
        {
            const uint flags = 0x101;
            uint chars;
            uint code = CM_Get_Device_ID_List_SizeW(out chars, "USB", flags);
            if (code != 0 || chars > 512 * 1024 || chars == 0) { errors.Add("UsbSize/" + Hex(code)); return null; }
            var raw = new char[chars];
            code = CM_Get_Device_ID_ListW("USB", raw, chars, flags);
            if (code != 0) { errors.Add("UsbPresent/" + Hex(code)); return null; }
            return new string(raw).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.ToUpperInvariant()).Where(s => PhysicalUsb.IsMatch(s))
                .Select(s => aliases.Id("instance", s)).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToArray();
        }

        void ReadLookup(Frame frame, LookupRequest request)
        {
            var result = new LookupFact { Id = aliases.Id(request.Kind == "StableId" ? "stable" : "endpoint", request.Raw), Kind = request.Kind };
            IMMDevice device = null;
            try
            {
                int hr = enumerator.GetDevice(request.Raw, out device);
                if (hr == Missing) result.Result = "Missing";
                else
                {
                    Check(hr);
                    uint state;
                    Check(device.GetState(out state));
                    string resolved;
                    Check(device.GetId(out resolved));
                    result.Result = "Found";
                    result.State = state;
                    result.ResolvedId = aliases.Id("endpoint", resolved);
                }
            }
            catch (Exception error) { result.Result = "Error/" + Hex(error.HResult); }
            finally { Release(device); }
            frame.Lookups.Add(result);
        }

        void StartAep()
        {
            try
            {
                string query = "System.Devices.Aep.ProtocolId:=\"{" + BluetoothIdentity.Classic +
                    "}\" OR System.Devices.Aep.ProtocolId:=\"{" + BluetoothIdentity.LowEnergy + "}\"";
                watcher = DeviceInformation.CreateWatcher(query, new[] { Connected, Paired, Protocol, Container }, DeviceInformationKind.AssociationEndpoint);
                watcher.Added += (sender, value) => ReceiveAep("AepAdded", value.Id, value.Properties, sender.Status);
                watcher.Updated += (sender, value) => ReceiveAep("AepUpdated", value.Id, value.Properties, sender.Status);
                watcher.Removed += (sender, value) => ReceiveAep("AepRemoved", value.Id, value.Properties, sender.Status);
                watcher.EnumerationCompleted += (sender, value) => SetWatcher("AepEnumerationCompleted", sender.Status);
                watcher.Stopped += (sender, value) => SetWatcher("AepStopped", sender.Status);
                aepStatus = "Started";
                watcher.Start();
            }
            catch (Exception error) { aepStatus = "Failed"; failures.Add("AepStart/" + Hex(error.HResult)); }
        }

        void ReceiveAep(string kind, string raw, IReadOnlyDictionary<string, object> props, DeviceWatcherStatus status)
        {
            lock (gate)
            {
                if (closing) return;
                string id = aliases.Id("aep", raw);
                AepFact old;
                aep.TryGetValue(id, out old);
                var item = new AepFact
                {
                    Id = id, Container = old == null ? null : old.Container, Protocol = old == null ? null : old.Protocol,
                    Paired = old == null ? null : old.Paired, Connected = old == null ? null : old.Connected
                };
                object value;
                bool connectionProvided = props.TryGetValue(Connected, out value);
                if (connectionProvided) item.Connected = value as bool?;
                if (props.TryGetValue(Paired, out value)) item.Paired = value as bool?;
                if (props.TryGetValue(Protocol, out value)) item.Protocol = SafeProtocol(value);
                if (props.TryGetValue(Container, out value)) item.Container = aliases.Container(GuidText(value));
                if (kind == "AepRemoved") aep.Remove(id);
                else if (old != null || aep.Count < 256) aep[id] = item;
                else { aepDropped++; return; }
                bool edge = kind == "AepUpdated" && aepStatus == "EnumerationCompleted" && connectionProvided &&
                    old != null && old.Connected == false && item.Connected == true;
                Emit(new Signal { Kind = kind, Id = id, Container = item.Container, Protocol = item.Protocol,
                    Status = edge ? "ConnectedTransition" : status.ToString(), Connected = item.Connected });
            }
        }

        void SetWatcher(string kind, DeviceWatcherStatus status)
        {
            lock (gate)
            {
                if (closing) return;
                aepStatus = status.ToString();
                Emit(new Signal { Kind = kind, Status = aepStatus });
            }
        }

        void StopAep()
        {
            try
            {
                if (watcher != null && (watcher.Status == DeviceWatcherStatus.Started ||
                    watcher.Status == DeviceWatcherStatus.EnumerationCompleted)) watcher.Stop();
            }
            catch (Exception error) { failures.Add("AepStop/" + Hex(error.HResult)); }
        }

        void StartPower()
        {
            try { SystemEvents.PowerModeChanged += PowerChanged; powerStatus = "Registered"; }
            catch (Exception error) { powerStatus = "Unavailable"; failures.Add("PowerSubscribe/" + Hex(error.HResult)); }
        }

        void StopPower()
        {
            if (powerStatus == "Registered")
                try { SystemEvents.PowerModeChanged -= PowerChanged; }
                catch (Exception error) { failures.Add("PowerUnsubscribe/" + Hex(error.HResult)); }
        }

        void PowerChanged(object sender, PowerModeChangedEventArgs args)
        {
            lock (gate)
            {
                if (args.Mode == PowerModes.Resume) lastUsb = null;
                Emit(new Signal { Kind = "Power", Status = args.Mode.ToString() });
            }
        }

        Settings ReadSettings()
        {
            string[] paths = { Path.Combine(DataFolder("AudioFollow"), "settings.json"), Path.Combine(DataFolder("BarracudaSwitch"), "settings.json") };
            for (int index = 0; index < paths.Length; index++)
            {
                try
                {
                    using (var stream = new FileStream(paths[index], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        if (stream.Length > 256 * 1024) { settingsStatus = "TooLarge"; return null; }
                        using (var reader = new StreamReader(stream, Encoding.UTF8))
                        {
                            var data = new char[256 * 1024 + 1];
                            int count = reader.ReadBlock(data, 0, data.Length);
                            if (count == data.Length) { settingsStatus = "TooLarge"; return null; }
                            Settings value = Program.Serializer.Deserialize<Settings>(new string(data, 0, count));
                            settingsStatus = value == null ? "Invalid" : index == 0 ? "Available" : "LegacyAvailable";
                            return value;
                        }
                    }
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                catch (Exception error) { settingsStatus = "Error/" + Hex(error.HResult); return null; }
            }
            settingsStatus = "Missing";
            return null;
        }

        static bool TrayPresent()
        {
            Process[] processes = Process.GetProcessesByName("AudioFollow");
            try { return processes.Length > 0; }
            finally { foreach (Process process in processes) process.Dispose(); }
        }

        static SwitchStatus ReadStatus(out string availability)
        {
            string raw = SendStatus();
            if (raw == null)
            {
                availability = TrayPresent() ? "TrayFoundIpcUnavailable" : "NoTray";
                return null;
            }
            try
            {
                SwitchStatus status = Program.Serializer.Deserialize<SwitchStatus>(raw);
                availability = status == null ? "Invalid" : "Available";
                return status;
            }
            catch (Exception error) { availability = "Invalid/" + Hex(error.HResult); return null; }
        }

        static string SendStatus()
        {
            try
            {
                string pipeName;
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent()) pipeName = "AudioFollow." + identity.User.Value;
                using (var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
                {
                    pipe.Connect(750);
                    using (var reader = new StreamReader(pipe))
                    using (var writer = new StreamWriter(pipe) { AutoFlush = true })
                    {
                        writer.WriteLine("status");
                        var reply = reader.ReadLineAsync();
                        return reply.Wait(2500) ? reply.Result : null;
                    }
                }
            }
            catch (Exception) { return null; }
        }

        void ReadConfiguration(Settings settings, SwitchStatus tray)
        {
            if (settings != null)
            {
                RouteTargets connected = settings.Connected, disconnected = settings.Disconnected;
                scene.Saved = Saved("ConnectedOutput", 0, connected == null ? null : connected.Output, settings.HeadsetEndpointId);
                scene.OtherTargets = new[] {
                    Saved("DisconnectedOutput", 0, disconnected == null ? null : disconnected.Output, settings.MonitorEndpointId),
                    Saved("ConnectedInput", 1, connected == null ? null : connected.Microphone, settings.HeadsetMicrophoneId),
                    Saved("DisconnectedInput", 1, disconnected == null ? null : disconnected.Microphone, settings.FallbackMicrophoneId),
                    Saved("ReferenceOutput", 0, null, settings.ReferenceEndpointId)
                }.Where(target => target != null).ToArray();
                scene.Manual = connected != null || disconnected != null || (scene.Saved != null && scene.Saved.Id != null) ||
                    scene.OtherTargets.Any(target => target.Id != null) || settings.Trigger != null;
            }
            TriggerSettings trigger = settings == null ? null : settings.Trigger;
            if (trigger == null && tray != null) trigger = tray.Trigger;
            scene.Trigger = SafeTrigger(trigger);
            if (scene.Trigger != null) scene.Trigger.Power = MatchingPower(tray) ?? "Unknown";
        }

        Selection Saved(string slot, int flow, EndpointTarget target, string legacyId)
        {
            string id = target == null ? legacyId : target.EndpointId;
            if (target == null && string.IsNullOrEmpty(id)) return null;
            if (!string.IsNullOrEmpty(id) && !requests.Any(request => DeviceIdentity.Same(request.Raw, id)))
                requests.Add(new LookupRequest { Raw = id, Kind = "EndpointId" });
            return new Selection { Slot = slot, Flow = flow, Id = aliases.Id("endpoint", id), KeepCurrent = target != null && target.KeepCurrent,
                NameTag = aliases.Id("name", target == null ? null : target.DisplayName) };
        }

        TriggerFact SafeTrigger(TriggerSettings trigger)
        {
            if (trigger == null || !Enum.IsDefined(typeof(TriggerKind), trigger.Kind)) return null;
            var result = new TriggerFact { Kind = trigger.Kind.ToString(), Container = aliases.Container(trigger.ContainerId),
                Protocol = SafeProtocol(trigger.ProtocolId) };
            result.DeviceId = trigger.Kind == TriggerKind.Bluetooth ? aliases.Id("aep", trigger.DeviceId) :
                trigger.Kind == TriggerKind.UsbAudio && trigger.DeviceId != null && trigger.DeviceId.StartsWith("usb:", StringComparison.OrdinalIgnoreCase)
                    ? "usb:" + aliases.Container(trigger.DeviceId.Substring(4)) : aliases.Id("trigger", trigger.DeviceId);
            return result;
        }

        string MatchingPower(SwitchStatus status)
        {
            TriggerFact actual = status == null ? null : SafeTrigger(status.Trigger);
            TriggerFact saved = scene.Trigger;
            if (actual == null || saved == null || saved.Kind != "Hid" || actual.Kind != saved.Kind ||
                !DeviceIdentity.Same(actual.DeviceId, saved.DeviceId) || !DeviceIdentity.Same(actual.Container, saved.Container))
                return "Unknown";
            return status.Link == "Connected" || status.Link == "Disconnected" ? status.Link : "Unknown";
        }

        object SafeStatus(SwitchStatus status, string availability)
        {
            if (status == null) return new { Availability = availability, HidPower = "Unknown" };
            return new
            {
                Availability = availability,
                Mode = Allowed(status.Mode, "Automatic", "Headset", "Monitor", "Paused"),
                Link = Allowed(status.Link, "Connected", "Disconnected", "ReceiverMissing", "Unknown"),
                Stable = Allowed(status.StableLink, "Connected", "Disconnected", "ReceiverMissing", "Unknown"),
                ErrorPresent = !string.IsNullOrEmpty(status.Error), InputErrorPresent = !string.IsNullOrEmpty(status.MicrophoneError),
                HidPower = MatchingPower(status), Trigger = SafeTrigger(status.Trigger)
            };
        }

        void ReadHistory()
        {
            var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var saved = new HashSet<string>(requests.Where(request => request.Kind == "EndpointId").Select(request => aliases.Id("endpoint", request.Raw)));
            string mode = null;
            string path = Path.Combine(DataFolder("AudioFollow"), "switcher.log");
            olderLogStatus = ReadLog(path + ".1", tokens, saved, ref mode);
            logStatus = ReadLog(path, tokens, saved, ref mode);
            history.DistinctEndpointTokens = tokens.Count;
        }

        string ReadLog(string path, HashSet<string> tokens, HashSet<string> saved, ref string mode)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    if (stream.Length > 1024 * 1024) return "TooLarge";
                    string line;
                    int chars = 0;
                    while ((line = reader.ReadLine()) != null)
                    {
                        chars += line.Length + 1;
                        if (chars > 1024 * 1024 || line.Length > 16000) return "PartialLimit";
                        history.Lines++;
                        RecordHistory(line, tokens, saved, ref mode);
                    }
                }
                return "Available";
            }
            catch (FileNotFoundException) { return "Missing"; }
            catch (DirectoryNotFoundException) { return "Missing"; }
            catch (Exception error) { return "Error/" + Hex(error.HResult); }
        }

        void RecordHistory(string line, HashSet<string> tokens, HashSet<string> saved, ref string mode)
        {
            int space = line.IndexOf(' ');
            if (space < 0) return;
            DateTimeOffset timestamp;
            if (DateTimeOffset.TryParseExact(line.Substring(0, space), "o", CultureInfo.InvariantCulture, DateTimeStyles.None, out timestamp))
            {
                string value = timestamp.UtcDateTime.ToString("o", CultureInfo.InvariantCulture);
                if (history.FirstUtc == null) history.FirstUtc = value;
                history.LastUtc = value;
            }
            string entry = line.Substring(space + 1);
            if (entry.StartsWith("ERROR ", StringComparison.Ordinal)) history.Error++;
            if (entry.StartsWith("SETTINGS invalid", StringComparison.Ordinal)) history.SettingsInvalid++;
            if (entry.StartsWith("RESUME ", StringComparison.Ordinal) || entry.StartsWith("POWER Resume", StringComparison.Ordinal)) history.ResumeTagged++;
            if (entry.Contains("指定的声音输出不可用")) history.OutputUnavailable++;
            if (entry.Contains("目标麦克风不可用")) history.InputUnavailable++;
            if (entry.Contains("切换失败"))
            {
                int marker = entry.IndexOf("micFollow=", StringComparison.Ordinal);
                if (marker >= 0)
                {
                    string[] fields = entry.Substring(marker).Split('|');
                    if (fields.Length > 1 && fields[1].Contains("切换失败")) history.OutputSwitchFailure++;
                    if (fields.Length > 2 && fields[2].Contains("切换失败")) history.InputSwitchFailure++;
                }
            }
            int delimiter = entry.IndexOf(" | ", StringComparison.Ordinal);
            string candidate = delimiter > 0 ? Allowed(entry.Substring(0, delimiter), "Automatic", "Headset", "Monitor", "Paused") : null;
            if (candidate != null && candidate != mode)
            {
                if (mode != null) history.ModeTransitions++;
                mode = candidate;
            }
            bool matched = false;
            foreach (Match match in EndpointPattern.Matches(entry))
            {
                string token = aliases.Id("endpoint", match.Value);
                tokens.Add(token);
                matched |= saved.Contains(token);
            }
            if (matched) history.SavedEndpointTokenLines++;
        }

        static string Allowed(string value, params string[] choices) { return choices.Contains(value, StringComparer.Ordinal) ? value : null; }
        static string DataFolder(string name) { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), name); }
        static string GuidText(object value) { return value is Guid ? ((Guid)value).ToString() : value as string; }
        static string SafeProtocol(object value)
        {
            Guid id;
            if (!Guid.TryParse(GuidText(value), out id)) return null;
            string text = id.ToString();
            return BluetoothIdentity.AudioProtocol(text) ? text : null;
        }

        static void Check(int hr) { Marshal.ThrowExceptionForHR(hr); }
        static void Release(object value) { if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }

        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        sealed class Notification : IMMNotificationClient
        {
            readonly Capture capture;
            public Notification(Capture capture) { this.capture = capture; }

            int Notify(string kind, string raw, uint? state = null, int? flow = null, int? role = null, string status = null)
            {
                capture.Emit(new Signal { Kind = kind, Id = capture.aliases.Id("endpoint", raw), State = state, Flow = flow, Role = role, Status = status });
                return 0;
            }

            public int OnDeviceStateChanged(string id, uint state) { return Notify("DeviceState", id, state); }
            public int OnDeviceAdded(string id) { return Notify("DeviceAdded", id); }
            public int OnDeviceRemoved(string id) { return Notify("DeviceRemoved", id); }
            public int OnDefaultDeviceChanged(int flow, int role, string id) { return Notify("DefaultChanged", id, null, flow, role); }
            public int OnPropertyValueChanged(string id, PropertyKey key)
            {
                string status = key.FormatId == new Guid(BaseProperty) ? "AudioEndpointProperty/" + key.PropertyId : null;
                return Notify("PropertyChanged", id, null, null, null, status);
            }
        }

        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant value);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
        [DllImport("cfgmgr32.dll")] static extern uint CM_Get_Parent(out uint parent, uint node, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_Device_IDW(uint node, StringBuilder buffer, int length, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key, out uint type, byte[] data, ref uint bytes, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint length, uint flags);

        public enum TriggerKind { Hid, UsbAudio, Bluetooth }

        public sealed class TriggerSettings
        {
            public TriggerKind Kind { get; set; }
            public string DeviceId { get; set; }
            public string ContainerId { get; set; }
            public string ProtocolId { get; set; }
        }

        public sealed class EndpointTarget
        {
            public string EndpointId { get; set; }
            public string DisplayName { get; set; }
            public bool KeepCurrent { get; set; }
        }

        public sealed class RouteTargets
        {
            public EndpointTarget Output { get; set; }
            public EndpointTarget Microphone { get; set; }
        }

        public sealed class Settings
        {
            public string HeadsetEndpointId { get; set; }
            public string MonitorEndpointId { get; set; }
            public string ReferenceEndpointId { get; set; }
            public string HeadsetMicrophoneId { get; set; }
            public string FallbackMicrophoneId { get; set; }
            public RouteTargets Connected { get; set; }
            public RouteTargets Disconnected { get; set; }
            public TriggerSettings Trigger { get; set; }
        }

        public sealed class SwitchStatus
        {
            public string Mode { get; set; }
            public string Link { get; set; }
            public string StableLink { get; set; }
            public string Error { get; set; }
            public string MicrophoneError { get; set; }
            public TriggerSettings Trigger { get; set; }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PropertyKey
        {
            public Guid FormatId;
            public uint PropertyId;
            public PropertyKey(Guid format, uint property) { FormatId = format; PropertyId = property; }
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        struct PropVariant
        {
            [FieldOffset(0)] public ushort Type;
            [FieldOffset(8)] public IntPtr Pointer;
            [FieldOffset(8)] public uint UnsignedValue;
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class MMDeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, uint stateMask, out IMMDeviceCollection collection);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
            [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, uint context, IntPtr parameters, out IntPtr instance);
            [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore properties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out uint state);
        }

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        }

        [ComVisible(true), Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMNotificationClient
        {
            [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, uint state);
            [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
            [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
            [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string id);
            [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, PropertyKey key);
        }
    }
}
