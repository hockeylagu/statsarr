# Instructions for agents

Statsarr is a Blazor Server app (.NET 10, MudBlazor, EF Core with SQLite) to manage a media server from one place. [README.md](README.md) says what it does.

This file is public, like the rest of the repository. Never put server addresses, keys, tokens, databases or details of someone's library in it, in the code, in tests or in commits. Examples use `192.168.1.10` and `tower.local`.

## What it is for

- It has two jobs: free space by deleting media nobody watches, and stop downloading media nobody would watch. It should save a trip to another app.
- Don't propose integrations or statistics for their own sake. Approving requests stays in Seer, and searching stays in Radarr and Sonarr.
- Nothing is deleted without someone choosing and confirming it.
- Keep what still seeds. The tags `lts` and `upload` mean keep.
- Never stop a season that is airing, only later ones.
- Suggest whole shows, not single seasons. A 4K and a 1080p copy of one movie are both wanted.
- Only suggest emptying the trash of Plex by hand, never turning on automatic emptying.

## How to work

- When asked for a plan, an analysis or a proposal, give that and stop. Start after a yes.
- Do one step of a plan at a time, then stop.
- Measure or check the official documentation before adding complexity. Pick the simplest pattern that fits the problem.
- When a fix only works around a structural problem, say so and propose the structural fix.
- No source file is longer than 1,000 lines, tests included. Migrations are exempt. Split a file by what its parts do, not just where it gets too long. `FileLengthTests` checks it, so never raise its limit or add an exception to pass.
- Leave out minor review findings unless asked.
- Don't ask again about something that was passed over.
- Keep answers short, in plain words.

## Structure

`StructureTests` checks most of this. When one fails, fix the structure, not the test.

- Components show things and ask services. They don't use the database or the clients of the apps.
- What decides whether a title can go is in `DeletionDecisions`, `KeepRules`, `DeletionPoints` and `Watches`. They get the data and the time in `RuleFacts`, and don't load anything. A new reason to keep a title is one rule there.
- `Models` and the rules don't know the interface. The component picks colors and icons.
- Compare fixed values, never a sentence that people read.
- Services don't need each other in a circle. What two of them share gets a file of its own.
- Put a new file in the folder of its subject. The folders in `Services` share one namespace.

## Interface

- MudBlazor components and options first. Custom code or CSS only where it has none.
- Reuse the rows, lists and buttons that exist. The same kind of thing has the same font size, alignment, height and wording on every page.
- Keep text short. Drop what is implied or repeated, but never a fact, such as when something happened.
- Buttons in a row are icons with a tooltip. Every list with an action has a button for all of it.
- What needs action comes first, statistics after. Use calm wording, in sentence case.
- Don't change colors or the order of a list unless asked.
- **Cleanup** is for deciding. Fixing a match belongs in **Matches**.
- Before a change is done, look at it on a desktop and at 448x998 (phone), also with its panels, dialogs and menus open, while it loads, and after a reload.

## Safety

- Reading a real server or library is fine. Never delete, mark, keep, sync, change monitoring, make hardlinks or empty trash there. Test with fake services, temporary files and a separate database.
- Only stop programs that you started. The app on port 5010 can be in use.

## Git

- Work directly on `main`: no branches and no pull requests.
- Commit finished work once the tests pass, without asking. Push or publish only when told to.
- Another agent can be working in this folder. Look at `git status` first, add files by name, check what is staged, and never commit or undo changes that aren't yours.
- Use Conventional Commits, such as `fix(ui): keep the order of the list`.
- Use the `hockeylagu` account for GitHub, and never open a login prompt (`GIT_TERMINAL_PROMPT=0`).
- Put changes that people notice in `CHANGELOG.md` under **Unreleased**, in the same commit. Update the README when a feature, setting or label in it changes.

## Release

"Publish 1.2.3" means all of these steps:

1. Do steps 1 to 3 of the release steps in the README. The commit is `chore(release): 1.2.3`.
2. Run `dotnet test -c Release` before that commit.
3. Make an annotated tag: `git tag -a v1.2.3 -m "Statsarr 1.2.3"`.
4. Push both at once: `git push --atomic origin main v1.2.3`.
5. Follow the build until the image and the GitHub release are there, then say so.

## Commands

```
dotnet watch --project src/Statsarr run --launch-profile http
dotnet test
```

A running app locks its build folder. Build and test next to it with another output folder, outside the repository and ending in a slash:

```
dotnet test tests/Statsarr.Tests -p:BaseOutputPath="<temporary folder>/"
```

To run a second copy, set `ConnectionStrings__DefaultConnection` to `Data Source=<temporary database>`, and give it another port with `--urls`.

While working, run only the tests of what you change, with `--filter`. Run all of them once before a commit that changes code, and once in Release before a release.

Keep the tests quick: no real services and no waiting. Every fix of a bug gets a test when it can be tested without a browser.
