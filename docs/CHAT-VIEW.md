# The screen

Planwharf has one window: your projects on the left, the chat with your lead in the middle, and one panel at a time on the right.

## Who does what

**You are the captain.** You choose the goal, the team, and when work starts or stops. Nothing runs unless you set it in motion, and you can stop it at any time.

| On screen | Job |
| --- | --- |
| Lead | Talks with you, plans the work and picks who does each step. |
| Build | Writes the code and the tests. |
| Verify | Checks the builder's work independently with a strong model, and fixes what fails. |
| Bench | Available, but not used until you give it a role. |

## Left: your projects

**New project**, then the list, with the project you used last first, its status and who is working. Click a project with the right mouse button to rename it.

## Middle: the chat

The work appears in the conversation as it happens:

- one short line for each milestone;
- a **proposal card** with the steps and who does each, and **Approve and start**;
- a **Crew at work** card with a progress bar, each step's model and state, and what the running model is doing, in plain words;
- a **decision** when something is yours to choose, with the lead's suggestion and buttons to answer;
- a **Work finished** card: what was done, whether it works, what to do now, and what the work used;
- a **Something needs a look** card when Planwharf's own checks see stalled, failed or conflicting work. These checks use no model. **Ignore** hides one warning.

Above the chat box, a switch chooses how this project talks to the lead:

- **Talk:** a conversation. Nothing starts.
- **Plan** (the default): the lead shapes a goal; you press **Let the crew do it**.

Next to it is one main button, depending on the state: **Let the crew do it**, **Approve and start**, **Stop work** or **Stop the crew**, **Resume**. The line beside it says why when something is missing.

## Right: the panels

The buttons at the top open one panel at a time. **✕** closes it.

- **Overview:** the goal, the team and the progress of this project. It is what you see when no other panel is open.
- **Team:** the lead, who builds and who verifies in this project, the AI tools and their models.
- **Progress:** the current state, the steps and recent activity.
- **Usage:** this computer's memory, processor and graphics card, the quota left for each company, and the calls, time and tokens used. A value the provider does not report shows "not reported", never an estimate.
- **Files:** files changed since the last Git commit in the project folder, with commit and push.
- **Decisions:** every open decision of every project, and the answered ones.
- **Logs:** what the engine, the workers and the lead did in the last minutes, to read or copy.
- **Settings:** the project folder, new projects, the look, the phone, limits for the crew's commands, updates; and, under **Advanced settings**, tools, approvals, the automatic model switch and skills.
- **Quit:** saves unfinished work and closes Planwharf.

At the top, **Talk** and **Factory** switch between the chat and the factory page, which is still being built: it shows the queue of requests of a project, and will show the whole assembly line.

## Commands in the chat

Short commands are handled by Planwharf itself, without calling a model:

| Type | Result |
| --- | --- |
| `team` | Opens Team. |
| `progress` | Opens Progress. |
| `usage` | Opens Usage. |
| `files` | Opens Files. |
| `settings` | Opens Settings. |
| `bench <model>` | Asks you to confirm, then removes all of the model's roles. |
| `stop` | Stops the work now; it stays saved. |
| `stop in 10 minutes` | Stops the work at that time. A countdown with **Cancel** shows by the main button. It runs while the Planwharf window is open. |
| `mode talk`, `mode plan` | Moves the switch to Talk or Plan. |
| `mode manual` | Selects Plan, and you approve each start. |
| `mode normal`, `mode safe`, `mode ultra safe` | Chooses the [saving mode](USER-GUIDE.md#the-team). |

Anything else goes to the lead. The commands work in Italian too.

The [user guide](USER-GUIDE.md) explains each part in detail.
