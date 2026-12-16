# Burl

Fast Git repository viewer for Windows and Linux (no git write operations in v1). Repository: github.com/KarelDolansky/burl

If `PLAN.md` exists in the repository root, it is the full specification. Read it before starting work, and at the start of every session read its "Status" section to continue where the work stopped. It is local only: never commit it and never copy its contents into committed files.

## Stack

- .NET 10 (ASP.NET Core Minimal API, Kestrel on 127.0.0.1 with token), Photino.NET window
- React 19 + TypeScript + Vite + Tailwind 4 (design tokens as CSS custom properties), pnpm workspace, own DiffView on Monaco editors (hunks from git), TanStack Query/Virtual
- Git via the `git` CLI (machine-readable output: `-z`, `--porcelain=v2`), not LibGit2Sharp
- Distribution and auto-updates: Velopack (Windows installer, Linux AppImage), released by GitHub Actions to GitHub Releases
- Tests: xunit.v3 on Microsoft.Testing.Platform, Shouldly, NSubstitute; Vitest; Playwright against `--browser` mode
- Stack decisions and deviations: `docs/decisions.md`

## Rules

- v1 runs **no git command that modifies the repository**. The allowlist in `LocalGitRunner` is never bypassed. The only write is saving a working-tree file edited in the diff viewer.
- Run git only via `ArgumentList` (never a shell string), with `--no-optional-locks`, `GIT_OPTIONAL_LOCKS=0`, `GIT_TERMINAL_PROMPT=0`, `LC_ALL=C`. `diff`/`show`/`log -p` always get `--no-ext-diff --no-textconv`.
- Opening a repository must never run commands defined in its own config unless the user trusted it. Never add `safe.directory` automatically. The marker-file security test is never weakened.
- Test parsers against real git output from repositories created in the tests, never hard-coded text.
- No hacks, workarounds, TODO stubs, disabled tests or suppressed warnings. If something cannot be done properly, stop and ask.
- Nothing personal in the repository: generic docs with placeholders, fictional test data.
- Everything in English. Conventional Commits.

## Commands

- Install (also git hooks): `pnpm install`
- Frontend: `pnpm build`, `pnpm dev` (Vite on 127.0.0.1:5173), `pnpm lint`, `pnpm format:check`, `pnpm typecheck`, `pnpm test`
- Backend: `dotnet build Burl.slnx`, `dotnet test --solution Burl.slnx`, `dotnet format Burl.slnx --verify-no-changes`
- Run: `dotnet run --project src/Burl.Host [-- --browser] [-- --port <n>]`; dev with HMR: `pnpm dev` + `DOTNET_ENVIRONMENT=Development dotnet run --project src/Burl.Host -- --port 5180`
- Smoke test (headless on Linux): `xvfb-run -a src/Burl.Host/bin/Release/net10.0/burl --smoke-test`
- API types: `dotnet build src/Burl.Host` (writes `src/Burl.Host/openapi/openapi.json`), then `pnpm gen:api`
- Release build: `scripts/build.sh` / `scripts/build.ps1` → `artifacts/publish/<rid>`
