# SourceGitSvn: SourceGit with Subversion support

This is an **unofficial fork** of [SourceGit](https://github.com/sourcegit-org/sourcegit), an open source Git client.
It opens Git repositories and Subversion working copies in one window, each in its own tab.

* **You only need Git?** Use the [original SourceGit](https://github.com/sourcegit-org/sourcegit). It is newer and supports more platforms.
* **Windows x64 only.** macOS and Linux are not tested, and there are no builds for them.
* This is a personal project, made for everyday work. It is not connected with the authors of SourceGit: please do not report problems of this fork to them.

## What works with Subversion

* Local changes grouped by changelist: create, rename and delete changelists, move files between them
* Side-by-side and unified diff with syntax highlighting
* History of the working copy, of a folder and of a file, with the files and the diff of each revision
* Blame
* Add
* Commit of a changelist or of selected files
* Update, with a list of the incoming changes before it
* Resolving conflicts, also with an external merge tool
* A log of every `svn` command which changes something

Git tabs work as in the original application.

## What does not work

* Revert, cleanup, merge, switch, branches and tags are not there. Use another client for them, such as TortoiseSVN.
* The `svn` command line client on Windows cannot take file names with characters outside of the system code page. Such files are shown, but they cannot be added or committed here.
* Resolving conflicts is new, and was tried only on test repositories so far. Keep a copy of important changes.

## Install

You need the `svn` command line client in `PATH`. TortoiseSVN has it: choose "command line client tools" in its installer.
Git tabs need [Git for Windows](https://git-scm.com/download/win).

Run this in PowerShell. It installs the newest release to `Apps\SourceGitSvn` in your user folder:

```powershell
irm https://raw.githubusercontent.com/mphome/sourcegit/svn/build/scripts/install-svn.ps1 | iex
```

Run the same command again to update: close the application first. Your settings stay.

Or download the zip from [Releases](https://github.com/mphome/sourcegit/releases), unpack it and run `SourceGitSvn.exe`.
Create an empty folder `data` next to it to keep its settings apart from an installed SourceGit.
The exe is not signed, so Windows may show a warning when it is started for the first time.

To uninstall, delete the folder.

## Build from source

You need the .NET SDK 10 and, for the release build, Visual Studio or its Build Tools with "Desktop development with C++".

```powershell
git clone --recurse-submodules https://github.com/mphome/sourcegit.git
cd sourcegit
dotnet run --project src/SourceGit.csproj
```

This builds the release version and installs it to `Apps\SourceGitSvn` in your user folder:

```powershell
.\build\scripts\publish-svn.ps1
```

## Branches

| Branch | Content |
|---|---|
| `svn` | This application: SourceGit with Subversion support |
| `master` | An exact copy of the original SourceGit |

New versions of the original are merged into `svn`. Its own description is in [README.md](../README.md).

## License and thanks

[MIT](../LICENSE), as the original. Almost all of this application is the work of the
[SourceGit](https://github.com/sourcegit-org/sourcegit) authors and contributors. Thank you!
