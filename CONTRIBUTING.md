# Contributing

## Requirements

- .NET SDK 10 (see `global.json`)
- Node.js 26 and pnpm 10 (`corepack` or a system package)
- git 2.30 or newer
- Linux: WebKitGTK 4.1 and libnotify (`libwebkit2gtk-4.1-0 libnotify4` on Debian/Ubuntu, `webkit2gtk4.1 libnotify` on Fedora)
- Windows: WebView2 runtime (preinstalled on Windows 10/11)
- [gitleaks](https://github.com/gitleaks/gitleaks) for the pre-commit hook

## Build and run

```sh
pnpm install          # also installs the git hooks (lefthook)
pnpm build            # frontend → src/Burl.Web/dist
dotnet build Burl.slnx
dotnet run --project src/Burl.Host            # native window
dotnet run --project src/Burl.Host -- --browser
```

### Development with hot reload

Run the Vite dev server and the host in the `Development` environment; the window then loads the dev server,
which proxies `/api` to the host:

```sh
pnpm dev                                                   # terminal 1
DOTNET_ENVIRONMENT=Development dotnet run --project src/Burl.Host -- --port 5180   # terminal 2
```

The launch profiles in `src/Burl.Host/Properties/launchSettings.json` do the same from an IDE.

## Test

```sh
dotnet test --solution Burl.slnx
pnpm lint && pnpm typecheck && pnpm test
```

The end-to-end tests drive the release build in `--browser` mode with Playwright, so build it first:

```sh
pnpm build && dotnet build src/Burl.Host -c Release
pnpm test:e2e
```

`pnpm screenshots` regenerates the README screenshots in `docs/images` from the same build and the fixture
repository (`scripts/make-fixture-repo.sh`).

After changing an endpoint, regenerate the API types: `dotnet build src/Burl.Host` writes
`src/Burl.Host/openapi/openapi.json`, then `pnpm gen:api` writes `src/Burl.Web/src/api/schema.d.ts`.
CI fails when they are out of date.

## Release builds

`scripts/build.sh` (Linux) or `scripts/build.ps1` (Windows) builds the frontend and publishes self-contained
executables for `linux-x64` and `win-x64` into `artifacts/publish/`.

`scripts/pack.sh <rid> <version>` packs a published build with Velopack into `artifacts/releases/<channel>/`
(`Burl-win-Setup.exe` or `Burl.AppImage`); the AppImage needs `mksquashfs` (`squashfs-tools`).
`scripts/appimage-smoke-test.sh artifacts/releases/linux/Burl.AppImage` opens its window in a clean Debian 13
container (Docker).

## Releasing

1. On a branch, run `pnpm changelog vX.Y.Z`, review the new section of `CHANGELOG.md`, add what one line does not say
   about a large pull request, and merge it through a pull request.
2. Wait until CI of `main` has passed on the merge commit, then tag it and push the tag:
   `git tag vX.Y.Z && git push origin vX.Y.Z`.
3. `release.yml` checks that CI of `main` passed on the tagged commit, packs both platforms and publishes the GitHub
   release with the version's notes. Installed copies offer the update from then on.

## Commits and pull requests

- [Conventional Commits](https://www.conventionalcommits.org/): `<type>(<scope>)?: <summary>`, types
  `feat fix refactor perf test docs build ci chore revert`, summary in lowercase imperative.
- Pull requests are squash-merged; the PR title becomes the commit message and must follow the same format.
- Run the tests before opening a pull request. CI runs everything on Linux and Windows;
  when only documentation changed (`docs/` and the Markdown files of the root), it runs only the quick checks.
- Test data is fictional (for example `Alice Example <alice@example.com>`).
