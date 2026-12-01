using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace AudioFollowLab
{
    static class DeviceIdentity
    {
        public const string BaseContainer = "00000000-0000-0000-ffff-ffffffffffff";

        public static bool Same(string left, string right)
        {
            return !string.IsNullOrEmpty(left) && !string.IsNullOrEmpty(right) &&
                string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }

        public static bool ValidContainer(string value)
        {
            Guid id;
            return Guid.TryParse(value, out id) && id != Guid.Empty && id != new Guid(BaseContainer);
        }
    }

    static class BluetoothIdentity
    {
        public const string Classic = "e0cbf06c-cd8b-4647-bb8a-263b43f0f974";
        public const string LowEnergy = "bb7bb05e-5972-42b5-94fc-76eaa7084d49";

        public static bool AudioProtocol(string protocol)
        {
            return DeviceIdentity.Same(protocol, Classic) || DeviceIdentity.Same(protocol, LowEnergy);
        }
    }

    public sealed class Trace
    {
        public int Schema = 1;
        public List<Scenario> Scenarios = new List<Scenario>();
    }

    public sealed class Scenario
    {
        public string Name, Source, Phase;
        public Selection Saved;
        public Selection[] OtherTargets;
        public TriggerFact Trigger;
        public bool Manual;
        public string Initial;
        public List<Frame> Frames = new List<Frame>();
        public List<Signal> Events = new List<Signal>();
        public Expectation Expected;
        public object Inspection;
    }

    public sealed class Selection
    {
        public string Slot, Id, StableId, Container, Feature, NameTag;
        public int Flow;
        public bool FeatureVerified, KeepCurrent;
    }

    public sealed class TriggerFact
    {
        public string Kind, DeviceId, Container, Protocol, Power;
    }

    public sealed class Frame
    {
        public long MonoMs;
        public int Sequence;
        public string UtcIso, AepStatus, TriggerPower;
        public bool[] AudioComplete = new bool[2];
        public List<EndpointFact> Endpoints = new List<EndpointFact>();
        public List<AepFact> Aep = new List<AepFact>();
        public List<DefaultFact> Defaults = new List<DefaultFact>();
        public List<LookupFact> Lookups = new List<LookupFact>();
        public List<string> Errors = new List<string>();
        public string[] UsbPresent;
    }

    public sealed class EndpointFact
    {
        public string Id, StableId, StableStatus, Container, ContainerSource, Instance, LookupInstance, Transport, NameTag, DescriptionRole, Profile;
        public string Association, JackSubType, Feature, HeadphoneEvidence, DedicatedJackEvidence, UsbAnchor;
        public bool? BaseContainer;
        public bool FeatureVerified;
        public int Flow;
        public uint State;
        public uint? FormFactor;
        public string[] Ancestors;
        public List<string> Errors = new List<string>();
    }

    public sealed class AepFact
    {
        public string Id, Container, Protocol;
        public bool? Connected, Paired;
    }

    public sealed class DefaultFact
    {
        public string Id;
        public int Flow, Role;
    }

    public sealed class LookupFact
    {
        public string Id, Kind, Result, ResolvedId;
        public uint? State;
    }

    public sealed class Signal
    {
        public long MonoMs;
        public int Sequence;
        public string UtcIso, Kind, Id, Container, Protocol, Status;
        public int? Flow, Role;
        public uint? State;
        public bool? Connected;
    }

    public sealed class Expectation
    {
        public string[] RestoreA, RestoreB;
        public string RestoreTarget;
        public bool RestoreReview;
        public string[] SafeChoices;
        public string[] RequiredFacts, ForbiddenFacts, Observations, AlternativeChoices;
        public string[] ActionsA, ActionsB;
    }

    sealed class Policy
    {
        public string Action, Priority;
        public bool Preempt, SpeakerOnDisconnect;
        public string Key { get { return Action + "/" + Priority + "/" + Preempt + "/" + SpeakerOnDisconnect; } }
    }

    sealed class Decision
    {
        public string Slot, Kind, Id, Reason, ActiveClock, UtcIso;
        public long MonoMs;
        public long? ActiveToDecisionMs;
    }

    sealed class Evaluation
    {
        public string Variant, Policy;
        public HashSet<string> Facts = new HashSet<string>();
        public List<Decision> Restoration = new List<Decision>();
        public List<Decision> Decisions = new List<Decision>();
        public int? Wrong, Missed, Duplicates, Confirm;
        public int? RestoreWrong, RestoreMissed, RestoreDuplicates, RestoreReview;
    }

    sealed class SceneResult
    {
        public string Name, Source;
        public string[] LabelledObservations;
        public List<Evaluation> Runs = new List<Evaluation>();
    }

    static class Replay
    {
        const long RestoreWait = 1000, Debounce = 250, Recent = 1500;
        const int PolicyCount = 24;

        public static object Run(Trace trace, bool assert)
        {
            if (trace.Schema != 1 || trace.Scenarios.Count == 0)
                throw new InvalidDataException("Unsupported or empty trace.");
            var results = new List<SceneResult>();
            int assertions = 0;
            foreach (Scenario scene in trace.Scenarios)
            {
                Validate(scene);
                var result = new SceneResult { Name = scene.Name, Source = scene.Source,
                    LabelledObservations = scene.Expected == null ? null : scene.Expected.Observations };
                foreach (Policy policy in Policies())
                    foreach (string variant in new[] { "A", "B" })
                        result.Runs.Add(Evaluate(scene, policy, variant));
                if (assert)
                {
                    if (scene.Source != "Simulated" || scene.Expected == null)
                        throw new InvalidDataException("Assertions require labelled simulation.");
                    for (int index = 0; index < PolicyCount; index++)
                    {
                        Evaluation first = result.Runs[2 * index], second = result.Runs[2 * index + 1];
                        assertions += Check(scene, first, index == 0);
                        assertions += Check(scene, second, index == 0);
                        Require(scene, first.Restoration.Select(Code).SequenceEqual(result.Runs[0].Restoration.Select(Code)), "A restoration independent of policy");
                        Require(scene, second.Restoration.Select(Code).SequenceEqual(result.Runs[1].Restoration.Select(Code)), "B restoration independent of policy");
                        assertions += 2;
                    }
                    assertions += CheckPolicy(scene, result.Runs);
                }
                results.Add(result);
            }
            Console.WriteLine("Replay scenario count={0} policies={1} assertions={2}", results.Count, PolicyCount, assertions);
            foreach (string variant in new[] { "A", "B" })
            {
                var labelled = results.Where(result => result.Source == "Simulated")
                    .SelectMany(result => result.Runs.Take(2)).Where(run => run.Variant == variant).ToArray();
                if (labelled.Length > 0)
                {
                    Console.WriteLine("{0} baseline wrong={1} missed={2} duplicates={3} confirm={4}",
                        variant, labelled.Sum(run => run.Wrong), labelled.Sum(run => run.Missed),
                        labelled.Sum(run => run.Duplicates), labelled.Sum(run => run.Confirm));
                    Console.WriteLine("{0} restoration wrong={1} missed={2} duplicates={3} review={4}",
                        variant, labelled.Sum(run => run.RestoreWrong), labelled.Sum(run => run.RestoreMissed),
                        labelled.Sum(run => run.RestoreDuplicates), labelled.Sum(run => run.RestoreReview));
                }
            }
            return new { RestoreWaitMs = RestoreWait, DebounceMs = Debounce, EventWindowMs = Recent, Assertions = assertions, Scenarios = results };
        }

        static IEnumerable<Policy> Policies()
        {
            foreach (string action in new[] { "Auto", "Confirm" })
                foreach (string priority in new[] { "NoPreference", "Bluetooth", "Wired" })
                    foreach (bool preempt in new[] { false, true })
                        foreach (bool speaker in new[] { false, true })
                            yield return new Policy { Action = action, Priority = priority, Preempt = preempt, SpeakerOnDisconnect = speaker };
        }

        static void Validate(Scenario scene)
        {
            Require(scene, scene.Source == "Observed" || scene.Source == "Simulated", "source marker");
            Require(scene, scene.Frames.Count > 0 && Ordered(scene.Frames.Select(frame => frame.MonoMs)), "snapshot monotonic time");
            Require(scene, Ordered(scene.Events.Select(signal => signal.MonoMs)), "event monotonic time");
            foreach (string utc in scene.Frames.Select(frame => frame.UtcIso).Concat(scene.Events.Select(signal => signal.UtcIso)))
            {
                DateTimeOffset parsed;
                Require(scene, DateTimeOffset.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out parsed) &&
                    parsed.Offset == TimeSpan.Zero, "UTC timestamp");
            }
        }

        static bool Ordered(IEnumerable<long> items)
        {
            long previous = -1;
            foreach (long item in items)
            {
                if (item < 0 || item < previous) return false;
                previous = item;
            }
            return true;
        }

        static Evaluation Evaluate(Scenario scene, Policy policy, string variant)
        {
            var result = new Evaluation { Variant = variant, Policy = policy.Key };
            var selections = new[] { scene.Saved }.Concat(scene.OtherTargets ?? new Selection[0]).Where(saved => saved != null)
                .Select(saved => new RestoreTracker(saved)).ToArray();
            var auto = new Discovery(scene, policy, variant);
            Frame previous = null;
            var active = new Dictionary<string, Signal>(StringComparer.OrdinalIgnoreCase);
            var recent = new Dictionary<string, Signal>(StringComparer.OrdinalIgnoreCase);
            long phaseStart = scene.Frames[0].MonoMs;
            int eventIndex = 0;
            foreach (Frame frame in scene.Frames)
            {
                while (eventIndex < scene.Events.Count &&
                    (scene.Events[eventIndex].MonoMs < frame.MonoMs ||
                    (scene.Events[eventIndex].MonoMs == frame.MonoMs && scene.Events[eventIndex].Sequence <= frame.Sequence)))
                {
                    Signal signal = scene.Events[eventIndex++];
                    if (signal.Kind == "Power" && signal.Status == "Resume")
                    {
                        phaseStart = signal.MonoMs;
                        foreach (RestoreTracker tracker in selections) tracker.Reset();
                        active.Clear(); recent.Clear(); auto.Resume();
                        previous = null;
                    }
                    TrackSignal(signal, active, recent);
                }
                UpdateActive(frame, active);
                foreach (RestoreTracker tracker in selections)
                {
                    string reason;
                    EndpointFact endpoint = tracker.Resolve(frame, variant, phaseStart, out reason);
                    string key = reason + "/" + (endpoint == null ? null : endpoint.Id);
                    if (key == tracker.Last) continue;
                    tracker.Last = key;
                    result.Restoration.Add(Record(frame, active, "Restore", endpoint == null ? null : endpoint.Id, reason, tracker.Saved.Slot));
                }
                auto.Evaluate(frame, previous, recent, active, result);
                previous = frame;
            }
            if (scene.Expected != null)
            {
                Decision[] choices = result.Decisions.Where(decision => decision.Id != null).ToArray();
                string[] safe = scene.Expected.SafeChoices ?? new string[0];
                string[] allowed = safe.Concat(scene.Expected.AlternativeChoices ?? new string[0]).ToArray();
                result.Wrong = choices.Count(decision => !allowed.Contains(decision.Id));
                bool canVary = policy.Priority != "NoPreference" || !policy.Preempt;
                result.Missed = safe.Length > 0 && !choices.Any(decision => safe.Contains(decision.Id)) &&
                    !(canVary && choices.Any(decision => allowed.Contains(decision.Id))) ? 1 : 0;
                result.Duplicates = result.Decisions.Zip(result.Decisions.Skip(1), (left, right) =>
                    Code(left) == Code(right) && left.Kind == right.Kind).Count(same => same);
                result.Confirm = result.Decisions.Count(decision => decision.Kind == "Confirm");
                if (scene.Saved != null && scene.Expected.RestoreA != null)
                {
                    Decision[] restoration = result.Restoration.Where(decision => decision.Slot == scene.Saved.Slot).ToArray();
                    string expected = scene.Expected.RestoreTarget;
                    result.RestoreWrong = restoration.Count(decision => decision.Id != null && decision.Id != expected);
                    result.RestoreMissed = expected != null && restoration.LastOrDefault().Id != expected ? 1 : 0;
                    result.RestoreDuplicates = restoration.Zip(restoration.Skip(1), (left, right) =>
                        left.Id != null && left.Id == right.Id).Count(same => same);
                    result.RestoreReview = scene.Expected.RestoreReview && restoration.LastOrDefault().Id == null ? 1 : 0;
                }
            }
            return result;
        }

        static void TrackSignal(Signal signal, Dictionary<string, Signal> active, Dictionary<string, Signal> recent)
        {
            if (signal.Id != null && (signal.Kind == "DeviceState" || signal.Kind == "DeviceRemoved"))
            {
                Signal existing;
                if (signal.State != 1) active.Remove(signal.Id);
                else if (!active.TryGetValue(signal.Id, out existing) || existing.Kind == "SnapshotActive")
                    active[signal.Id] = signal;
            }
            if (signal.Kind == "UsbInserted" && signal.Id != null)
                recent["usb/" + signal.Id] = signal;
            if (signal.Kind == "UsbRemoved" && signal.Id != null)
                recent.Remove("usb/" + signal.Id);
            if (signal.Container != null && signal.Id != null && signal.Kind == "AepUpdated" && signal.Status == "ConnectedTransition" && signal.Connected == true)
                recent["bt/" + signal.Id] = signal;
            if (signal.Id != null && signal.Kind.StartsWith("Aep", StringComparison.Ordinal) &&
                (signal.Connected == false || signal.Kind == "AepRemoved"))
                recent.Remove("bt/" + signal.Id);
        }

        static void UpdateActive(Frame frame, Dictionary<string, Signal> active)
        {
            foreach (EndpointFact endpoint in frame.Endpoints)
            {
                if (endpoint.State != 1) active.Remove(endpoint.Id);
                else if (!active.ContainsKey(endpoint.Id))
                    active[endpoint.Id] = new Signal { MonoMs = frame.MonoMs, Kind = "SnapshotActive" };
            }
            if (frame.AudioComplete.All(value => value))
                foreach (string id in active.Keys.Where(id => CodeLookup(frame, id) == null).ToArray())
                    active.Remove(id);
        }

        static EndpointFact CodeLookup(Frame frame, string id)
        {
            return frame.Endpoints.FirstOrDefault(endpoint => DeviceIdentity.Same(endpoint.Id, id));
        }

        static Decision Record(Frame frame, Dictionary<string, Signal> active, string kind, string id, string reason, string slot = null)
        {
            var decision = new Decision { MonoMs = frame.MonoMs, UtcIso = frame.UtcIso, Id = id, Kind = kind, Reason = reason, Slot = slot };
            Signal signal;
            if (id != null && active.TryGetValue(id, out signal))
            {
                decision.ActiveClock = signal.Kind == "SnapshotActive" ? "FirstObservedActive" : "MMDeviceStateEvent";
                decision.ActiveToDecisionMs = frame.MonoMs - signal.MonoMs;
            }
            return decision;
        }

        static string Code(Decision entry) { return entry.Reason + (entry.Id == null ? "" : ":" + entry.Id); }

        sealed class RestoreTracker
        {
            public readonly Selection Saved;
            public string Last;
            int lossReads;
            long? lossSince;

            public RestoreTracker(Selection saved) { Saved = saved; }
            public void Reset() { lossReads = 0; lossSince = null; }

            public EndpointFact Resolve(Frame frame, string variant, long start, out string reason)
            {
                if (Saved.KeepCurrent) { reason = "KeepCurrent"; return null; }
                var sameFlow = frame.Endpoints.Where(endpoint => endpoint.Flow == Saved.Flow).ToArray();
                EndpointFact original = sameFlow.FirstOrDefault(endpoint => DeviceIdentity.Same(endpoint.Id, Saved.Id));
                LookupFact lookup = frame.Lookups.FirstOrDefault(value => value.Id == Saved.Id && value.Kind != "StableId");
                if (original != null && original.State == 1)
                {
                    Reset(); reason = "Original"; return original;
                }
                if (string.IsNullOrEmpty(Saved.Id) || !frame.AudioComplete[Saved.Flow])
                {
                    Reset(); reason = string.IsNullOrEmpty(Saved.Id) ? "NoSavedId" : "EnumerationIncomplete"; return null;
                }
                bool loss = (original == null || original.State == 4) &&
                    (lookup == null || lookup.Result == "Missing" || (lookup.Result == "Found" && lookup.State == 4 &&
                        (lookup.ResolvedId == null || DeviceIdentity.Same(lookup.ResolvedId, Saved.Id))));
                if (loss)
                {
                    lossReads++;
                    if (lossSince == null) lossSince = frame.MonoMs;
                }
                else Reset();
                string state = original == null ? "Missing" : original.State == 4 ? "NotPresent" :
                    original.State == 2 ? "Disabled" : original.State == 8 ? "Unplugged" : "Other";
                if (frame.MonoMs - start < RestoreWait || (loss && (lossReads < 2 || frame.MonoMs - lossSince.Value < RestoreWait)))
                {
                    reason = "Wait" + state; return null;
                }
                if (original == null && lookup != null && !loss)
                {
                    reason = lookup.Result == "Found" ? "LookupConflict" : "LookupUncertain"; return null;
                }
                if (variant == "A") { reason = "Keep" + state; return null; }
                if (loss && !string.IsNullOrEmpty(Saved.StableId))
                {
                    var durable = sameFlow.Where(endpoint => string.Equals(endpoint.StableId, Saved.StableId, StringComparison.Ordinal)).ToArray();
                    if (durable.Length > 1) { reason = "AmbiguousStable"; return null; }
                    if (durable.Length == 1)
                    {
                        reason = durable[0].State == 1 ? "Stable" : "StableInactive";
                        return durable[0].State == 1 ? durable[0] : null;
                    }
                }
                if (loss && Saved.FeatureVerified && !string.IsNullOrEmpty(Saved.Feature) && DeviceIdentity.ValidContainer(Saved.Container))
                {
                    var siblings = sameFlow.Where(endpoint => endpoint != original && DeviceIdentity.Same(endpoint.Container, Saved.Container)).ToArray();
                    var candidates = siblings.Where(endpoint => endpoint.FeatureVerified && endpoint.Feature == Saved.Feature).ToArray();
                    if (candidates.Length > 1) { reason = "AmbiguousFeature"; return null; }
                    if (candidates.Length == 1 && siblings.Any(endpoint => !endpoint.FeatureVerified))
                    {
                        reason = "FeatureNotUnique"; return null;
                    }
                    if (candidates.Length == 1 && candidates[0].State == 1) { reason = "ContainerFeature"; return candidates[0]; }
                }
                reason = "Keep" + state;
                return null;
            }
        }

        sealed class Discovery
        {
            readonly Scenario scene;
            readonly Policy policy;
            readonly string variant;
            static readonly string[] Protocols = { BluetoothIdentity.Classic, BluetoothIdentity.LowEnergy };
            readonly Dictionary<string, long> jackEdges = new Dictionary<string, long>();
            readonly Dictionary<string, long> newCandidates = new Dictionary<string, long>();
            HashSet<string> lastCandidates;
            string selected, pending, emitted, displaced;
            long pendingSince;

            public Discovery(Scenario scene, Policy policy, string variant)
            {
                this.scene = scene; this.policy = policy; this.variant = variant; selected = scene.Initial;
            }

            public void Resume()
            {
                pending = null;
                emitted = null;
                lastCandidates = null;
                newCandidates.Clear();
                jackEdges.Clear();
            }

            public void Evaluate(Frame frame, Frame previous, Dictionary<string, Signal> recent, Dictionary<string, Signal> active, Evaluation result)
            {
                if (scene.Manual) { result.Facts.Add("ManualBypass"); return; }
                foreach (EndpointFact endpoint in frame.Endpoints)
                {
                    EndpointFact prior = previous == null ? null : CodeLookup(previous, endpoint.Id);
                    if (variant == "B" && endpoint.DedicatedJackEvidence != null && prior != null && prior.State == 8 && endpoint.State == 1)
                        jackEdges[endpoint.Id] = frame.MonoMs;
                    if (endpoint.State != 1) jackEdges.Remove(endpoint.Id);
                }
                var qualified = Eligible(frame, result).ToArray();
                var candidates = qualified.GroupBy(endpoint => DeviceIdentity.ValidContainer(endpoint.Container) ? endpoint.Container : endpoint.Id,
                    StringComparer.OrdinalIgnoreCase).SelectMany(group =>
                    {
                        var media = group.Where(endpoint => endpoint.Profile == "A2DP").ToArray();
                        return media.Length > 0 ? media : group.Where(endpoint => endpoint.Profile != "HFP").ToArray();
                    }).ToArray();
                if (!frame.AudioComplete[0]) return;
                bool wiredPreferenceSatisfied = policy.Priority == "Wired" && candidates.Any(endpoint => !IsBluetooth(endpoint));
                if (!wiredPreferenceSatisfied && frame.AepStatus != "EnumerationCompleted" && frame.Endpoints.Any(endpoint =>
                    endpoint.Flow == 0 && endpoint.State == 1 && IsBluetooth(endpoint) &&
                    endpoint.HeadphoneEvidence != null && endpoint.Profile != "HFP"))
                {
                    result.Facts.Add("AepEnumerationPending");
                    pending = null;
                    return;
                }
                DefaultFact[] renderRoles = frame.Defaults.Where(value => value.Flow == 0 && value.Id != null).ToArray();
                if (selected == null && displaced == null && renderRoles.Length == 3 &&
                    renderRoles.All(role => DeviceIdentity.Same(role.Id, renderRoles[0].Id)) &&
                    candidates.Any(endpoint => DeviceIdentity.Same(endpoint.Id, renderRoles[0].Id)))
                {
                    selected = renderRoles[0].Id;
                    result.Facts.Add("AlreadyDefault");
                }
                var currentIds = new HashSet<string>(candidates.Select(endpoint => endpoint.Id));
                if (lastCandidates != null)
                {
                    foreach (string id in currentIds.Except(lastCandidates)) newCandidates[id] = frame.MonoMs;
                    foreach (string id in lastCandidates.Except(currentIds)) newCandidates.Remove(id);
                }
                lastCandidates = currentIds;
                if (selected != null && !candidates.Any(endpoint => endpoint.Id == selected))
                {
                    EndpointFact last = previous == null ? null : CodeLookup(previous, selected);
                    EndpointFact current = CodeLookup(frame, selected);
                    bool explicitlyOff = current != null && (HidPower(frame, current) == "Disconnected" ||
                        (UsableAep(frame) && IsBluetooth(current) && SameAep(frame, current).Any(aep => aep.Connected == false) &&
                            !SameAep(frame, current).Any(aep => aep.Connected == true)));
                    if (!explicitlyOff && (last == null || (current != null && current.State == 1))) return;
                    displaced = selected;
                    selected = null;
                    emitted = null;
                }
                if (selected != null && !policy.Preempt) return;
                EndpointFact[] available = Rank(candidates, frame, recent, result);
                if (selected != null && policy.Preempt)
                {
                    long added;
                    available = available.Where(endpoint => endpoint.Id != selected &&
                        newCandidates.TryGetValue(endpoint.Id, out added) && frame.MonoMs - added <= Recent).ToArray();
                }
                EndpointFact preferred = available.Length == 1 ? available[0] : null;
                if (preferred != null && preferred.Id == selected) { pending = null; return; }
                string key = preferred == null ? (available.Length > 1 ? "ambiguity" : null) : preferred.Id;
                EndpointFact speaker = null;
                if (key == null && displaced != null && policy.SpeakerOnDisconnect)
                {
                    speaker = frame.Endpoints.SingleOrDefaultSafe(endpoint => endpoint.Flow == 0 && endpoint.State == 1 &&
                        endpoint.DescriptionRole == "SpeakerTerminal" && endpoint.HeadphoneEvidence == null && endpoint.Transport != "USB" && !IsBluetooth(endpoint));
                    if (speaker != null) key = speaker.Id;
                }
                if (key == null) { pending = null; return; }
                if (pending != key) { pending = key; pendingSince = frame.MonoMs; return; }
                if (frame.MonoMs - pendingSince < Debounce || emitted == key) return;
                emitted = key;
                if (preferred == null && speaker == null)
                    result.Decisions.Add(Record(frame, active, "Confirm", null, "Ambiguous"));
                else
                {
                    string id = preferred != null ? preferred.Id : speaker.Id;
                    string reason = preferred != null ? "Headphone" : "SpeakerPolicy";
                    result.Decisions.Add(Record(frame, active, policy.Action, id, reason));
                    displaced = null;
                    if (policy.Action == "Auto" && preferred != null) selected = id;
                }
            }

            IEnumerable<EndpointFact> Eligible(Frame frame, Evaluation result)
            {
                foreach (EndpointFact endpoint in frame.Endpoints.Where(value => value.Flow == 0 && value.State == 1))
                {
                    if (IsBluetooth(endpoint))
                    {
                        if (!UsableAep(frame)) { result.Facts.Add("AepUnavailable"); continue; }
                        AepFact[] aep = SameAep(frame, endpoint).ToArray();
                        if (!aep.Any(item => item.Connected == true))
                        {
                            if (aep.Any(item => item.Paired == true)) result.Facts.Add("PairedWithoutConfirmedConnection");
                            continue;
                        }
                        result.Facts.Add("BluetoothAudioConnected");
                        if (endpoint.Profile == "HFP") { result.Facts.Add("HfpNotIndependent"); continue; }
                        if (endpoint.Transport == "Bluetooth" && endpoint.Profile == null)
                        {
                            result.Facts.Add("ClassicMediaUnknown"); continue;
                        }
                        if (endpoint.Profile == "A2DP") result.Facts.Add("A2dpAvailable");
                    }
                    else if (endpoint.Transport == "USB")
                    {
                        string power = HidPower(frame, endpoint);
                        result.Facts.Add("UsbEndpointActive");
                        if (power == "Disconnected") { result.Facts.Add("HeadsetPowerOff"); continue; }
                        if (power != "Connected" && endpoint.HeadphoneEvidence != "VerifiedWired")
                        {
                            result.Facts.Add("UsbHeadsetPowerUnknown"); continue;
                        }
                    }
                    else if (endpoint.Transport == "Analog")
                    {
                        if (endpoint.DedicatedJackEvidence == null) { result.Facts.Add("SharedJackUnknown"); continue; }
                        if (!jackEdges.ContainsKey(endpoint.Id))
                        {
                            result.Facts.Add("DedicatedJackActive"); continue;
                        }
                        result.Facts.Add("JackUnpluggedToActive");
                    }
                    else continue;
                    if (endpoint.HeadphoneEvidence != null)
                    {
                        result.Facts.Add("HeadphoneSupported");
                        yield return endpoint;
                    }
                }
                if (UsableAep(frame) && frame.Aep.Any(aep => aep.Connected == true && Protocols.Contains(aep.Protocol, StringComparer.OrdinalIgnoreCase) &&
                    DeviceIdentity.ValidContainer(aep.Container) && !frame.Endpoints.Any(endpoint => IsBluetooth(endpoint) &&
                        DeviceIdentity.Same(endpoint.Container, aep.Container) && ProtocolMatches(endpoint, aep))))
                    result.Facts.Add("AepConnectedWithoutAudio");
            }

            EndpointFact[] Rank(EndpointFact[] candidates, Frame frame, Dictionary<string, Signal> recent, Evaluation result)
            {
                foreach (EndpointFact endpoint in frame.Endpoints.Where(value => value.Flow == 0 && value.State == 1))
                {
                    if (variant == "B" && endpoint.Transport == "USB" && HasUsbEvent(endpoint, recent, frame.MonoMs))
                        result.Facts.Add("UsbInsertedThisRun");
                    if (variant == "B" && IsBluetooth(endpoint) && HasBluetoothEvent(frame, endpoint, recent))
                        result.Facts.Add("BluetoothConnectedThisRun");
                }
                if (candidates.Length < 2) return candidates;
                EndpointFact[] priority = candidates.Where(endpoint => policy.Priority == "Bluetooth" ? IsBluetooth(endpoint) :
                    policy.Priority == "Wired" && (endpoint.Transport == "USB" || endpoint.Transport == "Analog")).ToArray();
                if (priority.Length > 0) candidates = priority;
                if (variant == "A" || candidates.Select(IsBluetooth).Distinct().Count() > 1) return candidates;
                EndpointFact[] fresh = candidates.Where(endpoint => HasUsbEvent(endpoint, recent, frame.MonoMs) ||
                    HasBluetoothEvent(frame, endpoint, recent) || (jackEdges.ContainsKey(endpoint.Id) &&
                        frame.MonoMs - jackEdges[endpoint.Id] <= Recent)).ToArray();
                return fresh.Length > 0 ? fresh : candidates;
            }

            string HidPower(Frame frame, EndpointFact endpoint)
            {
                TriggerFact trigger = scene.Trigger;
                return trigger != null && trigger.Kind == "Hid" && DeviceIdentity.ValidContainer(endpoint.Container) &&
                    DeviceIdentity.Same(trigger.Container, endpoint.Container) ?
                    (frame.TriggerPower ?? (scene.Source == "Simulated" ? trigger.Power : null)) : null;
            }

            static IEnumerable<AepFact> SameAep(Frame frame, EndpointFact endpoint)
            {
                return frame.Aep.Where(aep => DeviceIdentity.ValidContainer(endpoint.Container) &&
                    DeviceIdentity.Same(aep.Container, endpoint.Container) && ProtocolMatches(endpoint, aep));
            }

            static bool ProtocolMatches(EndpointFact endpoint, AepFact aep)
            {
                return DeviceIdentity.Same(aep.Protocol, endpoint.Transport == "BluetoothLE" ? BluetoothIdentity.LowEnergy : BluetoothIdentity.Classic);
            }

            static bool HasBluetoothEvent(Frame frame, EndpointFact endpoint, Dictionary<string, Signal> recent)
            {
                Signal signal;
                return IsBluetooth(endpoint) && SameAep(frame, endpoint).Any(aep => aep.Connected == true &&
                    recent.TryGetValue("bt/" + aep.Id, out signal) && DeviceIdentity.Same(signal.Container, aep.Container) &&
                    DeviceIdentity.Same(signal.Protocol, aep.Protocol) && frame.MonoMs - signal.MonoMs <= Recent);
            }

            static bool HasUsbEvent(EndpointFact endpoint, Dictionary<string, Signal> recent, long now)
            {
                Signal signal;
                return endpoint.Transport == "USB" && endpoint.UsbAnchor != null &&
                    recent.TryGetValue("usb/" + endpoint.UsbAnchor, out signal) && now - signal.MonoMs <= Recent;
            }

            static bool IsBluetooth(EndpointFact value) { return value.Transport == "Bluetooth" || value.Transport == "BluetoothLE"; }
            static bool UsableAep(Frame frame) { return frame.AepStatus == "Started" || frame.AepStatus == "EnumerationCompleted"; }
        }

        static T SingleOrDefaultSafe<T>(this IEnumerable<T> items, Func<T, bool> predicate) where T : class
        {
            T[] matches = items.Where(predicate).Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }

        static int Check(Scenario scene, Evaluation run, bool baseline)
        {
            Expectation expected = scene.Expected;
            string[] restore = run.Variant == "A" ? expected.RestoreA : expected.RestoreB;
            string[] actions = run.Variant == "A" ? expected.ActionsA : expected.ActionsB;
            int count = 0;
            if (restore != null)
            {
                Require(scene, run.Restoration.Where(entry => entry.Slot == scene.Saved.Slot).Select(Code).SequenceEqual(restore),
                    run.Variant + " restoration expected " + string.Join(",", restore) + " got " + string.Join(",", run.Restoration.Select(Code)));
                count++;
            }
            if (baseline && actions != null)
            {
                Require(scene, run.Decisions.Select(action => action.Kind + "/" + Code(action)).SequenceEqual(actions),
                    run.Variant + " actions expected " + string.Join(",", actions) + " got " +
                    string.Join(",", run.Decisions.Select(action => action.Kind + "/" + Code(action))));
                count++;
            }
            foreach (string fact in expected.RequiredFacts ?? new string[0])
            {
                string[] parts = fact.Split('/');
                if (parts.Length == 2 && parts[0] != run.Variant) continue;
                Require(scene, run.Facts.Contains(parts.Last()), run.Variant + " missing fact " + fact);
                count++;
            }
            foreach (string fact in expected.ForbiddenFacts ?? new string[0])
            {
                string[] parts = fact.Split('/');
                if (parts.Length == 2 && parts[0] != run.Variant) continue;
                Require(scene, !run.Facts.Contains(parts.Last()), run.Variant + " forbidden fact " + fact);
                count++;
            }
            Require(scene, run.Wrong == 0 && run.Duplicates == 0 &&
                (run.RestoreWrong == null || run.RestoreWrong == 0) && (run.RestoreDuplicates == null || run.RestoreDuplicates == 0) &&
                run.Decisions.All(action => action.ActiveToDecisionMs == null || action.ActiveToDecisionMs >= 0), run.Variant + " unsafe or duplicate decision");
            return count + 1;
        }

        static int CheckPolicy(Scenario scene, IEnumerable<Evaluation> runs)
        {
            int count = 0;
            foreach (Evaluation run in runs)
            {
                string[] settings = run.Policy.Split('/');
                var decisions = run.Decisions.Where(action => action.Id != null).ToArray();
                Require(scene, decisions.All(action => action.Kind == settings[0]), "automatic or confirmation policy");
                Require(scene, settings[3] == "True" || decisions.All(action => action.Reason != "SpeakerPolicy"), "speaker fallback policy");
                count += 2;
                if (scene.Name == "second-headphone" || scene.Name == "confirmed-disconnect")
                {
                    bool expected = settings[scene.Name == "second-headphone" ? 2 : 3] == "True";
                    Require(scene, decisions.Any() == expected, "preemption or disconnect policy switch");
                    count++;
                }
                if (scene.Name == "bluetooth-and-wired")
                {
                    string id = settings[1] == "Bluetooth" ? "bluetooth-media" : settings[1] == "Wired" ? "wired-usb" : null;
                    Require(scene, decisions.Length == (id == null ? 0 : 1) && decisions.All(action => action.Id == id), "transport preference");
                    count++;
                }
            }
            return count;
        }

        static void Require(Scenario scene, bool condition, string message)
        {
            if (!condition) throw new InvalidDataException((scene.Source == "Simulated" ? scene.Name + ": " : "") + message);
        }
    }

    static class Program
    {
        internal static readonly JavaScriptSerializer Serializer = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };

        [MTAThread]
        static int Main(string[] args)
        {
            bool testing = args.Length > 0 && args[0] == "test";
            try
            {
                string directory = AppDomain.CurrentDomain.BaseDirectory;
                if (args.Length == 2 && args[0] == "collect")
                    Write(Path.Combine(directory, "AudioFollowLab.live.json"), Capture.Run(int.Parse(args[1], CultureInfo.InvariantCulture),
                        Path.Combine(directory, "AudioFollowLab.salt")));
                else if (args.Length == 3 && (testing || args[0] == "replay"))
                    Write(args[2], Replay.Run(Serializer.Deserialize<Trace>(File.ReadAllText(args[1])), testing));
                else return 2;
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine("Lab failed ({0}, 0x{1:X8}).{2}", error.GetType().Name, error.HResult,
                    testing && error is InvalidDataException ? " " + error.Message : "");
                return 1;
            }
        }

        static void Write(string path, object value)
        {
            string absolute = Path.GetFullPath(path);
            if (!string.Equals(Path.GetDirectoryName(absolute), AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(absolute).StartsWith("AudioFollowLab.", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetExtension(absolute), ".json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Output must be an AudioFollowLab.*.json file in build.");
            string temporary = absolute + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, Serializer.Serialize(value), new UTF8Encoding(false));
                if (File.Exists(absolute)) File.Replace(temporary, absolute, null);
                else File.Move(temporary, absolute);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
}
