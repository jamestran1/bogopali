# Active Event Tap for the macOS Input Hook

On macOS, Pāli Key's input adapter is an **active** `CGEventTap` (`kCGEventTapOptionDefault`) that swallows keystrokes itself, so Core's `KeyDecision` contract stays unchanged: `Swallow` stops the key, and `Replace` sends `EraseCount` Backspaces where `EraseCount` excludes the trigger, exactly as on Windows. This is a sandboxed Mac App Store app, yet it asks for **Accessibility** ("Device Control and Data Access" on macOS 27) on top of Input Monitoring, because an active tap cannot be created without it. A sandboxed prototype ([#35](https://github.com/jamestran1/bogopali/issues/35)) showed that with both grants the active tap swallows keys, performs Replacement with no visible flash, recognises its own tagged events, and swallows `Alt + \`` (Option + \`) with no dead-key leak, so the default Toggle Hotkey stays the same on both platforms.

## Considered Options

- **Listen-only tap (`kCGEventTapOptionListenOnly`)**: needs only Input Monitoring, and Replacement still has no visible flash. But it cannot swallow, so `Option + \`` leaks a grave accent and every Replacement has to erase the trigger too. That means either the adapter quietly emulating swallow or a capability flag that pushes the platform difference into `InputEngine`. Rejected because the active tap honours the existing contract as it is.
- **Runtime fallback to listen-only when Accessibility is missing**: rejected. Two tap modes would double the adapter's behaviour and test matrix, and a degraded mode that leaks the hotkey is more confusing than a clear request to grant Accessibility. A missing grant is a permission onboarding problem, not an adapter mode.

## Consequences

- The App Store build declares only `com.apple.security.app-sandbox`; the Accessibility request is the main App Review risk and must be explained in the review notes.
- If App Review refuses the Accessibility request, the fallback is the listen-only design above, together with a Toggle Hotkey that produces no character when it leaks. This is a new decision, not a switch to flip.
- The adapter matches the Toggle Hotkey's key through the current keyboard layout with modifiers stripped (`UCKeyTranslate`), mirroring `VkKeyScanEx` on Windows, because Option changes the characters a key produces on macOS.
- `Hotkey` parsing accepts `Option`/`Opt` for Alt and `Cmd`/`Command` for Win on every platform; the stored form and the enum keep their current names.
