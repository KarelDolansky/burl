# Decisions

Architecture and tooling decisions that are not obvious from the code. Newest last.

## Git via the `git` CLI, not a library

Burl runs the user's `git` and parses machine-readable output (`--porcelain=v2`, `-z`, custom `--format`).
This honours the user's git configuration, credential helpers, LFS, sparse checkout and SHA-256 repositories,
and the same commands can run over SSH. Libraries such as LibGit2Sharp lag behind git.

## Local HTTP server with a session token

The UI is a web app in a native window (Photino: WebView2 / WebKitGTK) talking to an in-process Kestrel server.

- Kestrel listens on `127.0.0.1` only, on a random free port unless `--port` is given.
- A random 256-bit token is generated per launch. The window opens `/auth?token=…`, which sets an `HttpOnly`,
  `SameSite=Strict` session cookie and redirects to the app. Every request (API and static files) needs the cookie
  or the `X-Burl-Token` header; otherwise 401.
- The cookie name contains the port, because browsers share cookies of one host across ports.
- The `Host` header must be exactly `127.0.0.1:<port>` (DNS-rebinding protection), otherwise 400.
- A browser `Origin` header must be the app itself (or the development server); otherwise 403. Another site on
  `127.0.0.1` is _same-site_ for cookies, so `SameSite` alone would not stop it.

## Stack standard

The project follows a shared stack standard: pnpm 10 workspace, Tailwind CSS 4, Serilog, xunit.v3 with Shouldly
and NSubstitute, central package management, Node 26 in CI.

- **Tailwind with design tokens.** The visual design is defined as CSS custom properties (`docs/design.md`,
  phase "choose the look"); Tailwind's `@theme` maps them to utilities. No component framework.
- **Serilog** writes a rolling log file to `%LOCALAPPDATA%\Burl\logs` or `$XDG_STATE_HOME/burl/logs`
  (default `~/.local/state/burl/logs`). The log never contains file contents.
- **No ICU.** `InvariantGlobalization` is on: text handling is ordinal or uses explicit encodings, so the Linux
  build does not depend on `libicu`.
- **Host tests use the composition root on a TestServer** (`BurlApplication.Build` with `UseTestServer`) instead
  of `WebApplicationFactory`: the entry point parses Burl's own command line and opens a window, which
  `WebApplicationFactory`'s entry-point interception does not fit.

## OpenAPI document at build time

`Microsoft.Extensions.ApiDescription.Server` writes `src/Burl.Host/openapi/openapi.json` on every portable build;
`pnpm gen:api` generates the TypeScript types from it, and CI fails on drift.
The tool starts the entry point with `--applicationName=<assembly>`; the command line accepts that hidden option,
and while the tool runs (entry assembly `GetDocument.Insider`) the launcher serves without opening a window.
RID-specific builds (`dotnet publish -r …`) skip the generation because the target runtime may not run on the
build machine.

## Running git

- **Read-only by construction.** `LocalGitRunner` checks every request against `ReadOnlyCommandPolicy` before a
  process starts, and passes `--no-optional-locks` with `GIT_OPTIONAL_LOCKS=0`.
- **`-c diff.autoRefreshIndex=false` is a global argument.** Porcelain `git diff` rewrites `.git/index` when it finds
  files whose stat data is stale but whose content is unchanged, and it does so even with `--no-optional-locks`.
  With the option off, the output is the same (git drops those files from the diff) and the index is never written.
  Tests prove for every read command that a stale index stays byte-identical, with a control showing plain git writes it.
- **Paths are literal.** `--literal-pathspecs` is a global argument and inherited `GIT_*_PATHSPECS` variables are
  removed: every path Burl passes names a file or directory, so a name with `*`, `[` or a leading `:(` is matched as
  written and never as a pattern or pathspec magic.
- **Long paths on Windows.** `-c core.longpaths=true` is a global argument on Windows, so git reads working trees with
  paths over 260 characters; it changes how files are accessed, not what is written.
- **Stopping git.** Cancellation, the timeout or a failing output reader kill the process tree at once, which closes
  every pipe; the first failure is reported, not the follow-up errors of the other pipes.
- **Tests isolate git from the machine.** An assembly fixture points `GIT_CONFIG_GLOBAL` at an empty file and sets
  `GIT_CONFIG_NOSYSTEM=1`, so the developer's or the CI image's config (identity, signing, `core.autocrlf`) does not
  change results. `tests/Burl.Testing` builds repositories with plain git and a fictional identity.

## Partial clones

- **git 2.44 or newer is required for partial clones.** In a repository with a promisor remote, every read of a missing
  object downloads it, `cat-file --batch-check` included, and `-c remote.<name>.promisor=false` does not prevent that.
  Only `GIT_NO_LAZY_FETCH=1` (git 2.44) makes reads fail instead. With an older git, Burl refuses to open a partial
  clone rather than risk writing to it; missing blobs are shown as "not downloaded".

## Untrusted repositories

- **Detection** reads `git config --list --show-scope --show-origin -z` (reading config runs nothing) and keeps
  repository-local (`local`, `worktree`, and files they include) variables that run programs in the operations Burl
  uses: `core.fsmonitor` (unless boolean), `diff.external`, `diff.<driver>.textconv|command`,
  `filter.<name>.clean|smudge|process`, `gpg.program`, `gpg.<format>.program`, `core.sshCommand`,
  `credential[.<url>].helper`. Keys used only by write or network operations are added with the phases that use them.
- **Neutralising** adds `-c` overrides to every invocation through a per-repository runner: `core.fsmonitor=false`,
  empty filter commands plus `filter.<name>.required=false` (a required filter without a command is otherwise an
  error), empty `gpg.program` (signature status then shows as unverifiable). Diff drivers need nothing: every diff,
  show, log and blame runs with `--no-ext-diff --no-textconv`.
- **Trust** is stored per absolute path in a JSON file (atomic replace), compared case-insensitively on Windows.
- **The security test** builds a repository whose config points `core.fsmonitor`, a clean filter, textconv, a diff
  command and `gpg.program` at a marker script; untrusted reads never run it, and a trusted control proves each of
  them would run.

## Benchmarks

- **`tests/Burl.Benchmarks` is one tool for the whole of 4.10.** `make-large-repo` streams the synthetic repository into
  `git fast-import` (deterministic seed, about a minute at full size), `targets` times open-to-status, switching to a
  changed file (both versions and hunks) and file reads through the same services the API uses, `micro` runs the
  parser benchmarks with BenchmarkDotNet in process, and `compare` checks a run against the previous one.
- **Regression rule with a noise floor.** A measurement regresses when it is more than 20 % slower than in the previous
  successful run _and_ slower by more than an absolute floor (1 ms end-to-end, 0.05 ms for parsers). Shared CI runners
  vary by more than 20 % on sub-millisecond timings; the floor keeps those from failing the workflow.
- **No cache for the large repository.** Building it is faster than restoring 100k files from the Actions cache.
