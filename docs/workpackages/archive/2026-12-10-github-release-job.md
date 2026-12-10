# Manual GitLab job github-release: GitHub release, pluginmaster beta bump, 3-day promotion

Implementation plan: [2026-12-10-github-release-job](../plans/2026-12-10-github-release-job.md)

## Goal

Releasing a plugin version becomes one click by the release owner (the developer, value of the CI
variable `RELEASE_ALLOWED_USER`) on a plugin tag pipeline. An automatic job `release-build` builds and
tests the tagged commit and keeps `latest.zip` as an artifact. The manual job `github-release` then
creates the GitHub release on `RenNagasaki/Echokraut` with that zip and the changelog as body, and puts
the version into the **testing channel** of `pluginmaster.json` (repo `echotools/mydalamudplugins`).
Three days later a scheduled job promotes it to the stable channel automatically.

The start lock is an accident guard, not a security boundary: git-guard denies the known command paths
that would start, re-run or reconfigure a release for Claude, and both release jobs refuse a start by any
other GitLab login. Claude keeps using the developer's token (developer decision), so the login check
cannot tell Claude from the developer; git-guard is the barrier against Claude.

Why: today the GitHub release and the pluginmaster bump are manual steps on the PC (asset built locally,
release text "Full Changelog" only, which is useless here because the mirror pushes orphan snapshot
commits). They were missed for 0.20.0.0 (tag mirrored, no release, pluginmaster still at 0.19.3.2).

## Starting point

- `.gitlab-ci.yml`: stages security, analysis, privacy, mirror. Only `sonarqube` builds (Debug, branch
  pipelines only, Dalamud references from `goatcorp.github.io/dalamud-distrib/latest.zip` into
  `DALAMUD_HOME=/tmp/dalamud`, `DriveAuthProvider.Secrets.cs` copied from the `.example` = empty Drive
  credentials). `mirror-to-github` pushes a parentless snapshot of main and, on tag pipelines, the tag.
- Includes from `private/claude`: `privacy-gate` (local override sanctioned), `site-check` +
  `update-website` (`.post`) and `github-about` (runs on web/api/schedule pipelines of main). The global
  rules forbid overriding `site-check`/`update-website` and any key of `github-about` except `needs`
  (`site-check.js` errors `ci.own-job` / `ci.about-override`). No pipeline schedule exists yet.
- GitLab is **CE 18.10** (`enterprise: false`): protected environments (Premium) do not exist
  (`/protected_environments` answers 404). Protected tags `*` (create: Maintainers) and protected `main`
  exist since 2026-12-10, so the protected group variables `GITHUB_USER`/`GITHUB_PAT` reach tag pipelines.
- `GITHUB_PAT` already pushes tags to `RenNagasaki/Echokraut` (mirror), so it has contents write, which the
  releases API also needs. Releases created with a PAT trigger GitHub workflows (a `GITHUB_TOKEN` would not).
- Release asset: `latest.zip` written by DalamudPackager (auto-included by `Dalamud.NET.Sdk/15.0.0`) in
  Release builds, next to the enriched manifest `Echokraut.json` (AssemblyVersion from `<Version>`,
  DalamudApiLevel). Former releases: title `Echokraut - v.<tag>`, single asset `latest.zip`. Two builds of
  the same commit are not expected to give byte-identical zips (file times), so the release reuses the
  artifact of one build.
- GitHub "Latest" is currently `ELI-1.3.5.0`. No client of the current tree reads
  `RenNagasaki/Echokraut/releases/latest`: `RemoteUrls.json` pins ELI, voice pack and wrapper URLs.
- Discord: `.github/workflows/github-releases-to-discord.yml` posts on `release: published` (non-`ELI-`
  tags) from the changelog FILES at the tag (converted by `.github/scripts/post-changelog-to-discord.py`),
  not from the release body. No direct GitHub->Discord repo webhook exists (developer, 2026-12-10).
- `pluginmaster.json` (`echotools/mydalamudplugins`, default branch `master`, protected: Maintainers
  push): JSON array, **2-space indent**, LF, trailing newline; Echokraut entry at 0.19.3.2 in all fields.
  A push to master goes live only after that repo's `privacy-gate` and `mirror-to-github` (users read the
  GitHub copy). Dalamud offers `TestingAssemblyVersion` only to users who opted into testing builds.
- `git-guard.js` (`private/claude/hooks`) returns early for commands without `git`; it knows nothing about
  `glab`/`gh`/`curl`. The global settings allow `glab ci run|retry` without a prompt.
- `echokraut-commit-gate.js` denies every commit while csproj `<Version>` (0.20.0.0) is not above the
  latest GitHub tag (0.20.0.0), also with `(no changelog: ...)`.

## Scope

1. Console tool `Echokraut.ReleaseTool` (net10.0, plain `Microsoft.NET.Sdk`) with xUnit tests
   `Echokraut.ReleaseTool.Tests`, both in `Echokraut.sln`. Commands: `check-inputs`, `github-release`,
   `pluginmaster-beta` (with `--dry-run`), `pluginmaster-promote` (contract in the implementation plan).
2. `.gitlab-ci.yml`: stage `release`; automatic `release-build` and manual `github-release` on plugin tag
   pipelines (`^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$`); scheduled `pluginmaster-promote`
   (`PLUGINMASTER_PROMOTE=1`). Own jobs (`gitleaks`, `sonarqube`, `privacy-gate`, `mirror-to-github`)
   never run in schedule pipelines; the included `site-check`, `update-website`, `github-about` stay
   untouched (`site-check` and `github-about` run in the schedule pipeline, which is harmless and gives
   `github-about` its drift schedule).
3. `<Version>` bump to 0.20.0.1 (commit gate; no user-visible change, `(no changelog: release tooling)`).
4. git-guard extension in `private/claude` (outside this repo's claims, own commit there after the merge).
5. Domain doc `docs/claude/release-pipeline.md` (public via the mirror: no lock internals, no hosts).
6. GitLab settings the developer applies by hand (Claude is denied them by design).

## Out of scope

- Rolling out 0.20.0.0 (the tag commit a509c8d has no release jobs; first use is the next plugin tag).
- Plan `2026-12-07-engine-uninstall`, the uncommitted edits in `docs/todo.md` and
  `Echokraut.Tests/GameVoiceCharacterServiceTests.cs`, the staged Echotools pointer.
- Same pattern for the `echokrautts` wrapper and `ELI-*` tags (later, own plans).
- Full CI standard (`ci-verify: full`).
- A separate lower-privilege GitLab token for Claude (developer decision 2026-12-10).
- Changing the Discord workflow, `RemoteUrls.json`, the stale `IconUrl` (`master`) in pluginmaster,
  `tools/release/preflight.sh` (follow-up: compare release and pluginmaster state with the tag).
- Rollback automation: `hold` stops a promotion; testers keep a bad build until a newer tag (fix forward).

## Acceptance criteria

- [x] `Echokraut.ReleaseTool` implements the four commands exactly as the contract in the implementation
      plan, with no NuGet package beyond those already used in the repo.
- [x] `Echokraut.ReleaseTool.Tests` covers every behaviour listed under "Tests to add" with concrete
      expected values.
- [x] Round-trip test: the real `pluginmaster.json` (fixture copy) read and written without changes is
      byte-identical; a testing bump changes exactly the 3 testing lines of the Echokraut entry.
- [x] `glab ci lint` passes; `node "$CLAUDE_CONFIG_DIR/tools/site-check.js" .` reports no `ci.*` error.
- [x] `release-build` runs automatically only on plugin tag pipelines, builds with
      `dotnet build Echokraut.sln -c Release`, runs `dotnet test` with `Category!=Live`, runs
      `check-inputs`, keeps the zip and the env file as artifacts (30 days); the zip and manifest paths it
      uses are the ones a local run of exactly that build command produces.
- [x] `github-release` is `when: manual` with explicit `allow_failure: true`, only on plugin tag pipelines
      (`ELI-*`, `EK-*`, branch and schedule pipelines do not get it), `needs: [release-build,
      mirror-to-github]`, builds neither the plugin nor the tool (both come as `release-build`
      artifacts), and its first script line fails unless `GITLAB_USER_LOGIN == RELEASE_ALLOWED_USER` (both
      non-empty). Order: login check, clone pluginmaster repo, push dry run, `pluginmaster-beta --dry-run`,
      `github-release`, `pluginmaster-beta`, push.
- [x] `release-build` never falls back to the `.example` Drive secrets: a missing `DRIVE_AUTH_SECRETS_CS`
      fails it.
- [x] `gitleaks`, `sonarqube`, `privacy-gate`, `mirror-to-github` have a first rule excluding
      `$CI_PIPELINE_SOURCE == "schedule"`; `site-check`, `update-website`, `github-about` are not
      redefined; `pluginmaster-promote` runs only in schedule pipelines with `PLUGINMASTER_PROMOTE == "1"`
      and has the same login check.
- [x] Privacy: no host names, IPs, personal names or the pluginmaster project path in any file of this
      plan (GitLab URL from `CI_SERVER_PROTOCOL`/`CI_SERVER_HOST`/`CI_SERVER_PORT`, project path from the
      CI variable `PLUGINMASTER_PROJECT`, GitHub account only from `.github/about.json`; test fixtures of
      public data excepted); `privacy-scan.js` on the plan tree is clean.
- [x] `Echokraut/Echokraut.csproj` `<Version>` is 0.20.0.1; no changelog files are added.
- [x] git-guard denies every command in the T3 deny list, asks for unlisted writing `glab` calls, and still
      allows every command in its allow list; `hooks/test/_test-git-guard.js` covers all three and is green
      (checked in `private/claude` before the merge; its commit follows the merge).
- [x] `docs/claude/release-pipeline.md` exists with the sections named in the implementation plan.
- [x] Green `VERIFY_LEVEL=quick node .claude/verify.js` matching the final plan tree.

## Post-merge checks

- CLAUDE.md is claimed by the open plan `2026-12-07-engine-uninstall`: the one-line pointer to
  `docs/claude/release-pipeline.md` in the section about `tools/release/preflight.sh` is handed to that plan's T4
  (or added after it releases its claim). Same for the version note in its T4 step 0 (implementation
  plan, pre-step item 1): proposed to the developer, not edited here.
- T3 commit in `private/claude` proposed to the developer (ask first).
- Developer applied the T4 settings; report which keys exist via
  `glab api projects/:id/variables --jq 'map(.key)'` and `glab schedule list` (never values).
- First scheduled pipeline (the developer's manual "Run" of the schedule): contains `pluginmaster-promote`, `site-check`, `github-about` and no other
  job; `pluginmaster-promote` prints `nothing to promote`.
- First real use on the next plugin tag: release published with asset and body, Discord posted once,
  pluginmaster testing fields live on GitHub after the mydalamudplugins mirror, rollout file written;
  3 to 4 days later the stable fields moved by the schedule. Tick the matching release test plan items.

## Open questions

None. Decided 2026-12-10 by the developer: no direct Discord webhook; testing-only bump plus automatic
promotion after 3 days; release full and `make_latest=true` with the Discord post at publish time; C# tool;
hook + login check instead of a separate token; build+test before the release (now the automatic
`release-build` job the manual job depends on, so a re-run publishes the same bytes).
