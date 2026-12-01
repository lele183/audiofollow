# AudioFollow 只读实验报告

## 实机观测

2026 年 12 月 1 日，Windows 11 25H2（26200.9457）。两次独立启动采集器，各设置 12 秒，分别得到 26 帧、24 条事件。首帧分别是 `22:18:12Z`、`22:18:26Z`。两轮的端点假名、StableId 假名、端点状态和六个默认角色一致。五个保存槽位都找到原来的 Active 端点，对应四个不同 ID。A/B 实机回放都恢复五个原选择，手动配置使首次自动识别完全跳过，两组均产生零条首次识别决策。

| 方向 | Active (1) | Disabled (2) | NOTPRESENT (4) | Unplugged (8) |
|---|---:|---:|---:|---:|
| 播放 | 6 | 6 | 41 | 2 |
| 录音 | 3 | 8 | 28 | 2 |

96 个端点均读到 `FormFactor` 和 `StableId`。39 个端点落在基础容器，57 个是非基础容器。只有 9 个端点可取祖先链，另 87 个返回 `CR_NO_SUCH_DEVNODE`（69 个 NOTPRESENT、14 个 Disabled、4 个 Unplugged）。38 个 NOTPRESENT 端点的友好名读取返回 `E000020B`。这些端点仍保留状态和其余可用属性。两轮四个已选端点的原 ID、四个对应 StableId 均通过只读 `GetDevice` 查询到 Active 端点。端点到达、移除、默认角色变化及系统恢复均未在采集窗内观测到。

`PKEY_AudioEndpoint_StableId` 是 Windows 11 24H2 起的可选 `VT_LPWSTR`，按 opaque、区分大小写的字符串处理。微软官方 `mmdeviceapi.h` 将它定义为 `{1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E}, 12`，本机安装的旧 SDK 头文件缺少这一项。运行时读取区分可用、空值、类型不符及读取错误。微软文档允许用此值调用 `IMMDeviceEnumerator::GetDevice`。 [Microsoft Learn · StableId](https://learn.microsoft.com/en-us/windows/win32/coreaudio/pkey-audioendpoint-stableid) · [微软 mmdeviceapi.h](https://github.com/microsoft/win32metadata/blob/c16762d41f1bd641ff8c4389ebf16ee50747129f/generation/WinSDK/RecompiledIdlHeaders/um/mmdeviceapi.h)

托盘状态通过现有 `--status` 的 IPC 协议读取。两轮首尾均为 `Automatic`，HID 状态均为 `Disconnected`。HID 触发身份独立于已保存的播放和录音槽位。USB 采样可见 11 个当前存在的物理 devnode，未见插入或移除差分。每轮收到 19 个 WinRT AEP Added、4 个 Updated、1 个 Removed，均发生在初始枚举，结束时仍为 `Started`。末帧有 13 个已配对未连接、4 个未配对未连接、1 个已配对已连接，后者没有同容器的 Active 蓝牙音频端点。实机 A2DP/HFP 概要均未知。Windows 11 也可能将 A2DP/HFP 合在单一端点，经典蓝牙祖先链不足时应继续显示未知。 [Microsoft Learn · Bluetooth Classic audio](https://learn.microsoft.com/en-us/windows-hardware/drivers/bluetooth/bluetooth-classic-audio)

当前配置及两份滚动日志均可读。白名单扫描覆盖 14,677 行，命中通用输出不可用 80 次、麦克风不可用 18 次、输出切换失败 5 次、恢复标记 0 次。393 行中的默认角色 ID 格式令牌与已保存 ID 有交集。日志提供过往不可用的线索，缺少全状态枚举、原 ID 复查、历史身份特征和时间关联，无法从这些记录判断一次具体的失效是晚到、暂时禁用、拔出还是换 ID。

生产 `AudioCore` 枚举掩码为 `0x0B`，因此 Windows 中仍保留的 `NOTPRESENT` 对象在生产列表里表现为缺席。`SettingsForm` 的目标下拉框保留缺席的已存条目并显示不可用，Disabled/Unplugged 则仍出现在生产枚举中但不能成为可应用目标。触发列表另有「当前未枚举到」，`Engine` 的输出错误还取决于当前模式和所选路由。上述提示来自不同层，本次快照中的五个保存槽位均就绪，未重现用户遇到的启动或恢复瞬态。

## 同轨迹 A/B

恢复 A 首先复查保存的 EndpointId，Active 时直接用原 ID。启动和恢复给设备 1,000 ms 容错。恢复 B 同样保留原 ID，在连续两个完整快照且缺失或 NOTPRESENT 持续至少 1,000 ms 后，才接受同方向唯一的已记录 StableId。再往后才考虑同向、同非基础容器、已验证端点特征的唯一 Active 替代。其他同特征的非 Active 候选，以及特征不足以排除的同容器候选，都会阻止猜绑。Disabled、Unplugged 或直接查询不一致时保留选择。旧配置仅存名字和失效 ID 时也保留选择。

首次识别 A 从当前可用端点、形态及连接证据判断。B 增加本次实际观察到的物理 USB devnode 出现、蓝牙连接属性明确转为 `true`、独立模拟插孔端点从 Unplugged 到 Active。蓝牙须为同有效容器、同传输协议且 `IsConnected=true` 的音频端点，等待 AEP 枚举以确认候选范围。A2DP 优先，HFP 只记录通话证据。USB 接收器 Active 或新出现只证明接收器在场，同容器匹配的已适配 HID 电源信号可加强证据。有独立证据的有线耳机即使报告 Speakers 仍可进入候选，单凭 USB、蓝牙或 Speakers 形态不足。共用扬声器端点且没有插孔事件时为未知。

30 条预标注模拟轨迹，A/B 各遍历同样的 24 种策略组合，合计 1,440 个场景运行及 8,120 条断言。下表使用 `Auto / NoPreference / 不抢占 / 断开不回外放` 作为比较基线。首次识别仅对有充分证据、预标为可选的目标计算漏选，要求确认单列。恢复的「待人工」表示预标需人工核对的保存选择仍未恢复。

| 实验 | A 误选 / 漏选 / 重复 / 需人工 | B 误选 / 漏选 / 重复 / 需人工 |
|---|---|---|
| 保存目标恢复 | 0 / 3 / 0 / 10 | 0 / 0 / 0 / 7 |
| 首次耳机识别 | 0 / 2 / 0 / 2 | 0 / 0 / 0 / 1 |

恢复的三条差异是新 EndpointId 保留原 StableId、StableId 更换但原 ID 已 NOTPRESENT 且容器特征匹配、StableId 缺失但容器特征匹配。首次识别的两条差异是两副同类蓝牙耳机中只有一副有本次连接证据，以及独立模拟插孔转为 Active。两副音频设备跨传输类型且无优先偏好时，A/B 均要求确认。

回放每次决策保留 `MonoMs`、`UtcIso` 和 `ActiveToDecisionMs`。能匹配 MMDevice 状态事件时从事件起算，只有快照时从首次观测 Active 起算。模拟中原 ID 延后激活的决策耗时 100 ms，USB 有线为 350 ms，独立插孔为 375 ms。启动前已连接的蓝牙在 AEP 枚举完成后决策，从首次观测 Active 起为 650 ms。新 EndpointId 仍匹配原 StableId 的快照耗时 1,000 ms。首次识别参数为 250 ms 防抖与 1,500 ms 事件窗口。这些时间包含夹具采样间隔，实机快照没有物理连接到决策的延迟样本。进程内时钟用 `MonoMs`，同毫秒时用 `Sequence` 排序。跨进程或重启通过假名和 UTC 对照。

## 建议与待定项

生产最小改动可先做原 ID 延后复查及更准确的提示。分别提示等待枚举、端点 Disabled/Unplugged、缺席或 NOTPRESENT，并保留现有手配路由。以后若要支持 B，在可信的 Active 快照确认手动选择时，才为该选择记录 StableId 和验证过的特征，给失效旧配置展示显式重选。容器和通用音频特征做弱后备，需要实机验证。首次识别适合作为独立预览入口，保留未知、实际连接和首次接入三种信息，再把决策交给策略。

以下均留给用户决定：

1. 证据足够时直接自动切换，还是先让用户确认。
2. 蓝牙和有线都满足时，优先蓝牙、优先有线，还是询问。
3. 当前耳机工作时，后接入的第二副耳机是否抢占。
4. 原耳机明确断开且无其他合格耳机时，保留当前路由还是回扬声器。

剩余实机验证包括真正冷启动、重开托盘及睡眠恢复，分别记录原 ID 的晚到或换新。还需验证蓝牙枚举完成及实际连接边沿、统一端点的媒体/通话证据、两副耳机、普通 USB 接收器关机、新插物理 USB，以及共用/独立 3.5 mm 插孔。当前 `VerifiedWired` 来自模拟预标注，实机采集器尚无通用方法确认 USB 端点是有线耳机还是无线接收器。以后若主动操作硬件，先采一轮静态快照，再在用户操作期间开较长采集窗。USB 差分证明设备首次在该窗内被枚举，驱动重枚举也可能产生差分，轮询可能错过很短的变化。Windows 没有暴露共享插孔证据时继续留未知。

## 复跑与产物

在仓库根目录运行：

```powershell
.\tools\AudioFollowLab.ps1 -Mode Test
.\Test.ps1
.\tools\AudioFollowLab.ps1 -Mode Collect -Seconds 12
Copy-Item -LiteralPath build\AudioFollowLab.live.json -Destination build\AudioFollowLab.session1.json
.\tools\AudioFollowLab.ps1 -Mode Collect -Seconds 12
.\tools\AudioFollowLab.ps1 -Mode Replay -Trace build\AudioFollowLab.live.json -Output build\AudioFollowLab.live-replay.json
```

采集器接受 2–120 秒，初末两帧外约每 250 ms 请求一帧，最多 240 帧和 2,048 条结构化事件。只读注册 MMDevice、WinRT 和系统电源通知。启动与结束尝试现有托盘状态 IPC。缺少匹配的托盘 HID 状态时保留未知。采集输出和随机盐位于已忽略的 `build`，保留盐可跨采集启动延续假名。随机盐仅留本机。容器假名仍为 GUID，基础容器和协议常量原样记录。设备名、实例和端点身份在输出前转成假名，日志和托盘文本仅做白名单分类。

仓库现有 `Test.ps1` 的 88 项通过。现有 UI 夹具保留断言和绘制，在临时副本中关闭 PNG 保存后通过 10 个布局检查，临时副本已清除。原型使用 [CompilerReferences.ps1](../CompilerReferences.ps1)，编译单独 EXE。`src/`、用户配置和 Windows 默认路由保持原状。

- [采集与回放入口](../tools/AudioFollowLab.ps1) · [只读采集实现](../tools/AudioFollowLabCapture.cs) · [判定与回放实现](../tools/AudioFollowLab.cs)
- [模拟轨迹](../tests/AudioFollowLab.traces.json) · 本地回放与采集产物默认输出到被 Git 忽略的 `build/` 目录（如 `build/AudioFollowLab.replay.json`、`build/AudioFollowLab.live.json`）
