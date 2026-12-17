# Burl

**Burl** is a fast Git repository viewer for Windows and Linux. Open any folder and immediately see what matters:
working changes, diffs, history with a graph, branches, blame and file history.

> A _burl_ is a knot in wood where branches grow together.

> **Status:** early development. The application skeleton runs; repository views are being built.

## Goals

- **Instant:** `burl .` from a terminal opens a usable window within a second.
- **A first-class diff viewer:** side by side with connecting ribbons, change navigation and whitespace modes,
  built on the Monaco editor and showing exactly the hunks `git diff` shows.
- **Live:** edit a file in any editor and the change list and the open diff refresh on their own.
- **Safe:** v1 never runs a git command that modifies the repository. Opening a repository never runs commands
  defined in that repository's own configuration unless you trust it.
- **Fast on large repositories:** hundreds of thousands of commits and 100k+ files.

## No telemetry

Burl collects nothing. The only network requests are update checks against this repository's GitHub Releases.

## Requirements

- git 2.30 or newer on `PATH`
- **Windows 10/11 (x64):** WebView2 runtime (preinstalled)
- **Linux (x64):** WebKitGTK 4.1 and libnotify
  - Debian/Ubuntu: `sudo apt install libwebkit2gtk-4.1-0 libnotify4`
  - Fedora: `sudo dnf install webkit2gtk4.1 libnotify`

## Usage

```sh
burl [<path>]            # open the repository containing <path> (default: the current directory)
burl diff                # Changes view of the repository in the current directory
burl diff --staged       # ... with the first staged change selected (also --cached)
burl diff <rev>          # the working tree compared with any git revision (HEAD~2, main, @{u}, a tag)
burl diff [...] -- <path>...  # any of the above, limited to paths relative to the current directory
burl --browser           # open in the default browser instead of a window
burl --port 5180         # listen on a fixed port
burl --help
```

Revisions and paths are validated with git before anything opens; invalid input prints an error and exits with 1.
When Burl is already running, a later `burl …` opens the target in the running window and returns at once.

The window talks to a local server that listens only on `127.0.0.1` and requires a random per-session token.

## Building from source

See [CONTRIBUTING.md](CONTRIBUTING.md).

## Stack

.NET 10 (ASP.NET Core Minimal API, Photino.NET window), React 19 + TypeScript + Vite + Tailwind CSS,
git via its command line interface. Architecture decisions: [docs/decisions.md](docs/decisions.md).

## License

[MIT](LICENSE)
