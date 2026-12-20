# Desktop menu contract

## AI key and original audio context menus

On a Gemini or OpenAI key row, Copy precedes Delete and names the provider. Copy needs a nonempty key. Delete uses the same confirmation as its trash button. On a visible access warning, AI Settings… opens the AI page and Dismiss API Key Warning permanently hides the warning across windows and restarts. In the YouTube original audio row, Choose Audio File… and Remove Selection follow file availability. The two radio groups expose the same checked playback and transcription choices through their context menus. Keyboard and pointer activation use the same guards and selections.

Open in Browser follows the selected Help topic. Both desktop Help windows expose the action on the button and its context menu. After a page-load error, the adjacent Retry button and its context-menu item retry the requested guide URL.

- **Edit > individual segment actions:** in timed-section Edit mode, Select All Segments and Deselect All Segments precede row-specific edit/play/skip/re-analysis or narration actions. These entries share guarded context-menu dispatch and require exactly one selected visible row; zero/multiple selections disable them. Delete Selected Segments… instead uses the existing bulk deletion command and accepts any nonempty selection. AD Transcript follows the selected row kind. Transcript rows omit narration actions; description rows omit transcript re-analysis. Summary/Overview and viewing mode omit these Edit entries. Right-click still targets its individual row in either mode. Playback > Segment Narration groups a single Play Narration / Pause Narration / Resume Narration action and a conditional Stop Narration action. They appear in Descriptions/AD Transcript Edit mode, with exactly one description row selected. Right-click offers the same stateful controls in either mode. Pausing/resuming requires that specific row to be the active preview, and starting requires usable audio. Stop is hidden without an active or paused preview and disappears on completion, matching the row controls. Right-click menus separate edit, video navigation, narration playback, creation/import and deletion; audio-only and whole-segment deletion share the final destructive group; Delete Segment Audio… is disabled without attached audio. No new shortcuts. Stable segment-one-* IDs match across desktops.

The Edit menu is application-only on both desktops. Mac presents the dedicated custom Edit commands and excludes generated Edit/Format menus and AutoFill, Dictation and Emoji entries; native text-field Cmd-X/C/V/A/Z/Shift-Z still route to the active text editor without visible native Edit items. Windows retains its application-only Edit layout and native text-control keyboard handling.

Mac is the reference layout. Windows' shared menus follow this order:

- **File:** New Project, Open Project Folder, Export. Native Windows additions: Open Editor in New Window, Settings, Close Window.
  - Closing a project editor from the File menu brings All Projects forward. macOS uses its native Close command and Windows uses Close Window. The respective Command-W and Ctrl-W shortcuts use the same route.
- **Edit:** Search Project… / Search Projects… (`focus-search`, Command-F / Ctrl-F), Clear Search (`clear-search`), and contextual Open Result / Review Draft… (`open-search-result`), separator; Copy and Translate… followed by the active section’s Edit/Done Editing command (`segment-edit-mode`, Command-Option-E / Ctrl-Alt-E). The latter uses the same guarded toggle and dynamic title as Project > Segments and the inspector. In Descriptions it reads Edit Audio Description Segments or Done Editing Segments. The inspector retains its matching Done control while editing. Copy and Translate… (`copy-to`) opens the same translation and duplication dialog with the project language as source and one target-language picker on both platforms. No new shortcut; native text-copy shortcuts keep their normal behavior. The command is also available in the language inspector and editor background context menu. The inspector has one Copy and Translate button named for the active section, with no duplicate per-content buttons. Its dialog preselects only that section (both transcript and descriptions on AD Transcript); the generic Edit-menu action preselects all three content types. Selected Segments Only is available when rows are selected and starts off for both entry points. Both use the same guarded copy command with an explicit current-section default. Individual transcript/description row right-click and More Actions (ellipsis) menus omit Copy and Translate… on both desktops; Edit > Copy and Translate… and inspector entry points remain available. Selected rows make Selected Segments Only available; whole results can be copied individually or together. It works in viewing mode, requires saved nonempty content and an idle app, and is blocked by pending summary edits. Translate Text defaults on; Translate and Copy requires Gemini access and a specific target language. Turning Translate Text off enables local duplication into a different language category, including Auto when the source is another category. Both Translate and Copy and Copy are disabled when source and target languages match; the engine also rejects those requests before changing the project. Translations preserve timing and source results but need new narration.
- **View:** Project Language (dynamic checked saved-language choices), separator; Preview, Transcript Overlay (Transcript tab only), Timeline, Show/Hide Thumbnail Images (hidden by default, remembered on device, no shortcut); Project List visibility, Inspector visibility; Project List View, Project Grid View.
- **Playback:** Segment Narration (when applicable), separator, Preview, Full-Screen Video, dynamic Play Video/Pause Video, conditional Stop Video, Rewind/Fast Forward 5 Seconds, Toggle Narration. Stop Video is hidden before playback and after stopping/completion; it remains available while paused. The video transport uses the same conditional Stop control on both desktops.
  - **Transcript Overlay:** Cycle; Off, Transcript, AD Transcript. The same four commands, in the same order and with the same shortcut labels, also appear under View > Transcript Overlay on the Transcript tab. Both menus and the toolbar share the checked mode and playback availability.
  - **Summary Reading:** Play/Resume, Pause, Stop; Previous/Next Sentence; Previous/Next Paragraph; Read from Start, Read from Selection, Read Selected Text.
- **Project:**
  - **Editor Sections:** Transcript, Summary, Descriptions, AD Transcript, Overview.
  - **Segments:** Edit Mode, Add; Re-Analyze a Video Section, Select All, Deselect All, Edit Selected, Delete Selected; Follow, Undo, Redo.
  - **Analysis:** Analyze Video; Video Details/Timeline Pictures, Transcript, Summary.
  - **Narration:**
    - **AD Segment Generation:** Generate/Regenerate Audio Descriptions; Delete Descriptions.
    - **Narration Audio:** Generate/Regenerate All AD Audio, Generate Missing or Changed AD Audio, Review Narration Issues, Review Narration Voices; Delete All Narration Audio.
  - Delete Current Page; Import Existing Assets…; Show Project in Finder/File Explorer; Open Project Configuration (project.json in the default editor). Import Existing Assets… uses the same label and stable command ID `import-assets` on both desktops, appears at the same position after Delete Current Page, and has no new shortcut. It opens the existing-asset import sheet for the active editor project.
  - After a separator: Rename Project…; Move Project to Bin… (Windows: Move Project to Recycle Bin…). These target the active editor project, use the existing rename/confirmed whole-project recycling flows, require an idle editor, and do not require an API key. Rename is unavailable for an unreadable/missing project. No new shortcuts are assigned. The Bin/Recycle Bin label difference is the intentional native-OS exception, checked explicitly by the parity validator.
- **Help:** VidiStudio Help; About is here on Windows and in the native app menu on Mac.

The source declarations, not this summary, determine current labels, separators, and actions. Mac retains OS-owned app, standard Edit, and Window menus; Windows retains its system window menu/title-bar controls. Windows uses F1 for Help. Windows full-screen video is available for local media; the YouTube player owns its own full-screen action. Windows rendered-summary selection is paragraph based; Mac additionally supports a zero-length reading anchor.

## Shortcuts

Translate Command to Ctrl and Option to Alt. Standard text editing retains native Ctrl/Command+C/X/V/Z. Segment history uses the separate Ctrl/Command+Alt/Option+Z bindings. Native exceptions:

| Action | Mac | Windows |
|---|---|---|
| Overlay Off / Transcript / AD Transcript | Command+Control+0/1/2 | Ctrl+Alt+Shift+0/1/2 |
| Delete selected segments | Command+Control+Delete | Ctrl+Shift+Delete |
| Delete all narration | Command+Option+Delete | Ctrl+Alt+Backspace (Ctrl+Alt+Delete is reserved) |
| Help | Command+Option+/ | F1 |
| Previous / next summary sentence | Command+Shift+[ / ] | Ctrl+Shift+[ / ] |
| Previous / next summary paragraph | Command+Option+[ / ] | Ctrl+Alt+[ / ] |

Deselect All uses Command+Option+Shift+U / Ctrl+Alt+Shift+U to avoid colliding with Analyze Video. Ctrl+Shift+D toggles narration on Windows, matching Mac; it no longer generates all narration.

There are exactly two bulk audio commands in Overview, Inspector, and the menu on both desktops. `synthesize-tts` is labeled **Generate All AD Audio** before any segment has audio and **Regenerate All AD Audio…** once any segment has recorded audio. Both states always attempt every segment and save the selected primary engine/voice before generation starts, including when a later segment fails or the run is canceled. The initial run needs no replacement confirmation; subsequent runs use the same confirmation everywhere. The separate `regenerate-all-narration` entry was removed. Unqualified engine `synthesize-tts` is also a full run, so legacy callers cannot silently preserve usable audio or an obsolete primary voice.

`synthesize-changed` is labeled **Generate Missing or Changed AD Audio**. It is visible but disabled before any segment has generated audio, and enabled thereafter only if at least one segment is missing audio or has a text/timing/generation issue. It preserves valid audio and the primary voice. Single-segment generation remains in segment context menus, not as an extra Inspector bulk control. Full generation retains old files until replacements succeed; failed old files keep their truthful voice metadata. Actual generation failures are reported without an additional automatic mixed-voice dialog after a full run.

The Narration menu mirrors the Inspector's separate AD generation and narration audio groups using native nested submenus. Audio Description generation moved from Analysis into AD Segment Generation; its Command+Option+Shift+D / Ctrl+Alt+Shift+D shortcut and prerequisites are unchanged. Description deletion targets descriptions regardless of the active editor section and uses the existing confirmation. Review Narration Voices remains directly after Review Narration Issues inside Narration Audio.

Windows row/header More action buttons in Transcript, Descriptions, and AD Transcript are visible only in segment Edit mode, matching Mac's edit-only action controls. View-mode right-click/context menus and narration preview remain available. This changes the button entry point, not the underlying commands or shared menu hierarchy.

Speech-engine selection is independent of the narration playback mode. Both apps keep the saved engine when switching between saved-audio and live preview, and preview playback speaks segment text live without creating audio files in the project. Mac uses Apple Speech or a temporary Piper WAV for live preview; Windows uses the selected Windows OneCore, SAPI 5, or Piper voice. Gemini remains selectable for saved narration generation in either playback mode.

Saved narration uses Apple Voices on Mac or Windows OneCore and SAPI 5 on Windows, as well as Piper Voices, Gemini Voices, OpenAI Voices, Sarvam Voices and ElevenLabs Voices on both platforms. Installed Piper voices support offline speech. Select a separate on-device Summary voice. The Playback > Summary Reading commands retain their current shortcuts.

The summary editor's Markdown commands are editor-local. They use the shortcut list documented in Help (Command-B, Command-I, Command-Shift-X, Command-Option-Backtick, Command-Option-Shift-C, Command-K, Command-Shift-I, Command-Option-1–6, Command-Option-0, Command-Shift-8/7/9, Command-Option-Shift-Q, Command-Option-T, Command-Option-Hyphen, Command-Option-Shift-K, Command-Option-Shift-P, Command-Option-Shift-M, and Command-Z/Command-Shift-Z), translated to Ctrl/Alt on Windows. Neither desktop adds a Format menu, and the commands do not apply outside the summary editor. While that editor is active, Project List View and Project Grid View (Command-Option-1/2 on Mac, Ctrl-Alt-1/2 on Windows) are disabled because those combinations insert Heading 1 and Heading 2.

## Keeping parity

For any menu change, update both implementations, behavior/availability, shortcuts, native smoke expectations, and the checker as necessary. Run `python3 script/check_menu_parity.py` from the combined workspace or either desktop, then each desktop's `tests.test_menu_parity`. The checker compares actual hierarchy/order/separators, common labels, handler coverage, and translated editor shortcuts and rejects collisions. Mutation tests demonstrate that missing/moved actions, wrong labels, unwired commands, and conflicts fail.

Build and pre-commit scripts invoke the checker. Outside the combined workspace they explicitly skip; this does not validate parity. Windows UI smoke tests still require a Windows host.

## Import Existing Assets

Both desktops expose **Project → Import** with **Import Transcript…**, **Import Summary…**, **Import Descriptions…**, then a separator and **Import Existing Assets…**. Stable IDs are `import-transcript`, `import-summary`, `import-descriptions`, and `import-assets`. Windows shortcuts are Ctrl+Alt+I/M/D and Ctrl+Alt+Shift+I; Mac uses Command/Option equivalents. All actions require an idle, readable project. The editor also exposes scoped Add/Import actions.

Markdown commands are local to the Summary editor. While it is active, Project List/Grid menu items and accelerators are disabled on both platforms so Command+Option+1/2 and Ctrl+Alt+1/2 apply headings. Windows accelerators consult the same command guard as the menu and leave disabled keys unhandled so the text editor can receive them. This restores the already-implemented Mac behavior; it is not an OS-specific exception.

## Contextual editor overflow actions

Windows' header three-dot menu now follows the active section: Summary offers Edit/Done Editing Summary, Generate/Regenerate Summary, and Delete Summary (only Done while editing); Transcript offers segment editing, selection, and history actions; Descriptions adds the two bulk narration commands; Overview offers only those narration commands; AD Transcript offers segment selection/editing/history and narration, without Add. Timed-section header menus remain edit-only. Segment-row context menus remain scoped to their individual transcript or description. Relevant commands retain their normal prerequisites and dynamic titles, and activation rechecks the current project, section, editing mode, and shared command guard.

Native layout exception: Windows consolidates these existing commands in its compact header overflow menu. Mac already places the corresponding section-scoped actions in its native toolbar, Selection menu, Summary editor, and inspector, so it does not add a duplicate header overflow. The shared desktop menu hierarchy and shortcuts are unchanged.

## Remove from List in project context menus

Both desktops expose **Remove from List** (`remove-from-list`) in the main project gallery's list/grid context menu, before the separate destructive project actions. It requires an idle app and works for healthy, damaged, local, and external project entries without an API key. It stores a per-user visibility preference outside the project, leaves project files and open editors intact, and persists across refresh and restart. **Open Project** restores that folder to the list. Mac keeps open editor models independent from the filtered browser list; Windows filters removed folders from both full and incremental gallery refreshes.

**File → Remove from List** uses the same `remove-from-list` command after selecting a project in the main list/grid. It appears after Export, is disabled with no selected project, while processing, or when the editor project browser is hidden, and rechecks the current selection when activated. Windows preserves the selected project when switching list/grid layouts. This entry point uses the same non-destructive removal behavior as the context menu.

## Project browsing inside editor windows

Both desktop editors expose their project list/grid through View → Show/Hide Project List and Project List/Grid View. Selecting a listed project switches the current editor; the project context menu separately offers Open in This Window and Open in New Window, followed by Remove from List and the native project deletion action. Remove keeps project files and an already-open editor intact; deletion retains confirmation. The editor browser footer uses icon-only Remove and Delete buttons with tooltips and accessible names. Windows list and grid share the save-summary-before-switch path. Mac disables project switching while a summary is being edited and updates the typed scene value on switching, so subsequent window routing and restoration refer to the current project. Open-project settings track multiple windows owning the same project.

The project browser inside each editor starts closed on both platforms. View → Show Project List or the sidebar control opens it; choosing Project List View or Project Grid View also reveals it in the requested layout. Layout choice can be remembered while initial visibility remains closed.

## Rename pencil and project management availability

Both editor headers show an icon-only pencil beside the project name, labeled Rename project with a Rename this project tooltip. It uses the same guarded rename dialog as Project → Rename Project. Rename, Bin/Recycle Bin, folder access, and configuration access now act on the selected main-list project or the current editor project, including when the editor project browser is closed. They do not require an API key; processing and file-availability checks remain in place.

Editor control parity: Transcript, Summary, Descriptions, and AD Transcript use one native accent-colour pencil/checkmark button to enter/finish editing, with icon-only presentation, descriptive accessibility names, and tooltips. Summary uses the same control to save text and provenance; its second Save/Done button is removed. Generation appears in the inspector while open and falls back to the section toolbar when closed. Overview owns its narration controls without a second inspector group. Menu/context command alternatives remain available.

Project-pane transitions: the left project browser remains closed by default. Toolbar, View menu, and list/grid commands share the same native visibility state. Mac uses NavigationSplitView with a reduced-motion-aware animated binding. Windows uses inline SplitView panes for both projects and inspector, preserving editor space and delegating open/close transitions and reduced-motion handling to WinUI. Closing the Windows project pane restores keyboard focus to its toggle when focus was inside the pane.

## Developer-only project configuration

**Open Project Configuration** (`open-configuration`) is visible only while Settings → Appearance → Developer mode is on. Both desktops hide it from the Project menu, project list/grid context menus, and inspector when off. The command guard and final file-opening action recheck the current setting, including requests from a previously opened menu. Existing idle, selection, and file-availability requirements still apply.

## YouTube audio sources (1.0.194)

Project > Import includes Import Original Audio and Import AD Audio on both desktops. Original Audio is enabled for YouTube projects; AD Audio supports local and YouTube projects. Both actions use the shared command guard, and neither adds a keyboard shortcut. Audio Sources is also available from the editor toolbar, inspector, and YouTube audio export dialog.

## Internet availability (1.0.197)

Both desktops use the same command requirements for toolbar buttons, Project/Playback menus, project and segment context menus, and keyboard actions. Gemini processing requires reachable Gemini plus the existing key/service prerequisites. YouTube details, project creation, metadata refresh and streaming playback require reachable YouTube; local media preparation stays available offline. Cloud narration is gated by the selected provider. Export availability follows the selected soundtrack and AD source: local imported soundtracks, full AD mixes, narration-only audio and text do not acquire a YouTube requirement. Connection changes restore only actions whose other prerequisites are satisfied. Final execution guards recheck availability; Mac also rechecks after modal confirmation. No command IDs, menu order or shortcuts change.

The Check Connection action is on the connection banner on both platforms. Connectivity and API-key/quota validation are separate. Windows Summary Reading can use the selected Gemini provider and therefore requires internet when creating cloud speech; Mac summary reading uses its existing local Apple/Piper path.

Project > YouTube > Refresh YouTube Details (stable ID youtube-refresh) now refreshes the inspector and saved project metadata directly. The inspector button shares that action. Both routes can refresh a video that has become private through its connected owning channel. Video Details and caption import remain separate commands.

File has adjacent Settings… and Open Project Settings… commands. Open Project Settings uses stable ID `project-settings`, is enabled in an active usable editor, and opens Settings directly to Projects for that project. Project context menus target the clicked project. On Mac, Settings… also remains in the application menu.

## Settings shortcuts (1.0.211)

File > Settings… shows Cmd/Ctrl+Comma. File > Open Project Settings… shows Cmd/Ctrl+Shift+Comma and uses the existing guarded project-settings command for the active editor. The shared Settings window selects that editor project in Projects. The Mac application-menu Settings entry retains the native Cmd+Comma action.

Project > Language and Saved Results… is first in the Project menu on both desktops. It has no keyboard shortcut and uses the shared command guard. It opens the same language/result controls as the inspector; Filter Segments includes those controls too. Section deletion actions open Delete Content by Language, prefilled with the active result. Auto is a content category; All Languages is a filter only.

Language and Saved Results follows the active editor tab on both desktops. View Project Language is shared and available in view mode; section generation targets and Assign Language require Edit mode. Saved versions in the current language remain selectable in view mode. Edit is available even for an empty Transcript or Descriptions section so its initial target language can be chosen. Pending summary edits must be saved or cancelled before language/result context switches.

Manual editing of existing segments requires Edit mode on both desktops: row pencils/context Edit, double-click editing, and bulk editing. Add Segment, generation/regeneration, and deletion remain available in view mode. Context menus never automatically enter Edit mode. Playback/navigation remain available in view mode.

Read Frame Text remains available for review without segment editing. Mac offers Add as Description and Windows can open a new description draft in view mode; manually editing existing descriptions still requires Edit mode.

Every tab, including Overview, uses the single View Project Language picker. Saved-result selectors use that language. Viewing actions preserve section targets; language assignment and target changes retain their Edit-mode guards. There is no separate overview viewing-language override.

## Project Language submenu

View > Project Language uses stable parent ID `project-language` and option IDs `project-language-<code>` on both desktops. Choices and titles match the inspector: supported categories with saved nonempty content only; Auto stays distinct. Exactly the current available viewing language is checked. Selecting an option dispatches the guarded `select-language` action without Edit mode; busy operation, missing editor/project, unsupported/unavailable categories and pending summary edits block selection. Re-selecting the current language keeps it selected and performs no project write. No shortcut is added. Speech inspector metadata uses Engine, project viewing Language, Voice on Summary, Descriptions, Overview and AD Transcript.

## File menu deletion commands

After Export and its separator, both platforms show Delete Project… (`delete-project`), Choose What to Delete… (`delete-content`), then a separator and Remove from List. Both new commands target the active project editor, are disabled outside an editor or during processing/pending summary edits, and have no shortcut. Delete Project uses the existing confirmed Bin/Recycle Bin flow; Choose What to Delete opens Delete Content by Language. Existing Project-menu recycling and browser context actions retain their OS-specific labels. Confirmed deletion shows an indeterminate spinner/status across gallery/editor windows until completion or failure. Successful whole-project deletion closes every editor for that project, keeps or opens All Projects, and never switches the window to another project. Cancellation/failure leaves editors open; section deletion keeps them open. Deletion does not expose Cancel Processing or an estimated percentage.

View > Saved Results mirrors current-language inspector versions grouped by content kind. Stable IDs: `saved-results`, `saved-result-<resultID>`. Selection is guarded while busy or with unsaved summary edits; no new shortcut.

The View saved-results menu is flat: its dynamic title is Transcript Saved Results, Summary Saved Results, Description Saved Results, or AD Transcript Saved Results. Versions are direct checked options without kind submenus. Inspector result labels use the same kind-specific wording; mixed-kind menu entries include the kind in their name. Stable command IDs and language/tab guards are unchanged.

Saved-result View options expose Selected, All AD segments have audio, and Export ready through native menu accessibility labels and status icons. macOS propagates saved-result image/tooltip metadata to NSMenuItem accessibility labels; Windows names the icon and menu item through UI Automation.

View saved-result menus and inspector/settings pickers include all stored versions for the current tab and viewing language, including review drafts and incomplete results. Draft entries include “Review draft” in visible and accessible names. Explicitly selecting a draft keeps and selects it as a saved alternative (Keep Both), preserving earlier results and generation targets. Viewing languages include categories containing only drafts or empty results. Export readiness does not gate these selectors; busy and unsaved-summary guards still apply.

## Summary zoom

View contains Zoom In (`summary-zoom-in`), Zoom Out (`summary-zoom-out`) and Actual Size (100%) (`summary-zoom-reset`) while Summary is active. They use the shared guard in reader mode with nonempty content and an idle editor, including during reading; editing/processing disables them. Shortcuts are Command/Ctrl + Equals, Minus, and 0. Shifted Plus is accepted too, and Windows accepts Ctrl+keypad Add/Subtract. The native OEM Equals/Minus keys map to 187/189. Range is 50–400%, with 10 percentage point button steps. The playback row always has minus/100%/plus; the footer slider and percentage appear only with Preview hidden. Native pinch zoom reflows text without changing speech or selection. This layout does not require OS full screen. Zoom is per open editor, default 100%, and does not alter project data or exports.

## All Projects window menus

View uses the All Projects source/language filters, reset filters, and checked list/grid layout. Project offers Open Selected Project, Analysis (including description generation), folder/configuration, rename and trash. File Export, deletion, Remove from List and Project Settings target the visible selection. Filtering a selection out disables those actions. Editor-only controls are hidden in this window, including preview/timeline/inspector, saved results, sections, segments, import, narration and playback. Native macOS Edit/Window commands remain system-owned; Windows hides its application-only Edit/Playback menus in All Projects. The macOS grid icon-size slider remains a native Mac presentation control.

### Piper Settings voice sample

In Settings > Narration, the Piper sample button offers Play Sample and Stop Sample in its context menu (right-click; Windows also supports Shift-F10). Both use the same guarded actions as the button and stable IDs `piper-settings-play-sample` / `piper-settings-stop-sample`. Play requires Piper and a selected downloaded voice; Stop is enabled while preparing or playing audio. The button remains visible but disabled without that voice. Mac applies rate, pitch and volume to the local sample; Windows applies rate and volume, retaining its existing saved-narration pitch behavior.

## Export dialog control menus

One File with Selected Tracks and the remaining combined-track toggles/pickers provide native context menus using the same state and enabled choices. Transcript and AD Transcript are independent per-language controls; closed captions allow both, while open captions permit one track. Native secondary click or keyboard context-menu invocation opens these menus. Standalone text options are confined to the dedicated Text category and remain independent of media packaging. The File > Export entry point and shortcut are unchanged.

Combined Audio Description is fixed to selectable tracks. The former audio-presentation dropdown and its menu are removed on both desktops; Include Original Audio and per-language AD Audio keep their shared state/control menus. Caption presentation remains selectable.

Created Exports language picker/context menu lists All Languages plus only languages in tracked outputs; each entry shares the same selection and filter behavior. Combined files match each included language, are grouped once under Multilingual, and retain existing file actions and icons. Main menu hierarchy is unchanged.

## Timing validation navigation and sound
The segment dialog footer action (Show Description / Show Transcript / Show Validation Issues) has a matching context-menu action, stable IDs `show-validation-issue` and `show-validation-issue-menu`, and Command-Option-V / Ctrl-Alt-V keyboard access, scoped to a timing error in the active dialog. Bounds/order errors reveal the local error; overlaps briefly showcase affected rows in their corresponding sections and return to the unchanged draft. Settings > Narration includes the default-on Sound when timing validation fails toggle and a matching checked context-menu toggle (`timing-validation-sound-menu`) on both platforms.

## Segment filter modes and Sort Options
View > Filter Transcript / Filter Descriptions / Filter AD Transcript exposes All segments, Select segment numbers, Segment number ranges and Time ranges. Filter mode, segment checkbox, range add/remove and time-match actions have matching dialog-local context menus and checked state. Range bounds are separate controls and Apply is guarded by validation. System accent indicates checked rows. View > Sort Segments adds Sort Options… (`sort-segments`) before direct sort commands; its modal exposes saved results and sort choices only. Filter/Sort modals use the already viewed language and omit copy, language, generation-language, synchronization and editing controls. Existing View > Saved Results menu selectors operate on the same result state.

Clear Filter (`clear-segment-filter`) is conditional directly below Filter in View; Clear Sort (`clear-segment-sort`) is conditional at the top of Sort. Matching icon-only section-toolbar buttons sit next to Generate/Add. UI/menu share guarded dispatch and hide independently when inactive; each reset retains the other setting. Filters and sort orders are scoped to the current tab/language/result.

## Active tab and project source

Both desktops hide unrelated commands and reject them through the shared menu/shortcut dispatch. Transcript: transcription/import/delete; Summary: summary generation/import/delete, Summary Reading/Zoom, Edit Summary; Descriptions: AD generation/import/delete and narration; Overview: narration tools; AD Transcript: combined-segment and narration tools. Segments is limited to timed tabs, with Add/Re-Analyze/Undo/Redo only on Transcript and Descriptions. AD Transcript overlay and narration playback choices appear only on AD timed tabs. All Editor Sections navigation remains available. Shared project management, source preparation, export and generic existing-asset import remain project-wide. Full-project Analyze Video is scoped to the gallery.

Local-video editors hide YouTube from Project, File and the top-level bar. YouTube project details and refresh remain source-scoped. Original-audio import requires a YouTube project. The library is still reachable from All Projects, and library-only layout/list commands require the library window. Relevant actions stay visible while disabled by prerequisites, busy state or selection; hidden actions cannot run through accelerators. Windows normalizes separators after filtering; Mac conditionally declares the same groups and actions.

Edit/View filtering uses the same visibility predicate as command dispatch. Bulk selection and selected-row edit/delete require timed-section Edit mode. Re-analysis and Undo/Redo require Edit mode on Transcript/Descriptions. Add remains available in both modes as in the toolbar. Summary reading/zoom, generation/import/delete require viewing mode; Edit/Done remains accessible in both. Windows editor background action menus also filter through this predicate to avoid exposing hidden commands as disabled entries.

All Projects Edit contains Search Projects…, Clear Search, a separator, and Rename Project… on both desktops, using the visible selected project's existing rename guard and confirmation path. Open in New Window (`open-gallery-window`) is in File. Other file operations stay in File; analysis, folder access and Developer-mode configuration stay in Project. Right-click retains the full project context menu. Editor Edit includes the corresponding Search Project…, Clear Search and contextual Open Result / Review Draft… actions. Mac’s app-owned menus restore icons idempotently; system entries remain excluded and unchanged images are retained during menu tracking.

Project language filters (All Projects toolbar, View > Filter Projects by Language and the editor project-list dropdown) share the library’s unfiltered saved-content language set on both desktops. Include All Languages, plus only distinct languages with saved nonempty transcript/summary/description/imported-AD content. Empty results, drafts and configured-only languages do not add options. Auto requires actual saved Auto content; unknown legacy labels remain accessible when they have content. Clearing/removing the final matching content resets stale selections to All Languages. Reset Project Filters still clears search/source/language. Creation, import and edit-language pickers keep the supported catalog. Native action icons cover static and dynamic menu actions and nested groups; Mac preserves existing images and applies explicit visibility only when needed, while Windows uses the matching Fluent action icons.

## All Projects sorting and website

View > Sort Projects appears only in All Projects, after the language filter, with checked Last Opened (default), Name (A–Z), Duration (Longest First), and Type (Local, then YouTube) choices. Stable IDs projects-sort-opened/name/duration/type share guarded dispatch; sorting requires no selection or API key and remains available during processing. Choices affect list/grid presentation, preserve selection and filters, and last for the window. Reset Project Filters preserves sort. Local opening history persists outside projects, falling back to updatedAt for older projects. Help > VidiStudio Website (website) opens https://vidistudio.varunmanojkumar.in/ in the default browser on both desktops, including during processing; no shortcut. VidiStudio Help stays offline. Windows retains About after the website item; Mac retains native About placement.

## Matching context menus (1.0.287)

Mac is the reference for All Projects list/grid, the editor project browser, timed rows, Summary reading/text, and editor background. Windows gallery now mirrors the opening separator, Rename/source/settings/folder/configuration order, nested Analysis with its separators and dynamic labels, Export…, Remove from List, and the two final deletion commands. Editor browser uses only its seven applicable entries (including the source-specific YouTube item), with existing open-project-here/open-editor-window/trash-project IDs. Gallery uses open-gallery-window/delete-project. Export has no AI-key gate; description generation retains saved transcript/summary requirements. Captured targets, mode, busy, connection and developer prerequisites are checked at execution. Blank project/segment space never falls back to a previous pointer selection.

Windows mirrors the Mac Summary Play/text menus; Overview background omits Copy and Translate instead of disabling it. Row/menu actions retain shared guarded handlers. Native text commands, OS chrome, menu rendering and Bin/Recycle Bin destinations are genuine platform differences. Right-click and native keyboard context invocation are supported. The focused Windows ContextMenusOnly smoke checks order, nesting, separators, dynamic labels, source/developer scopes, offline export and stale context rejection using temporary fixtures.

Deletion icons: Windows command IDs and display labels resolve through the shared icon factory. Project/section/segment deletion uses Fluent Delete (E74D), content selection for deletion uses EraseTool (E75C), and narration-only audio removal uses E74F, matching Mac trash/eraser/audio-removal semantics. Native smoke assertions compare actual glyph values, including both gallery deletion items; a non-null fallback icon does not pass.

## Jump to Time

Playback > Jump to Time… (`jump-to-time`) follows Fast Forward 5 Seconds on both desktops. Command-Shift-J translates to Ctrl-Shift-J. It requires an idle editor, finite positive video duration and an available connection for YouTube projects. The native Time field accepts seconds, m:ss or h:mm:ss, including fractional seconds. Jump validates the range, preserves playing/paused/stopped transport intent, and resets active narration to the new position. Opening and cancelling do not change playback. Jump and Cancel are also exposed in the dialog context menu; Enter/Escape activate the native dialog buttons. No project data is rewritten.

### Generation completion sound

Settings > Narration > Play sound after generation is on by default on both desktops. The matching checked context command (generation-completion-sound-menu) changes the same device-wide setting. The scoped preview command and adjacent button play the existing export WAV without changing that setting. No new shortcut. Analysis, Edit, segment editor, inspector and project controls converge at the same completion handler, including whole-project, section and segment work.

### Export completion sound
Settings > Narration > Play sound after export is enabled by default on both desktops. Its context menu exposes the same checked toggle (`export-completion-sound-menu`), sharing `soundAfterExport` with the control. The choice persists per device and applies to all projects. It plays the bundled descend.wav once only after a successful whole export operation; failed, cancelled, interrupted, and all-skipped operations are silent. No shortcut is assigned.

Each of the four Narration sound rows now has an icon-only preview and a matching context-menu action. Play sound: [setting name] changes to Pause sound: [setting name] during playback, then returns to Play on completion. Both routes share the same per-Settings preview player and pause/resume state; preview remains available when the corresponding toggle is off. Preview IDs use each row ID plus -preview and -preview-menu. Only one sound preview plays at once; changing Settings sections or closing stops it.

Narration groups are aligned: engine/playback, four sound switches with preview, Voice controls (rate, pitch, volume, Restore Defaults), Voices, then Summary readback. Restore Defaults and Restore Highlight Defaults have matching context menu IDs restore-speech-defaults-menu and restore-summary-highlight-defaults-menu. Windows retains native OneCore/SAPI/Piper/Gemini provider choices and its voice picker; Mac retains Apple/Piper/Gemini and the Apple voice browser.

### Summary readback highlighting in Appearance (1.0.295)
Both desktops place sentence/word highlight toggles, their color pickers and Restore Highlight Defaults in Settings > Appearance. Narration contains no summary-highlighting controls. The toggles expose checked context-menu items summary-sentence-highlight-menu and summary-word-highlight-menu through the same shared state; restore-summary-highlight-defaults-menu stays with the moved reset button. Both highlights default on and work independently; restoring defaults turns both on and resets only highlight colors. Settings apply immediately to open summary views without restarting speech. Existing colors and Windows toggle choices are preserved.

1.0.297 accessibility/gallery follow-up: Windows All Projects exposes New Project as an icon-only plus button and adds Open Project Folder beside it, with the existing File menu actions/guards and accessible names; both destinations already exist on Mac. Search stays centered above these controls. Read-only heading semantics and spoken media-unit labels add no new application action or shortcut. Timing editing and native slider adjustment retain their existing routes.

1.0.299 inspector accessibility: disclosure names and native expanded/collapsed semantics are preserved independently of section headings. Keep All Sections in Sync is present only in the existing language edit mode, using the same guarded sync action; view-language and saved-result actions retain their view-mode availability. No new action or shortcut is introduced.

1.0.300: View > Editor Sections duplicates the existing Project > Editor Sections subtree in the same Transcript/Summary/Descriptions/AD Transcript/Overview order. Both copies reuse shared section IDs, guarded dispatch and existing shortcuts. Editor window titles and visible title headings include the current project and section, independently for each window.

Panel visibility accessibility (1.0.301): Project List and Inspector toolbar controls use native toggle semantics tied to the same panel state as the existing View Show/Hide commands. No new menu action, shortcut or hierarchy change.

Editor import toolbar parity (1.0.304): Windows now matches the existing Mac Import Existing Assets button before the section picker and centers the section heading above the toolbar. The button reuses Project > Import > Import Existing Assets, import-assets, the shared guard and Ctrl-Alt-Shift-I; no new command, shortcut or menu hierarchy was added.

Import review parity (1.0.305): removed the legacy Windows-only Replace existing assets after validation checkbox and its import selection flag. Imports retain the shared saved-result review workflow. Existing import/review menu commands and shortcuts are unchanged.

Import presentation parity (1.0.306): Windows groups the existing Language/Text assets/AD audio controls and reveals native radio choices after file selection, matching Mac. Existing choice values, import/review actions and shortcuts are unchanged. Both dialogs use concise project/output copy without a hardcoded English track label. No command/choice was added.

Windows native menu access (1.0.307): Alt/F10 focuses the menu bar with native contrast-aware key-tip boxes; F/E/V/L/P/Y/H identifies File/Edit/View/Playback/Project/YouTube/Help. Nested choices get unique scoped access keys. Existing hierarchy, stable command IDs, guards and shortcuts are unchanged. This is an OS navigation exception: macOS retains system menu-bar navigation and Command shortcuts. Named accessibility containers preserve existing controls/actions; they add no new UI action.

Context access keys (1.0.307): app-owned Windows MenuFlyouts share unique scoped access keys and native key-tip display; existing keyboard ContextRequested dispatch targets the focused row/selection. At the user's request, macOS keeps its existing native context menus and shortcuts with no added context letter equivalents. The original guarded actions, menu hierarchy and confirmations are unchanged.

## Project editor search

Search is per window/project and covers all saved versions and drafts in the viewing language. Plain queries retain the tab; Tr:, Sum:, Des: and ADT: scope and navigate. Results are read-only, grouped by source result with complete segment or summary-sentence excerpts. Opening saved results and reviewing drafts use existing guarded handlers. Clear Search resets only query text and focuses its field. Focus/clear require no selected gallery project or API key and remain available during processing, outside modal/editing guards. Both desktops use native clear icons and matching Edit commands; saved-result opening requires an idle editor without pending summary edits. Overview remains outside text search.

On Mac the shared Edit commands replace the pasteboard group in its File–Edit–View position. Summary formatting stays in the Summary editor. Windows presents the same application commands in Edit.

Search highlighting: Settings > Appearance has the default-on Highlight search matches switch and Search highlight color control (yellow #FFD60A). Their context menus mirror the checked toggle and Search Highlight Color… action with shared IDs search-highlight-menu and search-highlight-color-menu. The color command activates the same native color well/picker. Settings apply across open editor search results without changing query/result selection. Both desktop renderers highlight every matching occurrence with contrasting text, excluding scope prefixes.

Restore Highlight Defaults follows the live search highlight preview below Search highlight color on both desktops. The control and matching context-menu command (restore-highlight-defaults-menu) enable all three summary/search highlight toggles and reset all three highlight colors through one shared action; caption and other preferences are retained.

Mac text controls retain the app-owned Edit menu, including Search Project… / Search Projects… and Clear Search. Automatically inserted native Edit and Format menus are suppressed during focus changes and before window updates; standard text shortcuts still reach the focused text control. Windows retains its existing matching application Edit commands. Search prefix labels Tr, Sum, Des and ADT navigate immediately without a colon or search phrase.

SwiftUI owns the Mac main menu and supplies the focused actions. AppMenuController finalizes the focused Edit command list during native menu validation. SwiftUI retains the original actions, shortcuts, guards and VoiceOver labels. Application menus refresh their command icons after the original update delegate populates the rows.

## Sarvam and Summary voice settings

Sarvam and independent Summary settings use matching control context menus: model, language, voice, sample rate and audio format choices; Increase, Decrease and Restore Default for voice controls; Normalize text; API-key editing, deletion and dashboard; Play Sample and Stop Sample; and Summary voice management. Choices and availability share control state. Mac offers Apple Voices/Piper; Windows substitutes OneCore/SAPI 5/Piper. Menu identifiers use the shared sarvam-* and summary-* families. Windows opens focused context menus with Menu/Shift+F10.

Sarvam samples: every catalog voice exposes Play Sample when a Sarvam key is stored through its row and selected-voice action, with matching Play/Stop context menus. Published demos download without synthesis; missing demos generate a fixed, standard-tuning language sample once and persist locally. Both platforms use the shared engine cache and keep sample requests caching after Stop while suppressing stale playback.

All Sarvam sample Play controls and menu commands require a stored Sarvam key and are disabled while one sample prepares or plays. The active row and selected-voice Stop action remain available. Stop during preparation suppresses playback while the pending request finishes caching; Play re-enables after it finishes. V3 always uses its published demo, with no generated fallback.

Voice samples now share immediate Play/Stop labels/icons and an accessible preparation spinner across system/Apple, Piper, Gemini and Sarvam, including independent Summary and Piper catalog/removal windows. A shared native session disables competing Play commands, and failure/completion/Stop releases it. Stop restarts from the beginning on next Play; Windows sample Pause/Resume is removed to match the Mac reference. Both button and context menu use the same guarded actions. Provider-specific key/download requirements remain.

ElevenLabs Narration mirrors the key edit/check/delete/dashboard actions, model/voice search and sorting, source/language/filter choices, refresh/pagination/reset, Add & Select confirmation, recorded-demo Play/Stop and capability-specific adjustments through native context menus on both platforms. Account Plan rows are read-only.

## Shared inspector language (1.0.350)

View > Project Language and Project > Language and Saved Results… keep the same guarded project selection on both desktops. The inspector places that selector before its actions. Per-section generation, manual sync and review-language controls are removed together on both platforms; imports inherit the project language. Edit > Copy and Translate… and the section-specific inspector action share the selected source language and expose only the destination-language choice in their dialog. Existing native Edit/Done, Assign Language and saved-result actions retain their guards.

## 2026-11-17 — Help/About information actions (1.0.351)

Windows Help > About VidiStudio and global Settings/Help remain available from an editor during preparation/processing, matching the always-available native Mac app/Help commands. The shared Settings window selects About, restores from minimized and targets the invoking window. Project-editing prerequisites are unchanged. FFmpeg license, third-party index/folder and Help reference context-menu IDs match: `about-ffmpeg-license`, `about-license-index`, `about-license-folder`, `settings-shortcut-reference`. Folder labels use Finder on Mac and File Explorer on Windows. Jump to Time remains in Playback and Settings Help’s reference, with Command-Shift-J/Ctrl-Shift-J; About contains no standalone shortcut section.

## Cloud video actions (1.0.362)

File > New Project… opens Video File. File > New YouTube Project… opens YouTube Video. That action opens the shared browser with the configured bucket selected. The All Projects toolbar uses one New Project button for all sources.

The Gemini Developer API model menus also group compatible Gemini 4 versions under Gemini 4.

The shared [design system](../../DESIGN.md) defines the icon requirement. The menu parity command checks icon declarations before comparing menu behavior. The native Mac icon suite and packaged Windows smoke checks exercise runtime presentation.

View > Filter Projects… opens the same dialog as the All Projects toolbar button on both desktops. The direct Source, Language, AI Provider and Sort Projects submenus remain in the same order and reflect the applied choice. The dialog context menu accesses all four draft choices, Filter and Cancel. The AI Provider submenu and picker share All AI Providers and the categories represented across the loaded library. The checked choice returns to All AI Providers when its last matching project leaves the library. Reset Project Filters restores All AI Providers and preserves the sort.

## YouTube playback

Project > Import includes Choose Local Playback Video… for YouTube projects and Remove Local Playback Video… when a copy is attached. The preview and inspector use the same guarded actions. The Local Playback Video checkbox in Choose What to Delete has a matching context toggle.

View > Video Player sits beside Show or Hide Preview in every YouTube editor. YouTube Player and Local Video Player show the selected source. Switching is enabled for public and unlisted projects that have a usable copy. The same submenu offers Choose Local Playback Video and shows Remove Local Playback Video with a trash icon when a copy is attached. Project > Import keeps both commands. In Import Existing Assets the playback row has a context menu to choose a file or clear the staged selection. Settings > Projects > Import into this project offers the same playback commands in the row’s context menu. It shows Replace Local Playback Video when a copy is attached and Remove Local Playback Video only when there is a saved copy.

Video transport and transcript overlay commands disable when the editor has no working video source. Import Original Audio is disabled when a YouTube project has a saved playback attachment. Choose Local Playback Video is disabled when a standalone original audio file is saved. Project > Import includes the confirmed Remove Original Audio command when a saved soundtrack exists. The editor YouTube menu shows Open in YouTube Studio, enabled when the video’s channel ID matches a connected YouTube account. The inspector and Settings > Projects > YouTube video present the same action in their link row and its context menu only for a match.

The Original Audio File and Local Playback Video boxes in Choose What to Delete each have a context toggle that shares the checkbox state and availability. Both become part of the existing deletion review when selected.

Settings > Projects > Imported assets offers Choose What to Delete in the action’s context menu. It opens the existing scoped content review and confirmation. The action is disabled while the project is busy, unavailable or has unsaved summary edits.

### Import warnings

The warning’s scoped context menu mirrors Okay (cancel icon) and, when available, Import Anyway (import icon). Neither action is a global command. Both follow the same result as the dialog controls. Windows also mirrors applicable Review Timing or Choose Another File actions in its context menu, and macOS mirrors Choose Another File when present. No new global accelerators.

## Gemini narration voices

The inline Gemini browser in Settings > Narration exposes scoped menu actions for search, clearing search, library search, language, style, sort, reset, select, and play or stop. Row selection has checked state and each sample action names its voice for assistive technology.

## Settings Help shortcut reference

The Settings Help shortcut reference context menu provides its checked disclosure, Expand All, Collapse All, Search Shortcuts, and Clear Shortcut Search on both desktops. Search Shortcuts displays Command+F on Mac and Ctrl+F on Windows. The shortcut opens the reference and focuses its field only from Settings Help. Clearing shares the field action, and the bulk items match the enabled state of their buttons.

The video preview context menu starts with Copy and Translate… when the editor section supports it, then Open Project Settings… on both platforms. If a public or unlisted YouTube project has a usable local playback file, a separate group offers YouTube Player and Local Video Player in that order. Both reuse the View commands and their native checked state.

Smaller-copy creation and regeneration are visible in project menus only when an effective local video task uses Gemini. View > Video Player and the local preview context menu list Play Original Video followed by Play Smaller AI Copy when a project has an analysis copy. The native checkmark and accessible checked state identify the current preview. Disable either choice when its file is unavailable. Save the choice per project. Regenerate Smaller AI Copy is a separate command below a divider where the original exceeds 2 GB. All editor entries open the same confirmation before replacing a saved copy. Cancel is the default choice. The editor Project menu and Smaller AI Copy inspector context menu share the guarded Create Smaller AI Copy or Regenerate Smaller AI Copy action. Existing bucket videos above 2 GB also offer Create Smaller AI Copy in their row and Actions menus.

The Smaller AI Copy filename and eye button expose Smaller AI Copy Information, Open File and Open Folder from a scoped context menu. The information dialog offers the same two file actions. Open Folder selects the copy in Finder on Mac and File Explorer on Windows.

Both original and AI-copy rows expose the same file information eye button, context actions and Project submenus. Open Project in Finder or File Explorer opens the project root. Create Smaller AI Copy stays visible and disabled at 2 GB or below for local projects with no copy. Both creation and regeneration require an original over 2 GB. For projects with a copy, show Regenerate Smaller AI Copy only above that limit. Upload is offered for a bucket source with no project-owned cloud copy.

Editor AI commands, their shortcuts and matching controls require the key for the selected service. Changing or clearing a key disables the affected commands across open windows. Local playback, editing, speech and exports retain their own availability rules.

File > Export uses the same source checks on both desktops. A YouTube link alone offers transcript captions. An attached local playback video enables media exports and Import & Combine.

Personal Gemini, OpenAI, Sarvam and ElevenLabs key trash buttons and their delete menu entries open a provider-specific confirmation. Cancel or Escape keeps the local credential. Delete API Key confirms removal. macOS uses its native modal alert and Windows uses the Settings confirmation window.

File > Browse Gemini Files… uses `gemini-files-browser` on both desktops. It appears only for Gemini Developer API with the current verified personal key. The browser’s Actions menu mirrors Search files, Refresh, Delete, List View, Table View and Done. Delete from the Actions menu, the row menu, or the selection summary opens the same confirmation with Cancel as the default.

## Public YouTube details and Gemini configuration

File > New Project opens with Video File selected. File > New YouTube Project opens with YouTube Video selected. Paste a public or unlisted link and choose Fetch Details. The preview has visible and screen-reader-accessible metadata and leaves Create Project disabled for an inaccessible link. Settings and New Project have no Google account or remote bucket actions. The same layout and guards apply on Mac and Windows.

Project > YouTube retains Video Details and Refresh YouTube Details. The Inspector keeps caption availability, the saved URL, and metadata refresh. File > Open in YouTube opens that link with Command-Shift-Return on Mac or Ctrl-Shift-Enter on Windows. Local caption file import and caption export remain available. Saved ASCII or Unicode transcripts are unchanged. Existing private projects can still be edited locally and used with a matching local playback video.

Settings > AI uses personal Gemini and OpenAI keys. Saved result provenance stays readable. The 2 GB video limit and the existing smaller-copy actions are unchanged.

In New Project, the Project location row on each desktop has a **Choose Project Location…** context action with a folder icon. The row action and button open the same native chooser for the current dialog. They are unavailable while a file or folder chooser is open.

On Windows, **Shift+F10** on the focused **Choose Project Location…** button opens that row’s context menu and moves focus into it. Use the arrow keys and **Enter** to select the command. Mac uses its native contextual-menu interaction.

## Provider and history controls

From All Projects or the editor, open **Project → AI Processing**. Use **Command-Option-Shift** on Mac or **Ctrl-Alt-Shift** on Windows with the indicated letter.

| Command | Letter | Result |
| --- | --- | --- |
| AI Provider Settings… | P | Open Settings at AI. Check keys or change the local provider and task choices. |
| Narration Settings… | V | Open Narration for the selected project’s source. Confirm **Video source** before changing the voice. |
| Show Processing History | H | In an editor, reveal the Inspector, expand AI Processing and focus its disclosure control. |

Select a transcript or description row in Edit mode before opening history for that segment. On Summary, inspect the saved version. On Overview, review multiple stages. The menu and shortcuts use the same actions. They do not run requests or change providers by themselves.

Open **Settings** with Command-Comma or Ctrl-Comma. In **AI**, each picker exposes its choices in a keyboard-accessible menu. The same state drives the picker, icons, checkmarks and disabled choices. The OpenAI key actions share verification, browser and confirmation handlers with their context menu. Deleting the key affects only that connection. Escape cancels deletion. A model picker shows compatible choices for its task. The AI Processing default and five overrides never apply to a YouTube analysis command.

Show both providers in the picker and its context menu. A missing, changed or unverified key disables that provider, including its voice and eligible older-result assignment choices. Preserve the checkmark on a saved choice. **Use default** follows the effective provider for that task. Verify that keyboard selection and direct actions cannot bypass a disabled item. Filter menus and **Show Processing History** remain usable without either key.

In **Narration** use Video source to switch between Local video and YouTube video. The source, speech engine, model and voice controls share choices with their menus. Play Sample and Stop Sample must follow the actual preview state. YouTube allows OpenAI for finished narration text.

The **Inspector** reports source and saved history. Provider selection stays in Settings. Assignment actions for an eligible earlier version correct the saved label only. **View** segment filters expose Text provider and, for descriptions, Narration provider. The AD Transcript row menu checks the task of the clicked row, including during mixed-provider sessions. Bulk actions, menus and their shortcuts share the same availability and confirmations. All Projects > View > Filter Projects by AI Provider combines contributors to saved analysis across languages and versions. Narration alone does not make a project match an analysis provider.

The combined menu and UI checks verify the picker menu contracts, status layout and selected history. The packaged Windows smoke uses real native controls. The Mac accessibility check exercises context menu names, checkmarks, secure input, scrolling and appearance. See [AI provider checks](AI_PROVIDERS.md).

### Large local videos

**Use OpenAI** at import selects the provider only. The **Video analysis provider** picker under **Open Project Settings… → AI Processing** offers **Use default (Gemini)** or **Use default (OpenAI)**, **Gemini** and **OpenAI** with checked, key-aware context choices for local videos. YouTube displays Gemini as text with no change command. When a Gemini request needs a smaller copy, the prompt offers **Create Smaller AI Copy**, **Use OpenAI Instead** and **Cancel**. Native buttons and icon-bearing context actions use the same guards. Use Tab and Space or the native context menu. Escape cancels.

### Provider labels and keyless imports

Mac and Windows show a sparkle for Gemini and concentric circles for OpenAI beside the provider name. The default choice names the inherited provider in the picker and checked context menu. Analysis provider is read-only in the inspector and separate from Created with. YouTube creation and manual imports remain available without Gemini. AI generation, regeneration and re-analysis require Gemini from buttons, keyboard commands and menus. Finished-text narration follows its own voice setting.

## OpenAI quality for local video

On Mac and Windows, the Quality picker and its checked menu select Lower cost, Balanced, Higher quality or Custom. Only Custom places the six model rows, Reasoning and Output detail in the form, keyboard order, accessibility tree and context menus. Switching back to a preset leaves focus on Quality and applies its full configuration. The voice picker stays in Narration.

Gemini model pickers and their context menus include key-listed models with verified task capabilities. Keep Flash and Flash-Lite grouped, narration separate, and the saved choice visible if it needs replacement. Both desktop apps use the same checks.

## Gemini Advanced and file actions

Settings → AI → Advanced offers **Video processing** (Agentic or Static) and **Use latest available models**. Each has a matching context menu with the same key and catalog checks. The first edits video sampling. Only the second deliberately replaces eligible Gemini selections. API version is read-only and has no editing commands.

**Prepare Video for Analysis**, **Refresh Status** and **Read Frame Text** share the button action and provider guards in their context menus. Gemini file actions are scoped to eligible local projects. Frame reading follows the on-screen text task. Use the native context menu on the corresponding control. No new global shortcut is assigned.

The Settings language pickers have matching checked context menus. A new local-project language uses the effective generation providers, a new YouTube-project language uses Gemini, and the Project Language picker in AI Processing also includes the current language. Its checked context menu selects the language directly. Edit Result Languages in Saved Results has the same toggle in its context menu. View → Project Language continues to select among saved languages.

In Settings → Projects, the empty card’s Open Project menu and its context menu list project names from All Projects. Selecting a project uses the guarded gallery open action. Show All Projects appears when the library list is empty.

### Edit an Audio Description segment

The row’s right-click menu groups Delete Segment… and Delete Segment Audio… under the trash-icon Delete submenu. Delete Segment Audio… uses the muted-speaker icon and keeps its existing availability and confirmation. Transcript rows have a direct Delete Segment… command. In the single-description editor, the waveform button and its context-menu action share the same Synthesize Audio or Resynthesize Audio label, validation and availability. Both use the existing per-segment narration command.

OpenAI Speech rate, Pitch and Speech volume each use a native slider and a checked percentage context menu. Availability follows the OpenAI settings controls. The chosen value applies only to the current narration source profile.

Restore Defaults sits beside Play Sample for the current narration provider and for the independent Summary voice. The button and its context menu share an action and refresh icon. The action applies to the current source and stops any active sample.
