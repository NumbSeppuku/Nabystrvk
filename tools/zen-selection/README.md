# Zen selected-text Quick Answer (experimental)

This is a separate mode. The existing manual Quick Answer shortcut, composer, and screen picker are unchanged. Zen mode starts off in both the add-on and NabyScape.

With both settings on, highlight one question ending in `?` and at least two choices on separate lines, numbered `A.`, `B.`, and so on. Invoke the Zen add-on's command from that same tab. It reads only the current selection from the top-level page; it does not inspect neighboring text, iframes, editable fields, screenshots, or audio. Private windows, non-HTTP(S) pages and selections with multiple ranges are declined. Nonstandard or ambiguous formats may need the manual flow.

NabyScape accepts the selection only when its normal Google Gemini chat provider is already configured and the notch is visible and closed. It sends the question and choices as untrusted text with no tools. It checks the returned choice against the selection, shows it in the notch for 10 seconds from the result, and does not put it into NabyScape history or logs. Google Gemini's own processing and retention policies still apply. Click the notch to dismiss, or press Escape while the notch has focus.

## Setup status and removal

This repository does not install the add-on or register a host. Before any live rollout, review the add-on and get a Mozilla-signed build with the exact ID in `extension/manifest.json`. Do not turn off extension signing. Validate on a disposable Windows installation first: a fresh browser profile alone does not isolate registry registration.

On a machine approved for setup, the Mozilla native host manifest must use an absolute path to the reviewed `NabyScape.exe`. Its `allowed_extensions` list must contain only the shipped add-on ID. The documented per-user Gecko host location is `HKCU\Software\Mozilla\NativeMessagingHosts\app.nabyscape.zen_selection` (default value: the absolute manifest path). There is no system-wide setup. The host accepts one bounded text request per invocation and uses a same-user, same-session local pipe; this is not a sandbox between programs already trusted to run as the same Windows user.

No key is assigned automatically. Inspect Zen's **Manage Extension Shortcuts** and NabyScape's current shortcuts. Assign `Ctrl+Alt+A` only after confirming that neither NabyScape nor another app owns it and that Zen actually receives the chord. An assignment shown in Zen is not proof of delivery. If it is already owned, leave the add-on command unassigned and keep manual mode rather than changing any key silently or using `Q`.

To remove: turn off **Zen selected text** in NabyScape, remove the add-on from Zen, and remove only the named per-user registry entry and its dedicated JSON manifest. Do not remove the surrounding Gecko key or the normal NabyScape install.

## Tests

- `node --test tools/zen-selection/extension.test.cjs` uses WebExtension mocks and synthetic selections. No browser profile, screenshot, Gemini, or native registration is used.
- Build the application, then run `py tools/zen-selection/test_isolated_notch.py --exe <worktree-build.exe> --out <new-scratch-directory>`. The private Windows desktop and unique same-user pipe exercise native framing and the real collapsed notch with a synthetic question and mock Gemini; no live install is used.
- For future integration checks on a disposable Windows machine, serve `synthetic.html` from loopback. Test opt-out, the first question alone, a selection spanning more than one question, and the malformed choice list. The command is not a visibility detector: an explicitly selected range can contain content that page styling obscures, so highlight just the intended question and choices.
- These tests do not prove browser-to-host registration or physical shortcut delivery. Those are separate rollout gates.
