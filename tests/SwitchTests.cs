using System;
using System.Collections.Generic;
using System.Linq;
using AudioFollow;

class SwitchTests
{
    static int passed;
    static void Check(bool value, string name)
    {
        if (!value) throw new Exception("FAIL " + name);
        passed++; Console.WriteLine("PASS " + name);
    }
    static byte[] Frame(byte family, params byte[] data)
    {
        var result = new byte[10 + data.Length];
        result[0] = 0x50; result[1] = 0x49; result[2] = family;
        result[8] = (byte)data.Length;
        Array.Copy(data, 0, result, 10, data.Length);
        return result;
    }
    static byte[] Report(params byte[][] frames)
    {
        int length = frames.Sum(f => f.Length);
        var result = new byte[64]; result[0] = 1; result[1] = 0x80; result[2] = (byte)length;
        int offset = 3;
        foreach (byte[] frame in frames) { Array.Copy(frame, 0, result, offset, frame.Length); offset += frame.Length; }
        return result;
    }
    static void ProtocolTests()
    {
        var observations = new List<LinkReading>();
        var protocol = new LinkProtocol { OnReading = observations.Add };
        byte[] query = protocol.NewQuery();
        Check(BitConverter.ToString(query) == "01-80-06-50-41-0E-01-01-E3", "only validated read-only E3 command is emitted");
        protocol.Feed(Report(Frame(0x0e, 0xe3, 1)));
        Check(observations.Count == 0, "E3 without a matched ACK cannot invent a startup state");
        protocol.Feed(Report(Frame(1, 0x0e, 0x82, 0), Frame(0x0e, 0xe3, 0)));
        Check(observations.Count == 0, "ACK from another sequence is ignored");
        protocol.Feed(Report(Frame(1, 0x0e, 0x81, 1), Frame(0x0e, 0xe3, 0)));
        Check(observations.Count == 0, "failed status query is not treated as disconnected");
        protocol.Feed(Report(Frame(1, 0x0e, 0x81, 0), Frame(0x0e, 0xe3, 1)));
        Check(observations.Count == 1 && observations[0].State == LinkState.Connected, "coalesced ACK and E3 response establish an active link");
        protocol.Feed(Report(Frame(8, 0x21, 2, 1, 0), Frame(8, 0x2a, 2, 1, 0)));
        Check(observations.Count == 1, "zero battery and removed charging cable do not mean headset off");
        protocol.Feed(Report(Frame(8, 0x20, 2, 1, 0)));
        Check(observations.Count == 2 && observations[1].State == LinkState.Disconnected, "passive power-off event establishes disconnection");
        protocol.Feed(Report(Frame(8, 0x20, 2, 1, 1)));
        Check(observations.Count == 3 && observations[2].State == LinkState.Connected, "passive power-on event establishes connection");
        byte[] shortPrefix = new byte[5]; shortPrefix[0] = 1; shortPrefix[1] = 0x80; shortPrefix[2] = 2; shortPrefix[3] = 0x50; shortPrefix[4] = 0;
        protocol.Feed(shortPrefix);
        Check(observations.Count == 3, "short non-E3 report cannot crash or create a state");
        byte[] transmission = Frame(8, 0x20, 2, 1, 0);
        protocol.Feed(Report(transmission));
        Check(observations.Count == 4 && observations[3].State == LinkState.Disconnected, "fresh header replaces stale prefix and emits a complete event");
        protocol.Feed(Report(Frame(8, 0x20, 2, 1, 2)));
        Check(observations.Count == 4, "unknown link values are rejected");
        byte[] malformed = Report(Frame(8, 0x20, 2, 1, 0)); malformed[2] = 63;
        protocol.Feed(malformed);
        Check(observations.Count == 4, "truncated HID framing is rejected");
        byte[] media = new byte[64]; media[0] = 2; media[12] = 0x20; media[13] = 2; media[14] = 1; media[15] = 0;
        protocol.Feed(media);
        Check(observations.Count == 4, "consumer/media-key collection is not connection evidence");
        byte[] next = protocol.NewQuery();
        protocol.Feed(Report(Frame(1, 0x0e, (byte)(next[6] | 0x80), 0)));
        byte[] response = Frame(0x0e, 0xe3, 0);
        protocol.Feed(Report(response.Take(7).ToArray()));
        Check(observations.Count == 4, "partial response is buffered without changing state");
        protocol.Feed(Report(response.Skip(7).ToArray()));
        Check(observations.Count == 5 && observations[4].State == LinkState.Disconnected, "fragmented E3 response is reassembled");
        next = protocol.NewQuery();
        protocol.Feed(Report(Frame(1, 0x0e, (byte)(next[6] | 0x80), 0)));
        protocol.Reset();
        protocol.Feed(Report(Frame(0x0e, 0xe3, 1)));
        Check(observations.Count == 5, "reconnect discards a previous session ACK");
        next = protocol.NewQuery();
        protocol.Feed(Report(Frame(1, 0x0e, (byte)(next[6] | 0x80), 0), Frame(0x0e, 0xe3, 0)));
        Check(observations.Count == 6 && observations[5].State == LinkState.Disconnected, "headset can be verified off while USB receiver remains present");
    }
    static void RoutingTests()
    {
        Check(SwitchPlanner.Decide(SwitchMode.Automatic, LinkState.Connected, true) == Route.Headset, "automatic connected headset uses surround");
        Check(SwitchPlanner.Decide(SwitchMode.Automatic, LinkState.Disconnected, true) == Route.Monitor, "automatic disconnected headset uses monitor even while dongle endpoint is active");
        Check(SwitchPlanner.Decide(SwitchMode.Automatic, LinkState.ReceiverMissing, false) == Route.Monitor, "receiver unplug uses monitor");
        Check(SwitchPlanner.Decide(SwitchMode.Automatic, LinkState.Unknown, true) == Route.None, "unknown hardware state preserves current output");
        Check(SwitchPlanner.Decide(SwitchMode.Automatic, LinkState.Connected, false) == Route.Monitor, "missing physical playback endpoint does not route into surround");
        Check(SwitchPlanner.Decide(SwitchMode.Headset, LinkState.Disconnected, true) == Route.Headset, "manual fallback can select headset independently of detection");
        Check(SwitchPlanner.Decide(SwitchMode.Monitor, LinkState.Connected, true) == Route.Monitor, "manual monitor override persists until auto is resumed");
        Check(SwitchPlanner.Decide(SwitchMode.Paused, LinkState.Connected, true) == Route.None, "pause never switches outputs");
        var settings = new Settings();
        var snapshot = new AudioSnapshot();
        snapshot.Endpoints.Add(new Endpoint { Id = "old", Name = Settings.MonitorName, State = 8 });
        snapshot.Endpoints.Add(new Endpoint { Id = "active", Name = Settings.MonitorName, State = 1 });
        Check(settings.Resolve(snapshot, "monitor").Id == "active", "inactive duplicate display endpoint is not selected");
        snapshot.Endpoints.Add(new Endpoint { Id = "second", Name = Settings.MonitorName, State = 1 });
        Check(settings.Resolve(snapshot, "monitor") == null, "two active identical names require explicit selection");
        settings.MonitorEndpointId = "active";
        Check(settings.Resolve(snapshot, "monitor").Id == "active", "saved endpoint ID resolves duplicate names");
        settings.MonitorEndpointId = "old";
        Check(settings.Resolve(snapshot, "monitor") == null, "unavailable pinned endpoint does not silently select another device");
    }
    static void MicrophoneTests()
    {
        var settings = new Settings();
        var snapshot = new AudioSnapshot();
        snapshot.Endpoints.Add(new Endpoint { Id = "output-with-same-name", Name = Settings.HeadsetMicrophoneName, Flow = 0, State = 1 });
        snapshot.Endpoints.Add(new Endpoint { Id = "headset-mic", Name = Settings.HeadsetMicrophoneName, Flow = 1, State = 1 });
        snapshot.Endpoints.Add(new Endpoint { Id = "unplugged", Name = Settings.FallbackMicrophoneName, Flow = 1, State = 8 });
        Check(settings.ResolveMicrophone(snapshot, true).Id == "headset-mic", "microphone matching cannot select a playback endpoint with the same name");
        Check(settings.ResolveMicrophone(snapshot, false) == null, "unavailable fallback microphone is never selected");
        snapshot.Endpoints.Add(new Endpoint { Id = "desktop-mic", Name = Settings.FallbackMicrophoneName, Flow = 1, State = 1 });
        Check(settings.ResolveMicrophone(snapshot, false).Id == "desktop-mic", "unique active desktop microphone resolves despite an unplugged duplicate");
        snapshot.Endpoints.Add(new Endpoint { Id = "second-mic", Name = Settings.HeadsetMicrophoneName, Flow = 1, State = 1 });
        Check(settings.ResolveMicrophone(snapshot, true) == null, "duplicate active microphones require an explicit choice");
        settings.HeadsetMicrophoneId = "headset-mic";
        Check(settings.ResolveMicrophone(snapshot, true).Id == "headset-mic", "pinned microphone resolves duplicate names");
        settings.HeadsetMicrophoneId = "missing";
        Check(settings.ResolveMicrophone(snapshot, true) == null, "missing pinned microphone never falls back to another microphone");
        settings.HeadsetMicrophoneId = "output-with-same-name";
        Check(settings.ResolveMicrophone(snapshot, true) == null, "pinned playback ID cannot be selected as a microphone");
        settings.HeadsetEndpointId = "headset-mic";
        Check(settings.Resolve(snapshot, "headset") == null, "pinned microphone ID cannot be selected for playback");
        Settings legacy = Json.Decode<Settings>("{\"HeadsetEndpointId\":\"saved-output\",\"MonitorEndpointId\":\"saved-monitor\",\"ReferenceEndpointId\":\"saved-reference\"}");
        Check(legacy.SwitchMicrophone && legacy.HeadsetEndpointId == "saved-output" &&
            legacy.MonitorEndpointId == "saved-monitor" && legacy.ReferenceEndpointId == "saved-reference" &&
            legacy.HeadsetMicrophoneId == "" && legacy.FallbackMicrophoneId == "", "legacy settings preserve outputs and enable default microphone following");
        settings.SwitchMicrophone = false; settings.HeadsetMicrophoneId = "headset-mic"; settings.FallbackMicrophoneId = "desktop-mic";
        Settings restored = Json.Decode<Settings>(Json.Encode(settings));
        Check(!restored.SwitchMicrophone && restored.HeadsetMicrophoneId == "headset-mic" &&
            restored.FallbackMicrophoneId == "desktop-mic", "microphone preferences and disabled-follow setting survive serialization");
    }
    static int Main()
    {
        try { ProtocolTests(); RoutingTests(); MicrophoneTests(); TriggerTests(); MigrationTests(); IndependentRoutingTests(); AutomaticHeadsetTests(); DiagnosticTests(); Console.WriteLine("All " + passed + " checks passed."); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }

    sealed class FakeDetector : ITriggerDetector
    {
        public TriggerReading Reading = TriggerReading.Make(LinkState.Unknown, "enumerating", "a");
        public bool Disposed;
        public bool FailPoll;
        public TriggerReading Current { get { return Reading; } }
        public System.Threading.WaitHandle Ready { get { return null; } }
        public void Poll(AudioSnapshot output, AudioSnapshot input) { if (FailPoll) throw new Exception("read failed"); }
        public void Dispose() { Disposed = true; }
    }
    static void TriggerTests()
    {
        var first = new FakeDetector();
        var second = new FakeDetector();
        int created = 0;
        using (var session = new TriggerSession(delegate { return created++ == 0 ? first : second; }))
        {
            var selected = new TriggerSettings();
            session.Replace(selected); session.Poll(null, null, 0);
            Check(session.StableState == LinkState.Unknown, "initial enumeration preserves devices");
            first.Reading = TriggerReading.Make(LinkState.Connected, "connected", "a");
            session.Poll(null, null, 10); session.Poll(null, null, 509);
            Check(session.StableState == LinkState.Unknown && session.NextCheckMs(509) == 1, "connection waits for full 500ms");
            session.Poll(null, null, 510);
            Check(session.StableState == LinkState.Connected, "connection confirms after 500ms");
            first.Reading.State = LinkState.Disconnected; session.Poll(null, null, 600); session.Poll(null, null, 2099);
            Check(session.StableState == LinkState.Unknown, "disconnection waits for full 1500ms");
            first.Reading.State = LinkState.Connected; session.Poll(null, null, 2100); session.Poll(null, null, 2600);
            Check(session.StableState == LinkState.Connected, "short disconnect bounce cannot trigger fallback");
            first.Reading.State = LinkState.ReceiverMissing; session.Poll(null, null, 3000); session.Poll(null, null, 4500);
            Check(session.StableState == LinkState.ReceiverMissing, "receiver missing uses disconnect debounce");
            first.Reading.State = LinkState.Unknown; session.Poll(null, null, 4600);
            Check(session.StableState == LinkState.Unknown, "unknown immediately cancels confirmed state");
            first.Reading.State = LinkState.Connected; session.Poll(null, null, 4700);
            first.Reading.DeviceId = "different"; session.Poll(null, null, 5100); session.Poll(null, null, 5200);
            Check(session.StableState == LinkState.Unknown, "device identity change resets the debounce");
            session.Replace(selected);
            Check(first.Disposed && session.Generation == 2, "replacement disposes previous detector and advances generation");
            first.Reading = TriggerReading.Make(LinkState.Disconnected, "late callback", "a");
            session.Poll(null, null, 6000);
            Check(session.StableState == LinkState.Unknown && session.Current.Reason == "enumerating", "late old detector reading cannot enter new session");
            second.Reading.State = LinkState.Connected; session.Poll(null, null, 7000); session.Poll(null, null, 7500);
            Check(session.StableState == LinkState.Connected, "replacement must establish its own state");
            Check(SwitchPlanner.Decide(SwitchMode.Paused, session.StableState, true) == Route.None &&
                SwitchPlanner.Decide(SwitchMode.Monitor, session.StableState, true) == Route.Monitor, "manual and paused modes keep live detection without auto override");
        }
        Check(second.Disposed, "session exit disposes active detector");
        var retry = new FakeDetector { Reading = TriggerReading.Make(LinkState.Connected, "connected", "retry") };
        int attempts = 0;
        using (var session = new TriggerSession(delegate { if (attempts++ == 0) throw new Exception("open failed"); return retry; }))
        {
            try { session.Replace(new TriggerSettings()); } catch { }
            Check(!session.HasDetector && session.StableState == LinkState.Unknown, "factory failure leaves no active detector or stale confirmed state");
            session.Replace(new TriggerSettings()); session.Poll(null, null, 0); session.Poll(null, null, 500);
            Check(session.HasDetector && session.StableState == LinkState.Connected, "failed detector creation can be retried");
            retry.FailPoll = true;
            try { session.Poll(null, null, 600); } catch { }
            Check(session.StableState == LinkState.Unknown, "detector read exception clears pending and confirmed state");
        }
        string container = Guid.NewGuid().ToString(), other = Guid.NewGuid().ToString();
        var usb = new TriggerSettings { Kind = TriggerKind.UsbAudio, DeviceId = "usb:" + container, ContainerId = container };
        var playback = new AudioSnapshot(); var capture = new AudioSnapshot();
        var input = new Endpoint { Id = "input", Name = "same name", ContainerId = container, Transport = "USB", Flow = 1, State = 1 };
        capture.Endpoints.Add(input);
        Check(UsbAudioDetector.Observe(usb, playback, null).State == LinkState.Unknown, "partial USB enumeration cannot invent a disconnect");
        Check(UsbAudioDetector.Observe(usb, playback, capture).State == LinkState.Connected, "input-only USB device can trigger connection");
        input.State = 2;
        playback.Endpoints.Add(new Endpoint { Id = "other", Name = "same name", ContainerId = other, Transport = "USB", State = 1 });
        Check(UsbAudioDetector.Observe(usb, playback, capture).State == LinkState.Disconnected, "disabled selected endpoint cannot use a same-name device");
        playback.Endpoints.Add(new Endpoint { Id = "selected", Name = "same name", ContainerId = container, Transport = "USB", State = 1 });
        Check(UsbAudioDetector.Observe(usb, playback, capture).State == LinkState.Connected, "one available USB direction is sufficient");
        playback.Endpoints.Last().State = 8;
        Check(UsbAudioDetector.Observe(usb, playback, capture).State == LinkState.Disconnected, "all unavailable USB endpoints disconnect");
        playback.Endpoints.Clear(); capture.Endpoints.Clear();
        Check(UsbAudioDetector.Observe(usb, playback, capture).State == LinkState.Disconnected, "removed USB container disconnects");
        usb.ContainerId = "";
        Check(UsbAudioDetector.Observe(usb, playback, capture).State == LinkState.Unknown, "missing USB identity preserves devices");
        usb.ContainerId = container;
        input.State = 1; capture.Endpoints.Add(input);
        Check(TriggerCatalog.Recommend(usb, capture.Endpoints, 1) == input, "unique container association recommends microphone");
        capture.Endpoints.Add(new Endpoint { Id = "ambiguous", ContainerId = container, Flow = 1, State = 8 });
        Check(TriggerCatalog.Recommend(usb, capture.Endpoints, 1) == null, "multiple associated endpoints require explicit choice even if one is inactive");
        Check(TriggerCatalog.Recommend(new TriggerSettings(), capture.Endpoints, 1) == null, "names never establish an association");
        Check(TriggerCatalog.Usb(playback, capture).Length == 1, "USB candidates group playback and capture by container");

        var bt = new TriggerSettings { Kind = TriggerKind.Bluetooth, DeviceId = "bt-a", ProtocolId = BluetoothIdentity.Classic };
        Check(BluetoothIdentity.Observe(bt, "bt-a", bt.ProtocolId, false, true, true, null).State == LinkState.Disconnected, "paired Bluetooth device without connection is disconnected");
        Check(BluetoothIdentity.Observe(bt, "bt-a", bt.ProtocolId, true, true, true, null).State == LinkState.Connected, "Bluetooth actual connection property confirms selected identity");
        Check(BluetoothIdentity.Observe(bt, "bt-b", bt.ProtocolId, true, true, true, null).State == LinkState.Unknown, "another Bluetooth device cannot trigger selected device");
        Check(BluetoothIdentity.Observe(bt, "bt-a", BluetoothIdentity.LowEnergy, true, true, true, null).State == LinkState.Unknown, "companion LE connection cannot substitute for classic audio transport");
        Check(BluetoothIdentity.Observe(bt, "bt-a", bt.ProtocolId, null, false, false, null).State == LinkState.Unknown, "Bluetooth startup enumeration preserves current route");
        Check(BluetoothIdentity.Observe(bt, "bt-a", bt.ProtocolId, null, true, false, null).State == LinkState.Disconnected, "completed Bluetooth enumeration can confirm device absent");
        Check(BluetoothIdentity.Observe(bt, "bt-a", bt.ProtocolId, true, true, true, "watcher failed").State == LinkState.Unknown, "Bluetooth watcher failure never reuses cached connected state");
        Check(!BluetoothIdentity.CanList(BluetoothIdentity.LowEnergy, container, capture.Endpoints), "auxiliary BLE services are excluded from audio candidates");
        input.Transport = "BluetoothLE";
        Check(BluetoothIdentity.CanList(BluetoothIdentity.LowEnergy, container, capture.Endpoints), "LE candidate requires actual LE audio endpoint association");
    }
    static void MigrationTests()
    {
        var old = new Settings { HeadsetEndpointId = "pinned", SwitchMicrophone = false, FallbackMicrophoneId = "old-mic" };
        var playback = new AudioSnapshot(); var capture = new AudioSnapshot();
        Settings upgraded = old.Upgrade(playback, capture);
        Check(old.Trigger == null && upgraded.Trigger.Kind == TriggerKind.Hid && upgraded.Connected.Output.EndpointId == "pinned" &&
            upgraded.Disconnected.Microphone.EndpointId == "old-mic" && !upgraded.SwitchMicrophone, "legacy upgrade preserves pinned routes and disabled microphone flag without mutating source");
        Check(!upgraded.Connected.Output.KeepCurrent && upgraded.Connected.Output.Resolve(playback, 0) == null, "unavailable selected route is distinct from Keep");
        upgraded.Connected.Output = EndpointTarget.Keep();
        Settings restored = Json.Decode<Settings>(Json.Encode(upgraded));
        Check(restored.Connected.Output.KeepCurrent && restored.Trigger.Kind == TriggerKind.Hid, "new route actions and trigger serialize");
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AudioFollow-test-" + Guid.NewGuid().ToString("N") + ".json");
        string text = "{\"HeadsetEndpointId\":\"pinned\",\"SwitchMicrophone\":false}";
        try
        {
            System.IO.File.WriteAllText(path, text);
            Settings.PreserveLegacy(path);
            Check(System.IO.File.ReadAllText(path + ".pre-v1.3.bak") == text && System.IO.File.ReadAllText(path) == text, "first upgraded save preserves exact original bytes without changing current file");
            System.IO.File.WriteAllText(path, "{}"); Settings.PreserveLegacy(path);
            Check(System.IO.File.ReadAllText(path + ".pre-v1.3.bak") == text, "later saves never overwrite original migration backup");
        }
        finally { System.IO.File.Delete(path); System.IO.File.Delete(path + ".pre-v1.3.bak"); }
        capture.Endpoints.Add(new Endpoint { Id = "legacy-mic", Name = Settings.HeadsetMicrophoneName, State = 1, Flow = 1 });
        upgraded = new Settings().Upgrade(playback, capture);
        Check(upgraded.Connected.Microphone.EndpointId == "legacy-mic", "legacy unique name resolves once into fixed identity");
        capture.Endpoints.Add(new Endpoint { Id = "new-same-name", Name = Settings.HeadsetMicrophoneName, State = 1, Flow = 1 });
        capture.Endpoints.RemoveAt(0);
        Check(upgraded.ResolveMicrophone(capture, true) == null, "identity change cannot silently substitute same-name device");
    }
    static void IndependentRoutingTests()
    {
        var output = new AudioSnapshot(); var input = new AudioSnapshot();
        output.Defaults = new[] { "old", "old", "old" }; input.Defaults = new[] { "old-input", "old-input", "old-input" };
        output.Endpoints.Add(new Endpoint { Id = "speaker", Flow = 0, State = 1 });
        input.Endpoints.Add(new Endpoint { Id = "mic", Flow = 1, State = 1 });
        var outputTarget = new EndpointTarget { EndpointId = "speaker" };
        var inputTarget = new EndpointTarget { EndpointId = "mic" };
        DirectionResult result = RouteApplier.Apply(outputTarget, output, 0, delegate { throw new Exception("output failed"); }, delegate { return output; });
        DirectionResult microphone = RouteApplier.Apply(inputTarget, input, 1, delegate(string id) { input.Defaults = Enumerable.Repeat(id, 3).ToArray(); }, delegate { return input; });
        Check(result.Error != null && microphone.Changed && microphone.Error == null, "output switch failure does not block microphone");
        input.Defaults = new[] { "old-input", "old-input", "old-input" };
        microphone = RouteApplier.Apply(inputTarget, input, 1, delegate { throw new Exception("input failed"); }, delegate { return input; });
        result = RouteApplier.Apply(outputTarget, output, 0, delegate(string id) { output.Defaults = Enumerable.Repeat(id, 3).ToArray(); }, delegate { return output; });
        Check(result.Changed && microphone.Error != null, "microphone failure does not block output");
        bool called = false;
        result = RouteApplier.Apply(EndpointTarget.Keep(), output, 0, delegate { called = true; }, delegate { return output; });
        Check(!called && result.Error == null && !result.Changed, "Keep explicitly skips setters and has no unavailable error");
        output.Endpoints.Clear();
        result = RouteApplier.Apply(outputTarget, output, 0, delegate { called = true; }, delegate { return output; });
        Check(!called && result.Error != null, "missing target preserves actual defaults and reports error");
        output.Endpoints.Add(new Endpoint { Id = "speaker", Flow = 0, State = 1 });
        output.Defaults = new[] { "old", "old", "old" };
        result = RouteApplier.Apply(outputTarget, output, 0, delegate(string id) { output.Defaults = Enumerable.Repeat(id, 3).ToArray(); }, delegate { return output; });
        Check(result.Changed && result.Error == null, "late arriving target becomes routable without trigger transition");
        output.Defaults = new[] { "speaker", "speaker", "other" };
        result = RouteApplier.Apply(outputTarget, output, 0, delegate { }, delegate { return output; });
        Check(result.Error != null, "readback disagreement is reported per direction");
    }

    static void AutomaticHeadsetTests()
    {
        var usb = new Endpoint { Id = "usb", State = 1, FormFactor = 5, Transport = "USB",
            ContainerId = "7c3083f3-1035-4d6e-91e8-fcd88af40ca8" };
        var wired = new Endpoint { Id = "wired", State = 1, FormFactor = 3, Transport = "Analog" };
        var wireless = new Endpoint { Id = "wireless", State = 1, FormFactor = 3, Transport = "Bluetooth",
            ContainerId = "f3b2988f-d072-4043-a61c-454360f0a49e" };
        var speaker = new Endpoint { Id = "speaker", State = 1, FormFactor = 1, Transport = "Analog" };
        var callOutput = new Endpoint { Id = "handsfree", State = 1, FormFactor = 5, Transport = "Bluetooth",
            ContainerId = wireless.ContainerId, HandsFree = true };
        var output = new AudioSnapshot { Endpoints = new List<Endpoint> { usb, wired, wireless, speaker, callOutput },
            Defaults = new[] { speaker.Id, speaker.Id, speaker.Id } };
        var paired = new BluetoothRecord { ContainerId = wireless.ContainerId, ProtocolId = BluetoothIdentity.Classic, Connected = false };
        var headsets = AutomaticHeadsetMonitor.Observe(output, null, new[] { paired }, true, true, null, LinkState.Unknown);
        Check(headsets.Single(item => item.Output == usb).SuggestionOnly, "unconfirmed USB headset can be recommended without assuming a live wireless link");
        Check(!headsets.Any(item => item.Output == callOutput || item.Output == speaker), "speaker and separately identified hands-free render are excluded from automatic selection");
        Check(headsets.Single(item => item.Output == wireless).State == LinkState.Disconnected, "paired Bluetooth headset must actually be connected");
        Check(AutomaticHeadsetRouting.Suggest(headsets, speaker.Id) == wired, "setup recommends a known connected headset before an unconfirmed USB headset");
        Check(AutomaticHeadsetRouting.SuggestSpeaker(output, headsets) == speaker, "setup suggests the current speaker as a fallback");

        paired.Connected = true;
        headsets = AutomaticHeadsetMonitor.Observe(output, null, new[] { paired }, true, true, null, LinkState.Unknown);
        Check(AutomaticHeadsetRouting.Suggest(headsets, speaker.Id) == wireless, "setup prefers the connected Bluetooth headset when wired and Bluetooth headsets are both available");
        output.Endpoints.Add(new Endpoint { Id = "display", State = 1, FormFactor = 9 });
        output.Defaults[1] = wireless.Id;
        Check(AutomaticHeadsetRouting.SuggestSpeaker(output, headsets, speaker.Id) == speaker,
            "setup remembers the original speaker when Windows defaults to the newly connected headset");
        Check(AutomaticHeadsetMonitor.Observe(output, usb, new[] { paired }, true, true, null, LinkState.Unknown)
            .Any(item => item.Output == usb && !item.SuggestionOnly), "an explicitly chosen USB headset participates in automatic routing");
        Check(AutomaticHeadsetMonitor.Observe(output, usb, new[] { paired }, true, true, usb.ContainerId, LinkState.Disconnected)
            .Single(item => item.Output == usb).State == LinkState.Disconnected, "supported wireless receiver must report the headset on before automatic routing");
        usb.TransportInstanceId = @"USB\VID_1532&PID_0552&MI_00";
        Check(AutomaticHeadsetMonitor.Observe(output, usb, new[] { paired }, true, true, null, LinkState.Unknown)
            .Single(item => item.Output == usb).State == LinkState.Unknown, "known wireless receiver does not use USB presence when power status is unavailable");

        var routing = new AutomaticHeadsetRouting();
        var onlyWired = headsets.Where(item => item.Output == wired).ToArray();
        routing.Update(onlyWired, null, speaker.Id, false, false, 0);
        Check(routing.Output == null && routing.State == LinkState.Unknown, "a new headset is observed before any automatic change");
        routing.Update(onlyWired, null, speaker.Id, false, false, 500);
        Check(routing.Output == wired, "stable wired connection is selected automatically");
        routing.Update(headsets, null, wired.Id, false, false, 600);
        routing.Update(headsets, null, wired.Id, false, false, 1100);
        Check(routing.Output == wired, "a later Bluetooth connection leaves the current headset alone when switching is off");

        routing = new AutomaticHeadsetRouting();
        routing.Update(onlyWired, null, speaker.Id, true, false, 0);
        routing.Update(onlyWired, null, speaker.Id, true, false, 500);
        routing.Update(headsets, null, wired.Id, true, false, 600);
        routing.Update(headsets, null, wired.Id, true, false, 1100);
        Check(routing.Output == wireless, "a newly connected second headset takes over when the option is enabled");
        routing.Update(onlyWired, null, wireless.Id, true, false, 1200);
        Check(routing.State == LinkState.Unknown, "a brief dropout does not switch to the other headset");
        routing.Update(headsets, null, wireless.Id, true, false, 1250);
        Check(routing.Output == wireless, "a returning headset survives a brief dropout without another decision");
        routing.Update(onlyWired, null, wireless.Id, true, false, 1300);
        routing.Update(onlyWired, null, wireless.Id, true, false, 2800);
        Check(routing.Output == wired, "when the second headset disconnects the first still connected headset plays");
        routing.Update(new HeadsetObservation[0], null, wired.Id, true, false, 2900);
        Check(routing.State == LinkState.Unknown, "temporary headset loss does not send audio to speakers");
        routing.Update(new HeadsetObservation[0], null, wired.Id, true, false, 4400);
        Check(SwitchPlanner.Decide(SwitchMode.Automatic, routing.State, true) == Route.Monitor, "confirmed loss of the last headset uses the existing speaker fallback");
        routing.Update(new HeadsetObservation[0], null, speaker.Id, true, true, 4500);
        Check(routing.State == LinkState.Unknown, "startup and resume grace prevent acting on incomplete discovery");

        var original = new Endpoint { Id = "former", Name = "Same name", State = 4, StableId = "Original" };
        var replacement = new Endpoint { Id = "new", Name = original.Name, State = 1, StableId = "Original" };
        var wrong = new Endpoint { Id = "other", Name = original.Name, State = 1, StableId = "original" };
        var previous = EndpointTarget.For(original);
        output.Endpoints = new List<Endpoint> { original, replacement, wrong };
        Check(previous.Resolve(output, 0) == null && previous.Resolve(output, 0, true) == replacement, "stable endpoint recovery waits and compares the opaque ID exactly");
        output.Endpoints.Add(new Endpoint { Id = "duplicate", State = 2, StableId = original.StableId });
        Check(previous.Resolve(output, 0, true) == null, "recovery declines ambiguous stable identities even if only one alternative is active");
        output.Endpoints.RemoveAt(output.Endpoints.Count - 1);
        original.State = 8;
        Check(previous.Resolve(output, 0, true) == null, "an unplugged pinned endpoint is not rebound");
        original.State = 1;
        Check(previous.Resolve(output, 0, true) == original, "original active endpoint is preferred to the recovered identity");
    }

    static void DiagnosticTests()
    {
        Exception caught = null;
        try { throw new InvalidOperationException("line1\r\nline2", new ArgumentException("inner-bad")); }
        catch (Exception ex) { caught = ex; }
        string formatted = DiagnosticReport.FormatException(caught);
        Check(formatted.Contains("System.InvalidOperationException") && formatted.Contains("0x") &&
            formatted.Contains("ArgumentException") && formatted.Contains("Stack:") &&
            !formatted.Contains("\n") && !formatted.Contains("\r"),
            "formatted exception keeps type, hresult, inner exception, and single-line stack trace");

        var snap = new AudioSnapshot();
        snap.Endpoints.Add(new Endpoint { Id = "ep-active", Name = "Headset", Flow = 0, State = 1, StableId = "st-1" });
        snap.Endpoints.Add(new Endpoint { Id = "ep-disabled", Name = "Disabled", Flow = 0, State = 2 });
        snap.Endpoints.Add(new Endpoint { Id = "ep-unplugged", Name = "Unplugged", Flow = 0, State = 8 });
        snap.Endpoints.Add(new Endpoint { Id = "ep-gone", Name = "Gone", Flow = 0, State = 4, StableId = "st-recover" });
        snap.Endpoints.Add(new Endpoint { Id = "ep-new", Name = "Gone", Flow = 0, State = 1, StableId = "st-recover" });
        Check(DiagnosticReport.DescribeTarget(EndpointTarget.Keep(), snap, 0) == "KeepCurrent", "diagnostic describes keep-current target");
        Check(DiagnosticReport.DescribeTarget(new EndpointTarget { EndpointId = "ep-disabled" }, snap, 0) == "Disabled", "diagnostic identifies disabled target");
        Check(DiagnosticReport.DescribeTarget(new EndpointTarget { EndpointId = "ep-unplugged" }, snap, 0) == "Unplugged", "diagnostic identifies unplugged target");
        Check(DiagnosticReport.DescribeTarget(new EndpointTarget { EndpointId = "ep-gone", StableId = "st-recover" }, snap, 0) == "NotPresent(recoverableViaStableId)", "diagnostic identifies recoverable StableId target");
        Check(DiagnosticReport.DescribeTarget(new EndpointTarget { EndpointId = "ep-missing" }, snap, 0) == "Missing(noStableId)", "diagnostic identifies missing target without StableId");

        string epId = "{0.0.0.00000000}.{8dc8be16-d738-4b3a-bab8-078f82c1d6e8}";
        string stableId = "{0.0.0.00000000}.{001.{F34722A1-79A4-4179-9A2D-5C56CEE819FA}}";
        string containerId = "3fe43476-4a18-5228-a330-5080306ae4ee";
        string hidPath = @"\\?\hid#vid_1532&pid_0552&mi_03&col01#8&132b5ccb&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";
        var settings = new Settings {
            SchemaVersion = 3,
            Trigger = new TriggerSettings { Kind = TriggerKind.Hid, DeviceId = hidPath, ContainerId = containerId, DisplayName = "Barracuda X 2022" },
            Connected = new RouteTargets {
                Output = new EndpointTarget { EndpointId = epId, DisplayName = "扬声器 (Razer Barracuda X 2.4)", StableId = stableId },
                Microphone = EndpointTarget.Keep()
            },
            Disconnected = new RouteTargets { Output = EndpointTarget.Keep(), Microphone = EndpointTarget.Keep() }
        };
        var status = new SwitchStatus {
            ProcessId = 1234, Mode = "Automatic", Link = "Connected", StableLink = "Connected",
            Trigger = settings.Trigger, Message = "使用连接时设备组", Evidence = "HID E3 query (matched ACK)",
            DefaultIds = new[] { epId, epId, epId }, DefaultNames = new[] { "扬声器 (Razer Barracuda X 2.4)", "扬声器 (Razer Barracuda X 2.4)", "扬声器 (Razer Barracuda X 2.4)" },
            Endpoints = new[] {
                new Endpoint { Id = epId, Name = "扬声器 (Razer Barracuda X 2.4)", State = 1, Flow = 0, StableId = stableId, ContainerId = containerId, Transport = "USB", FormFactor = 5 },
                new Endpoint { Id = "{0.0.0.00000000}.{11111111-2222-3333-4444-555555555555}", Name = "旧未关联设备", State = 4, Flow = 0, ContainerId = "00000000-0000-0000-ffff-ffffffffffff" }
            },
            CaptureEndpoints = new Endpoint[0]
        };
        string[] logs = {
            "2026-12-01T18:00:00Z Automatic | Connected | " + epId + " | HID " + hidPath,
            @"2026-12-01T18:00:01Z ERROR at C:\Users\alice99\code\AudioFollow on MYWORKSTATION Bluetooth#Bluetoothaa:bb:cc:dd:ee:ff-11:22:33:44:55:66"
        };
        string report = DiagnosticReport.Build(status, settings, logs, true, "Windows 11 Test", "alice99", "MYWORKSTATION");
        Check(!report.Contains("8dc8be16-d738-4b3a-bab8-078f82c1d6e8") &&
            !report.Contains("F34722A1-79A4-4179-9A2D-5C56CEE819FA") &&
            !report.Contains("3fe43476-4a18-5228-a330-5080306ae4ee") &&
            !report.Contains("132b5ccb") &&
            !report.Contains("aa:bb:cc:dd:ee:ff") &&
            !report.Contains("11:22:33:44:55:66") &&
            !report.Contains("alice99") &&
            !report.Contains("MYWORKSTATION"),
            "diagnostic report redacts endpoint IDs, StableIds, container GUIDs, HID instance paths, Bluetooth MACs, user paths, and hostnames");
        Check(report.Contains("扬声器 (Razer Barracuda X 2.4)") &&
            report.Contains("HID(1532:0552)#01") &&
            report.Contains("EP-01") &&
            report.Contains("STABLE-01") &&
            report.Contains("<USER_PROFILE>") &&
            report.Contains("<BT-AEP>") &&
            report.Contains("已省略 1 个未关联配置的 NotPresent 历史端点"),
            "diagnostic report keeps device names, VID/PID, consistent correlation tokens, and omits unrelated NotPresent endpoints");

        string tempLog = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AudioFollow-logtest-" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            System.IO.File.WriteAllLines(tempLog + ".1", new[] { "old-1", "old-2", "old-3" });
            System.IO.File.WriteAllLines(tempLog, new[] { "cur-1", "cur-2" });
            string[] merged = DiagnosticReport.ReadRecentLogs(tempLog, 4);
            Check(merged.SequenceEqual(new[] { "old-2", "old-3", "cur-1", "cur-2" }),
                "recent log reader merges rotated backup log seamlessly up to limit");
        }
        finally
        {
            if (System.IO.File.Exists(tempLog)) System.IO.File.Delete(tempLog);
            if (System.IO.File.Exists(tempLog + ".1")) System.IO.File.Delete(tempLog + ".1");
        }
    }
}
