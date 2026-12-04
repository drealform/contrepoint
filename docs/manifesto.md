# Contrepoint Manifesto

## Who This Is For

Stockfish beats every human on earth, and people still play chess. Nobody hires an engine to play for them so they can enjoy a won game; the best players train with it.

Software differs from chess in two ways: it leaves something behind, and much of it is not the game.

Where what it leaves behind is disposable or mechanical, an autonomous agent harness will get you there faster. Use it. But software that matters isn't built in one sitting. You return to it, live in it, and keep shaping it—and it stays sound only while you still understand it. Good craft makes the thing and gives the maker a grip on it. Take away all the difficulty and the grip goes, and the reason to care goes with it.

Keeping all the difficulty is no answer either. Every chess move is a decision, while much of the code a builder types is plumbing. Typing it by hand buries the craft and caps how much one person can build. Contrepoint works in the band between: the model carries the plumbing, and the decisions stay with you.

Contrepoint is **not** for vibe coders, early juniors, or developers who view coding as a tax on shipping. It is built for:

* **Hobbyists, solo developers, and small workshops** who want to stay inside **autotelic flow**, where the work is its own reward, not a means to an end—with AI as a high-leverage instrument you *play* rather than a black-box worker you supervise.
* **Experienced engineers on complex, high-stakes projects** who answer for what breaks in production—and cannot let an autonomous agent harness make silent background edits across entangled architecture.

Deep architectural comprehension and design ownership are not a defensive chore you perform by policing diffs after the fact. That policing fails even on its own terms: once generated code arrives faster than anyone can absorb it, review stops catching latent bugs—spotting them requires a mental model you build only by staying at the point of ignition, where the structural decisions are actually made. Comprehension and ownership cannot be chased after the code is written; they ensue from never leaving the room.

---

## What Contrepoint Is Not

A craft is known as much by what it refuses as by what it makes. Martin Heidegger described the right posture toward technology as a simultaneous "yes" and "no": let technical tools into the workshop where they serve the work, and keep a final resistance against letting them dictate your thinking or evict you from the craft. Contrepoint is not meant for every job:

* Use **your own hands** for a two-line fix, or whenever working it out yourself is the point.
* Use a **chat assistant** for brainstorming, thinking out loud, and quick experiments that don't touch your codebase.
* Use **autonomous agent harnesses** for mechanical bulk work—mass refactoring, sweeping migrations, or grinding through outdated unit tests.
* Use **Contrepoint** when you want deliberate, hands-on creation, with the model working at your pace and under your hand.

---

## The Flow Architecture

Flow is worth protecting for three reasons. It is where skill and judgment get built, because you learn a system by working in it. It is what brings a person back to a long, hard project day after day. And it is where the mundane and the magic meet: work that feels meaningful in itself. Most AI coding tools optimize strictly for output throughput and quietly dismantle the core conditions Mihaly Csikszentmihalyi identified as necessary for Flow. Contrepoint is shaped directly around those conditions:

### 1. Autotelic Craft Over Output

Autonomous agents turn a codebase into stock on demand, produced behind the developer's back, and demote the builder to a prompt-and-wait manager approving tickets. With Contrepoint, you still make the thing yourself. The model absorbs the rote calculation and syntax drag, so the human stays inside the shaping and the decisions. When a task's heart is an algorithm worth writing yourself, *Craftsman's Stub* builds everything around it and, when you want it to, leaves that one method body to you.

### 2. Challenge–Skill Balance

Typing repetitive boilerplate induces boredom; auditing sprawling, opaque agent diffs induces friction and alienation. Working in tightly scoped vertical slices keeps the builder inside the narrow Flow Channel where skill meets real structural challenge. The model is a critical peer: it raises risks and, where there's a real fork, alternatives; what to do with them is your call.

### 3. Clear Goals & Bounded Horizon

Flow collapses under vague "build the whole app" prompts and agent loops that drift. *Plan mode* separates thinking from execution, breaking designed features into bounded, revisable slices—one clear horizon at a time. A plan is only a draft: you edit it, push back on it, and re-plan it; no code is written until you approve.

### 4. Immediate, Tactile Feedback

Waiting minutes on a background worker forces a focus shift that breaks working memory; silent file edits sever spatial orientation. A short turn (up to 30 seconds with the right models) and file-anchored staging inside the editor keep the instrument ready-to-hand: it disappears into the craft and leaves compiler truth with you. You paste each change yourself; one-click apply is the shortcut.

Orientation has to hold at the scale of the whole system too: people move through a city with confidence only when they carry a legible image of it. The *Architecture map* gives a codebase that image. The code supplies the raw stock: files, symbols, references. When you ask, the model turns it into meaning—named steps and the flow between them, each tied to its code. So you see where a change lands before you make it. It is a map you read and shape, not a report written about you: where the code moves on, the map shows it, and what to do about it stays your decision.

### 5. Unbroken Concentration & Agency Without Paternalism

Most agent interfaces turn an execution loop into a science of noise—conversational filler, status theater, and sprawling diffs. Structured changes and restrained status readouts keep attention on the system itself. Prompts remain transparent and editable, and the context sent to the model is always visible. The tool keeps the challenge–skill balance mechanically, not morally: it never nags, it adds friction to one-click apply on harder work, and the lock is yours to switch off. The alternative is the quiet comfort of letting a guardian understand the system on your behalf. A black-box agent is one such guardian, and a tool that nags would be another. Contrepoint is built to be neither.

---

Contrepoint exists for the builder who refuses to be evicted from their own craft. It gives up some of the raw speed an autonomous agent offers rather than pay for that speed in cognitive debt: you understand what you built, because you built it.

How to work with it day to day: the [practical manual](manual.md).

