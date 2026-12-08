using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AudioFollow
{
    public static class DiagnosticReport
    {
        const string BaseContainer = "00000000-0000-0000-ffff-ffffffffffff";
        const int MaxLogLines = 150;
        const int MaxSavedReports = 20;

        static readonly Regex UserProfileRegex = new Regex(@"[A-Za-z]:\\Users\\[^\\\s""'|;]+", RegexOptions.Compiled);
        static readonly Regex HidPathRegex = new Regex(@"\\\\\?\\hid#[^\s|;""']+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex VidPidRegex = new Regex(@"vid_([0-9a-f]{4})&pid_([0-9a-f]{4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex BtAepRegex = new Regex(@"Bluetooth(?:LE)?#Bluetooth(?:LE)?[0-9a-f:\-]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex BtMacRegex = new Regex(@"\b(?:[0-9a-f]{2}[:\-]){5}[0-9a-f]{2}\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex BtDevHexRegex = new Regex(@"\bDEV_[0-9a-f]{12}\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex StableIdRegex = new Regex(@"\{0\.0\.[01]\.\d+\}\.\{\d+\.\{[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\}\}", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex EndpointIdRegex = new Regex(@"\{0\.0\.[01]\.\d+\}\.\{[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\}", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex GuidRegex = new Regex(@"\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly HashSet<string> CommonWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "user", "admin", "administrator", "system", "audio", "default", "public", "guest", "test", "owner", "windows"
        };

        public static string FormatException(Exception ex)
        {
            if (ex == null) return "Unknown exception";
            var sb = new StringBuilder();
            Exception current = ex;
            int depth = 0;
            while (current != null && depth < 4)
            {
                if (depth > 0) sb.Append(" ---> ");
                sb.Append(current.GetType().FullName);
                sb.Append(" [0x").Append(current.HResult.ToString("X8")).Append("]: ");
                sb.Append(CollapseWhitespace(current.Message));
                if (!string.IsNullOrEmpty(current.StackTrace))
                {
                    string[] frames = current.StackTrace.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(line => line.Trim())
                        .Take(6)
                        .ToArray();
                    if (frames.Length > 0) sb.Append(" | Stack: ").Append(string.Join(" <= ", frames));
                }
                current = current.InnerException;
                depth++;
            }
            return sb.ToString();
        }

        public static string ExceptionKey(Exception ex)
        {
            return ex == null ? "" : ex.GetType().FullName + ":0x" + ex.HResult.ToString("X8") + ":" + CollapseWhitespace(ex.Message);
        }

        public static string StateName(uint state)
        {
            switch (state)
            {
                case 1: return "Active";
                case 2: return "Disabled";
                case 4: return "NotPresent";
                case 8: return "Unplugged";
                default: return "State(" + state + ")";
            }
        }

        public static string DescribeTarget(EndpointTarget target, AudioSnapshot snapshot, int flow)
        {
            if (target == null) return "Null";
            if (target.KeepCurrent) return "KeepCurrent";
            if (string.IsNullOrEmpty(target.EndpointId)) return "Unset";
            if (snapshot == null) return "NoSnapshot";
            Endpoint original = snapshot.AllEndpoints.FirstOrDefault(e => e.Flow == flow && DeviceIdentity.Same(e.Id, target.EndpointId));
            if (original != null)
            {
                if (original.Active) return "Active";
                if (original.State != 4) return StateName(original.State);
                return "NotPresent(" + DescribeRecovery(target, original, snapshot, flow) + ")";
            }
            return "Missing(" + DescribeRecovery(target, null, snapshot, flow) + ")";
        }

        static string DescribeRecovery(EndpointTarget target, Endpoint original, AudioSnapshot snapshot, int flow)
        {
            string stableId = target.EffectiveStableId(original);
            if (!string.IsNullOrEmpty(stableId))
            {
                Endpoint[] stableMatches = snapshot.AllEndpoints.Where(e =>
                    e.Flow == flow && e.State != 4 && !DeviceIdentity.Same(e.Id, target.EndpointId) &&
                    string.Equals(e.StableId, stableId, StringComparison.Ordinal)).ToArray();
                if (stableMatches.Length > 1) return "ambiguousStableId=" + stableMatches.Length;
                if (stableMatches.Length == 1)
                    return stableMatches[0].Active ? "recoverableViaStableId" : "stableMatch=" + StateName(stableMatches[0].State);
            }

            string stablePrefix = string.IsNullOrEmpty(stableId) ? "noStableId" : "stableMatches=0";
            string containerId = target.EffectiveContainerId(original);
            uint? formFactor = target.EffectiveFormFactor(original);
            string jackSubType = target.EffectiveJackSubType(original);
            if (!DeviceIdentity.ValidContainer(containerId) || !formFactor.HasValue)
                return stablePrefix;

            Endpoint[] containerPresent = snapshot.AllEndpoints.Where(e =>
                e.Flow == flow && e.State != 4 && !DeviceIdentity.Same(e.Id, target.EndpointId) &&
                DeviceIdentity.Same(e.ContainerId, containerId)).ToArray();
            if (containerPresent.Length == 0) return stablePrefix + ";containerMatches=0";
            if (containerPresent.Any(e => !e.FormFactor.HasValue)) return "containerFeatureUnverified";

            Endpoint[] sameForm = containerPresent.Where(e => e.FormFactor == formFactor).ToArray();
            if (sameForm.Length == 0) return stablePrefix + ";containerMatches=0";
            if (!string.IsNullOrEmpty(jackSubType) && sameForm.Any(e => string.IsNullOrEmpty(e.JackSubType)))
                return "containerFeatureUnverified";

            Endpoint[] matches = string.IsNullOrEmpty(jackSubType)
                ? sameForm
                : sameForm.Where(e => DeviceIdentity.Same(e.JackSubType, jackSubType)).ToArray();
            if (matches.Length == 0) return stablePrefix + ";containerMatches=0";
            if (matches.Length > 1) return "ambiguousContainer=" + matches.Length;
            return matches[0].Active ? "recoverableViaContainer" : "containerMatch=" + StateName(matches[0].State);
        }

        public static string[] ReadRecentLogs(int maxLines = MaxLogLines)
        {
            return ReadRecentLogs(AppFiles.LogFile, maxLines);
        }

        internal static string[] ReadRecentLogs(string logPath, int maxLines)
        {
            var lines = new List<string>();
            try
            {
                string previous = logPath + ".1";
                string[] currentLines = File.Exists(logPath) ? File.ReadAllLines(logPath, Encoding.UTF8) : new string[0];
                if (currentLines.Length < maxLines && File.Exists(previous))
                {
                    int need = maxLines - currentLines.Length;
                    string[] oldLines = File.ReadAllLines(previous, Encoding.UTF8);
                    lines.AddRange(oldLines.Skip(Math.Max(0, oldLines.Length - need)));
                }
                lines.AddRange(currentLines.Skip(Math.Max(0, currentLines.Length - maxLines)));
                if (lines.Count > maxLines) lines.RemoveRange(0, lines.Count - maxLines);
            }
            catch (Exception ex)
            {
                lines.Add("LOG_READ_ERROR " + FormatException(ex));
            }
            return lines.ToArray();
        }

        public static string ReadOsDescription()
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (key != null)
                    {
                        string product = key.GetValue("ProductName") as string ?? "Windows";
                        string displayVersion = key.GetValue("DisplayVersion") as string ?? "";
                        string build = key.GetValue("CurrentBuildNumber") as string ?? "";
                        object ubr = key.GetValue("UBR");
                        int buildNumber;
                        if (int.TryParse(build, out buildNumber) && buildNumber >= 22000 && product.IndexOf("Windows 10", StringComparison.OrdinalIgnoreCase) >= 0)
                            product = product.Replace("Windows 10", "Windows 11");
                        string buildText = string.IsNullOrEmpty(build) ? Environment.OSVersion.Version.ToString() :
                            build + (ubr == null ? "" : "." + ubr);
                        return (product + (string.IsNullOrEmpty(displayVersion) ? "" : " " + displayVersion) + " (Build " + buildText + ")").Trim();
                    }
                }
            }
            catch { }
            return Environment.OSVersion.VersionString;
        }

        public static string Build(SwitchStatus status, Settings settings, string[] logLines, bool startupEnabled,
            string osDescription = null, string userName = null, string machineName = null)
        {
            var sanitizer = new Sanitizer(userName ?? Environment.UserName, machineName ?? Environment.MachineName);
            SwitchStatus current = status ?? new SwitchStatus();
            Settings config = settings ?? new Settings();
            var playback = new AudioSnapshot { Endpoints = (current.Endpoints ?? new Endpoint[0]).ToList() };
            var capture = new AudioSnapshot { Endpoints = (current.CaptureEndpoints ?? new Endpoint[0]).ToList() };
            if (config.Trigger == null || config.Connected == null || config.Disconnected == null)
                config = config.Upgrade(playback, capture);

            // Register all structured IDs first so log lines reuse the exact same pseudonym tokens.
            sanitizer.RegisterSettings(config);
            sanitizer.RegisterStatus(current);

            var sb = new StringBuilder();
            sb.AppendLine("# AudioFollow 诊断与报错报告（已自动脱敏）");
            sb.AppendLine("说明：本报告已自动将本机设备 ID、StableId、容器 GUID、蓝牙地址和用户名路径替换为可对照的短代号。分享前仍可自行检查内容。");
            sb.AppendLine("生成时间 (UTC): " + DateTime.UtcNow.ToString("o"));
            sb.AppendLine();

            sb.AppendLine("## 环境与运行状态");
            sb.AppendLine("- 程序版本: " + (current.Version ?? "unknown"));
            sb.AppendLine("- 操作系统: " + (osDescription ?? ReadOsDescription()));
            sb.AppendLine("- 运行时: .NET " + Environment.Version + " (" + (Environment.Is64BitProcess ? "x64" : "x86") + ")");
            sb.AppendLine("- 登录启动: " + startupEnabled);
            sb.AppendLine("- 进程 ID: " + current.ProcessId);
            sb.AppendLine("- 模式: " + (current.Mode ?? "unknown"));
            sb.AppendLine("- 连接状态: Link=" + (current.Link ?? "unknown") + ", StableLink=" + (current.StableLink ?? "unknown") +
                ", WaitingForSavedDevice=" + current.WaitingForSavedDevice);
            sb.AppendLine("- 状态说明: " + sanitizer.Scrub(current.Message));
            sb.AppendLine("- 连接依据: " + sanitizer.Scrub(current.Evidence));
            sb.AppendLine("- 输出报错: " + (string.IsNullOrEmpty(current.Error) ? "无" : sanitizer.Scrub(current.Error)));
            sb.AppendLine("- 麦克风报错: " + (string.IsNullOrEmpty(current.MicrophoneError) ? "无" : sanitizer.Scrub(current.MicrophoneError)));
            sb.AppendLine("- 全局快捷键: Toggle=" + current.HotkeyToggleRegistered + ", Auto=" + current.HotkeyAutomaticRegistered);
            sb.AppendLine("- 工作计数: Iterations=" + current.WorkerIterations + ", AudioReads=" + current.AudioReads +
                ", StatusWrites=" + current.StatusWrites + ", DetectorGen=" + current.DetectorGeneration);
            if ((current.Trigger != null && current.Trigger.Kind == TriggerKind.Hid) ||
                current.HidTxQueries > 0 || current.HidRxReports > 0 || current.HidReopens > 0)
            {
                sb.AppendLine("- HID 通信统计: TxQueries=" + current.HidTxQueries +
                    ", RxReports=" + current.HidRxReports +
                    ", Reopens=" + current.HidReopens +
                    ", LastRxUtc=" + (string.IsNullOrEmpty(current.HidLastRxUtc) ? "(无)" : current.HidLastRxUtc));
            }
            sb.AppendLine();

            sb.AppendLine("## 已保存配置与目标解析");
            TriggerSettings trigger = config.Trigger ?? current.Trigger;
            sb.AppendLine("- SchemaVersion: " + config.SchemaVersion);
            sb.AppendLine("- AutomaticSetupPending: " + config.AutomaticSetupPending +
                ", SwitchMicrophone: " + config.SwitchMicrophone +
                ", SwitchToNewHeadset: " + config.SwitchToNewHeadset);
            if (trigger != null)
            {
                sb.AppendLine("- 触发器: Kind=" + trigger.Kind +
                    ", Name=" + sanitizer.Scrub(trigger.DisplayName) +
                    ", Device=" + sanitizer.Trigger(trigger.DeviceId) +
                    ", Container=" + sanitizer.Container(trigger.ContainerId) +
                    (string.IsNullOrEmpty(trigger.ProtocolId) ? "" : ", Protocol=" + trigger.ProtocolId));
            }
            AppendSlot(sb, "连接时声音输出", config.Connected == null ? null : config.Connected.Output, playback, 0, sanitizer);
            AppendSlot(sb, "连接时麦克风", config.Connected == null ? null : config.Connected.Microphone, capture, 1, sanitizer);
            AppendSlot(sb, "断开时声音输出", config.Disconnected == null ? null : config.Disconnected.Output, playback, 0, sanitizer);
            AppendSlot(sb, "断开时麦克风", config.Disconnected == null ? null : config.Disconnected.Microphone, capture, 1, sanitizer);
            if (trigger != null && trigger.Kind == TriggerKind.Hid)
            {
                EndpointTarget referenceTarget = config.ReferenceTarget;
                if (referenceTarget == null && !string.IsNullOrEmpty(config.ReferenceEndpointId))
                {
                    Endpoint matchedRef = playback.AllEndpoints.FirstOrDefault(e => e.Flow == 0 && DeviceIdentity.Same(e.Id, config.ReferenceEndpointId));
                    referenceTarget = matchedRef != null ? EndpointTarget.For(matchedRef) : new EndpointTarget { EndpointId = config.ReferenceEndpointId, DisplayName = Settings.ReferenceName };
                }
                AppendSlot(sb, "HID 关联播放设备", referenceTarget, playback, 0, sanitizer);
            }
            if (current.SuggestedHeadset != null)
                sb.AppendLine("- 自动推荐耳机: " + sanitizer.Scrub(current.SuggestedHeadset.Name) + " [" + sanitizer.Endpoint(current.SuggestedHeadset.Id) + "]");
            if (current.SuggestedSpeaker != null)
                sb.AppendLine("- 自动推荐扬声器: " + sanitizer.Scrub(current.SuggestedSpeaker.Name) + " [" + sanitizer.Endpoint(current.SuggestedSpeaker.Id) + "]");
            sb.AppendLine();

            sb.AppendLine("## 当前系统默认设备");
            AppendDefaults(sb, "播放", current.DefaultNames, current.DefaultIds, sanitizer);
            AppendDefaults(sb, "麦克风", current.CaptureDefaultNames, current.CaptureDefaultIds, sanitizer);
            sb.AppendLine();

            sb.AppendLine("## 音频端点列表");
            HashSet<string> referencedIds = CollectReferencedIds(config);
            HashSet<string> referencedStables = CollectReferencedStables(config);
            HashSet<string> referencedContainers = CollectReferencedContainers(config, playback.AllEndpoints.Concat(capture.AllEndpoints), referencedIds);
            AppendEndpoints(sb, "播放端点", playback.AllEndpoints, referencedIds, referencedStables, referencedContainers, sanitizer);
            AppendEndpoints(sb, "麦克风端点", capture.AllEndpoints, referencedIds, referencedStables, referencedContainers, sanitizer);
            sb.AppendLine();

            string[] recent = logLines ?? new string[0];
            sb.AppendLine("## 最近日志（最新 " + recent.Length + " 条）");
            if (recent.Length == 0) sb.AppendLine("（暂无日志记录）");
            else foreach (string line in recent) sb.AppendLine(sanitizer.Scrub(line));

            return sb.ToString();
        }

        public static string Export(SwitchStatus status, Settings settings, string outputPath = null)
        {
            string report = Build(status, settings, ReadRecentLogs(), Startup.Enabled);
            string target = outputPath;
            if (string.IsNullOrEmpty(target))
            {
                Directory.CreateDirectory(AppFiles.ReportsFolder);
                target = Path.Combine(AppFiles.ReportsFolder, "AudioFollow-report-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt");
            }
            else
            {
                string parent = Path.GetDirectoryName(Path.GetFullPath(target));
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            }
            File.WriteAllText(target, report, new UTF8Encoding(true));
            if (string.IsNullOrEmpty(outputPath)) PruneOldReports();
            return target;
        }

        public static void ExportAndReveal(IWin32Window owner, SwitchStatus status, Settings settings)
        {
            try
            {
                string path = Export(status, settings);
                try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch { }
                MessageBox.Show(owner,
                    "已生成脱敏报错报告，可直接发给开发者排查问题：\r\n\r\n" + path +
                    "\r\n\r\n（已自动隐藏设备标识、蓝牙地址和本机路径，发送前可自行打开查看。）",
                    "声随 AudioFollow · 导出报错报告", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                try { AppFiles.Log("REPORT EXPORT ERROR " + FormatException(ex)); } catch { }
                MessageBox.Show(owner, "导出报错报告失败：" + ex.Message, "声随 AudioFollow", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        static void PruneOldReports()
        {
            try
            {
                if (!Directory.Exists(AppFiles.ReportsFolder)) return;
                var files = new DirectoryInfo(AppFiles.ReportsFolder).GetFiles("AudioFollow-report-*.txt")
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Skip(MaxSavedReports);
                foreach (FileInfo file in files) { try { file.Delete(); } catch { } }
            }
            catch { }
        }

        static void AppendSlot(StringBuilder sb, string label, EndpointTarget target, AudioSnapshot snapshot, int flow, Sanitizer sanitizer)
        {
            if (target == null) { sb.AppendLine("- " + label + ": (未配置)"); return; }
            string status = DescribeTarget(target, snapshot, flow);
            if (target.KeepCurrent) { sb.AppendLine("- " + label + ": 保持当前 (" + status + ")"); return; }
            sb.AppendLine("- " + label + ": " + sanitizer.Scrub(string.IsNullOrEmpty(target.DisplayName) ? "(无名称)" : target.DisplayName) +
                " | Id=" + sanitizer.Endpoint(target.EndpointId) +
                (string.IsNullOrEmpty(target.StableId) ? "" : " | Stable=" + sanitizer.Stable(target.StableId)) +
                (DeviceIdentity.ValidContainer(target.ContainerId) ? " | Container=" + sanitizer.Container(target.ContainerId) : "") +
                (target.FormFactor.HasValue ? " | Form=" + target.FormFactor.Value : "") +
                " | Status=" + status);
        }

        static void AppendDefaults(StringBuilder sb, string label, string[] names, string[] ids, Sanitizer sanitizer)
        {
            string[] roles = { "Console", "Multimedia", "Communications" };
            for (int i = 0; i < roles.Length; i++)
            {
                string name = names != null && i < names.Length ? names[i] : null;
                string id = ids != null && i < ids.Length ? ids[i] : null;
                sb.AppendLine("- " + label + " [" + roles[i] + "]: " +
                    (string.IsNullOrEmpty(name) ? "(无)" : sanitizer.Scrub(name)) +
                    (string.IsNullOrEmpty(id) ? "" : " (" + sanitizer.Endpoint(id) + ")"));
            }
        }

        static void AppendEndpoints(StringBuilder sb, string heading, IEnumerable<Endpoint> source,
            HashSet<string> referencedIds, HashSet<string> referencedStables, HashSet<string> referencedContainers, Sanitizer sanitizer)
        {
            Endpoint[] endpoints = source == null ? new Endpoint[0] : source.ToArray();
            int active = endpoints.Count(e => e.State == 1);
            int unplugged = endpoints.Count(e => e.State == 8);
            int disabled = endpoints.Count(e => e.State == 2);
            int notPresent = endpoints.Count(e => e.State == 4);
            sb.AppendLine("### " + heading + "（共 " + endpoints.Length + "：Active=" + active +
                ", Unplugged=" + unplugged + ", Disabled=" + disabled + ", NotPresent=" + notPresent + "）");

            var shown = endpoints.Where(e =>
                e.State != 4 ||
                referencedIds.Contains(e.Id ?? "") ||
                (!string.IsNullOrEmpty(e.StableId) && referencedStables.Contains(e.StableId)) ||
                (DeviceIdentity.ValidContainer(e.ContainerId) && referencedContainers.Contains(e.ContainerId.Trim().Trim('{', '}'))))
                .OrderBy(e => e.State == 1 ? 0 : e.State == 8 ? 1 : e.State == 2 ? 2 : 3)
                .ThenBy(e => e.Name)
                .ToArray();

            foreach (Endpoint e in shown)
            {
                sb.AppendLine("  * [" + StateName(e.State) + "] " + sanitizer.Scrub(e.Name) +
                    " | Id=" + sanitizer.Endpoint(e.Id) +
                    (string.IsNullOrEmpty(e.StableId) ? "" : " | Stable=" + sanitizer.Stable(e.StableId)) +
                    " | Container=" + sanitizer.Container(e.ContainerId) +
                    (string.IsNullOrEmpty(e.Transport) ? "" : " | Transport=" + e.Transport) +
                    (e.FormFactor.HasValue ? " | Form=" + e.FormFactor.Value : "") +
                    (e.HandsFree ? " | HandsFree=true" : "") +
                    (string.IsNullOrEmpty(e.Diagnostic) ? "" : " | Diag=" + sanitizer.Scrub(e.Diagnostic)));
            }
            int omitted = endpoints.Length - shown.Length;
            if (omitted > 0) sb.AppendLine("  * （已省略 " + omitted + " 个未关联配置的 NotPresent 历史端点）");
        }

        static HashSet<string> CollectReferencedIds(Settings config)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<EndpointTarget> add = t => { if (t != null && !string.IsNullOrEmpty(t.EndpointId)) set.Add(t.EndpointId); };
            if (config.Connected != null) { add(config.Connected.Output); add(config.Connected.Microphone); }
            if (config.Disconnected != null) { add(config.Disconnected.Output); add(config.Disconnected.Microphone); }
            add(config.ReferenceTarget);
            return set;
        }

        static HashSet<string> CollectReferencedStables(Settings config)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            Action<EndpointTarget> add = t => { if (t != null && !string.IsNullOrEmpty(t.StableId)) set.Add(t.StableId); };
            if (config.Connected != null) { add(config.Connected.Output); add(config.Connected.Microphone); }
            if (config.Disconnected != null) { add(config.Disconnected.Output); add(config.Disconnected.Microphone); }
            add(config.ReferenceTarget);
            return set;
        }

        static HashSet<string> CollectReferencedContainers(Settings config, IEnumerable<Endpoint> endpoints, HashSet<string> referencedIds)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string> addContainer = value => {
                if (DeviceIdentity.ValidContainer(value)) set.Add(value.Trim().Trim('{', '}'));
            };
            Action<EndpointTarget> addTarget = t => { if (t != null) addContainer(t.ContainerId); };
            if (config.Connected != null) { addTarget(config.Connected.Output); addTarget(config.Connected.Microphone); }
            if (config.Disconnected != null) { addTarget(config.Disconnected.Output); addTarget(config.Disconnected.Microphone); }
            addTarget(config.ReferenceTarget);
            if (endpoints != null)
                foreach (Endpoint e in endpoints)
                    if (e != null && referencedIds.Contains(e.Id ?? "")) addContainer(e.ContainerId);
            return set;
        }

        static string CollapseWhitespace(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return text.Replace("\r", " ").Replace("\n", " ").Trim();
        }

        sealed class Sanitizer
        {
            readonly Dictionary<string, string> endpoints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<string, string> stables = new Dictionary<string, string>(StringComparer.Ordinal);
            readonly Dictionary<string, string> containers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<string, string> triggers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<string, string> guids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            readonly List<KeyValuePair<string, string>> exactTokens = new List<KeyValuePair<string, string>>();
            readonly string userName, machineName;
            bool sorted;

            public Sanitizer(string userName, string machineName)
            {
                this.userName = userName ?? "";
                this.machineName = machineName ?? "";
            }

            public void RegisterSettings(Settings config)
            {
                if (config == null) return;
                if (config.Trigger != null) { Trigger(config.Trigger.DeviceId); Container(config.Trigger.ContainerId); }
                RegisterTarget(config.Connected == null ? null : config.Connected.Output);
                RegisterTarget(config.Connected == null ? null : config.Connected.Microphone);
                RegisterTarget(config.Disconnected == null ? null : config.Disconnected.Output);
                RegisterTarget(config.Disconnected == null ? null : config.Disconnected.Microphone);
                RegisterTarget(config.ReferenceTarget);
                Endpoint(config.HeadsetEndpointId);
                Endpoint(config.MonitorEndpointId);
                Endpoint(config.ReferenceEndpointId);
                Endpoint(config.HeadsetMicrophoneId);
                Endpoint(config.FallbackMicrophoneId);
            }

            public void RegisterStatus(SwitchStatus status)
            {
                if (status == null) return;
                if (status.Trigger != null) { Trigger(status.Trigger.DeviceId); Container(status.Trigger.ContainerId); }
                RegisterEndpoints(status.Endpoints);
                RegisterEndpoints(status.CaptureEndpoints);
                if (status.DefaultIds != null) foreach (string id in status.DefaultIds) Endpoint(id);
                if (status.CaptureDefaultIds != null) foreach (string id in status.CaptureDefaultIds) Endpoint(id);
                if (status.SuggestedHeadset != null) { Endpoint(status.SuggestedHeadset.Id); Stable(status.SuggestedHeadset.StableId); }
                if (status.SuggestedSpeaker != null) { Endpoint(status.SuggestedSpeaker.Id); Stable(status.SuggestedSpeaker.StableId); }
            }

            void RegisterTarget(EndpointTarget target)
            {
                if (target == null) return;
                Endpoint(target.EndpointId);
                Stable(target.StableId);
                Container(target.ContainerId);
            }

            void RegisterEndpoints(Endpoint[] list)
            {
                if (list == null) return;
                foreach (Endpoint e in list)
                {
                    if (e == null) continue;
                    Endpoint(e.Id);
                    Stable(e.StableId);
                    Container(e.ContainerId);
                    Trigger(e.InstanceId);
                    Trigger(e.TransportInstanceId);
                }
            }

            public string Endpoint(string id)
            {
                if (string.IsNullOrEmpty(id)) return "(空)";
                string token;
                if (!endpoints.TryGetValue(id, out token))
                {
                    token = "EP-" + (endpoints.Count + 1).ToString("D2");
                    endpoints[id] = token;
                    AddExact(id, token);
                }
                return token;
            }

            public string Stable(string id)
            {
                if (string.IsNullOrEmpty(id)) return "(空)";
                string token;
                if (!stables.TryGetValue(id, out token))
                {
                    token = "STABLE-" + (stables.Count + 1).ToString("D2");
                    stables[id] = token;
                    AddExact(id, token);
                }
                return token;
            }

            public string Container(string id)
            {
                if (string.IsNullOrEmpty(id)) return "(空)";
                string trimmed = id.Trim().Trim('{', '}');
                if (string.Equals(trimmed, BaseContainer, StringComparison.OrdinalIgnoreCase)) return "BASE-CONTAINER";
                string token;
                if (!containers.TryGetValue(trimmed, out token))
                {
                    token = "CONTAINER-" + (containers.Count + 1).ToString("D2");
                    containers[trimmed] = token;
                    AddExact(id, token);
                    if (!string.Equals(trimmed, id, StringComparison.OrdinalIgnoreCase)) AddExact(trimmed, token);
                }
                return token;
            }

            public string Trigger(string id)
            {
                if (string.IsNullOrEmpty(id)) return "(空)";
                string token;
                if (!triggers.TryGetValue(id, out token))
                {
                    string prefix = "TRG";
                    Match vidPid = VidPidRegex.Match(id);
                    if (vidPid.Success) prefix = "HID(" + vidPid.Groups[1].Value.ToUpperInvariant() + ":" + vidPid.Groups[2].Value.ToUpperInvariant() + ")";
                    else if (id.StartsWith("usb:", StringComparison.OrdinalIgnoreCase)) prefix = "USB";
                    else if (id.IndexOf("Bluetooth", StringComparison.OrdinalIgnoreCase) >= 0) prefix = "BT-AEP";
                    token = prefix + "#" + (triggers.Count + 1).ToString("D2");
                    triggers[id] = token;
                    AddExact(id, token);
                }
                return token;
            }

            string FallbackGuid(string guid)
            {
                if (string.Equals(guid, BaseContainer, StringComparison.OrdinalIgnoreCase)) return "BASE-CONTAINER";
                string token;
                if (containers.TryGetValue(guid, out token)) return token;
                if (!guids.TryGetValue(guid, out token))
                {
                    token = "GUID-" + (guids.Count + 1).ToString("D2");
                    guids[guid] = token;
                }
                return token;
            }

            void AddExact(string raw, string replacement)
            {
                if (string.IsNullOrEmpty(raw) || raw.Length < 8) return;
                exactTokens.Add(new KeyValuePair<string, string>(raw, replacement));
                sorted = false;
            }

            public string Scrub(string text)
            {
                if (string.IsNullOrEmpty(text)) return "";
                if (!sorted)
                {
                    exactTokens.Sort((a, b) => b.Key.Length.CompareTo(a.Key.Length));
                    sorted = true;
                }
                string result = text;
                foreach (var pair in exactTokens)
                    result = ReplaceIgnoreCase(result, pair.Key, pair.Value);

                result = StableIdRegex.Replace(result, m => Stable(m.Value));
                result = EndpointIdRegex.Replace(result, m => Endpoint(m.Value));
                result = HidPathRegex.Replace(result, m => Trigger(m.Value));
                result = BtAepRegex.Replace(result, "<BT-AEP>");
                result = BtMacRegex.Replace(result, "<BT-MAC>");
                result = BtDevHexRegex.Replace(result, "DEV_<BT-MAC>");
                result = GuidRegex.Replace(result, m => FallbackGuid(m.Value));
                result = UserProfileRegex.Replace(result, "<USER_PROFILE>");

                if (userName.Length >= 3)
                {
                    result = Regex.Replace(result, @"\\" + Regex.Escape(userName) + @"(?=[\\\s""'|;]|$)", @"\<USER>", RegexOptions.IgnoreCase);
                    if (!CommonWords.Contains(userName))
                        result = Regex.Replace(result, @"(?<![A-Za-z0-9_])" + Regex.Escape(userName) + @"(?![A-Za-z0-9_])", "<USER>", RegexOptions.IgnoreCase);
                }
                if (machineName.Length >= 3 && !CommonWords.Contains(machineName))
                    result = Regex.Replace(result, @"(?<![A-Za-z0-9_])" + Regex.Escape(machineName) + @"(?![A-Za-z0-9_])", "<HOST>", RegexOptions.IgnoreCase);

                return result;
            }

            static string ReplaceIgnoreCase(string input, string search, string replacement)
            {
                int index = input.IndexOf(search, StringComparison.OrdinalIgnoreCase);
                if (index < 0) return input;
                var sb = new StringBuilder(input.Length);
                int last = 0;
                while (index >= 0)
                {
                    sb.Append(input, last, index - last);
                    sb.Append(replacement);
                    last = index + search.Length;
                    index = input.IndexOf(search, last, StringComparison.OrdinalIgnoreCase);
                }
                sb.Append(input, last, input.Length - last);
                return sb.ToString();
            }
        }
    }
}
