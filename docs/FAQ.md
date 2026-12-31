# Frequently asked questions

For step-by-step instructions, see the [quick start](QUICKSTART.md), the [first project guide](HOW-TO.md) and the [user guide](USER-GUIDE.md).

## Getting started

### What is Planwharf?

A free app for Linux that runs a team of AI models on your computer. You tell a lead model what you want built; other models build it and check it, and you follow the work in one chat.

### Why is it called Planwharf?

The name combines **plan** and **wharf**, the dock where arrivals, departures and work are coordinated. Like a harbor, it is a place where work comes together and can set off again without losing its progress. The name is not tied to any AI provider.

### Why use Planwharf instead of running the AI coding tools separately?

You can run Codex, Claude Code and the others directly. Planwharf puts them to work on the same goal: one builds, another checks, a third takes over when the quota of the first runs low. It keeps the goal, the results and the checkpoints of each project, so interrupted work goes on from where it was.

### How do I install it?

Download the zip from the [latest release](https://github.com/benitz94/Planwharf/releases/latest), extract it and open `Planwharf`. Nothing else is needed to open the app. To do any work you also need at least one AI coding tool, installed and signed in.

### Is there a version for Windows or macOS, or one that runs in the browser?

No. The app is for 64-bit Linux. Windows was supported up to v0.2.412. The earlier browser version and the Electron desktop app are no longer published or updated; their last version is [v0.2.244](https://github.com/benitz94/Planwharf/releases/tag/v0.2.244).

### Is Planwharf cloud-hosted?

No. The app, its engine and your project data stay on your computer. The AI tools it runs send your instructions and the code they read to their own provider, under your agreement with that provider. Models on your own computer, with [Ollama or Magnitude](EXTERNAL-PROVIDERS.md#models-on-this-computer), send nothing out.

### Do I need API keys or paid subscriptions?

You need access to at least one model: an AI coding tool signed in with your subscription, an API connection, or a model on your own computer. A chat subscription does not always include the command-line tool or API access. Possible charges depend on the provider. See [external providers](EXTERNAL-PROVIDERS.md).

## The team

### Can models of different companies work on one project?

Yes, and it is a good idea: a checker from another company is less likely to miss the builder's mistakes. Planwharf works with Codex, Claude Code, Grok and Antigravity, with direct APIs, and with local models.

### What is the difference between Lead, Build and Verify?

The **Lead** talks with you, plans and assigns the work; **Build** writes the code and tests; **Verify** checks the whole work and fixes what fails. These are permissions you give each model in **Team**, not a ranking.

### Does Planwharf use a model I did not choose?

No. Only models with a role in **Team** work. When one runs out of quota, its step moves to another model you gave that role to, and the chat says so. If no other can take it, the work stops and says why.

### Does Planwharf change my source code by itself?

Not while you talk. Work starts only when you press **Let the crew do it** or **Approve and start**. The crew then edits files in the project folder, on its own branch, and saves its steps as commits there. It never pushes and never works on `main`.

## Progress and recovery

### Can I stop and resume later?

Yes. **Stop the crew** ends the running workers and saves a checkpoint. **Resume** continues the unfinished steps and keeps the finished ones, also after a restart.

### What happens if a worker fails?

A step that ends with no result is tried once more, then moves to another model. When a step stops part way, the lead hears what was done and plans the rest. If the crew makes no progress twice, it stops and asks you.

### Can Planwharf manage several projects?

Yes. Each has its own folder, chat, team and history, and they can work at the same time.

### Can I see how much quota is left?

Yes, in **Usage** and on each model in **Team**, when the provider reports it. When it does not, Planwharf says so instead of inventing a number. It is not a billing calculator.

## Limits and help

### Does Planwharf sandbox the AI workers?

No. Workers may have broad access to local files and processes, depending on the tool and its permissions. Use folders you trust, and look at the result before you use it.

### Where can I report a bug?

On [GitHub Issues](https://github.com/benitz94/Planwharf/issues), with the steps to reproduce it. Never include credentials or private source code.
