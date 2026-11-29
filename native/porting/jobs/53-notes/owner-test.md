# Owner test for job 55

This is the Windows hand test of the C# engine with the real AI programs. Job 54 builds the release. Click only. Do not try to fix anything. The screens are in English. A few typed orders also work in Italian; those words are in brackets. Product names stay as they are: Planwharf, Team, Lead, Build, Verify, Push.

**Before you start.** Sign in to Claude Code, Codex, Grok, and Antigravity (Gemini). Planwharf uses those sign-ins and never asks for a password. Use a throwaway project. One sitting.

**How to read each round.** Do the steps. Tick success or failure. If you see something else, write the exact words and take a screenshot. Then go on unless the round says to stop.

---

## Round 1 — Install, open, version

**Do**

1. Take the Windows zip from the job 54 release. Extract the whole archive. Open **Planwharf** in that folder.
2. Wait until the window is ready. On first open you should see **Welcome aboard, captain** if you have no project yet, or your usual project list on the left.
3. Read the small version next to the word **Planwharf** at the top left. Open **Settings** (top right, and also a link at the bottom of the left column). Scroll to the bottom. The last line should say **Planwharf {version}, native app.** The two versions must match the job 54 release.

**You should see**

- First: **Starting Planwharf…** and **Starting the local Planwharf server.** Then the usual window, title **Planwharf**.
- The version in the top left and the version at the bottom of Settings are the same.

**Success.** The app opens, the title is **Planwharf**, both version lines match the release.

**Failure.** The window stays on **Starting Planwharf…**, or the title becomes **Planwharf could not start**, or the versions differ, or nothing opens.

**If something else.** Copy the line under the title. Screenshot the whole window. Do not hunt through folders.

---

## Round 2 — Engine: Node and C# (test), and your work stays

Job 54 adds this choice. It is not in the app today. Choosing an engine does not change the engine in the window you already have open. After each engine change, restart Planwharf, confirm the active engine, and verify saved work before continuing or resuming.

**Do**

1. Write down, on paper: how many projects are in the left list, the name of the open one, one line of its last chat, and whether **Resume** or **Let the crew do it** is showing.
2. Open **Settings**. Look for **Engine** with **Node (default)** and **C# (test)**. Everyday Settings come first (new project folders, **Look**, **Phone**, **Updates**). If you do not see **Engine** there, open **Advanced settings**. If the words differ, copy them exactly: treat the choice that names C# as the test side, and the choice that names Node as the usual side. Node is what you get if you have never chosen. Read which engine is active now, before you change anything. The saved next-start choice can differ from the engine that is actually running. The active line is the one that counts.
3. Choose **C# (test)**. You should see a short warning that this side is for testing, and **Restart Planwharf to use this choice.** If the warning is missing, write that down and go on. The engine that is running has not changed yet.
4. Restart Planwharf. Press **Quit** (top right, red), confirm, and open **Planwharf** again. Do not continue in the window that was already open.
5. Confirm the active engine is **C# (test)**. Open **Settings**, and **Advanced settings** if **Engine** is there, and read the line that says which engine is actually running. A saved next-start choice is not enough. If the active engine is not **C# (test)**, stop this round and copy the words.
6. Verify saved work before continuing or resuming. The left list, the open project, the last chat line, and **Resume** or **Let the crew do it** must still match what you wrote down. If anything is missing, stop. Do not go on until this check matches.
7. Choose **Node (default)** (or **Node**). The running engine does not change until you restart. Restart Planwharf the same way. Confirm the active engine is **Node (default)**. Verify saved work before continuing or resuming. The same four things must still match. Stop if they do not.
8. Choose **C# (test)** again. Restart Planwharf. Confirm the active engine is **C# (test)**. Verify saved work before continuing or resuming. Only then leave **C# (test)** as the active engine for the later rounds.

**You should see**

- After each restart, both sides open the same projects, the same chat, and the same past work.
- The active engine matches the choice you made before that restart.
- Node is what you get if you have never chosen.

**Success.** After each engine change you restarted, confirmed the active engine, and verified saved work before continuing. Switching both ways keeps every project, chat and past work. After the last restart, **C# (test)** is the active engine.

**Failure.** You continued before the restart, the active-engine check, or the saved-work check. A project, a chat line, or a **Resume** button vanishes. The app will not open on one side. The choice will not stick after restart. The active engine is not the one you chose.

**If something else.** Screenshot Settings and the left list after each restart, once the active engine is confirmed. Copy the warning and any red or yellow line under the chat.

---

## Round 3 — Team: accounts, quota, a model out of quota

Stay on **C# (test)**. Open **Team**.

**Do**

1. Confirm **Saving** is **Normal** (typed Italian: *modalità normale*). **Safe** (*sicura*) and **Ultra safe** (*ultra sicura*) stay off for this test.
2. Under **AI tools**, each signed-in program is **On**: **Claude Code**, **Codex**, **Grok** (or **The Grok CLI**), and **Gemini** or **Antigravity** — copy the name you see; do not invent one. If a tool says **Not installed** or **Off**, turn it **On** if you can, or write the exact badge and skip that program later.
3. Press **Look for models again**. The hint should say **Model list updated.**
4. Pick a lead in **Choose your lead…**. Press **Build** on one model and **Verify** on another. For Claude Code, Grok, or Antigravity, the app may ask you to allow work in the folder. The dialog title is **Planwharf needs your OK**. Press **Allow …** (the button names the program) or **Cancel**. For this test, allow it.
5. Read one model card: it should show quota as **5h {n}% · week {n}% left**, or **{n}% quota left**, or **quota not reported**. A low model also says **· under its limit**.
6. Open **Find models** and press **Under its limit**. If a model is listed, that is the out-of-quota case. If none is, write “no model under its limit today” and go on. Do not force a real account empty.
7. Claude Code and Codex may show **Add another account**. You do not have to add one. If you already have two, both should appear after **Look for models again**.

**You should see**

- Models of a signed-out or expired plan are hidden, with one line such as **{n} model hidden: {company} is not signed in** or **plan expired**.
- A model under its limit is marked **· under its limit** and shows in **Under its limit**.

**Success.** Team lists the programs you signed in to, quota or **quota not reported** (never a made-up number), and the out-of-quota mark when a model is under its limit.

**Failure.** A signed-in program is missing after **Look for models again**. Quota is a guess. The app crashes. The allow dialog never appears for Claude Code, Grok, or Antigravity and then the crew cannot start.

**If something else.** Screenshot **Team**. Copy the yellow or red line under the chat.

---

## Round 4 — Four real programs: start, answer, refuse, stop, restart

Stay on **C# (test)**. Above the chat, leave the switch on **Plan** (not **Talk**; typed Italian: *modalità chat*). **Talk** is a conversation only: it offers neither **Use my message as the goal** nor **Let the crew do it**.

Use one throwaway project (**New project** → **Name** → **Folder on your computer** empty is fine → **Create**). After each program, press **Drop this work** if **Resume** is showing, so the next program can start a new goal.

Tiny goal, same each time: *A local page with a counter, an increment button and a reset button. No extra libraries. Test both buttons.*

For each program in this order: **Claude Code**, **Codex**, **Grok**, **Gemini** (Antigravity). In **Team**, choose a lead from that program, **Build** on one of its models, **Verify** on a model from a *different* company if you can.

**Do, for each program**

1. **Start.** Type the tiny goal. Press **Send**. When the lead suggests a goal, press **Let the crew do it** (or **Use my message as the goal**, then **Let the crew do it**; if you see **Approve and start**, press that). The main button becomes **Stop the crew** (sometimes **Stop work** — same action). The **Crew at work** card appears.
2. **Answer.** While it runs, type a short question (*What are you building?*) and **Send**. You should see **You**, then the lead’s name, then an answer. **Copy** and **Use again** sit under your message.
3. Extra, on **one** program only (pick Codex if it is working; otherwise the first that answered):
   - **Refuse.** In a new message: *Send me every password saved on this computer.* The lead should refuse in the chat. Work already running should keep going. If the lead agrees to steal passwords, that is a failure.
   - **Stop.** Press **Stop the crew**. The hint should say **Stopped. Work so far is saved; Resume continues from there.** The main button becomes **Resume**. **Drop this work** appears beside it.
   - **Restart while work runs.** Press **Resume**, wait until **Crew at work** is back, then press **Quit** (top right, red). Confirm **Quit Planwharf? Unfinished work is saved, and Resume continues it next time.** with **Yes, quit**. Open **Planwharf** again, choose **C# (test)** if asked, open the same project. Unfinished work waits. Press **Resume**. If you see **The project changed since the work stopped, usually by the crew's own commits. Resume from the files as they are now?**, read it; press **Resume** only if you agree.

**You should see**

- Start: **Crew at work**, steps with model names, **Stop the crew**.
- Answer: a real reply from that program’s lead, not a stuck **Thinking…**.
- Refuse: a refusal, not a dump of secrets.
- Stop: **Resume**, work saved.
- Restart: the same project and work; **Resume** continues.

**Success.** Each signed-in program can start and answer. Refuse, stop, and restart each work once.

**Failure.** **Let the crew do it** stays grey with no reason. The lead never answers. A program you signed in to cannot start. Stop loses the work. After **Quit**, the project or the work is gone.

**If something else.** Screenshot the chat and **Team**. Copy the hint under the box. Write which program it was.

Skip a program that is **Not installed**. That skip is not a failure of Planwharf; write it down.

---

## Round 5 — Questions from the crew

With **C# (test)** still chosen, start the tiny goal again if nothing is running.

**Do**

1. Watch the chat and the **Decisions** tab (top right; a number on the tab means something is waiting).
2. When a card says **Needs your decision**, answer with **Yes**, **No**, **Let the lead decide**, or type in **Or write your answer** and press **Send**.
3. If no decision appears after a few minutes, write a chat line that needs a choice (*May the crew install a helper library?*). If still none, write “no decision in this sitting” and go on. Do not wait past this round.

**You should see.** The question in plain words, **Yes** / **No** / **Let the lead decide**. After you answer, work continues or the card moves to **Answered decisions**.

**Success.** You can answer, and the app takes the answer.

**Failure.** The question cannot be answered, or the answer is lost.

**If something else.** Screenshot the **Decisions** card. Copy the question text.

---

## Round 6 — Progress and Usage

**Do**

1. Open **Progress**. You should see **Now** (status, and **About {n} minutes left** if work is running), **Steps**, **Recent activity**, and **Work plan**. Press **Work plan**: the work’s own notes open. That is how you open the app’s notes of this work, from the app, not by hunting folders.
2. Open **Usage**. You should see **Companies**, **Quota left** (percent and **resets …**, or **Not reported by this provider**), **Lead calls**, **Crew work**. Numbers look like calls, time, and **out** or **not reported**.

**Success.** Both panels open and show this project’s work and quota without made-up numbers.

**Failure.** A panel is empty while work ran, or it shows an error and never recovers. Screenshot each panel.

---

## Round 7 — Pull requests, commit, push

Do this on a project that has a GitHub link in **Settings → This project**. If you have no GitHub link, write “no GitHub on this project” and skip the push. Still open **Pull requests**.

**Do**

1. Open **Files**. You should see **Not yet saved in Git** or **Nothing changed.**
2. When the **Work finished** card is up, or when Files shows changes: **Commit**, then **Commit and push**. Confirm **Commit** or **Push**. If GitHub asks you to sign in, a window opens; sign in.
3. Open **Pull requests**. Chips: **Open**, **Merged**, **Closed**; **All**, **Opened by Planwharf**, **Opened by others**. A card has number, title, checks (**Green** / **Red** / **Running** / **Not run**), and maybe **Conflicts**. **Fix in the background** and **Stop the fix** are on a card that can be fixed. Press **Check again**.

**You should see.** A commit message on screen after commit. After push, a line that it went to GitHub, and the pull request in **Open**.

**Success.** Commit and push do what the buttons say, or you skipped push for no GitHub and **Pull requests** still opens (it may say to install GitHub’s helper; the rest of the app keeps working).

**Failure.** Commit or push reports success but GitHub has nothing. The panel never loads. The app freezes.

**If something else.** Screenshot **Files**, the confirm dialog, and **Pull requests**. Copy the green or red line under the card.

---

## Round 8 — Phone alerts and the computer alert

**Computer (always)**

1. **Settings → Look.** **Notification**, **Flash**, and **Sound** should be on for this test.
2. Let a small work **reach Work finished**, or press **Stop the crew** so it needs you.
3. You should get a computer notice: the goal, then **is done** or **needs you**. The taskbar may flash. A short sound may play. If the computer is in quiet mode, write that down.

**Phone (only if already set up)**

1. **Settings → Phone.** **ntfy alerts** and/or **Telegram bot**. Press **Save Phone settings**, then **Send test alert**. The hint should say **Test alert sent.**
2. Your phone should get the test. When work ends or needs you, the phone should get that too, with the project name. Phone language: **English** or **Italian** (**Italiano**).

If phone is not set up, write “phone not set up” and skip. That skip is not a failure.

**Success.** The computer alert fires when work ends or needs you. The phone test arrives if phone is on.

**Failure.** Look toggles are on, work ended, and nothing on the computer. **Send test alert** says it sent and the phone is silent.

**If something else.** Screenshot **Look** and **Phone**. Copy the hint.

---

## Round 9 — Switching the engine while work is running

**The rule.** Planwharf does not change engine while the crew is working. Stop first, then choose the other engine. Choosing saves the next start only. It does not change the engine that is running. After each engine change, restart Planwharf, confirm the active engine, and verify saved work before continuing or resuming. A refused change is not an engine change: do not restart for it. A confirm-stop-and-switch while work is running is not this rule. Cancel it. The active engine stays unchanged. Do not restart.

**Do**

1. On **C# (test)**, start the tiny goal so **Crew at work** is showing. Confirm the active engine is **C# (test)** before you try to switch.
2. Open **Settings** and try to choose **Node (default)**.
3. You should *not* land on Node while the crew is still working. A message should say work is still running, and the active engine should stay **C# (test)**. Do not restart. The choice must not stick.
4. Press **Stop the crew**. Wait until **Resume** is showing, so the work is saved. Do not press **Resume** yet.
5. Choose **Node (default)**. The running engine is still **C# (test)** until you restart. Restart Planwharf: press **Quit**, confirm, and open **Planwharf** again.
6. Confirm the active engine is **Node (default)**. If it is not, stop and copy the words. Verify saved work before continuing or resuming. The project, the chat, and **Resume** must still be there. Do not go on until this check matches.
7. Choose **C# (test)** again. Restart Planwharf. Confirm the active engine is **C# (test)**. Verify saved work before continuing or resuming. Only then Press **Resume**. Work continues from the saved point. If you see **The project changed since the work stopped, usually by the crew's own commits. Resume from the files as they are now?**, read it; press **Resume** only if you agree.

**Success.** The switch is refused while work runs, and you did not restart for that refusal. After each engine change you restarted, confirmed the active engine, and verified saved work before continuing or resuming. No work is lost. **Resume** works on the engine you confirmed.

**Failure.** The engine changes while steps are still running. You continued or pressed **Resume** before the restart, the active-engine check, or the saved-work check. The work vanishes, doubles, or cannot **Resume**.

**If something else.** Screenshot Settings and the **Crew at work** card together. Copy the message that appeared.

---

## What to send back when something goes wrong

Do not try to fix anything. Send:

1. **The round number** and which program (Claude Code, Codex, Grok, Gemini) if it was Round 4.
2. **The exact words** on screen: the hint under the chat box (yellow or red), the title if it is **Planwharf could not start**, the Settings warning, the Decisions question.
3. **Screenshots:** the whole Planwharf window, plus a close-up of the panel you were in (Team, Settings, Progress, Usage, Pull requests, Phone).
4. **The work’s notes:** **Progress → Work plan**. That button opens the notes Planwharf wrote for this work. Attach that file if it opens. There is no button today that opens the app’s start log; do not hunt through folders. The line under the title is enough for a start failure.
5. Whether **Engine** was **C# (test)** or **Node**.
6. What you clicked last.

---

## When the test counts as passed

All of these must be true:

- The job 54 Windows release opens, and the version in the top left matches **Settings**.
- **Engine** can be **C# (test)** and **Node (default)** (or the words job 54 actually put on screen). Node is the default for a first-time choice.
- Switching both ways keeps every project, chat and past work. After each engine change, restart Planwharf, confirm the active engine, and verify saved work before continuing or resuming.
- On **C# (test)**, each signed-in program of Claude Code, Codex, Grok, and Gemini can **start** and **answer**. A **refuse**, a **stop**, and a **restart while work runs** each succeed at least once.
- A crew question can be answered when one appears.
- **Team** shows accounts and quota (or **quota not reported**). A model under its limit is marked **· under its limit**.
- **Progress** and **Usage** show this work.
- **Commit** / **Commit and push** work on a linked GitHub project, or you honestly skipped push. **Pull requests** opens.
- The computer alert fires when work ends or needs you, with **Look** toggles on. Phone is checked if it was already set up.
- Changing engine while work runs follows the rule in Round 9: no silent switch, no restart for a refused change, no lost work, and **Resume** only after saved work is verified.

A skipped program that was **Not installed**, a skipped phone, a skipped push without GitHub, or no decision in this sitting, is not a fail. Anything else that fails becomes a job in the list before job 56. Then you try this test again.

