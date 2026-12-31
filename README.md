# Planwharf

**Your team of AI models, in one chat.**

<p align="center"><img src="docs/images/planwharf-flow.svg" width="900" alt="What Planwharf does after you press Let the crew do it: a safe start on a new branch, the lead splits the work, the crew builds the parts in parallel while a quota watch hands a step to another model when one runs low, the parts are joined, another model verifies and flags what needs you, and the lead checks whether the goal is reached before the work is finished and you push it."></p>

Planwharf is a free app for Linux and Windows. You tell a lead model what you want built, in plain words. A crew of AI models builds it, a second model checks the work and fixes what fails, and you follow everything in the chat. You can stop it at any time.

- **You are the captain.** You set the goal and choose the team.
- **One model builds, another checks.** The checker can come from another company, so mistakes are less likely to slip through.
- **No Planwharf account, no Planwharf server.** Your project files stay in your folder on your computer.
- **Your AI providers do see your work.** The tools Planwharf runs (Claude Code, Codex, Grok CLI, Antigravity) or the API you connect send your instructions and the code they read to their provider (Anthropic, OpenAI, xAI, Google), under your own agreement with that provider.
- **Models on your own computer work too.** With [Ollama](https://ollama.com/) or Magnitude, a local model can join the crew: it has no quota, and what that model reads stays on your computer.
- **No passwords.** Planwharf uses the sign-ins you already have. For an API it stores only the name of the environment variable that holds the key, never the key.
- **Your crew decides the cost.** Planwharf does not save tokens or time by itself: what a goal costs depends on the models you choose and on the task.
- **Nothing is published without you.** The crew works on its own branch in your project folder and never pushes; only you publish the result, with one button, and never to `main`. See [Commits and pushes](#commits-and-pushes).

## The models you paid for

You probably have more than one. A strong one for the hard parts, a fast one for the small ones, maybe a local one that costs nothing. In most setups the choice gets made for you. The orchestrator picks, a small model gets used somewhere you never see, and the one you actually wanted stays idle. You subscribed to all of them. You should be the one spending them.

In Planwharf every model you have is on the table. You see it, you see how much quota it has left, and you decide. This one builds. That one checks. This one sits out today. A small, cheap model is not hidden inside the machinery. It is a tool, the same as the strongest one you own, and you point it where it is useful. If you cancel a subscription or add one, the list changes with it. Nothing is reserved, and nothing is spent without you saying so.

## Planwharf builds Planwharf

Planwharf moved its own engine from JavaScript to C# **with its own crew**, and it keeps building itself.
The owner writes one line to the lead, *"Read docs/NEXT-WORK.md and continue."*; the lead picks the next
job of the plan, one model builds it, another model checks it and fixes what fails, and every pull request
is reviewed before it is merged.

| Where it stands | 31 December 2026 |
|---|---|
| Engine | The app runs **only on the C# engine**. The old JavaScript code is still in the repository as a reference, until it is removed |
| Automatic tests | More than **5,700**, run on Linux and Windows before each merge |
| Now in progress | The new look: the factory view, then a home page with every project |
| Companies in the crew so far | Anthropic, OpenAI, Google and xAI |

The full record, job by job, with each crew and what the review changed: [Built with Planwharf](docs/BUILT-WITH-PLANWHARF.md).

## See it

You talk with the lead in a chat; when the plan is right you press **Let the crew do it**, and the crew builds and checks the work while you watch.

![The crew at work: Opus 5.5 built the page, GPT-6 Astra checks it; each step has a menu to change its model at any time](docs/images/crew-at-work.png)

When the work is done, a summary says what happened, who did what and what is left; you can commit and push from there.

![Work finished: a summary in plain English, what the checks said and what to do next](docs/images/work-finished.png)

![Team: the lead, and who can build and verify](docs/images/team.png)

![Usage: quota left for each provider and what each model used](docs/images/usage.png)

![Settings: updates, project folder, look and more](docs/images/settings.png)

<sub>Screenshots of the native app, on a sample project with sample data.</sub>

On the phone, a Telegram bot keeps you posted, in the voice of a ship's crew ([more examples](docs/PHONE.md)):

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

## Download

| System | File in the [latest release](https://github.com/benitz94/Planwharf/releases/latest) |
|---|---|
| **Windows** (64-bit) | `Planwharf-native-win-x64-vX.Y.Z.zip` |
| **Linux** (64-bit) | `Planwharf-native-linux-x64-vX.Y.Z.zip` |

1. Download the zip for your system, under **Assets**, and extract it.
2. Open `Planwharf` (`Planwharf.exe` on Windows). Nothing else to install: the zip carries what the app needs. From its first start it is in your app list (Linux) or Start menu (Windows).
3. Install and sign in to at least one AI coding tool: [Claude Code](https://github.com/anthropics/claude-code), [Codex](https://github.com/openai/codex), Grok CLI or Antigravity. A chat subscription alone does not include the command-line tool.

The app is not code-signed yet: on Windows choose **More info > Run anyway**, only if you downloaded it from this page. There is no version for macOS or for ARM computers.

**Updates** arrive inside the app: **Settings → Updates → Update now** downloads the new version, checks it and restarts. Your projects and settings are kept.

Something not working on your system? Please [tell us](https://github.com/benitz94/Planwharf/issues).

## Commits and pushes

All git work runs with the git on your computer, under your own name and GitHub sign-in.

1. **Safe start.** When you press **Let the crew do it**, Planwharf checks that the project folder has no
   uncommitted changes (if it has, it tells you which files and waits), fetches GitHub, and creates a new
   branch for the work from the latest `main`. It never works on `main` itself.
2. **Each finished step is saved as a commit on that branch**, on your computer only. The commits carry
   your git name and email.
3. **The crew never pushes.** Every worker runs with a git setting that makes any push fail.
4. **You push.** Under a finished work, **Push** sends the branch to GitHub under its own name. If
   changes are still uncommitted, the card offers a commit message first, which you can edit. Push never
   publishes `main` (or the branch GitHub uses by default): that one you push yourself, if you mean to.
5. **Private email.** If GitHub refuses the push because a commit shows your private email (GH007), the
   commits not yet on GitHub get your GitHub noreply address, the project keeps it for later commits, and
   the push is tried again. Commits already on GitHub are never rewritten.
6. **Push** also opens the pull request, with the names of the models that built and checked each step.
   You review it and merge it on GitHub.

## First steps

1. **Team:** choose the lead, give one model **Build** and another **Verify**.
2. **New project:** give it a name and a folder.
3. In the chat, tell the lead what you want built. It suggests a goal.
4. Press **Let the crew do it** and follow the work in the chat.

## Learn more

- [User guide](docs/USER-GUIDE.md) · [The chat screen](docs/CHAT-VIEW.md) · [Planwharf on your phone](docs/PHONE.md) · [FAQ](docs/FAQ.md)
- [Benchmark: a small SQL database, four AI tools and Planwharf](docs/benchmarks/2026-11-minidb/README.md)
- [Benchmark: Planwharf and four AI tools on the same task](docs/benchmarks/2026-11-logbook/README.md)
- [Two ways of working, and how the crew talks to Planwharf](docs/DESIGN-PIPELINE.md): chat and pipeline, the design in progress
- [Built with Planwharf](docs/BUILT-WITH-PLANWHARF.md): how Planwharf moved its own engine to C# with its own crew, and what it improved on the way
- [Technical reference](docs/REFERENCE.md), for advanced users and contributors
- Past verification reports, reviews and handoff notes: the [`archive/old-material-2026-11`](https://github.com/benitz94/Planwharf/tree/archive/old-material-2026-11) branch

Planwharf is under active development and is provided **as is**, without warranty. Ideas and bug reports are welcome in [Issues](https://github.com/benitz94/Planwharf/issues).

## License

Free software under the **GNU General Public License version 3 only** ([LICENSE](LICENSE), [COPYRIGHT](COPYRIGHT)). The letters are [Barlow](https://github.com/jpt/barlow), under the [SIL Open Font License](native/Planwharf.Native/Assets/Fonts/Barlow-OFL.txt). Contributions need a [CLA](CLA.md); see [CONTRIBUTING.md](CONTRIBUTING.md).
