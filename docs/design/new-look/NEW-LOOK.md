# The new look

This folder holds the design the owner chose for Planwharf's new look.
Build it in pieces, one goal per piece, in the order below. Piece 1 is done,
80a–80c delivered part of the Chat design, and 80d is in progress: parts 1–2
are merged and part 3 is implemented but not yet merged. The Factory assembly
line in section 3 is job 82, which comes next. The requirements below remain design
intent for the pieces that are not yet delivered.

- `prototype.html`: a clickable prototype of every screen. Open it in a
  browser. Treat it as the reference for layout, wording and colours.
- `mascot/`: the mascot's design sheet and its sprites.

Piece 1 (the dark violet palette) is already in the app (#280).

## 1. Palette (done)

These are the dark theme values in `native/Planwharf.Native/Palette.cs`.

| Role | Colour |
|---|---|
| Background | `#14121c` |
| Panel | `#181622` |
| Card | `#1d1a28` |
| Raised surface | `#262236` |
| Line | `#2c2840` |
| Muted text | `#a9a3be` |
| Accent (purple) | `#b197fc` |
| Done / passed (green) | `#69db7c` |
| Waits for you (orange) | `#f5a623` |

Each colour has the same meaning on every screen:

- Purple means "in progress" or "the app's own".
- Green means "done" or "passed".
- Orange means "waits for you".

## 2. Chat mode: you talk only with the lead

- The input reads "Scrivi al lead…" ("Write to the lead…"). The owner talks
  only with the lead.
- The crew's exchanges appear between the lead's messages. They are small,
  indented, and collapsible. Each one carries the speaker's name and their
  company colour, for example "Lead → Luna", "Luna · ChatGPT" or
  "Haiku · Claude". A collapsed group shows a single line, such as
  "3 exchanges in the crew".
- Status: 80a delivered the English and Italian lead composer and collapsible groups of recorded crew activity with localized counts, historically supported speaker names and provider colours, and a neutral fallback for missing attribution. The implementation is merged as [#353](https://github.com/benitz94/Planwharf/pull/353),
  corrections and tests as [#402](https://github.com/benitz94/Planwharf/pull/402),
  and independent verification reports as [#403](https://github.com/benitz94/Planwharf/pull/403).
  That independent pass covered the isolated `f83b72e` overlay only; see the
  [80a validation record](../../../native/porting/jobs/80a-validation.md) and
  [final verifier verdict](../../engineering/job80a-configured-verifier.md).
  The recorded activity is not invented dialogue. 80b delivered orange inline
  decision boxes backed by recorded choices, fallback Yes/No and suggestion
  acceptance, custom answers, and delegation to the lead, merged as
  [#410](https://github.com/benitz94/Planwharf/pull/410) (implementation, strings,
  and tests) and [#412](https://github.com/benitz94/Planwharf/pull/412)
  (screenshot tests and synthetic captures under docs/images/job80b/); see the
  [80b validation record](../../../native/porting/jobs/80b-validation.md).
  80c is done: it delivered the read-only goal sidebar showing the goal, condition outcomes,
  assigned team roles and provider dots, and current progress, merged as
  [#425](https://github.com/benitz94/Planwharf/pull/425) (`fa42f37`); see the
  [80c validation record](../../../native/porting/jobs/80c-validation.md) and
  [EN/IT captures at 1920×1080 and 900×1080](../../images/job80c/). The merged
  sidebar implementation is distinct from 80c.3, which records screenshots and
  validation evidence only. 80d parts 1 and 2 are merged as
  [#431](https://github.com/benitz94/Planwharf/pull/431) (`382a5cd`, Factory
  keys and read-only loader) and [#434](https://github.com/benitz94/Planwharf/pull/434)
  (`5e04880`, the explicit start button), with
  [#433](https://github.com/benitz94/Planwharf/pull/433) (`8be9a54`) adding the
  Overview button; part 3 (the Talk/Factory switch and minimal Factory
  destination) is implemented on
  `planwharf/build-job-80d-part-3-from-refreshed-orig` pending PR review and
  merge. The section 3 Factory assembly line is job 82.
- When the crew needs a decision, the lead brings it in an orange box with
  one button per choice. The answer goes back to the lead.
- A goal sheet sits on the right side. It shows:
  - the goal, with each condition marked ✓, ✗ or ?;
  - the team, as a name, a role and a company dot;
  - progress;
  - a "Mettilo in fabbrica" ("Put it in the factory") button, which starts
    the work.
- At the top, a switch reads "Parla · Fabbrica" ("Talk · Factory") and
  moves between this view and the factory.

## 3. Factory view

The pipeline is drawn as an assembly line, from left to right:

Requests → Questions (grill) → Specification → Builds ⇄ Tests →
reviews (chosen by risk) → Approve → Pull request / You decide

- Each job is a chip that sits on its current stage:
  - an orange chip waits for you;
  - a purple chip is in progress;
  - a green chip is done.
- Clicking a chip opens that job's chat.
- A right column lists the open grill questions, each with its answer
  buttons.
- The number of reviews depends on the job's risk. A small job gets one
  review, and a risky job gets more. The line shows the reviews that were
  actually chosen.

## 4. Home

- There is one tile per project, with its name, state and last activity.
- A project that waits for you has an orange border and moves to the top.
- A "New project" tile comes last.
- A strip at the bottom shows each company's quota, as a bar per company,
  in that company's colour.

## 5. Mascot: a separate desktop app

The mascot is its own small app. It is not a part of the Planwharf window.

- It stays on the desktop and keeps working when Planwharf is closed.
- It reacts to Planwharf, and also to any AI tool that runs in a terminal
  (Claude Code, Codex, Gemini CLI and others).
- It starts by itself with the computer if the user wants it to, and it can
  be hidden from the tray.

### How it hears what happens

All sources write small events to one place that the mascot watches, for
example a local folder of JSON lines or a local port. The events are
`working`, `waiting`, `finished`, `problem` and `low-quota`, plus the
source's name.

| Source | How it sends events |
|---|---|
| Planwharf | Its engine writes an event whenever the work state changes. |
| Claude Code | Hooks (`UserPromptSubmit`, `Notification`, `Stop`) call a tiny `planwharf-pet` command. |
| Codex CLI | The `notify` program in `~/.codex/config.toml` calls the same command. |
| Gemini CLI and others | Their hooks call the same command, if they have hooks. |

The mascot's settings offer a "Connect" button for each tool it finds
installed. The button writes that tool's hook for the user, and it asks
before changing any file.

### States

| State | When | Sprite |
|---|---|---|
| idle | Nothing is running. | `captain/idle.png` |
| working | A crew or an AI tool is working. | `captain/working.png` |
| waiting | Something needs the user's answer. | `captain/waiting.png` |
| finished | The work ended well. Show it for a few seconds, then go back to idle. | `captain/finished.png` |
| problem | The work failed or there is an alert. | `captain/problem.png` |
| sleeping | Idle for a long time, for example 10 minutes. | `captain/sleeping.png` |
| low-quota | A company's quota is nearly used up. | `captain/low-quota.png` |

When two sources disagree, the state with the higher priority wins:
waiting, then problem, then working, then low-quota, then finished, then
idle, then sleeping.

Clicking the mascot opens the window or terminal that needs the user.

### Walking

- The walk cycle uses `captain/walk-1.png` to `captain/walk-4.png`, at
  about 170 ms per frame.
- The frames face right. Mirror them to walk left.
- The mascot walks along the bottom of the screen now and then while it is
  idle. It stops and shows the right pose when its state changes.
- The user can drag it anywhere.

### Characters

- The captain is the first character. Others will follow. Each character
  is a folder with the same file names, so adding one needs no new code.
- The settings offer a choice of character and size.
- The character used by default and in public screenshots must be
  suitable for all audiences.
- Every character must be original.

The sprites are 480 px tall and have a transparent background.
`captain-design-sheet.jpg` shows the character from every side.
