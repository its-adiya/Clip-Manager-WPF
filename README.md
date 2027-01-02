# Clips Manager WPF v1.0.1

Clips Manager is a native Windows x64 WPF application for organizing MP4 libraries. The solution builds independently of the 2.x repository. The tray icon and tray menu use the Windows Forms notification API. All application pages and review dialogs use WPF.

## Getting started

1. Exit an older running copy from its tray menu. The two versions share a single-instance lock.
2. Download `ClipsManager-1.0.1.exe` from [GitHub Releases](https://github.com/its-adiya/Clip-Manager-WPF/releases) or build the solution below. Install the WPF version manually the first time. Older builds check a different repository.
3. Choose a working folder in **Workspace**. Tracking roots, archive routes and compilation sessions have their own settings.
4. Press **Ctrl+K** to find a tool or **Ctrl+J** to view jobs and history. Switching pages keeps the current form, preview and selection.
5. Preview proposed changes, check the complete paths and confirm. Filtering a review only hides rows. It never removes changes from the plan.

The app uses the same `%APPDATA%\ClipsManager` profile as 2.x, including presets, cached models, history and archive catalogs. Existing continuous routes and monthly automation can resume on launch. For a separate profile, set the process environment variable `CLIPSMANAGER_DATA_FOLDER` to an absolute folder before launching. Profiles have independent job schedulers. Keep their media folders separate if you run them at the same time. Use **Settings → General** to select the new executable for Windows startup. The installer-free build does not change an old startup registration by itself.

## Working in parallel

Start another tool while a job is running. Activity shows each job with its own progress and Cancel button. Two searches can read the same folder. A move locks the affected inputs and destinations together until it finishes or recovers. Later jobs that need a conflicting path wait in line. Independent jobs and archive routes continue. Jobs sharing Whisper models and the transcription log run in sequence.

The scheduler compares normalized Windows paths including ancestor folders. Different mapped drives, hard links or network aliases can point to the same files. Avoid editing files in external applications during a review or operation. Reviewed changes recheck file identities. Cancellation attempts in-process recovery for transactional changes. Completed verified archive copies, completed transcripts and successful individual recycling in Compare folders are retained. A power loss or forced termination can leave pending files. Inspect **Activity** before retrying.

## Tools

| Tool | Workflow |
| --- | --- |
| Workspace | Choose the working folder, see clip counts, tracked playback totals and recent activity. |
| Archive | Create independent one-time or continuous copy routes. Choose Fast or Slow, settle delay, rate limits and naming. Monitor pending files, retry suspensions, recheck content and inspect the catalog. Stop a route to organize its existing archive by embedded creation month or number matching clips chronologically. |
| Seek clips | Browse all MP4s or filter by local embedded dates, duration and detected FPS. Pick a random match, add to a compilation, move or recycle selected matches. |
| Identify clip | Find exact copies of a reference by full hash and duration. The reference stays in place. |
| Compare folders | Review cross-folder duplicates. Independent matching copies in folder B default to recycling. Check the keeper before confirming. |
| Remove duplicates | Review exact groups in one folder and its subfolders. The first full path alphabetically is the keeper. |
| Prepare batch | Choose one source folder. Clips move into its highest-numbered `c_` subfolder or a new batch folder inside it. Older presets' separate destinations are ignored. The tool shuffles source names, fills the target duration, recycles exact duplicates, refills the batch and reshuffles remaining names. It creates no backup copies. |
| Shuffle batches | Remix MP4s across folders using a maximum playback length. Long clips get their own batch. |
| Best of the month | Copy unique dated clips to a new folder for a completed month. Set up automatic catch-up under Settings. |
| Shuffle & name, Name by 10s, Random names | Preview duration order, natural order or random names. The reviewed mapping is fixed until refreshed. |
| Compilation | Lock in a folder, switch sessions, watch incoming clips or drop MP4s. Verified copies and existing compilation clips are shuffled and numbered after each addition. |
| Saved compilations and Check recency | Save publication dates and clip hashes, review records and identify recent and scheduled use. Records expire 30 days after publication. |
| Transcribe clips | Transcribe a file or folder locally with Windows Media Foundation and Whisper. The first use with speech downloads about 149 MB of models. The Microsoft Visual C++ x64 runtime is required. Existing timed transcripts are preserved. |
| VOD workspace | Choose the folder containing `Clip Library\Open Clip Library.cmd`. Use the external review launcher, transcribe recordings or open the Finished folder. |
| Presets | Create, edit, duplicate, rename and set defaults. Opening a preset fills the tool without running it. |
| Settings | Choose the theme, startup, notifications, duration roots, monthly preparation and manual updates. The updater checks public releases from [its-adiya/Clip-Manager-WPF](https://github.com/its-adiya/Clip-Manager-WPF/releases/latest). For private releases, choose **Updates → View GitHub releases** and sign in using your browser. |

**Close to tray** keeps background work alive. Use **Exit** from the tray to cancel foreground jobs, drain route workers and close the app.

## Build and test

Use Windows x64 and the .NET 10 SDK. The repository includes a .NET 10 SDK selection file and a solution for Visual Studio.

```powershell
dotnet build ClipsManager.slnx -c Release
dotnet run --project ClipsManager.Tests -c Release
dotnet publish ClipsManager/ClipsManager.csproj -c Release -o artifacts/publish
```

The self-contained executable extracts its runtime files on first use so Whisper can locate both Windows CPU implementations. The standard tests use offscreen WPF windows, disposable profiles and generated media. The optional `ClipsManager.Tests/TestSpeech.ps1` test requires FFmpeg, a local Windows voice and both models already in the default cache. Set `CLIPS_TEST_SCREENSHOTS` to an output folder to render both themes during the shell suite.

The release workflow runs the checks and builds the versioned executable. Pushing a new version on main, a version tag or a manual release workflow can publish to the configured repository.

