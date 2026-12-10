# Release pipeline (GitLab CI)

How a plugin tag becomes a GitHub release, a testing build and, three days later, a stable build.
Jobs live in `.gitlab-ci.yml`; the logic sits in the console tool `Echokraut.ReleaseTool`
(commands `check-inputs`, `github-release`, `pluginmaster-beta`, `pluginmaster-promote`).
Plan: `docs/plans/archive/2026-12-10-github-release-job.md`.

## Overview

1. A plugin tag (`X.Y.Z.W`, four numbers) is pushed. Its pipeline runs `privacy-gate` and
   `mirror-to-github` (tag mirrored to GitHub) and, in parallel, `release-build` (Release build,
   tests, input checks; keeps `latest.zip` and the published tool as artifacts).
2. The release owner starts the manual job `github-release` in that pipeline. It creates (or
   finishes) the GitHub release with `latest.zip` and the changelog as body, publishes it as
   Latest, and writes the version into the **testing channel** of `pluginmaster.json` plus a
   rollout file.
3. A daily pipeline schedule runs `pluginmaster-promote`. At the first schedule run 3 or more
   days after the testing bump (`betaSince`), the version moves to the **stable channel**.

## Jobs and rules

| Job | Stage | Runs in | Start |
|---|---|---|---|
| `gitleaks`, `sonarqube` | security, analysis | branch pipelines, never schedule | automatic |
| `privacy-gate`, `mirror-to-github` | privacy, mirror | `main` and tag pipelines, never schedule | automatic |
| `release-build` | release | plugin tag pipelines | automatic, `needs: []` |
| `github-release` | release | plugin tag pipelines | manual, `allow_failure: true` |
| `pluginmaster-promote` | release | schedule pipelines with `PLUGINMASTER_PROMOTE == "1"` | automatic |
| `site-check`, `update-website`, `github-about` | `.post` | from the included templates, unchanged | automatic |

- Plugin tag rule: `$CI_COMMIT_TAG =~ /^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$/`. `ELI-*` and `EK-*`
  tags, branches and schedules never get `release-build` or `github-release`.
- The schedule exclusion (`$CI_PIPELINE_SOURCE == "schedule"` -> `when: never`) is the FIRST rule
  of `gitleaks`, `sonarqube`, `privacy-gate` and `mirror-to-github`. A schedule pipeline on `main`
  therefore holds `pluginmaster-promote`, `site-check` and `github-about` and nothing else.
- `github-release` needs `release-build` (artifacts) and `mirror-to-github` (the tag must exist on
  GitHub). It builds neither the plugin nor the tool.
- `allow_failure: true` on `github-release` is deliberate: a manual job from `rules:` defaults to
  `false` and would hold the tag pipeline and its `.post` jobs until someone starts it.
- `.post` waits for every earlier job: a failed `release-build` also skips the tag's `site-check`
  and `update-website` until it is retried green.
- `github-release` and `pluginmaster-promote` share `resource_group: pluginmaster`, so they never
  edit the pluginmaster repo at the same time.
- Both pluginmaster jobs share the shell helpers of the hidden job `.pluginmaster-git`
  (`pm_clone`, `pm_commit_push`, `pm_trigger`, `pm_publish`).

### release-build

1. Fails unless the File variable `DRIVE_AUTH_SECRETS_CS` exists; copies it to
   `Echokraut/Services/DriveAuthProvider.Secrets.cs`. The `.example` file is never used here.
2. Dalamud references from `https://goatcorp.github.io/dalamud-distrib/latest.zip` (unpinned, as
   in `sonarqube`); the log shows the zip's sha256 and the Dalamud file/product version.
3. `dotnet build Echokraut.sln -c Release`, `dotnet test Echokraut.sln -c Release --no-build
   --filter "Category!=Live"`.
4. `dotnet publish Echokraut.ReleaseTool -c Release -o tool`, then `check-inputs` (tag ==
   csproj `<Version>` == checklist version == manifest `AssemblyVersion`, changelog files and
   EmbeddedResource lines, zip contents). It writes `RELEASE_API_LEVEL` to `release.env`.
5. Artifacts (30 days): `latest.zip`, `tool/`, and `release.env` as a dotenv report, which reaches
   `github-release` through `needs`.

### github-release (order matters)

1. Login check (first script line): `GITLAB_USER_LOGIN` must equal `RELEASE_ALLOWED_USER`, both
   non-empty.
2. `RELEASE_API_LEVEL` from the dotenv report must be set.
3. Clone the pluginmaster repo (`$PLUGINMASTER_PROJECT`, branch `master`, depth 1) into `pm/` and
   `git push --dry-run` (proves push rights before anything public happens).
4. Download URL from `github-release --print-download-url` (the GitHub account comes only from
   `.github/about.json`), then `pluginmaster-beta --dry-run`. An older tag than the testing or
   stable version is refused here, before any GitHub write.
5. `github-release`: create or finish the release, upload or verify `latest.zip`, publish.
6. `pluginmaster-beta` for real, commit `Echokraut <tag>: testing channel` only when
   `git status --porcelain` shows a change, push.

### pluginmaster-promote

Login check, publish the tool, clone and push dry run as above, `pluginmaster-promote
--min-age-days 3`, commit `Promote testing to stable` only on change, push.

### Push retry

A rejected push removes `pm/`, clones again, repeats the edit command and the commit once (the tool
is idempotent). A second rejection fails the job.

### Starting the pluginmaster pipeline

The push carries `-o ci.skip`; after a successful push `pm_trigger` starts the pluginmaster pipeline on
`master` through `PLUGINMASTER_TRIGGER_TOKEN`. Reason (first release, 2026-12-10, pipeline 3147): a
pipeline created by a push runs as the pushing user, here the bot of `MYDALAMUDPLUGINS_TOKEN`, which
cannot read the pluginmaster's includes from the private config project; the pipeline failed with a CI
configuration error, no job ran and nothing was mirrored. A trigger pipeline runs as the trigger token's
owner. `pm_clone` fails the job before anything public happens when the variable is missing. A trigger
that fails after the push fails the job; then run a pipeline on the pluginmaster's `master` by hand.
Giving the bot read access to the config project was rejected: anyone with the token could read it.

## CI variables

Never write values into files, logs or messages; check presence with key listings only.

| Variable | Scope, type | Protected | Masked | Notes |
|---|---|---|---|---|
| `RELEASE_ALLOWED_USER` | project, variable | yes | no | GitLab login of the release owner |
| `DRIVE_AUTH_SECRETS_CS` | project, File | yes | no (multi-line) | the real `DriveAuthProvider.Secrets.cs` |
| `PLUGINMASTER_PROJECT` | project, variable | yes | no | path of the pluginmaster repo; never in a file |
| `MYDALAMUDPLUGINS_TOKEN` | project, variable | yes | yes | project access token on the pluginmaster repo, role Maintainer (only Maintainers push to `master`), scope `write_repository` |
| `GITHUB_USER`, `GITHUB_PAT` | group, variable | yes | PAT yes | shared with the mirror and `github-about`; the PAT needs contents write (releases) |
| `PLUGINMASTER_TRIGGER_TOKEN` | project, variable | yes | yes | pipeline trigger token of the pluginmaster repo, owned by the release owner (the trigger pipeline runs as its owner) |
| `PLUGINMASTER_PROMOTE` | schedule variable | - | - | `1` enables `pluginmaster-promote` |

- Protected variables reach only protected refs: `main` and all tags are protected, so tag and
  `main` schedule pipelines see them.
- Expiry and renewal: `MYDALAMUDPLUGINS_TOKEN` (project access token) and `GITHUB_PAT`
  (fine-grained token) expire. Note the expiry date when creating them; renew before it, update
  the variable, and re-run the failed job. An expired token fails the clone/push dry run or the
  first GitHub request with 401/403, before anything is written.

## Schedule

- One pipeline schedule on `main`, daily (for example 06:00 local time), variable
  `PLUGINMASTER_PROMOTE=1`, owner = the release owner.
- It also serves `github-about` as its drift correction run.
- The schedule runs as its owner. If someone else takes ownership, the login check fails every day
  until ownership returns to the release owner.
- Without `PLUGINMASTER_PROMOTE=1` the schedule would hold only `.post` jobs, and GitLab creates no
  pipeline at all.

## Rollout file, hold and fix-forward

- `rollout/<InternalName>.json` in the pluginmaster repo: `plugin`, `version`, `apiLevel`,
  `downloadUrl`, `betaSince` (UTC), `hold`. Written by `pluginmaster-beta`, read by
  `pluginmaster-promote`, never deleted.
- `hold: true` (edit by hand in the pluginmaster repo) stops the promotion only. Testers keep the
  build they have; nothing is rolled back.
- Fix forward: a newer tag overwrites the testing channel, restarts the clock (`betaSince` = now)
  and keeps an existing `hold: true` (printed as `hold kept`). Remove the hold by hand when the
  build is good.
- Continuous hotfixes delay stable indefinitely; the rollout file shows why.

## Who receives the testing channel

Only Dalamud users who enabled testing builds for the plugin get `TestingAssemblyVersion`. Everyone
else stays on the stable `AssemblyVersion` until the promotion.

## Where pluginmaster goes live

A push to the pluginmaster repo's `master` is not yet live. That repo's own `privacy-gate` and
`mirror-to-github` must pass; users read the GitHub copy (raw file). A failed mirror there means
nothing is live, also when this pipeline is green. The log line `pluginmaster pipeline started`
means the mirror was started, not that it passed.

## Re-run and failure recovery

- Retry single jobs in the ORIGINAL tag pipeline only. A new pipeline for an already mirrored tag
  always fails at `mirror-to-github` (new snapshot commit, non-force tag push).
- Re-running `github-release` is safe: it reuses the `release-build` artifact, finds the existing
  release (draft or published), keeps an equal asset and skips steps already done.
- Retry `release-build` only before `github-release` published anything. A rebuild gives a
  different zip (file times), and a published release refuses a different asset.
- Artifacts expire after 30 days; after that `github-release` cannot run in that pipeline.
- `pluginmaster-promote` failed: fix the cause (token, invalid rollout file) and wait for the next
  schedule run, or let the release owner run the schedule by hand.

## Failure signals

- Failed pipelines mail the user who started them; for the schedule that is its owner.
- GitLab mails before a project access token expires; GitHub mails before a fine-grained token
  expires.
- `pluginmaster-promote` printing `warning: skip <plugin>: ...` on stderr (testing version edited by hand) is not a
  failure; check the job log when stable does not move.

## Discord

The GitHub workflow `.github/workflows/github-releases-to-discord.yml` posts on `release:
published` for non-`ELI-` tags, from the changelog files at the tag. `github-release` publishes
(draft -> published) only after `latest.zip` is uploaded, so the post links a complete release.
Stable users get the version 3 to 4 days after the post.

## Starting user

`github-release` and `pluginmaster-promote` check the starting login against
`RELEASE_ALLOWED_USER`. This is an accident guard, not a security boundary. A retried automatic job
(`release-build`) is not checked; it only builds. Further lock details are kept in the developer's
non-mirrored configuration docs, not here.

## Build paths

A local `dotnet build Echokraut.sln -c Release` (macOS, 2026-12-10) and the CI build write:

- zip: `Echokraut/bin/x64/Release/Echokraut/latest.zip` (holds `Echokraut.dll` and `Echokraut.json`
  at its root)
- manifest: `Echokraut/bin/x64/Release/Echokraut/Echokraut.json` (enriched by DalamudPackager:
  `AssemblyVersion` from `<Version>`, `DalamudApiLevel`)
- `x64` comes from the Dalamud SDK forcing `PlatformTarget=x64`; a change of SDK or packager can
  move these paths, and `check-inputs` then fails on the missing file.
- tool: `tool/Echokraut.ReleaseTool.dll` (from `dotnet publish`), run as `dotnet
  tool/Echokraut.ReleaseTool.dll <command>`.
