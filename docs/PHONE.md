# Planwharf on your phone

Planwharf can tell you on the phone when the crew starts, switches model, verifies, stops or finishes, and you can answer
from there. Set it up in **Settings → Phone**: ntfy (a private topic name, no account) or a Telegram bot you create with
BotFather and pair with the code shown there.

In **Settings → Phone**, follow the three Telegram steps:

1. **Paste the bot token** from @BotFather.
2. **Turn Telegram on** with the switch.
3. **Send this code** to your bot in Telegram.

Press **Save and check connection** to save the token and switch together and check for your message.
You can press the same button again after sending the code. A blank token field keeps the saved token.
The status under the steps also follows background checks without clearing anything you are typing:

- **Wrong bot token:** copy the token from @BotFather and save again.
- **Telegram Conflict:** another app, computer or webhook is using this bot. Stop the other listener and try again.
- **No message yet:** send the displayed code to your bot, then check again.

The setup messages support English and Italian, following the saved Phone language.

![Phone setup with three numbered Telegram steps, one save/check button and connection status, rendered from sample data](images/phone-settings.png)

The Telegram bot speaks like a ship's crew: you are the captain, the project is the ship, the goal is the mission. It
writes in English or Italian, like the app (**Settings → Look → Language**).

Messages carry only the project name, the goal, the state, the times and the names of the models: never code, file names or paths.
Alerts and `/status` also name the project's saving mode: **Saving: Normal**, **Safe** or **Ultra safe** (in Italian, **Risparmio: Normale**, **Sicura** or **Ultra sicura**).

## Examples

These are the messages the bot sends, on a sample project. Each one has one item per line: the news, the
ship, the mission, the state, the progress and the time, then the crew: the lead (👑), each Build step (🔨)
and the Verify step (🔍), with ✅ done, ⚙️ working, ❌ failed. When a model took over since the last
message, the line shows who it replaced: `GPT-6 Astra → Gemini 3.8 Flash`. The lead is the one of the
project's own team, and a new lead sends a message of its own.

**The crew starts**

```text
🏴‍☠️ AHOY, CAPTAIN!
🚀 The crew has set sail on a new mission!
🚢 Recipe app
🎯 Add a shopping list to the recipes
🧭 Started ▶️
□□ 0/2
⏳ About 25 minutes
👑 Lead Grok 4.7
🔨 Build Opus 5.5 ⚙️
🔍 Verify GPT-6 Astra
🦜 The crew is hard at work. I'll keep you posted, Captain!
```

**Another model takes over a step**

```text
🏴‍☠️ AHOY, CAPTAIN!
🔁 Change of watch!
🚢 Recipe app
🎯 Add a shopping list to the recipes
🧭 Switched model 🔁
■□ 1/2
⏳ About 8 minutes
👑 Lead Grok 4.7
🔨 Build Opus 5.5 ✅
🔍 Verify GPT-6 Astra → Gemini 3.8 Flash ⚙️
🦜 Another sailor took over this step.
```

**A new lead takes over**

```text
🏴‍☠️ AHOY, CAPTAIN!
👑 A new navigator takes the helm!
🚢 Recipe app
🎯 Add a shopping list to the recipes
🧭 New lead 👑
■□ 1/2
👑 Lead Grok 4.7 → GPT-6 Astra
🔨 Build Opus 5.5 ✅
🔍 Verify Gemini 3.8 Flash ⚙️
🦜 The new lead steers the crew from here.
```

**The work is finished** (in Italian)

```text
🏴‍☠️ AHOY, CAPITANO!
🏆 Missione compiuta!
🚢 Recipe app
🎯 Add a shopping list to the recipes
🧭 Fatto ✅
■■ 2/2
⏱️ 31m
👑 Lead Grok 4.7
🔨 Build Opus 5.5 ✅
🔍 Verify Gemini 3.8 Flash ✅
🍻 Il bottino è nella stiva. Controllalo e fai il push quando ti piace.
```

Other messages follow the same pattern: the crew dropped anchor (stopped), back at sea (resumed), rough seas (failed),
the crew awaits your orders (needs you), stuck on the rocks (blocked).

## Commands

At the bottom of the chat the bot keeps three buttons: **📊 Status**, **⏹ Stop** and **▶️ Resume**. The status message adds a stop or resume button for each project that can use it. You can also type:

| Command | What it does |
|---|---|
| `/status` | The state of each project: who is working, the step, the time left, the chat mode (Talk or Plan; in Italian Chat or Piano), and the saving mode (Normal, Safe or Ultra safe; in Italian Normale, Sicura or Ultra sicura) |
| `/stop <project>` | Stops the crew, after you answer "yes" |
| `/resume <project>` | Resumes the work from its checkpoint |
| `/ask <project>: <question>` | Asks that project's configured lead; a question in plain words works when there is only one project |

Questions use the lead chosen in **Team**, with the same provider, model and account.
There is no separate local reply model to install or configure. With several projects,
name the recipient, for example `/ask Recipe app: What is the crew doing?`.
Commands and status messages continue to work without a model call.

Replies use bounded project facts and do not start work or apply model-proposed actions.
They use an isolated working folder, disabled tool access for Claude and Grok, a read-only
Codex sandbox, or an API request without tools. Antigravity and custom CLI adapters do
not yet have this Phone transport: the bot says the lead could not answer, and does
not substitute another model. The same message is shown when a provider fails.
A reply has a 45-second process deadline. Each question stands alone; old local chat
memory files are left untouched and are no longer used.
