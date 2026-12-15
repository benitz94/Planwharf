# Job 78: Clear sections everywhere

**Goal.** One section style, so a person can see where each block starts and ends.
No new behaviour: the same words, controls and actions.

The owner said this on 10 December 2026: "you can't tell where each section starts
and ends", across the whole app, not only Settings. Colours are the ones in
[the new look](../../../docs/design/new-look/NEW-LOOK.md).

## Why this is four pull requests

The work touches separate screens that are built in different ways:

| Part | Branch | What it changes |
|---|---|---|
| 78a | `feat/look-sections` | The shared section card in `Look.cs`, used by every screen that already calls `Look.Section`: Team, Progress, Usage, Files, and the "Last 30 days" block of Pull requests. Before and after screenshots of each of those panels. |
| 78b | `feat/look-sections-settings` | Settings. Each block becomes the same card. Phone stays job 77b. |
| 78c | `feat/look-sections-decisions` | The Decisions panel. The open group and the answered group become the same card. A decision stays its own card inside the group. |
| 78d | `feat/look-sections-chat` | The chat's cards (welcome, start, the work card, a decision in the thread) use the same title, one-line explanation, padding and gap. |

Build only the part in hand. Later parts start from `origin/main` after the
previous part is merged, so they pick up the card.

## The section card (78a)

`Look.Section` returns a `SectionCard`.

- A card: background `Palette.Card` (`#1d1a28` in the dark theme), a 1px
  `Palette.Line` border, corner radius 14.
- Padding 16 on every side. Space between the title, the explanation and the
  contents is 8.
- A gap under the card of 16, so two sections do not touch. The line around
  the card is the edge; the gap is the space between edges.
- The title is the existing heading (icon tile plus bold text).
- The explanation is optional. It is one sentence in one text block, in muted
  text, and it wraps when the panel is narrow. An empty explanation, including
  one that is only spaces or line breaks, is the same as none. A sentence with
  spaces around it keeps those spaces. It is not a second heading and not a
  second paragraph.
- Callers still add the section's contents with `Children.Add`. Those contents
  do not change.

`Look.SectionCards` is true in the app. Tests set it to false before opening
a window to photograph the previous plain sections (a heading and a 14px gap,
no card). The flag is read when the section is built. A section already on
screen keeps the look it was built with.

## 78a acceptance

- A section with a title and an explanation shows both, inside the card.
- A section with no explanation has no explanation text.
- Two sections use the same padding, border, radius and gap.
- Team, Progress, Usage, Files and Pull requests each have a screenshot from
  before the card and one from after. The copies for the pull request are in
  `docs/design/new-look/sections/`. The test takes a fresh pair each run and
  checks the side of the window, not those saved files: another computer's
  fonts must not fail it. The side contains more card-coloured pixels after.
  The words on the panel stay.
- Building many sections while the flag stays on produces only cards.
- Turning the flag off does not restyle a card already built.

## Out of 78a

Settings, Decisions, the chat's cards, and Phone (job 77b). Pull request rows
are items in a list, not sections; 78a cards only the "Last 30 days" block.

## Check

```
dotnet test native/Planwharf.Native.Tests --filter LookSection
```

## Files 78a may change

`native/Planwharf.Native/Look.cs`, `native/Planwharf.Native.Tests/LookSectionTests.cs`,
the screenshots under `docs/design/new-look/sections/`, this sheet,
`docs/NEXT-WORK.md` and `docs/BUILT-WITH-PLANWHARF.md`.

## 78c

The Decisions panel. The open group and the answered group are each one
`Look.Section` card. A decision stays a `Look.Card` inside its group.

- Open uses the check icon, `Palette.Warn` and `Palette.WarnSoft`, titled
  `Open (N)`. An empty inbox still shows that card and "No decisions waiting".
- Answered uses the check icon, `Palette.Muted` and `Palette.Surface2`, titled
  `Answered decisions (N)`. It is shown only when something has been answered.
  The list stays open. The old fold is gone, so the group has the same edge as
  the other sections. Answering, changing an answer, and hiding **Change
  answer** after the step has started stay as they were.
- The panel introduction and the auto switch stay above the groups.
- Screenshots: `docs/design/new-look/sections/decisions-before.png` and
  `decisions-after.png`. The test takes a fresh pair each run and does not
  compare them with the saved pictures.

```
dotnet test native/Planwharf.Native.Tests --filter Decisions
```
