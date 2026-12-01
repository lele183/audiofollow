using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;

namespace AudioFollow
{
    internal sealed class HeadsetObservation
    {
        public Endpoint Output;
        public LinkState State;
        public bool SuggestionOnly;
        public bool Bluetooth;

        public string Key
        {
            get
            {
                if (DeviceIdentity.ValidContainer(Output.ContainerId) &&
                    (Bluetooth || Output.Transport == "USB"))
                    return "container:" + Output.ContainerId.Trim('{', '}').ToUpperInvariant();
                return !string.IsNullOrEmpty(Output.StableId) ? "stable:" + Output.StableId : "endpoint:" + Output.Id.ToUpperInvariant();
            }
        }
    }

    internal sealed class AutomaticHeadsetMonitor : IDisposable
    {
        readonly BluetoothSource bluetooth;
        readonly TriggerSession wireless;
        TriggerSettings receiver;
        AudioSnapshot lastOutput;
        long nextReceiverScan;

        public AutomaticHeadsetMonitor(Action changed)
        {
            bluetooth = new BluetoothSource(changed);
            wireless = new TriggerSession(settings => new HidTriggerDetector(settings));
        }

        public WaitHandle Ready { get { return wireless.Ready; } }

        public HeadsetObservation[] Read(AudioSnapshot output, AudioSnapshot capture, Endpoint preferred, long now)
        {
            if (output != lastOutput || now >= nextReceiverScan)
            {
                lastOutput = output;
                nextReceiverScan = now + 5000;
                TriggerSettings found = receiver;
                try
                {
                    if (output.Endpoints.Any(endpoint => endpoint.Active && IsSupportedReceiver(endpoint)))
                    {
                        var receivers = TriggerCatalog.HidDevices(output).Select(item => item.Settings)
                            .Where(item => DeviceIdentity.ValidContainer(item.ContainerId) &&
                                output.Endpoints.Any(endpoint => endpoint.Active && DeviceIdentity.Same(endpoint.ContainerId, item.ContainerId)))
                            .ToArray();
                        found = receivers.Length == 1 ? receivers[0] : null;
                    }
                    else found = null;
                }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
                if (found == null && receiver != null) wireless.Dispose();
                if (found != null && (receiver == null || !DeviceIdentity.Same(found.DeviceId, receiver.DeviceId)))
                    wireless.Replace(found);
                receiver = found;
            }
            if (receiver != null) wireless.Poll(output, capture, now);
            bluetooth.Poll();
            bool enumerated;
            string error;
            var bluetoothDevices = bluetooth.Snapshot(out enumerated, out error);
            return Observe(output, preferred, bluetoothDevices, enumerated && error == null,
                error == null, receiver == null ? null : receiver.ContainerId, wireless.Current.State);
        }

        public static HeadsetObservation[] Observe(AudioSnapshot output, Endpoint preferred, BluetoothRecord[] bluetooth,
            bool bluetoothEnumerated, bool bluetoothAvailable, string receiverContainer, LinkState wireless)
        {
            var observations = new List<HeadsetObservation>();
            foreach (Endpoint endpoint in output.Endpoints.Where(item => item.Flow == 0))
            {
                bool isPreferred = preferred != null && DeviceIdentity.Same(preferred.Id, endpoint.Id);
                bool headset = endpoint.FormFactor == 3 || endpoint.FormFactor == 5;
                bool isBluetooth = endpoint.Transport == "Bluetooth" || endpoint.Transport == "BluetoothLE";
                bool verifiedReceiver = DeviceIdentity.Same(endpoint.ContainerId, receiverContainer);
                bool receiver = verifiedReceiver || IsSupportedReceiver(endpoint);
                if ((!headset && !isPreferred && !receiver) || (isBluetooth && endpoint.HandsFree)) continue;
                if (!isBluetooth && endpoint.Transport != "USB" && endpoint.Transport != "Analog" && !isPreferred) continue;

                var observation = new HeadsetObservation { Output = endpoint, Bluetooth = isBluetooth };
                if (!endpoint.Active) observation.State = LinkState.Disconnected;
                else if (isBluetooth)
                {
                    string protocol = endpoint.Transport == "Bluetooth" ? BluetoothIdentity.Classic : BluetoothIdentity.LowEnergy;
                    var related = bluetooth.Where(record => DeviceIdentity.ValidContainer(endpoint.ContainerId) &&
                        DeviceIdentity.Same(record.ContainerId, endpoint.ContainerId) && DeviceIdentity.Same(record.ProtocolId, protocol)).ToArray();
                    observation.State = !bluetoothAvailable ? LinkState.Unknown
                        : related.Any(record => record.Connected == true) ? LinkState.Connected
                        : (bluetoothEnumerated || related.Length > 0) && related.All(record => record.Connected == false) ? LinkState.Disconnected : LinkState.Unknown;
                }
                else if (receiver) observation.State = verifiedReceiver ? wireless : LinkState.Unknown;
                else
                {
                    observation.State = LinkState.Connected;
                    observation.SuggestionOnly = endpoint.Transport == "USB" && !isPreferred;
                }
                observations.Add(observation);
            }
            return observations.ToArray();
        }

        static bool IsSupportedReceiver(Endpoint endpoint)
        {
            return endpoint.Transport == "USB" && endpoint.TransportInstanceId != null &&
                endpoint.TransportInstanceId.StartsWith(@"USB\VID_1532&PID_0552", StringComparison.OrdinalIgnoreCase);
        }

        public void Dispose()
        {
            wireless.Dispose();
            bluetooth.Dispose();
        }
    }

    internal sealed class AutomaticHeadsetRouting
    {
        sealed class Connection
        {
            public long Since;
            public long? MissingSince;
            public bool Ready;
        }

        readonly Dictionary<string, Connection> connections = new Dictionary<string, Connection>(StringComparer.Ordinal);
        string current;
        long? missingSince;

        public Endpoint Output { get; private set; }
        public LinkState State { get; private set; }

        public void Update(HeadsetObservation[] observed, Endpoint preferred, string defaultId,
            bool switchToNew, bool settling, long now)
        {
            var groups = observed.Where(item => !item.SuggestionOnly && item.State == LinkState.Connected)
                .GroupBy(item => item.Key, StringComparer.Ordinal)
                .Select(group => new { group.Key, Choice = ChooseOutput(group, preferred, defaultId) }).ToArray();
            var ready = groups.Where(group => group.Choice != null).ToDictionary(group => group.Key, group => group.Choice, StringComparer.Ordinal);
            foreach (string stale in connections.Keys.Where(key => !ready.ContainsKey(key)).ToArray())
            {
                Connection connection = connections[stale];
                if (!connection.MissingSince.HasValue) connection.MissingSince = now;
                if (now - connection.MissingSince.Value >= 1500) connections.Remove(stale);
            }
            var justConnected = new List<HeadsetObservation>();
            bool warmingUp = false;
            foreach (var pair in ready)
            {
                Connection connection;
                if (!connections.TryGetValue(pair.Key, out connection))
                    connections.Add(pair.Key, connection = new Connection { Since = now });
                if (connection.MissingSince.HasValue && !connection.Ready) connection.Since = now;
                connection.MissingSince = null;
                if (!connection.Ready && now - connection.Since >= 500)
                {
                    connection.Ready = true;
                    justConnected.Add(pair.Value);
                }
                warmingUp |= !connection.Ready;
            }

            var stable = ready.Where(pair => connections[pair.Key].Ready).Select(pair => pair.Value).ToArray();
            bool unknown = observed.Any(item => item.State == LinkState.Unknown && item.Key == current)
                || groups.Any(group => group.Choice == null && (current == null || group.Key == current))
                || (ready.Count == 0 && observed.Any(item => item.State == LinkState.Unknown));
            Output = null;
            State = LinkState.Unknown;
            if (settling || unknown) { missingSince = null; return; }

            HeadsetObservation selected = stable.FirstOrDefault(item => item.Key == current);
            if (selected != null)
            {
                if (switchToNew)
                    selected = Choose(justConnected.Where(item => item.Key != current), preferred, defaultId) ?? selected;
            }
            else
            {
                if (current != null)
                {
                    if (!missingSince.HasValue) missingSince = now;
                    if (now - missingSince.Value < 1500) return;
                }
                if (!warmingUp)
                {
                    selected = Choose(stable, preferred, defaultId);
                    if (selected == null && stable.Length != 0) return;
                }
            }
            if (selected != null)
            {
                missingSince = null;
                current = selected.Key;
                Output = selected.Output;
                State = LinkState.Connected;
            }
            else if (!warmingUp && ready.Count == 0)
            {
                if (!missingSince.HasValue) missingSince = now;
                if (now - missingSince.Value >= 1500)
                {
                    current = null;
                    State = LinkState.Disconnected;
                }
            }
            else if (current == null) missingSince = null;
        }

        public static Endpoint Suggest(HeadsetObservation[] observations, string defaultId)
        {
            var connected = observations.Where(item => item.State == LinkState.Connected).ToArray();
            var trusted = connected.Where(item => !item.SuggestionOnly).ToArray();
            var preferred = trusted.Length > 0 ? trusted : connected;
            var groups = preferred.GroupBy(item => item.Key, StringComparer.Ordinal)
                .Select(group => ChooseOutput(group, null, defaultId)).ToArray();
            if (groups.Any(item => item == null)) return null;
            var selected = Choose(groups, null, defaultId);
            return selected == null ? null : selected.Output;
        }

        public static Endpoint SuggestSpeaker(AudioSnapshot output, HeadsetObservation[] observations, string previousId = null)
        {
            var available = output.Endpoints.Where(endpoint => endpoint.Active &&
                (endpoint.FormFactor == 1 || endpoint.FormFactor == 9) && endpoint.Transport != "USB" &&
                endpoint.Transport != "Bluetooth" && endpoint.Transport != "BluetoothLE" &&
                !observations.Any(item => DeviceIdentity.Same(item.Output.Id, endpoint.Id))).ToArray();
            return available.FirstOrDefault(endpoint => DeviceIdentity.Same(endpoint.Id, output.Defaults[1])) ??
                available.FirstOrDefault(endpoint => DeviceIdentity.Same(endpoint.Id, previousId)) ??
                (available.Length == 1 ? available[0] : null);
        }

        static HeadsetObservation ChooseOutput(IEnumerable<HeadsetObservation> values, Endpoint preferred, string defaultId)
        {
            var choices = values.ToArray();
            return choices.FirstOrDefault(item => preferred != null && DeviceIdentity.Same(item.Output.Id, preferred.Id))
                ?? choices.FirstOrDefault(item => DeviceIdentity.Same(item.Output.Id, defaultId))
                ?? (choices.Length == 1 ? choices[0] : null);
        }

        static HeadsetObservation Choose(IEnumerable<HeadsetObservation> values, Endpoint preferred, string defaultId)
        {
            var choices = values.ToArray();
            var selected = choices.FirstOrDefault(item => preferred != null && DeviceIdentity.Same(item.Output.Id, preferred.Id));
            if (selected != null) return selected;
            var wireless = choices.Where(item => item.Bluetooth).ToArray();
            return ChooseOutput(wireless.Length > 0 ? wireless : choices, null, defaultId);
        }
    }
}
