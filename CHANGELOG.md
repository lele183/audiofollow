# Changelog

## 1.3.0-preview.4 — 2026-12-08

- Add two-tier endpoint identity recovery: when Windows / NVIDIA HDMI & DisplayPort audio reassigns KS wave pins on reboot and changes both `EndpointId` and `PKEY_AudioEndpoint_StableId`, safely recover via unique non-base `ContainerId` + `FormFactor` + `PKEY_AudioEndpoint_JackSubType` (with fallback reading from still-present `NotPresent` records while preserving `Disabled`/`Unplugged` and base-container safety guards).
- Auto-persist backfilled identity metadata (`StableId`, `ContainerId`, `FormFactor`, `JackSubType`) and confirmed rebound `EndpointId` values (after 1500ms stability) back to `settings.json`, syncing live tray and clean settings-window state without overwriting unsaved user drafts.
- Fix settings dropdowns after endpoint recovery so dead `NotPresent` duplicates are hidden, duplicate names are numbered per device name, and saving persists the active replacement `EndpointId` and full identity metadata.
- Harden 2.4G HID detection (`HeadsetSensor`): drain up to 16 queued input reports per poll, automatically reopen stalled handles on silence (`15s → 30s → 60s` backoff on initial handshake and after `45s` verified silence), report clear zero-RX diagnostics, and include `TxQueries`/`RxReports`/`Reopens`/`LastRxUtc` in status and sanitized diagnostic reports.
- Add a 2000ms runtime transient availability grace window in `Automatic` mode to absorb brief display-sleep/hotplug/audio-service blinks without false error banners or tray flicker.
- Expand automated verification to 161 offline checks plus rebound-dropdown and persisted-settings sync UI checks.

## 1.3.0-preview.3 — 2026-12-01

- Add one-click sanitized diagnostic/error report export in the tray menu, settings window ("导出报错报告"), and CLI (`--export-report [path]`), automatically redacting raw endpoint IDs, StableIds, container GUIDs, HID instance paths, Bluetooth addresses, and user profile paths into consistent correlation tokens.
- Enhance error logs with exception types, HRESULTs, collapsed single-line stack traces, target endpoint unavailability states (`Disabled`/`Unplugged`/`NotPresent`/`Missing`), and global unhandled/unobserved task exception handlers.
- Expand automated verification to 121 offline checks plus export-button UI verification.

## 1.3.0-preview.2 — 2026-12-01

- Add a first-setup automatic headset recommendation and speaker fallback without requiring beginners to choose a trigger protocol.
- Follow confirmed headset connections after saving, with a plain-language option to switch to a newly connected second headset.
- Prefer the selected headset, use Bluetooth as a tie-breaker, and retain the existing disconnected-output fallback.
- Recheck endpoints during startup and resume, retain unavailable saved choices, and support exact unique persisted Windows StableId recovery.
- Prevent mouse wheel scrolling over closed dropdown selectors from accidentally changing device selections; forward wheel events to the scrollable settings container.
- Add read-only AudioFollowLab trace capture and offline A/B replay tools (`tools/AudioFollowLab*`, `docs/AUDIOFOLLOW-LAB.zh-CN.md`).
- Expand automated verification to 112 offline checks and 11 native UI layouts/interaction checks (including closed-dropdown scroll safety).
- Preserve manual trigger and virtual-output configurations; full physical trigger and sleep/resume sign-off for formal v1.3.0 remains pending.

## 1.3.0-preview.1 — 2026-10-22

- Select one replaceable trigger: validated 2.4G HID, USB audio availability, or actual Bluetooth AEP connection.
- Add fixed device/transport identities, independent connected/disconnected output and microphone actions, and explicit Keep current.
- Preserve original HID protocol safeguards; add deterministic 500ms/1500ms debounce, unknown-state protection, generation-safe replacement and notification-first detection.
- Recommend targets only for unique PnP container associations; preserve fallback targets and require Save and apply for all route edits.
- Back up pre-v1.3 settings before the first upgraded save; retain legacy CLI route aliases and extend read-only diagnostics.
- Pass 88 offline checks, 10 UI layouts/interactions and 14 real-state/routing/lifecycle checks, including 12 real detector replacements.
- Prerelease only: physical headset power, USB unplug, Bluetooth connection/radio and sleep/resume cycles remain unverified in this iteration. See docs/ACCEPTANCE-v1.3.md.
## 1.2.0 — 2026-10-22

- Rename the application to 声随 · AudioFollow, with a new executable, data directory, startup entry, and IPC identity.
- Follow the headset route for all three microphone roles, with separate headset and desktop input selections.
- Preserve current input when its configured microphone is missing or ambiguous; keep playback switching independent from input failures.
- Add an option to disable microphone following, independent input/output cards, keyboard focus, named selectors, and scrollable device configuration.
- Adapt foundational control and accessibility ideas from Appica UI without adding a web framework or runtime dependency.
- Migrate legacy device settings without overwriting new preferences; gracefully stop the old app and replace its known login entry.
- Add ten microphone/legacy-settings regression checks and expand UI validation to nine layouts and microphone controls.

## 1.1.0 — 2026-10-22

- Keep an overlapped HID read armed and reuse its event and unmanaged buffers.
- Wake on HID and audio notifications; reduce fallback audio enumeration to 30 seconds.
- Cache the process ID, reduce idle status writes to 30 seconds, and expose diagnostic work counters.
- Replace tray/window polling timers with coalesced state notifications.
- Redesign the Chinese settings window around current output, mode selection, and expandable device settings.
- Add deterministic UI previews, installed-app smoke checks, performance measurements, and reproducible packaging.
- Add a Windows build/test workflow, documentation, and SHA-256 release assets.

## 1.0.0 — 2026-10-22

- Initial verified Windows utility for Razer Barracuda X 2022 receiver 1532:0552.
- Read-only E3 queries and passive wireless events; all three playback roles switch together.
- Tray controls, Chinese settings, global shortcuts, current-user startup, installer and uninstaller.
