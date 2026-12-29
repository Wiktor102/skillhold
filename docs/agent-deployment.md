# Sharing skills across computers

Share a personal skill from the dashboard to sync its entire folder, including scripts, references and hidden files. Each paired computer receives it in `.agents/skills` under the companion user's home directory. Offline computers catch up when they reconnect. An **Applied** status means the files are in place. A running coding agent may still need to reload them.

## Editing a shared skill

Edit the folder in `.agents/skills` directly. It is the only editable copy on that computer. Changed, added and removed files reach the other computers at the next sync. If two computers edit the same version, one edit is published. The other stays in its folder until you choose between them. Open the skill in the dashboard to compare the two versions, then keep the shared one or use the other everywhere. You can also leave the other version on its own device, or save it as a new skill. The version you don't choose stays in the skill's **History**, where you can see what any version changed before you restore it.

Edits made while a computer is offline are kept and sent when it reconnects.

A new folder you create in `.agents/skills` stays on that computer until you share it. The same applies if you replace a shared folder with a different folder of the same name. Skillhold doesn't upload the replacement. The dashboard shows both versions so you can choose which one to keep.

If a shared folder disappears from a computer, Skillhold restores it at the next sync. It never treats a missing folder as a deletion. To remove a skill from every computer, delete it in the dashboard. A computer with unsent edits to that skill keeps its folder and asks whether to keep or discard it. Until every such computer has kept or discarded its edits, the Library lists the skill as **Deleted** under **Needs attention**.

## Personal skills

Other personal skills stay on their owning computer. The companion sends their names, locations and the `description` from `SKILL.md` to your server so the dashboard can list them. A folder counts as a skill once it has a `SKILL.md` directly inside, so agent caches and empty folders are left out. You can open or edit them while that computer is online. Their contents stay out of shared-library backups. Built-in and plugin-managed skills are read-only.

## When two copies have the same name

Skillhold compares the complete folders. If they match, it can use the existing copy without rewriting it. If they differ, choose what happens from the skill menu for that computer:

- **Use shared** applies the shared version on this computer.
- **Use local everywhere** publishes this computer's version to the other paired computers.
- **Keep local** keeps this computer's version independent. The dashboard shows **Keep local requested** until the companion reports back. Once you see **Using a computer-specific version**, later shared edits leave the copy alone until you change that choice.

## When you stop sharing

Choose where to keep a local copy:

- **Keep existing copies on all computers.** Each computer keeps the copy it already has. A computer that never received the skill skips it.
- **Keep a copy on one computer.** The chosen computer downloads the skill if needed. Other computers remove their clean shared copies.

Offline computers apply your choice when they reconnect. If a folder has unsent edits or conflicts with the version to keep, Skillhold preserves it for you to resolve. Copies you previously chose to keep local stay independent.

## Where Skillhold looks

The companion discovers personal skills under the account it runs as. Project folders are outside its search. See the [discovery matrix](implementation/adapter-capabilities.md) for supported locations and environment overrides. If you customize discovery with a `targets.json` beside `device.json`, restart the companion after editing it. Shared skills still go to the same `.agents/skills` destination.

Shared skills are not copied to `~/.claude/skills`. For Claude Code, link each shared skill into its configured skills folder. A successful sync confirms the files reached disk. A running agent may still need to reload them.

## Browser drafts

Shared drafts use IndexedDB and a per-tab identity so they can survive reload and
sign-in. Browser quotas, eviction and storage restrictions can prevent persistence.
Local-only drafts stay in memory because their contents must remain private to
the owning computer's explicit editing session. Leaving after confirmation drops
that browser draft. Closed tabs can leave shared drafts in storage; no automatic
expiry policy is defined.
