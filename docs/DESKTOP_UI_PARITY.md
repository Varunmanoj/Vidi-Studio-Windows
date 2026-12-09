# Desktop UI layout parity

Both desktop Help windows load the published /docs page on every open. The website controls its navigation, content, images and styling. A native header provides loading progress and Open in Browser. An unavailable connection displays “Documentation requires internet.” Retry appears immediately before Open in Browser after a page-load error. Starting a retry clears the error and restores the loading spinner.

Mac is the reference for shared organization and workflows. Use native SwiftUI/AppKit and WinUI controls; visual parity does not mean replacing native window chrome or copying OS-specific pixels.

| Paired surface | Shared layout contract | Source owners |
| --- | --- | --- |
| Settings pages | Compact named groups, common section order, aligned labels/fields, adjacent related actions, concise copy | Mac SettingsView and feature views; Windows SettingsDialog partials |
| Gemini, Sarvam and ElevenLabs credentials | Masked key, inline accessible status before trash; check/dashboard actions together below when they fit | GeminiAPISettingsView / SarvamVoiceSettingsView; SettingsDialog.Gemini / Sarvam / SpeechLayout |
| New Project | Source, source details, AD choices/assets and project location in compact groups | Mac project creation views; Windows NewProjectDialog |
| Open from Finder, File Explorer, or browser | Announce and display progress while opening the project. Keep All Projects available behind the separate editor and return focus to it on close. | Mac shared-video progress panel / window lifetime. Windows shared-video progress row / project library routing. |
| All Projects to project editor | New editors fill the usable display without entering full screen. Keep All Projects separate and preserve its normal, maximized or minimized state and existing bounds on open and close. Normal opening reuses the matching editor. | Windows uses native Maximize. Mac uses display-aware placement and receives project URLs without the system’s default window reopen behavior. On Windows, saved private projects open without the owner account and retain the separate authorization for online actions. Mac keeps its existing private-project account behavior. |
| Import and timing | Group language/text/audio; choose/remove next to filenames; retain timing tables and errors | ImportAssetsView; ImportAssetsDialog / TextTimingDialog |
| Export | Category sidebar, grouped format/content/audio/caption choices, aligned saved-result selectors and native actions | ExportOptionsMenu; ExportDialog / ExportDialog.Tracks |
| Voice management | Group search/filter/sort controls; samples/download/removal with the correct voice; scrolling result list | PiperVoiceCatalog; PiperVoicesDialog / PiperDeleteVoicesDialog |
| Language/results, filters, reviews and small prompts | Inline ordinary fields, grouped form content, related actions together; full-width multiline editors and previews | LanguageResults and segment views; WindowedDialog / CompactDialogLayout and dialog builders |
| Confirmation and validation | Preserve essential counts/errors/consequences, availability, confirmations and native Primary/Secondary/Cancel results | Both native dialog implementations |

Windows companion forms pass through CompactDialogLayout. It preserves control instances, values, Header metadata, event handlers, names and native dialog commands while changing presentation. Dynamic builders must prepare new content as well; Export, language results and segment ranges do this explicitly. Field rows reflow below 360 logical pixels; Settings rows use 480. Related actions measure their content and share a row whenever they fit. Multiline editors, timing tables and previews deliberately retain a full-width presentation. Do not force all text into two narrow columns.

Windows New Project retains Choose Project Location…; Mac uses the configured default folder for new projects.

Genuine exceptions: OS window chrome/file pickers; Command versus Ctrl/Alt; Apple voices versus Windows OneCore/SAPI; platform media-tool locations and actual dependency licenses.

## Automated checks

Run in **each** desktop checkout with the combined workspace present:

```
python3 script/check_desktop_ui_parity.py
python3 -m unittest tests.test_desktop_ui_parity
python3 script/check_menu_parity.py
python3 -m unittest tests.test_menu_parity
```

The mirrored UI checker runs before desktop builds and commits. Mutation tests reject dropping Mac grouped forms or horizontal key/timing actions, bypassing Windows shared forms, inheriting narrow native style width caps, fixed-light card fills, missing responsive layout/accessible groups and removal of native geometry/value checks. Keep the checker/tests mirrored. A standalone checkout reports an explicit skip rather than breaking its build; a skip is not paired validation. They guard the source architecture; they do not prove rendered visual parity.

Windows installed runtime acceptance uses script/test-windows-ui.ps1 separately with -DialogsOnly, -GallerySettingsOnly and any affected focused suite, -RequirePackage -FrozenEngine and the installed -AppDirectory. Dialog coverage includes rendered field/button bounds, dark fills, Header/value/event preservation, import mode gating, filter/sort and timing validation, content growth, cancel-before-show, keyboard lifetime and Primary/Secondary/Cancel results. Tests use stable control identities rather than old parent nesting. Cancel-only layout cases must leave project data unchanged.

Window-state acceptance covers normal, maximized and minimized All Projects in the installed apps. On Mac, run `script/test_editor_window_state.sh "/path/to/saved/local/test/project"` with All Projects open, Accessibility access granted to the test shell, and the designated test editor closed. Use a uniquely named local project already in the library. The harness exercises the real project handoff, including when the library cannot receive clicks, and restores the library geometry afterward. On Windows, run `script/test-windows-ui.ps1 -ShellOpenOnly -RequirePackage -FrozenEngine -AppDirectory <installed-directory>` against the installed Debug package. It uses isolated fixtures and also checks editor reuse and saved private projects with and without a local copy, leaving remote analysis blocked without the owner.

Mac acceptance must inspect actual installed settings/sheets with native UI tests or native accessibility/screenshots, including adjacent actions, light/dark appearance, ordinary/compact bounds, accessible labels and cancellation. Run tests.test_segment_dialog_layout when segment sizing changes; it compiles and exercises the production Mac sheet-sizing code. Record exact runtime evidence and blockers in PROGRESS.md on both desktops. Never substitute source checks or an app launch for a native visual check. No finite test suite guarantees identical future screenshots; new or changed surfaces must extend this matrix and their relevant regression coverage.

Sarvam samples: every catalog voice exposes Play Sample when a Sarvam key is stored through its row and selected-voice action, with matching Play/Stop context menus. Published demos download without synthesis; missing demos generate a fixed, standard-tuning language sample once and persist locally. Both platforms use the shared engine cache and keep sample requests caching after Stop while suppressing stale playback.

All Sarvam sample Play controls and menu commands require a stored Sarvam key and are disabled while one sample prepares or plays. The active row and selected-voice Stop action remain available. Stop during preparation suppresses playback while the pending request finishes caching; Play re-enables after it finishes. V3 always uses its published demo, with no generated fallback.

Voice samples now share immediate Play/Stop labels/icons and an accessible preparation spinner across system/Apple, Piper, Gemini and Sarvam, including independent Summary and Piper catalog/removal windows. A shared native session disables competing Play commands, and failure/completion/Stop releases it. Stop restarts from the beginning on next Play; Windows sample Pause/Resume is removed to match the Mac reference. Both button and context menu use the same guarded actions. Provider-specific key/download requirements remain.

ElevenLabs Narration uses the same key/status/trash and adjacent action rows on both platforms, followed by Account Plan, Models and Voices, Voice Controls, then local Summary Voice. Both use recorded demos only. Account and Voice Library queries retain provider-supported pagination/sorts. Native API-key, account allowance and duplicate-name geometry checks live in SettingsDialog.ElevenLabs.cs; REST/security behavior is covered by test_elevenlabs_tts.py and the paired control/menu contract by test_elevenlabs_ui.py.

ElevenLabs models are dropdown-only. Only Search voices is a search box; Accent, Use case and public Style use native choice controls with provider/catalog metadata and All options on both desktops.

Voice-search fields span the full available browsing row on Windows, as on Mac; they are not ordinary two-column setting fields. ElevenLabs, Sarvam, independent Summary and Piper catalog/removal search retain their accessible names, filtering and menu commands. The shared full-width marker prevents dialog normalization from converting them back to half-width fields. Summary voice has an explicit heading, engine choice, speed/pitch/volume and reset, then voice browsing. Hidden engine groups collapse their headings and painted cards together. Native Settings/dialog checks assert these bounds and Summary ordering.

## Shared inspector language (1.0.350)

Mac and Windows put View Project Language (Edit Project Language in Edit mode) before Copy and Translate and Edit. Generation, imports, saved results and review drafts share that project selection. Per-section generation pickers, manual synchronization, import-language selection and review-language filtering are removed. Copy and Translate inherits the project source language and retains only Target Language in its dialog. Native language/result controls, accessible names, edit guards and saved version histories remain. The same controls are reused in Project Settings and Language and Saved Results. Windows native smoke checks cover ordering and rendered bounds across all five tabs at ordinary/compact widths in light and dark themes; runtime results are recorded in PROGRESS.md.

Created Exports and export-readiness counts also follow the shared project language. Inspector export-language controls are removed; version filters list only that language, and multilingual files appear when they contain it.


## 2026-11-17 — Help and About information parity (1.0.351)

Settings Help uses one Help and keyboard shortcuts group on both desktops: Open VidiStudio Help followed by a collapsed Keyboard shortcut reference, with a checked context-menu toggle (`settings-shortcut-reference`). The expanded reference presents matching accessible headings for Projects and Windows, Editor Navigation, Video Playback, Transcript Overlay, Summary Reading, Segment Editing, Generation and Narration, Import and Export, and YouTube Browser. Each section starts collapsed and expands independently with a native disclosure and a matching checked context-menu action. A named Search shortcuts field sits above Expand All and Collapse All. The same visible hint sits beside it on both platforms, wraps at compact widths, and is exposed as field help for screen readers. Searching by action or key displays matching rows and opens their sections automatically. Each new query opens its matches. Both platforms announce the settled result count, including zero and a single result. With one match, the announcement includes the action and its key combination. A new query or another captured key generates its own announcement even when the count is unchanged. While the field has focus, native key events insert the pressed shortcut and show exact key matches without running the command. Typing, editing and Tab navigation keep their normal behavior. Clearing search restores the previous expansion. The bulk commands apply to the visible sections and disable when nothing can expand or collapse. Expand All opens the reference when needed, and Collapse All leaves the parent in its current state. The parent context menu includes matching bulk and search commands. Command+F on Mac and Ctrl+F on Windows open the reference and focus its search field while Settings Help is selected, including when the reference is collapsed. Command+Q on Mac and Alt+F4 on Windows close the active Settings window from every page or close the standalone Help window, including from either window’s search field. The Settings window keeps the query and disclosure choices when switching pages or closing the parent disclosure. Each action and its key stay together. Both references include Jump to Time. About has VidiStudio, FFmpeg, Piper voices and Third-party notices in the same order. It does not include a separate shortcut section; Windows no longer has Other components. App versions use three parts. FFmpeg has a concise release and separate license row; Windows values align to the right, and bundled media metadata comes from the bundled executable. Development builds without that executable identify the configured/PATH version as Installed version.

Piper licensing remains an actual platform exception: Mac bundles OHF piper-tts 1.8.0 (GPL v3+, including g2pW notices); Windows bundles rhasspy/piper 2023.11.14-2 (MIT). Mac has a separate g2pW notice action and Finder folder action; Windows uses File Explorer. Both retain the matching FFmpeg license, notice-index and notice-folder actions and context menus. Windows copies original Python distribution notices into its bundled engine license folder during builds. Native caption buttons remain OS-owned; Windows supplies opaque theme-matched hover/pressed fills to DWM.

The paired source gate and mutation tests reject group/order/label/default drift, removed Jump to Time reference wiring, lost license menus, and information-command gating behind editor processing. Native Windows gallery/settings tests check the reference toggle, release/license rows, accessible grouping/alignment, collapsed default, ordinary/compact scrolling and actual About menu invocation while idle/busy and minimized. Runtime execution evidence is recorded in PROGRESS.md.

Settings > AI groups the provider, authentication method, project ID, bucket and per-task Gemini models. The signed-in account has a green check and a text label. Both platforms list Google Cloud project IDs and the selected project’s buckets in native pickers. Each picker has keyboard-accessible choices and adjacent Copy, Clear and Refresh actions. Switching or clearing the project clears the bucket. Test Connection requires sign-in and both selections. Selecting a project immediately checks Vertex API access independently of bucket loading. A dedicated row under the project picker shows checking, enabled or a project-specific warning. The enabled row uses the same green checkmark as the verified connection. It uses normal document flow and leaves the sidebar and bucket field accessible. The window stays open with both selections available for correction or retry. Remove Google sign-in asks for confirmation. After sign-out, Test Connection and its context-menu item are disabled. Express mode enables the same actions when an Express key is saved. The Inspector, project menus and source filters expose the cloud video on both platforms.

The signed-in New Project browser shows the current Google Cloud project, source bucket, bucket file, destination and refresh action on both platforms. All project buckets can be listed; file names include their folder paths. Only videos enable creation.

The Gemini Developer API picker has a Gemini 4 heading on each desktop whenever a compatible model is present.

The File menu creation commands share one New Project layout and preselect its source. The All Projects toolbar presents one New Project button that opens the shared source picker. On Mac the fixed title header retains its top inset while the form scrolls. Additional fields scroll within the window.

New Project stays in front of the All Projects or editor window that opened it. Mac presents an attached sheet and Windows uses its native companion window. Choose Video… and its context menu item open the system file picker. Open or Enter returns to the same form with the selected filename and moves focus back to Choose Different Video…. Cancel preserves the previous selection. A validated local selection shows its filename, and playback starts in the editor. The Project location row shows the parent folder for this project, initially the default library. Its button and matching context action open the native folder chooser, which can create a parent folder. Selection applies to either source, survives switching sources, and leaves the default library setting alone. The chooser returns focus to its button and announces a new path. All Projects remembers projects created outside the default library. Source and Audio Description radios expose their native roles, labels, and selection states. Offline and service warnings remain readable in place. Routine checks and recovery stay quiet during window changes.

## Project Overview

The final editor section follows AD Transcript. Project details span the editor. Transcript and Summary appear side by side when space allows, followed by Audio description details and Description origins. Each pair stacks in a compact editor. Create narration audio follows the statistics. Each group has a visible heading and an accessible name. Counts and summary availability use the selected saved results in the viewing language.

## Editor generation shortcuts

The Project menu and editor buttons share the same generation actions, eligibility checks and regeneration confirmations. Use Command+Option+Shift on Mac or Ctrl+Alt+Shift on Windows with T in Transcript, S in Summary, D in Descriptions and N in Descriptions, AD Transcript or Overview. Windows mouse-hover tooltips on editor buttons include their matching shortcut where available in the active section. Accessible control names remain descriptive, and Windows also exposes the shortcut through UI Automation.

## Inspector YouTube source copying

Video Information exposes Copy YouTube Video ID and Copy YouTube URL beside their corresponding values, with icon buttons, tooltips, screen-reader names and matching row context commands. Copying uses the same action from either control and preserves the full saved URL. These actions require a corresponding value in a YouTube project.

## Editor Projects sidebar layout

Both editors show the layout icons only while the Projects sidebar is open. Mac uses an icon-only List View and Grid View segmented control at the bottom of the sidebar. Windows uses an icon button that describes the layout it will switch to and shows the matching shortcut. Closing the Windows sidebar while its layout button has keyboard focus returns focus to the sidebar toggle. View menu actions and keyboard shortcuts can open the sidebar in either layout.

## Editor preview toolbar

Preview and full-screen video are icon buttons with tooltips and accessible names on both desktops. The toolbar, View and Playback preview controls collapse or restore the preview area, including the timeline. The timeline follows its separate View setting when the preview returns. On Windows the packaged editor smoke test checks both tooltip states, video and timeline collapse, reclaimed editor space and the timeline setting at regular and compact widths in both appearances.

The Windows native editor smoke test checks tooltip text for app-owned buttons across the five editor sections in light and dark appearances, at normal and compact widths. The test also moves the mouse over Generate, Add, and Edit and checks that their native tooltip popups open. Generate has a hover target when AI is unavailable.

## AI connection availability and oversized videos

On both desktops, AI controls and their existing commands share connection availability. A compatible saved connection can be used after confirmation when the selected connection cannot run the task. When Gemini Developer API is selected, the editor requires its current key to pass verification before offering any AI action or alternate connection. The confirmation identifies the connection and the Cloud project for signed-in Vertex. Local narration and manual editing have their own availability.

New Project and direct video opening check the selected file size. Above 2 GB, the warning offers Create Smaller AI Copy, Choose a Smaller Video and Cancel. New Project retains the selection until Create Project. Existing bucket objects above the Vertex limit show the same conversion choice before downloading. Above 2 GB, the row context menu and Actions menu also expose conversion. Local conversion stages the project until the copy is ready. The native processing surface exposes status, progress and cancellation. Video Information identifies the original. The native Smaller AI Copy disclosure follows it on both platforms, with KB, MB or GB sizing and a shared action for creating or regenerating the local copy. The disclosure has a named heading and exposes its expanded state. A Narration sound row has its own completion preference, preview and context menu.

The Cloud and YouTube browsers center the spinner and short status within the video results, with list selection and the action area kept in place. New YouTube projects center the details-fetch spinner in the source card. Cloud imports retain their separate byte progress.

All Projects uses one Filter Projects button in the toolbar. The native sheet on Mac and owned dialog on Windows group Source, Language, AI Provider and Sort by as aligned fields. Filter applies the choices together. Cancel and Escape leave the gallery unchanged. The AI Provider picker lists All AI Providers and the categories with matching loaded projects. It pairs with the direct View submenu and dialog context menu. The native layout and search controls remain in the toolbar.

## YouTube playback

New Project shows YouTube channel and connected account on both desktops. Saved YouTube Information starts with the video title and channel. Video Information and YouTube Information both show the ID and source URL beside their copy controls. All YouTube projects can attach a matching playback video from YouTube Information. Private projects also offer the chooser in the preview. The attachment supplies the gallery thumbnail and the native media player. Choose What to Delete includes the attachment as a project-wide checkbox. With a valid copy, Export offers Video and Web Playback. Without a usable playback copy, Export opens on Text and offers transcript captions in SRT or WebVTT. The File menu and its shortcut use the same dialog. A separate original-audio attachment enables playback or transcription only.

Both editor status areas use byte-based progress for the copy. Public and unlisted projects can switch players without changing the timeline or the video export source.

Each project keeps one local playback copy. Choosing another file opens the native Replace Local Playback Video confirmation on both desktops. Cancel keeps the current copy and thumbnail. Confirming swaps both after the file passes validation and copying finishes.

The inspector puts an accessible trash button beside the filename when a project has a copy. Settings > Projects shows the same controls under Import into this project for the selected YouTube project. Settings labels the chooser Replace Local Playback Video when a copy is saved. The filename, chooser, named trash button and matching context-menu actions use the same availability and confirmations as the inspector. YouTube projects show a Local playback video section at the top of Import Existing Assets. Choose and Clear invoke the same staged actions in the context menu. Import commits the selection using the matching-file check, copy progress and replacement confirmation. Selecting either playback video or original audio disables the other chooser. State text identifies the saved file or staged selection to remove.

A usable playback copy supplies the video’s soundtrack for audio and video exports, while video analysis still uses YouTube. Both platforms require removing a saved playback video before importing original audio, and removing original audio before importing a playback video. The preview, inspector, import dialog and menus share those guards. Older projects containing both files offer removal for either one. The inspector and Settings > Projects > YouTube video place Open in YouTube Studio next to Open in YouTube when a connected channel matches. Both use shared buttons and context menus and reflow the buttons when needed.

Choose What to Delete shows Original Audio File and Local Playback Video under Project attachments for YouTube projects. Each checkbox and its context-menu toggle are enabled when the corresponding attachment exists. These options apply to the entire project regardless of the language filter and share the existing deletion review.

Settings > Projects shows an Imported assets section after Import into this project. Both desktops list saved imported source filenames by content type, language and version, plus project-wide audio and playback attachments. Import controls use a green checkmark and the spoken Imported status for completed imports, including those awaiting review. The inventory labels those versions Review needed. The Settings playback row appears for a saved copy or when an existing audio file blocks the chooser. Choose What to Delete and its context action open the existing deletion review for that project. Windows presents the review from the target editor and returns to Settings after the dialog closes.

Local playback and original audio import warnings show labeled durations in hours, minutes, seconds and milliseconds as applicable. Original audio warnings also show the difference when the video runtime is known. The AD audio import report uses the same readable units. Both desktops preserve their existing import and confirmation rules.

### Import decisions

Mac uses the native AppKit alert and Windows the responsive, theme-aware companion dialog. The warning presents Okay as the default and Import Anyway only for recoverable cases. Details and named actions remain available through the native accessibility tree. The two safe exits are the Okay button and Escape/window dismissal. Windows can open Review Timing directly from a text warning, while Mac exposes the timing editor from the import form. Earlier completed files in a batch are retained.

## Gemini narration voices

Both Narration pages put the Gemini voice browser inside the existing Voices group. The active connection, Language and region, full-width search, style and sort controls, selected voice and scrollable rows use the same order. Voice rows show their group, selected state and an adjacent icon for preview. Choosing a row applies its voice immediately. Row samples use the Narration sample text and the existing one-sample guard. Express shows an unavailable state. Each eligible provider controls its own library search and saved narrator preference.

Both desktops put Play sound after generation immediately after Play sound after export. The row uses the existing aligned, named switch and adjacent preview button. The shared WAV is previewed from either row, but only the active preview shows Pause. The generation sound setting and menu check persist independently of export across projects.

In Settings > Narration, the selected narration provider’s voice and sample settings precede the separate on-device Summary voice section. This order applies to Gemini Voices, Sarvam Voices, and ElevenLabs Voices on both desktops.

## Processing announcements

Mac announces the current task when processing starts from All Projects or the editor. Windows announces the current task from the foreground Processing card, with one announcement per operation even when Settings and the main window observe the same job. Both keep the status available through accessibility and preserve keyboard focus. File and browser handoff progress uses its own opening announcement.

## Editor generation announcements

For Generate, Regenerate, Analyze Video and transcript or description range re-analysis, the visible editor processing indicator sends one native announcement per active stage on both desktops. It says Processing followed by Generating transcript, Generating summary or Generating descriptions. It never announces a queued stage, repeats changing status text or requests keyboard focus. Mac posts from the active status view; Windows posts from the foreground editor status with the progress ring active. Other project-opening, preparation and transfer statuses keep their own feedback.

## Project editor workspace

Project search shares the title row. The timeline and section controls keep their natural heights. On Mac the preview divider reserves room for the active section. Windows divides the remaining space between the video and the scrolling section, and returns the video’s space when preview is hidden. When a short workspace has enough width, Windows places the video beside the tracks above the full-width section. Long notices scroll above a short editor so their actions and section content remain reachable. The project-list buttons share the bottom status row. Windows centers playback controls between the timeline heading and time counter when they fit, and moves them below those labels in narrower panes.

The Smaller AI Copy filename has a trailing icon-only eye button with an accessible name and tooltip. Its native information dialog identifies the file and offers Open File, Open Folder and Cancel. The filename and eye button expose the same file actions in a context menu. A missing copy disables the actions.

The editor preview shares a single context-menu layout across project types, with Copy and Translate… and Open Project Settings… first. A separate group holds the two preview sources when available, including YouTube Player and Local Video Player for public and unlisted videos with an attached playback file. Mouse and keyboard access use native menus with icons and checked states. The View menu offers the same source commands for keyboard and screen-reader users.

Both original and AI-copy rows expose the same file information eye button, context actions and Project submenus. On both platforms, View > Video Player and the preview context menu show two playback choices and check the active version. When eligible, Regenerate Smaller AI Copy is below a divider. Confirm before replacing a saved copy. Creation and regeneration show the current step, a percentage and a cancel control. Mac uses the New Project sheet and the editor status bar. Windows uses the shared processing card. Both announce milestones to screen readers. In Video Information, Preview Source names the selected version and filename when the project has a smaller AI copy. Its value wraps in narrow inspectors and the accessible label includes the full filename. Open Project in Finder or File Explorer opens the project root. Create Smaller AI Copy stays visible and disabled at 2 GB or below for local projects with no copy. Both creation and regeneration require an original over 2 GB. For projects with a copy, show Regenerate Smaller AI Copy only above that limit. Upload is offered for a bucket source with no project-owned cloud copy.

Windows Video export allows Original audio only with No transcript when a local video is available. The format picker shows the source extension and becomes read-only for that combination. Save and its existing replacement confirmation work with the keyboard and assistive technology. Mac retains its existing requirement for a description or caption choice.

Export Information opens the shared deletion chooser with only the inspected export checked. Accessibility names, keyboard operation and the final review retain the target and action.

On both desktops, editor AI controls, menus and shortcuts honor the selected Cloud project’s API status. An explicit disabled verdict persists across windows and restarts. A successful recheck or an explicitly selected compatible provider restores eligible actions. Local editing, playback, exports and local narration remain available.

Settings includes Account and billing, with session, wallet and activity above accessible account actions. The first card in the scrolling editor inspector shows AI analysis and Narration separately, with wrapping values and accessible names. A signed-in editor shows Billing and usage with one Available credits row if either active provider uses Vidi Account. Unavailable balance, refresh time and activity stay with that wallet. With personal providers or device narration, the AI and narration card identifies the selected services and funding. Personal provider choices stay visible after Vidi Account sign-out. When both selections use Vidi Account and the user is signed out, the inspector omits the card. Account and billing in Settings remains available for wallet management.

Personal Gemini, Sarvam and ElevenLabs key trash buttons and their delete menu entries open a provider-specific confirmation. Cancel or Escape keeps the local credential. Delete API Key confirms removal. macOS uses its native modal alert and Windows uses the Settings confirmation window.

Managed generation in both desktop editors follows the available balance of the signed-in Vidi account. A zero or negative balance disables provider-funded generation without personal credentials. Account top-ups and monthly charges refresh the matching controls, context menus and shortcuts automatically. Local voices, editing and saved results remain available.

The separate Account and billing control sits at the bottom left of Settings on both desktops. The signed-in panel shows Profile, Credits and usage, and Manage account in order. While signed out, the panel shows Manage account with Sign in. The signed-in profile shows Name, Email and Phone number. Open account dashboard leads to the editable web profile. Sign out and Request account deletion appear only while signed in. Signing out clears the profile rows and leaves Sign in as the only account action. Refresh and Open account dashboard appear after sign-in.

In Appearance › Advanced, Developer mode and its context menu use the same personal Gemini Developer API requirement. Removing the last key turns the mode off and hides Developer prompts on both platforms.

The signed-in Sign out button has a red background and retains its exit icon, text label and keyboard focus. Windows uses system colors in high-contrast mode.

Account sign-in started in desktop Settings completes automatically after successful browser authentication. The signed-in account stays in Settings and the app requests foreground activation. The browser shows an accessible progress message and a Continue to Vidi Studio fallback if the return needs a retry.

### Credit-funded models and voices

AI Settings presents the service catalogue in the existing local model rows. Narration uses labeled Model and Voice controls for the selected credit-funded provider. Funded Gemini narration shares its model selection across the two tabs. Both platforms disable every credit-funded choice at zero available credits, after sign-out or if its catalogue is unavailable. Selectable choices and context menus share checked states and the same guarded preference writes. Personal-provider and device-voice controls keep their independent paths.

## Vidi Account provider and narration

AI Settings defaults to Vidi Account on new profiles. It exposes separate local and YouTube task pickers, with no personal API-key field. Narration defaults to Vidi Account and exposes a managed model and voice selection. Saved provider choices carry forward. Each credit-funded picker and its context menu uses the same disabled state when signed out or unfunded. Existing project documents remain accessible. The attached voice browser and provider-specific configuration use their native Mac and Windows layouts.

Vidi Account narration has a Voice provider picker with approved Gemini, Sarvam and monthly ElevenLabs choices. The model and voice pickers follow the selected provider. Personal providers only use their own credentials. The accessible AI access warning offers Sign in or Open Billing, plus AI Settings. Any positive balance hides the missing-key warning.

**Gemini Files.** AI Settings uses aligned quota rows. The companion browser has search, refresh, list and table layouts, a selection summary and an Actions menu. Search, Refresh and Done share the top row, with Actions trailing the layout controls. Empty states are centered in the results area. The Refresh button shows a native spinner in place of its icon during listing, keeps its label and alignment, and is disabled until the request ends. VoiceOver and Narrator announce “Loading Gemini Files…” for initial listing and refresh. A confirmed Delete refreshes the file list and Settings quota. Both surfaces require Gemini Developer API and the verified current personal key. Changing the provider or invalidating the key clears any open list.


## Public YouTube details and Gemini configuration

File > New Project opens with Video File selected. File > New YouTube Project opens with YouTube Video selected. Paste a public or unlisted link and choose Fetch Details. The preview has visible and screen-reader-accessible metadata and leaves Create Project disabled for an inaccessible link. Settings and New Project have no Google account or remote bucket actions. The same layout and guards apply on Mac and Windows.

Project > YouTube retains Video Details and Refresh YouTube Details. The Inspector keeps caption availability, the saved URL, and metadata refresh. File > Open in YouTube opens that link with Command-Shift-Return on Mac or Ctrl-Shift-Enter on Windows. Local caption file import and caption export remain available. Saved ASCII or Unicode transcripts are unchanged. Existing private projects can still be edited locally and used with a matching local playback video.

Settings > AI and inspector provider assignments retain Gemini Developer API and Vidi Account. Older results remain saved without offering a retired provider as a choice. The 2 GB video limit and the existing smaller-copy actions are unchanged.
