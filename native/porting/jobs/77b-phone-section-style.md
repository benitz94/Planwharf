# Job 77b: Phone in the shared section card

Base: refreshed `origin/main`, `2555f95` (#324, which merged job 78a). Branch:
`fix/phone-section-style`. Commit only; no push or merge.

## Scope and assumptions

Apply job 78a's shared section card (`Look.Section` in
`native/Planwharf.Native/Look.cs`, described in [job 78](78-look-sections.md)) to
the Phone block of native Settings, `PhoneSection()` in
`native/Planwharf.Native/MainWindow.Settings.cs`.

This is not a feature change: the same controls, the same text and the same
behaviour. Only the container changes, from a plain heading and explanation to a
`Look.Section` card.

- Icon and colours: `"phone"`, `Palette.Accent`, `Palette.AccentSoft`, the same
  as the existing `SettingsHead` mapping for "Phone".
- Title: `Strings.T("Phone")`.
- Explanation: `Strings.T("Alerts on your phone when work finishes or needs you,
  and short Telegram commands.")`.

## Acceptance

- The Phone block is one `SectionCard` with the same background, border, radius,
  padding and gap as the other sections.
- The title and the explanation are inside the card, and so is everything Phone
  showed before, in the same order: the ntfy switch and topic, the three numbered
  Telegram steps, the token box, the Telegram switch, pairing or the start code,
  the connection status, and **Save and check connection** and **Send test
  alert**.
- Every control stays inside the card, in English and Italian. The card is
  narrower than the panel, so **Send test alert** moves to a second line when
  both buttons do not fit on one.
- No string, event handler or logic changes. The other Settings blocks keep their
  plain headings.
- There is a screenshot from before the card and one from after:
  `docs/design/new-look/sections/phone-before.png` and `phone-after.png`.

## Validation

```
dotnet test native/Planwharf.Native.Tests --filter Phone
dotnet test native/Planwharf.Native.Tests --filter LookSection
```

The screenshot test takes a fresh pair each run, in the test output folder. It
does not compare them with the saved pictures: another computer's fonts must not
fail it.

## Out of scope

The rest of Settings (job 78b), Decisions (job 78c) and the chat's cards (job
78d). No other `SettingsHead(...)` block changes.

## Files changed

- `native/Planwharf.Native/MainWindow.Settings.cs`
- `native/Planwharf.Native.Tests/PhoneSectionTests.cs`
- `docs/design/new-look/sections/phone-before.png` and `phone-after.png`
- `docs/images/phone-settings.png`, retaken for `docs/PHONE.md`
- this sheet, `docs/NEXT-WORK.md` and `docs/BUILT-WITH-PLANWHARF.md`

## Delivery evidence

Built on the requested branch. On Linux, on 14 December 2026, the `Phone` filter
(43 tests), the `LookSection` filter (32 tests) and the whole native test project
(640 tests) passed. The first after picture showed **Send test alert** crossing
the card's right edge; the button row now wraps and the saved pictures are from
after that fix.

Verified independently afterwards on Linux: the `Phone` filter (43 tests) and the
`LookSection` filter (32 tests) passed again on the committed tree, and
`docs/images/phone-settings.png`, the picture in `docs/PHONE.md`, was retaken so
it shows the card. Owner checks and GitHub Windows/macOS/Linux CI remain.
