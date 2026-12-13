# Vidi Studio for Windows

Native WinUI 3 / .NET 8 front end for the VidiStudio portable media engine. The Windows application targets **ARM64 and x64**. Project folders remain compatible with the macOS engine. Minimum OS: **Windows 10 version 1809 (build 17763) on x64**, or **Windows 11 version 21H2 (build 22000) on ARM64**. The ARM64 package uses x64 helpers through Windows 11 emulation; Windows 10 on ARM is not supported. See [the dependency and compatibility audit](docs/PLATFORM_COMPATIBILITY.md). Windows Help and YouTube playback require the WebView2 Evergreen Runtime. Piper voices also require the Microsoft Visual C++ v14 x64 Redistributable on both x64 and ARM64.

## Choose Gemini or OpenAI

Open **Project → AI Processing** for **AI Provider Settings…** or **Narration Settings…**. In an editor, **Show Processing History** jumps to the Inspector for the selected result or segment.

You can create projects, edit and import text, play existing media and use installed voices without an AI key. For online work, use your own provider key. The app saves it in Windows Credential Manager on this computer. Providers may charge for requests.

1. Open **Settings** with **Ctrl-Comma** and choose **AI**. Under **Connect to Gemini** or **Connect to OpenAI**, enter the corresponding personal API key. Run the key check. A green check beside the masked field and the accessible status confirm verification. You can connect both services.
2. For local files, choose **Local video providers → Default provider**. Leave each task on **Use default** or choose a service separately for transcription, summaries, descriptions, on-screen text, and rewrites, translation and alignment. Check the source-specific model pickers. OpenAI starts on **Balanced**.
3. YouTube analysis, transcription, summaries, descriptions and text operations always use Gemini. Attaching a playback file or an imported soundtrack keeps that rule.
4. In **Settings → Narration**, choose **Video source**, select the speech engine, model and voice, and play a sample. Repeat for the other source. OpenAI Voices can read finished narration for either source. Disclose AI-generated speech to listeners. The separate Summary voice remains on-device.
5. Open **AI Processing** in the Inspector. **Created with** describes the saved version. **Overview → Saved processing by task** groups results by task and shows how many segments each provider processed. In Edit mode select a row to see who produced its text, timing and narration. Re-analyzing a range can affect neighboring rows. Check their labels and use **Text provider** and **Narration provider** in the segment filter.

Open projects from earlier Mac and Windows versions, including Microsoft Store releases, as usual. Older AI analysis without a provider shows **Gemini (earlier version)**. The app keeps earlier provider, model and voice data where present. It distinguishes manual work, imported material and known local voices. Changing settings never relabels saved work. Keep the complete project folder together when copying it.

See [the provider guide](https://vidistudio.varunmanojkumar.in/docs#docs-18-ai-provider-routing) in the corresponding Help release and the [desktop behavior and test notes](docs/AI_PROVIDERS.md) on this branch.

## Official Repositories & Live Website

VidiStudio is maintained across dedicated desktop repositories and an online showcase:

| Component | Platform / Role | Repository URL | Links |
| :--- | :--- | :--- | :--- |
| **Windows Application** | Native WinUI 3 / .NET 8 (ARM64 & x64) | `https://github.com/Varunmanoj/Vidi-Studio-Windows.git` | [GitHub Repo](https://github.com/Varunmanoj/Vidi-Studio-Windows) |
| **macOS Application** | Native SwiftUI / AVKit (macOS 26.4+ on Apple Silicon) | `https://github.com/Varunmanoj/VidiStudio-Mac.git` | [GitHub Repo](https://github.com/Varunmanoj/VidiStudio-Mac) |
| **Online Showcase & Web** | React / Vite Landing Page & Documentation | `https://github.com/Varunmanoj/VidiStudio.git` | [GitHub Repo](https://github.com/Varunmanoj/VidiStudio) |
| **Official Website** | Live Product Showcase & Feature Guide | — | [accessivideo.pages.dev](https://accessivideo.pages.dev/) |

## Browser extensions

Install **Describe with Vidi Studio** from the [Chrome Web Store](https://chromewebstore.google.com/detail/describe-with-vidi-studio/cpdbdailfhcbcfjmhoofbielolonncop) or [Microsoft Edge Add-ons](https://microsoftedge.microsoft.com/addons/detail/describe-with-vidi-studio/gdmkdnhfhblkjggbhngdbohpgbfecpac) to open YouTube videos in the installed VidiStudio desktop app. See the [browser extension setup guide](https://vidistudio.varunmanojkumar.in/docs#docs-3-2-share) for setup and use.

## Build and run in Visual Studio on Windows ARM64

1. Install Visual Studio with WinUI application development support, .NET desktop tools, and the Windows SDK. The native Windows 11 File Explorer context-menu extension is optional: when the **Desktop development with C++** workload and its matching ARM64 or x64 build tools are installed, the app's `BuildOptionalShellExtension` target builds `ShellExtension/VidiStudio.ShellExtension.vcxproj` and packages the DLL. Without that workload the app still builds and runs with the legacy **Show more options** context menu; install it and rebuild to enable the modern menu. The extension inherits `<DefaultPlatformToolset>` rather than pinning v143, so VS 2022 and newer releases use their installed toolset. This project retains the template's Microsoft.WindowsAppSDK 2.5.1 and SDK BuildTools 10.0.28000.2705 references. NuGet restore needs network access.
2. Install Python 3.11 or later. FFmpeg and FFprobe can use your existing Winget installation. Restart Visual Studio after installing tools so its PATH is refreshed.
3. Open PowerShell in this repository and run:

   ```powershell
   .\script\setup-windows.ps1 -Platform ARM64 -Python 'C:\path\to\python.exe'
   ```

   This creates `.venv-windows`, installs the Google GenAI SDK, publishes a self-contained ARM64 speech helper to `runtime/speech/ARM64`, and fetches the verified Piper runtime to `runtime/piper`. The script does not install FFmpeg or change system speech registrations.
4. Open `Vidi Studio Windows.slnx` in Visual Studio. Select **Debug / ARM64**, set **Vidi Studio Windows** as the startup project, and start **Vidi Studio Windows (Package)**. Use Visual Studio's development signing/deployment settings when prompted. Enable Windows Developer Mode for local packaged development if required by Visual Studio.
5. In **Settings → Storage**, set **Python executable** to the full path of `.venv-windows\Scripts\python.exe` in this repository. FFmpeg and FFprobe use PATH by default; if needed, use the **Browse…** button beside each path to select its `.exe`. Save, then reopen Settings and run the engine check.
6. In **Settings → Narration**, choose **Windows OneCore**, **Windows SAPI 5**, **Piper Voices**, **Gemini Voices**, **OpenAI Voices**, **Sarvam Voices** or **ElevenLabs Voices**. **Piper Voices** runs the bundled Piper neural speech engine entirely on this PC; download only the voices you need from the in-app catalog (see [Piper voices](#piper-voices)). The voice dropdown follows the selected speech engine; refresh installed voices and adjust rate, pitch, and volume with sliders. Play a sample with the Play button, which becomes Pause during playback and Resume when paused; Stop cancels generation or resets playback. OneCore samples use Windows speech directly in the app; SAPI 5 samples use the selected local SAPI host; Piper samples use the bundled runtime and a downloaded voice. Sample and live playback apply rate and volume; pitch is applied when generating saved narration. For Gemini or OpenAI, verify the key and load available models in **Settings → AI**.
7. Import a video, or open an existing folder containing `project.json`. Existing projects are edited in place, so use a copy if you want to compare platforms independently.

For x64, rerun setup with `-Platform x64`, then select **x64** in Visual Studio. A command-line build is also available:

```powershell
.\script\build-windows.ps1 -Platform ARM64
.\script\build-windows.ps1 -Platform x64 -Configuration Release
```

If Visual Studio reports missing controls that were removed from XAML (for example,
`InspectorRegenerateAllNarrationButton` or `InspectorNarrateSelectedButton`), run this
diagnostic inside the checkout being built:

```powershell
python script\check_xaml_references.py --deep
```

It scans every file — including ignored build output such as `obj/` and `bin/` — and
lists the exact file and line still containing a retired name. Delete the folders it
reports (MSBuild regenerates them), or update the checkout so every listed file matches
the current commit. A clean scan result means the failing project lives in a different
folder than the one you scanned.

```powershell
.\script\build-windows.ps1 -Platform ARM64 -Configuration Debug -Rebuild
```

Use `-Platform x64` or `-Configuration Release` when appropriate. `-Rebuild` invokes
MSBuild's standard Rebuild target and clears the persistent XAML compiler cache
(`%LOCALAPPDATA%\Temp\XamlCompiler`) instead of reusing incremental XAML output; it
does not restore the removed duplicate buttons. The build script also checks
production inspector field references against the current XAML before building.
If the error persists after a current-checkout rebuild, report the exact file path
and line number from the build output to distinguish stale generated code from an
out-of-date source partial class.

## Engine distribution and CPU architecture

The WinUI process and default speech helper use the selected platform. In Release they run as separate processes and share one app-local .NET runtime. The packaged FFmpeg and FFprobe executables share seven DLLs under `engine-bin/media`. Release builds include those files for offline use from the first launch. The current Windows ARM64 package runs the x64 media tools, Python engine and Piper runtime under Windows 11 emulation. See the [desktop release guide](docs/DISTRIBUTION.md) for build inputs and offline staging.

For a frozen Python engine, run setup with `-FreezeEngine`. The engine is built using the architecture of the Python executable supplied, then copied into `runtime/engine`. Build the WinUI app after setup so the engine and speech helper files are included. Frozen builds take precedence over source Python in the app. Validate this mode with `.\script\test-windows-ui.ps1 -Platform ARM64 -FrozenEngine`; the test deliberately disables the external Python path. Do not mix stale frozen engine files with newer engine source.

Legacy third-party SAPI voices may be registered only for x86 or x64. Run setup with `-LegacySapiHosts` and select the matching `runtime/speech/x86/VidiStudio.SpeechHost.exe` or x64 helper in Narration settings. Keep the helper's entire directory together. The application itself remains ARM64 or x64. Voices are never copied between registry views or silently substituted.

## Piper voices

**Piper Voices** is the built-in neural speech engine for natural-sounding offline narration. The Piper runtime (`piper.exe` and its dependencies) ships inside Vidi Studio, so there is nothing to install separately. The much larger voice models are optional and downloaded only when you choose them.

1. In **Settings → Narration**, choose **Piper Voices**, then choose **Download or remove voices**.
2. Search or filter the public Piper voice collection by language and quality, then sort by language, name, quality, or size. Each entry shows the voice name, quality, size, and the language and dialect in plain English, such as **English (United States)**. Use **Play sample** to hear a short published sample before downloading; samples need the internet, while a downloaded voice works offline. Voices range from small extra-low-quality models to larger high-quality models. Some catalog voices contain multiple speakers; Vidi Studio currently uses the model's first speaker.
3. Choose **Download**. A progress bar under the row shows the percentage and downloaded size while Vidi Studio verifies the published size and MD5 checksum, then the voice becomes available in the voice list. Use **Delete** in the same dialog to remove a downloaded voice; the row shows a removal indicator while the model and its cached sample are deleted.
4. Select a Piper voice and play a sample. Rate and volume apply to samples and live playback; pitch is applied when generating saved narration.

Piper voices work entirely on this PC. Voice samples, saved narration files and exports, live **Speak with an on-device voice** preview, and summary read-aloud all use the selected Piper voice without sending narration text anywhere. The summary is read with the same engine and voice chosen for narration and never creates project files.

Downloaded voices live in `%APPDATA%\VidiStudio\piper\voices` as `<voice-id>.onnx` plus `<voice-id>.onnx.json`. The bundled runtime lives in the app's `piper` folder. If the app reports that the Piper engine is missing, reinstall Vidi Studio or run `script\fetch-piper.ps1` and build again. The build scripts fetch the verified official Rhasspy Piper Windows x64 release automatically.

Windows SAPI 5 remains available for classic desktop voices and compatible third-party SAPI engines.

When a voice cannot speak, Vidi Studio says why instead of showing a general error, for example that the Piper engine or selected voice is missing, or that the voice produced no audio. Live narration reports the same message in the status bar. A voice that stalls is stopped after two minutes, and a SAPI voice that fails or produces no audio is retried up to three times. **Settings → Storage → Open diagnostics folder** opens `diagnostics.log`, which records the speech helper's full error, including retry notes.

## Workflow

- For online tasks, configure the provider in **Settings → AI**. Check the status beside the key, then review model selections and task overrides. You can set up an offline project first.
- Library: **New Project** offers Video File and YouTube Video sources in one light/dark-aware dialog. Choose a local file to preview it and inspect FFprobe duration, resolution, frame rate, codecs, and size before creating the project. For a public YouTube URL, select **Fetch Details** to review its title, channel, and thumbnail; Create stays disabled until details load. The engine checks Gemini availability when the YouTube project is created and a key is configured. All Projects switches between cards and a table with name, duration, AD segment count, transcript, summary, narration, video exports, and audio exports. Open portable project folders, search/filter, rename, or move a project to the Recycle Bin. System speech narration works offline once projects exist, but project creation and AI stages require the BYOK key.
- Analyze: complete analysis or individual transcript, summary, and description generation. The engine checks the required providers before starting an analysis chain. A Gemini video upload is only needed for Gemini video tasks.
- Timeline pictures: Local frames and YouTube cover images fill the complete timeline strip with centered cropping and resize with the editor. A YouTube cover fills one full-width cell; local frames divide the strip evenly. Click or drag anywhere on the strip to seek and play, or use the video-position slider for keyboard seeking. The playhead follows playback, and missing pictures show a placeholder.
- Editor: Transcript, Summary, Descriptions, Overview, combined AD Transcript, and Created Exports. Click or drag across the timeline tracks to seek and begin playback, or drag the position slider; a red triangle marks the playhead above the tracks. The transport has one button that changes between Play and Pause, with the Playback menu reflecting the same state. Transcript, Descriptions, and AD Transcript scroll to and highlight the active row when **Follow** is enabled. The top-right **Open folder** button reveals the current project in File Explorer. Add/edit/select/delete rows, undo/redo, re-analyze a selected range, extract frame text, or rewrite an AD cue to fit.
- Select **Narration → Video source** and choose the voice for that source. Generate all, changed or selected narration and preview one cue. OneCore supplies word boundaries where available. For generated speech, verify playback position and cue duration before exporting.
- Export: Video offers MKV (default), MP4, MOV, and M4V, with original, selectable, or mixed Audio Description soundtracks and closed, open, or dual captions. Choose captions or Audio Description before saving a video. Audio offers WAV (default), MP3, and M4A for original audio, described audio, or narration alone. YouTube link projects retain text and caption exports. Original and described audio exports can download the soundtrack for public and unlisted links. Imported original audio or an attached playback video with sound takes precedence. Video exports require an attached playback video. Text offers SRT, VTT, TXT, and JSON, plus Markdown for summaries. Web Playback creates an HLS folder. Narration choices are disabled until every description has current, nonempty saved audio and valid timing; AD Transcript captions require both dialogue and descriptions. Save applies the same checks. An existing matching export requires selecting **Replace the existing export**; a failed export preserves the previous file. A different format creates a separate export. Open captions display a picture-quality/HDR notice. Created Exports recognizes every supported format, including M4V.
- Progress: Processing and active exports appear in a centered card in every library/editor window and Settings, with larger status text and Cancel buttons. Export cards show the project name, current step, percentage and progress bar when known. The card closes automatically when work finishes; final status and errors remain in the footer. Video/audio progress follows FFmpeg media time; HLS combines all rendition/audio stages. Unknown download sizes use indeterminate progress. Progress remains below 100% through checking, MOV accessibility tagging, and saving. Windows requests cooperative export cancellation, with a process-tree termination fallback after three seconds for an unresponsive engine.
- Menus: Every menu-bar action, project context action, and segment/editor **More options** action has a Fluent icon alongside its text. Segment menus include seek, edit, delete, and description-specific narration preview, generation, rewrite, and deletion. Playback menu icons follow Play/Pause/Resume state.

Ctrl+N opens New Project; Ctrl+Shift+O opens a project folder; Ctrl+Shift+E exports; Ctrl+Shift+Space toggles playback; Ctrl+1 through Ctrl+5 choose editor sections. Native controls provide keyboard focus and accessible names.

## Storage and credentials

Project JSON and referenced media are portable. The engine is the sole writer of project data; it retains path confinement, OS locks, atomic JSON replacement, edit validation, bounded history, and generated-file cleanup.

User settings live in `%APPDATA%\VidiStudio\config.json` outside projects. The Gemini and OpenAI API keys use distinct generic credential targets in Windows Credential Manager, `VidiStudio/GeminiApiKey` and `VidiStudio/OpenAIApiKey`. A project transferred between devices carries its own saved history. Configure credentials on each device.

**Settings → AI** keeps separate model choices for local files and YouTube. Choose a supported speech transcription model and video timing model for local speech. YouTube video and imported-audio analysis use their own Gemini selections. Choose an available model for new work if a previous model has been retired. The saved label remains intact.

Settings opens as a native window with standard minimize and close controls and follows the selected light, dark, or system appearance. **Appearance** includes an **Advanced** card with **Developer mode**, which is off by default; enabling it shows **Developer prompts** in the Settings sidebar plus the optional Python, FFmpeg, and FFprobe executable paths in **Storage**, the optional SAPI host executable in **Narration**, and the legacy File Explorer context-menu repair action. Disabling it hides those controls while keeping saved prompt edits and paths. The Windows 11 modern **Describe with Vidi Studio** context menu is registered automatically by the package through its native `IExplorerCommand` COM surrogate; the repair action only restores the legacy **Show more options** entry. The overview's **Voice and Narration Settings** button opens Narration; the Help menu and F1 open the live website guide inside the app; the Settings Help page can open the same window. About remains in Settings. If Settings is already open, entry points switch its page and bring that window forward. **Help** lists Windows keyboard shortcuts; **About** reads the app version from package metadata, reports the configured FFmpeg build's version and license flags, and identifies the bundled Piper speech engine with its MIT license, copyright notice, source link, and the bundled Piper notice. Piper voice models are downloaded on demand and keep the license and terms published with each voice. FFmpeg is supplied by the user's installation, not bundled by this repository. The detected license depends on that build's configuration; see [FFmpeg's licensing page](https://ffmpeg.org/legal.html).

Cancelling processing lets export workers stop and clean up, then terminates an unresponsive engine process tree after three seconds. Completed stages remain saved; forced Windows process termination can leave temporary work files until project cleanup. Do not manually delete source files or change a project while it is processing.

## Verification and status

Windows 1.0.3 retries a temporary YouTube audio download failure once with a fresh worker and removes partial downloads before retrying. Connection, YouTube refusal/restriction, JavaScript runtime, and missing media-tool errors have specific messages. Worker diagnostics carry only fixed error codes, so temporary signed media URLs stay out of saved project errors and logs. FFmpeg and FFprobe are checked before downloading. This Windows reliability update extends the Mac d38a3b1 downloader; the export parity script recognizes this exact reviewed difference and flags any subsequent downloader change on either platform.

Both ARM64 and x64 WinUI builds and native smoke tests have passed. The smoke test covers Settings button and menu routing, OneCore and SAPI 5 sample playback, appearance changes, the gallery/editor, timeline position, Transcript and AD Transcript synchronization, summary highlight colors and readback controls, local-video inspection, YouTube preview gating, saved narration, format arguments, disabled export choices, replacement gating, shared export progress, and menu icons. **116 engine regression tests passed**, including actual Core and SAPI WAV generation and real FFmpeg import/export, HLS, caption, HDR, format, progress, and cancellation tests, with bundled CLI paths exercised. Live public YouTube original-audio and described-audio exports passed through the frozen engine. Live Gemini model/voice listings and a live YouTube import preview have not been checked against a live account in the smoke test.

Run `.\script\test-windows-ui.ps1 -Platform ARM64` (or `x64`) to rebuild and check the native views, persisted edits, undo/redo, Core/SAPI narration, caption timing, synchronized playback pause/seek, and combined subtitle export against an isolated synthetic project. It saves screen renders and a report under `build/ui-test-<platform>` without changing your library.

The full port remains in progress. See [feature parity](docs/FEATURE_PARITY.md), [architecture](docs/ARCHITECTURE.md), and [validation record](PROGRESS.md) for implemented workflows and outstanding work. Do not treat a passing build as proof of complete Mac feature parity.

The Windows 1.0.2 export engine was compared with Mac commit `d38a3b1`. Run `.venv-windows\Scripts\python.exe script/check-mac-export-parity.py --mac-root '<Mac checkout>'` after Mac export changes. It compares 53 shared export/progress functions, formats, ducking, and the YouTube downloader while allowing documented Windows cancellation and MOV-finalization hooks. A nonzero exit flags code requiring review; the script never rewrites either checkout. Keep checking the native UI policies and run the engine/native tests when porting a new Mac change. This is a drift check, not automatic synchronization. `script/bundle-windows-engine.ps1` refreshes the frozen engine after source changes; setup also calls it when `-FreezeEngine` is selected.

## Inspect a distribution package

Run `.\script\build-windows.ps1 -Platform ARM64 -Configuration Release -Package` (or `x64`) to produce an unsigned MSIX under `Vidi Studio Windows/AppPackages`. The command does not install the app or modify certificate trust. To install outside Visual Studio, sign using your own development/distribution certificate whose publisher matches the manifest.

Verify the package with `.venv-windows\Scripts\python.exe script/verify-windows-package.py '<path-to-msix>' --platform arm64` (or `x64`). This checks the manifest, native UI and speech-host CPU types, engine files, and player asset. It does not prove installed-package activation. A bundled x64 engine is supported as a separate process on Windows ARM64.

See [remaining acceptance checks](docs/ACCEPTANCE.md) for live-service, installed-package, listening, accessibility, and cross-platform verification steps.

The ARM64 development registration and Windows launch contract have been tested. After registering a DEBUG build from Visual Studio or `Add-AppxPackage -Register <AppxManifest.xml>`, run `script/test-windows-ui.ps1 -Platform ARM64 -FrozenEngine -AppDirectory <registered-build-directory> -RequirePackage` to verify actual package identity and the isolated workflow. This mode activates the registered app and closes its test windows afterward; Release builds do not contain the test entry point.

## Stale XAML build errors

Stale generated XAML can report CS0123 for the old `RightTappedEventHandler`, or CS0029 converting `ItemsControl` to `ExportProgressView` together with CS1061 for `MainWindow.CancelExport_Click`. The current source uses `ContextRequested` and the reusable `ExportProgressView`; the export cancel handler belongs to that control. These errors occur when `MainWindow.g.cs` still contains bindings from an earlier layout while `MainWindow.g.i.cs` has the current field types.

Close Visual Studio, remove only the affected generated `Vidi Studio Windows\obj\ARM64\Debug` directory (or the corresponding platform/configuration), reopen the solution, and rebuild. Do not edit generated `.g.cs` files or add a duplicate handler to MainWindow. Clearing that cache and rebuilding resolved both reproduced Debug ARM64 failures.


## Existing assets, provenance, and Markdown summary (1.0.149)

Start a project from a video or YouTube link and bring an existing transcript, summary, AD transcript, or AD audio. The wizard offers Create Project & Open Editor or Create Project & Combine, and **Project → Import Existing Assets…** (plus the editor import button) handles replacements later. Combining keeps Original Audio and adds a switchable English - Audio Description track by default; Open Audio Description remains an explicit single-mix choice. TXT imports are timed and reviewed before saving. Descriptions and transcripts carry provenance badges, imports produce an end-of-import report, overlapping descriptions are flagged and block described exports, per-segment narration can be imported, Overview reports generated/imported/unknown sources, and the Summary editor is a native Markdown surface with formatting, live preview, and documented shortcuts.

## YouTube original audio sources (desktop 1.0.194)

Choose a WAV, MP3, M4A, AAC, or FLAC original soundtrack in New Project, Import Existing Assets, Import Original Audio, or Audio Sources. Import AD Audio is separate and accepts narration or a full AD mix. Original files are copied into the portable project folder; removing a selection does not delete the external file. Audio Sources keeps filenames visible and separates playback and transcription. When no original is imported or attached, Export can download audio from the linked public or unlisted YouTube video. Narration-only export uses saved narration.

Differences up to 0.1 seconds are accepted. Larger differences or unknown video duration require Cancel, Choose Another File, or Import Anyway. Approval is tied to the reviewed file and video duration, and new timing mismatches require review. Accepted mismatches start at zero, omit excess audio, and end shorter audio in silence without stretching. Corrupt files cannot be overridden. Missing or changed copies require re-import.

Imported playback mutes YouTube audio and follows its transport and speed; narration ducks the active soundtrack. File transcription applies to full analysis, individual transcription, and transcript range analysis, while visual summary and description work continues using YouTube. Choosing a new source does not regenerate existing results. Existing transcripts and completed exports retain their actual source labels, including Multiple audio sources for mixed transcript inputs. Imported originals survive generated-content cleanup. Choosing imported audio for transcription sends the needed audio to Gemini; local playback and mixing do not.


## Desktop release distribution

See [the distribution guide](docs/DISTRIBUTION.md) for Release builds, Apple Silicon DMGs, Windows x64/ARM64 MSIX packages, certificate creation, public signing/notarization, browser extension stores, and GitHub Releases. Release configuration does not itself establish public certificate trust.
