# Gemini and OpenAI in VidiStudio

This guide covers the Mac and Windows desktop apps. The [Help chapter](https://vidistudio.varunmanojkumar.in/docs#docs-18-ai-provider-routing) ships with the matching website update. This branch alone does not change installed Help on other devices.

## Keep using an earlier project

1. Keep the whole project folder together, including its media, narration and saved results. Before updating, make a backup if the project is important. A Microsoft Store installation uses the same portable project format.
2. In **All Projects**, open the original project. If your library moved, choose the folder containing the project folders in **Settings → Storage**. Do not reimport the video or generate new results to make the earlier ones visible.
3. Choose the viewing language and the desired saved version. In **AI Processing**, read **Created with**. An earlier generated result missing its provider shows **Gemini (earlier version)**. VidiStudio preserves a saved model, provider, voice, project ID, language and source links. Retired models can still appear here.
4. In Edit mode select a transcript or description row. Check its words, timing and narration separately. Earlier versions might only identify the provider for the complete result. Imported and handwritten material and known voice engines keep their own sources. An empty project has no result to label. VidiStudio never uses today's model to fill a historical gap.
5. Play or export saved material. Opening earlier results needs no provider key. An edit carries the existing history into the saved project. **Assign Transcript Provider** or another assignment action corrects the label on an earlier version. It does not run a job or select a provider for later jobs.

## Connect providers and choose models

Every time you launch VidiStudio on Mac or Windows, it refreshes the model list in the background for each saved Gemini or OpenAI key. If you start offline, VidiStudio opens normally and shows connection status in the banner. When the connection returns, the banner clears once services are reachable. Each pending startup model check then runs for its saved key in the open app. While offline, AI analysis, generation, and regeneration commands for transcripts, summaries, and audio descriptions are disabled. They become available again when the selected provider can be reached and the project meets the action’s requirements. You can open projects and work while it runs. Opening Settings or another project does not repeat the check. In Narration settings, Gemini, OpenAI, Sarvam, and ElevenLabs remain visible while unavailable and cannot be selected until their service is reachable. A saved online voice stays selected. Generation and regeneration for a segment, a selection, missing or changed audio, or the full project are disabled until its service returns. Local speech engines stay selectable. Refreshing does not start analysis, switch your selected models or change saved results.

To check again while the app is running, open **Settings → AI** and choose **Check API Key & Reload Models** for that provider. Use this after a change in account access or an incomplete check. If a provider rejects your key, update the key before using that provider again.

From All Projects or the editor, open **Project → AI Processing**. Use **Command-Option-Shift** on Mac or **Ctrl-Alt-Shift** on Windows with the indicated letter.

| Command | Letter | Result |
| --- | --- | --- |
| AI Provider Settings… | P | Open Settings at AI. Check keys or change the local provider and task choices. |
| Narration Settings… | V | Open Narration for the selected project’s source. Confirm **Video source** before changing the voice. |
| Show Processing History | H | In an editor, reveal the Inspector, expand AI Processing and focus its disclosure control. |

Select a transcript or description row in Edit mode before opening history for that segment. On Summary, inspect the saved version. On Overview, review multiple stages. The menu and shortcuts use the same actions. They do not run requests or change providers by themselves.

1. On Mac press **Command-Comma**. On Windows press **Ctrl-Comma**. Choose **AI**. You can leave Gemini selected everywhere.
2. To use OpenAI, enter your existing [OpenAI project key](https://platform.openai.com/api-keys) in **Connect to OpenAI**. Choose **Check API Key & Reload Models**. For Gemini use **Connect to Gemini** and a Google AI Studio key. The green check beside each masked key has an accessible verification status. Changing the key clears the check. The trash button asks before removing a key.
3. Under **AI Processing**, choose **Default provider**. Pick **Use default** or a provider for each task. For example, keep Gemini as the default and select OpenAI for **Transcription**. If a task uses a different service from its input, the service can receive the input text. Connect both providers before a mixed run.
4. In **OpenAI · Local video**, select **Quality**. See **OpenAI quality presets for local video** below for the model and level choices.
5. To set a voice, open **Narration → Video source**. Choose **Local video** or **YouTube video**, then set **Speech engine**, **Model** and **Voice**. For example, choose **OpenAI Voices**, select an available Realtime model and choose Marin. Enter **Sample text** and choose **Play Sample**, then **Stop Sample**. Repeat for the other source. Summary read-aloud stays local.

## Compare Gemini model choices on Mac and Windows

1. Open **Settings → AI**. Under **AI Processing**, check **Default provider** first and then the five task choices. These preferences belong to this computer.
2. Under **Gemini · Local video** or **Gemini · YouTube video**, open the same task on each computer. The groups separate speech transcription, video, on-screen text, rewrites and narration. YouTube also has separate choices for imported audio. The popup and its context menu use the same labels.
3. Compare version numbers. **Gemini 3.8 Flash** and **Gemini 3.5 Flash-Lite** are examples of numbered choices. The menus omit rolling aliases such as **Gemini Pro Latest**. If an older setting uses an alias, choose a named model when you see **Choose a model**. Saved results keep their original attribution. Each list depends on the verified key, task compatibility and the provider’s catalog. Use **Check API Key & Reload Models** to retry a check.
4. To deliberately change all eligible Gemini model selections, expand **Advanced** and choose **Use latest available models**. The app selects the highest numeric version available for each task, including YouTube and narration. Ties use the model identifier in alphabetical order. Review the choices before generating because costs may change. This leaves provider defaults, OpenAI presets, saved projects and their recorded models intact.
5. **Advanced** also contains **API version** and **Video processing**. Read the current API version on the right and use the Video processing picker directly below it. API version is read-only. Choose **Agentic** for model-directed sampling or **Static** for fixed sampling. Use the context menus on the processing control and latest-model button for the same actions.

## Choose a project language

1. In **Settings → AI → AI Processing**, choose the default provider and any task overrides. Then choose **Default Language for New Local Projects**. The picker follows the providers selected for transcription, summaries, and audio descriptions. A mixed setup offers the languages shared by both providers.
2. Choose **Default Language for New YouTube Projects** separately. It uses the Gemini list. Until you set a separate YouTube default, it starts with your previous default language.
3. For a single project, open **Open Project Settings…**, check **Video analysis provider** under **AI Processing**, then choose **Edit Languages** under **Language and Saved Results**. Switch to another language or choose **Auto** to follow the source. The project’s current language remains selectable after a provider change, and saved content remains accessible in **View Project Language**.
4. If a saved global default falls outside the current local choices, new projects begin in **Auto**. Choose a supported language in Settings or pin the project to the provider you want. Imports and saved result labels still use the project’s language.

Vidi Studio uses a curated OpenAI list for named output choices. OpenAI’s model reference describes multilingual support without providing a complete output-language catalog. The curated list draws on public multilingual model examples and evaluations. Gemini keeps its documented text output list. [OpenAI models](https://developers.openai.com/api/docs/models), [OpenAI multilingual model examples](https://openai.com/index/hello-gpt-4o/), [Gemini text languages](https://docs.cloud.google.com/gemini/platform/models/google-models#language_support)

## OpenAI quality presets for local video

Under **Settings → AI → OpenAI · Local video → Quality**, choose **Lower cost**, **Balanced** (the default) or **Higher quality**. Each preset sets all six models and both levels automatically. Choose **Custom** to show the individual controls and their menus.

| Task or setting | Lower cost | Balanced | Higher quality |
|---|---|---|---|
| Speech transcription | GPT Transcribe | GPT Transcribe | GPT Transcribe |
| Transcript timing | GPT-6.3 Astra | GPT-6.3 Astra | GPT-6.3 Astra |
| Video summaries | GPT-6.3 Astra | GPT-6.3 Astra | GPT-6.3 Astra |
| Audio descriptions | GPT-6.3 Astra | GPT-6.3 Astra | GPT-6.3 Astra |
| On-screen text | GPT-6.1 Terra | GPT-6.2 Sol | GPT-6.3 Astra |
| Rewrites, translation and alignment | GPT-6.1 Terra | GPT-6.2 Sol | GPT-6.3 Astra |
| Reasoning | Low | Medium | High |
| Output detail | Low | Low | Medium |

**Reasoning** controls how much effort the model can spend working out an answer. Low favors speed. Medium balances speed with analysis. High gives the model more room to connect events across scenes or decide which visual details matter. It can take longer and use more billable tokens. You see the resulting text and timing in the project. The model’s private reasoning stays hidden.

**Output detail** guides how much the model writes. Low favors concise wording, Medium allows more context and High requests a fuller answer. For example, a summary might cover the main events at Low and include more about what led to each event at High. Longer answers can increase processing time and cost.

**Transcript** uses GPT Transcribe to recognize speech first. Both settings apply when GPT-6.3 Astra places the words on the timeline, identifies speakers and checks for missed speech. Even at High detail, the transcript should contain only spoken words.

**Audio descriptions** must still fit the pauses between lines of dialogue. A longer pause may allow a gesture or facial expression to be described. A brief pause may still get only a few words, even at High detail.

**Custom** starts with the current choices. Choose a compatible model for each task, then set Reasoning and Output detail independently to Low, Medium or High. For example, High reasoning with Low detail asks for careful analysis and concise wording. Each list shows models supported by the verified key for that task. Some tasks have one compatible model.

To refresh Gemini choices, open **Settings → AI → Connect to Gemini**. Choose **Check API Key & Plan** on the first check or **Check API Key & Reload Models** after verification. Open **Video summaries** or **Audio descriptions** under the Gemini local video or YouTube heading. The Flash and Flash-Lite groups appear when your key lists compatible models. For example, Gemini 3.6 Flash and Gemini 3.5 Flash-Lite can handle video. Flash-Lite TTS is for narration only. Changing a model affects future requests and leaves saved results and their model labels intact.

To refresh Custom choices, go to **Settings → AI → Connect to OpenAI** and choose **Check API Key & Reload Models**. VidiStudio compares the models available to your key with OpenAI’s public model cards. Newly documented video models appear under **Video summaries** and **Audio descriptions** when they support the required tools and structured results. **Transcript timing** also requires audio input. Models marked for retirement are excluded. The named presets keep the choices in the table.

VidiStudio checks the providers’ public documentation for newly listed models without sending keys or project content to the documentation sites. A new model may take time to appear if its capabilities are unpublished or it requires a different API. For Gemini, newly discovered models must have no announced shutdown date.

If the documentation is unavailable or changes format, you can still use the built-in models available to your key. VidiStudio rechecks newly discovered models before use. If it cannot confirm compatibility, reload the list and retry or choose another supported model.

**Applying a change** affects the next OpenAI generation or re-analysis. Choose Generate or Regenerate in the relevant tab to see a new result. Saved versions keep their original text and attribution. Choose the narration model and voice separately in Settings → Narration.

## When a provider is disabled

1. Open **Project → AI Processing → AI Provider Settings…**. Check the icon beside **Connect to Gemini** and **Connect to OpenAI**. Both names stay in the menus. Each needs its own verified key on this computer. A key for one service cannot enable the other.
2. If only one key is verified, set **Default provider** to that service. Check all five task rows. Choose **Use default** or a verified provider with a compatible model. An existing selection can stay checked and disabled after its key is removed. Verify the key again or change that row. VidiStudio never substitutes another service automatically.
3. To generate or regenerate a transcript, summary or audio description, check the provider for that task. Reanalyzing one segment uses the corresponding task setting. A full analysis requires all the providers used by its steps. YouTube analysis, including imported audio and text operations, requires Gemini.
4. Choose **Project → AI Processing → Narration Settings…** and check **Video source**. Gemini Voices and OpenAI Voices need their respective keys for new audio and voice samples. On YouTube, OpenAI Voices can read finished narration text. Apple Voices, Windows OneCore, SAPI 5 and installed Piper voices work without either key. Other online voice services use their own credentials.
5. With neither key available, you can still open, edit, play and export existing material. **Show Processing History** stays available in the editor. Provider filters describe saved work. To correct an earlier result's provider label, verify that provider first. This correction does not regenerate any content.

| Task | Local project | YouTube project |
| --- | --- | --- |
| Speech and timing | Transcription | Gemini |
| Summary | Video summaries | Gemini |
| Description text | Audio descriptions | Gemini |
| Read Frame Text | On-screen text | Gemini |
| Rewrite, translate or propose times | Rewrites, translation and alignment | Gemini |
| Read finished description text | Local video voice | YouTube video voice, including optional OpenAI Voices |

The original project type sets the boundary. Adding a local playback file or soundtrack to a YouTube project leaves its analysis on Gemini. The optional OpenAI speech path receives finished text and speech instructions only. Provider pickers and their keyboard-accessible menus are in Settings. The Inspector reports choices and history.

## Generate and check results

1. Choose **New Project…** for a file or **New YouTube Project…** for a supported link. For a large file, see **Local videos over 2 GB** below. Check **View Project Language** in the inspector. Review your provider and model in **Project → AI Processing → AI Provider Settings…**.
2. Use **Analyze Video…** and review the confirmation, or run the stages below one by one. **Processing with** shows the active task.
3. In **Transcript**, choose **Generate Transcript**. Verify the transcription source on YouTube. Check speakers and times around music, fast exchanges and overlapping speech. A silent video can have a completed, empty transcript.
4. In **Summary**, choose **Generate Summary**, select the appropriate transcript when prompted and check the result. In **Descriptions**, choose **Generate Audio Descriptions**. Review the input versions and check each cue against the dialogue.
5. On a description, choose **Synthesize This Segment** and **Play Narration**. Check the words, pronunciation and duration. Use **Rewrite to Fit** as needed and make the recording again. Choose **Generate All AD Audio** when ready. Check the playable recording count in Overview before [exporting](https://vidistudio.varunmanojkumar.in/docs#docs-8-exports). Disclose AI-generated voices to listeners.

## Read the inspector and Overview

1. Select a language and a saved version. Choose **Project → AI Processing → Show Processing History**. Read **Created with** for the selected version. A Settings change leaves these labels intact. **Processing with** identifies the current job.
2. In **Transcript**, read the text provider and **Transcript timing**. The two can use different models. **OpenAI · 5 segments** means five saved rows. If three use GPT Transcribe and two use GPT-6.3 Astra, the two model counts add up to five. A timing count of five refers to the same rows. Repeated attempts stay in segment history and do not increase the total.
3. In **Summary**, read the model for the saved summary, its history and any recorded source transcript. In **Descriptions**, check **Audio Descriptions**, **Description timing** and **Narration** separately. The voice can come from a different provider.
4. In **AD Transcript**, compare the **Transcript** and **Audio Descriptions** groups. In Edit mode, select one segment to read its text, timing and any narration steps. A source label identifies which transcript or summary informed the result.
5. In **Overview**, find **Saved processing by task**. It lists the active results in the viewing language and distinguishes missing narration from generated audio. The Overview inspector groups these results by task. Switch to a task tab to review an individual step.

Settings and the inspector show readable names such as **Gemini 3.5 Transcribe** and **GPT-6.3 Astra**. The original identifiers remain in settings and project history. A model that was never recorded stays unspecified.

## Change just one section

1. In a local project, choose the language and saved version. Set **Video analysis provider** to **Use default** in **Open Project Settings…** before testing individual task overrides. Note the current task choice. In **Settings → AI → AI Processing**, change only **Transcription** or **Audio descriptions**. Confirm the task selection in Settings and close the window.
2. Open the row, or choose **Project → Segments → Re-Analyze a Video Section** with **Command-Option-R** on Mac or **Ctrl-Alt-R** on Windows. Verify the start and end. Add a **Re-analysis hint** if useful. **Read Frame Text** has its own provider.
3. Choose **Re-Analyze This Segment**. Compare the new range and any adjusted neighbours with the previous saved result. Select each affected row in Edit mode. The author of the text, the timing provider and the voice can differ. Unchanged rows keep their earlier attribution. Regenerate audio for changed text.
4. In **View**, open **Filter Transcript…**, **Filter Descriptions…** or **Filter AD Transcript…** and choose **Text provider** or **Narration provider**. Choose **Clear Filter** when done. A project may match multiple providers in All Projects.
5. Restore the task choice or select **Use default**. This setting applies to subsequent jobs in other local projects on this computer.
6. For translation, choose **Copy and Translate**, select versions and a target language and enable **Translate Text**. Leaving it off makes a local copy. When importing untimed text, review the proposed times from **Auto-time with Gemini** or **Auto-time with OpenAI** before accepting.

## Troubleshooting and privacy

- If a model is missing, check that the correct key is verified and reload the list. Verify project permissions, model access, connectivity, billing and quota. Retry the affected step. A failed request does not silently switch providers. Preview and generation can incur charges.
- Keys stay in Keychain or Windows Credential Manager. Reconnect them on another computer. Never put them in a project folder, command, log, support message or screenshot. Local editing, media playback and installed voices can be used offline.
- OpenAI can receive task-specific local audio, requested frames, instructions and text. VidiStudio requests Responses with storage disabled. Review [OpenAI data controls](https://developers.openai.com/api/docs/guides/your-data/) and [pricing](https://developers.openai.com/api/docs/pricing/) for your project. Only send material you have permission to process.

## Regression checks for maintainers

Run the following checks in each desktop checkout with the sibling repository present, the platform's Python environment activated and FFmpeg and FFprobe available. Use temporary folders outside the user's library.

1. Run `python3 script/check_menu_icons.py`, `python3 script/check_menu_parity.py` and `python3 script/check_desktop_ui_parity.py`. Then run `python3 -m unittest tests.test_menu_parity tests.test_desktop_ui_parity tests.test_parity`. A missing sibling is a skipped check.
2. Include `tests` and `engine` on `PYTHONPATH`. Run `python3 -m unittest tests.test_provider_compatibility tests.test_processing_history tests.test_analysis_copy`. These checks cover source routing, disabled operations, model filtering, key handling, legacy labels, rollback, mixed histories and real media preparation. Set `VIDISTUDIO_TEST_ENGINE` to the packaged executable to exercise packaged CLI paths as well. Use `python` on Windows.
3. With release tags available locally, run `python3 script/check_legacy_projects.py --output <new-directory>` in each checkout. The old engines create real projects with manually entered results. Run `python3 script/check_legacy_projects.py --replay <directory> --engine <installed-engine>` for each set on both platforms. This checks opening, exporting, saving, undo and redo on copies. Keep the originals for comparison.
4. Pass project directories containing `project.json` as arguments to `python3 script/native_tests.py` on Mac and `python script/check_project_history.py` in the Windows checkout. Include earlier projects with actual saved AI results as well as the generated manual projects. Compare version counts, recorded labels, inherited Gemini labels, segment links and file integrity.
5. On the installed Mac build, open Settings and check both verified key indicators with VoiceOver. With Accessibility permission, compile `xcrun swiftc tests/provider_settings_ax.swift -o build/provider-settings-ax` and run `build/provider-settings-ax --matrix` on an unlocked desktop. Verify compact and ordinary widths and both appearances. Close Settings and run `build/provider-settings-ax --commands` from All Projects. Open one completed local OpenAI test project and run `build/provider-settings-ax --commands --editor` and `build/provider-settings-ax --tabs` to check both menu and shortcut activation, history focus and all five tabs. Use `--matrix --with-editor` to repeat the tab checks in light and dark mode at both widths.
6. On Windows use an installed Debug package. Run `script/test-windows-ui.ps1 -Platform ARM64 -AppDirectory <installed-directory> -RequirePackage -FrozenEngine -NativeProviders` separately with `-GallerySettingsOnly`, `-DialogsOnly` and `-ContextMenusOnly`. Substitute the installed architecture. For `-ProviderHistory <folder>`, supply the earlier generated projects in `mac` and `windows` subdirectories and a real short OpenAI project in `short` with transcript, summary, descriptions and at least one OpenAI-voiced cue. Use copies. The checks need no provider keys.
7. For a Store release, back up a library from the previous Store build. Record the package identity and app data locations. Update via the Store on that machine, then check discovery, playback, project language, earlier provider and model details, search, mixed re-analysis, undo, export and reopening after restart. Compare unchanged results and media with the backup. Local package registration and release-tag checks are separate from this Store upgrade test.

## Check what a project will use

1. In **Settings → AI → AI Processing**, choose a default. In each task menu, **Use default (Gemini)** or **Use default (OpenAI)** names the inherited provider. A sparkle marks Gemini and concentric circles mark OpenAI.
2. In **Open Project Settings… → AI Processing**, select **Use default** to follow the app. Any video tasks that use the other provider appear below the picker. Select a specific provider to apply it to all three video tasks.
3. In the inspector, check **Analysis provider** on each tab. This follows changes in Settings and Project Settings while the project is open. **Created with** reports saved work, even after a provider change.
4. In **Project Settings → Project and media details**, check the original file name or YouTube video ID and source URL. For local files, compare resolution, frame rate, video format and audio with **Inspector → Video Information**. The inspector also lists video bit rate, color, container and source size where available. An older project can show **Not available** for missing metadata.
5. For local tasks using Gemini, expand **Gemini Video Analysis Availability**. Choose **Prepare Video for Analysis** to upload the analysis file or **Refresh Status** to check an existing upload. **Read Frame Text** follows the on-screen text choice independently. The Gemini upload section and the commands to create or regenerate a smaller copy disappear when all three video tasks use OpenAI. Any existing smaller copy remains available for playback.
6. For a file at or below 2 GB, either provider can use the original without a size warning. For a larger file, follow **Local videos over 2 GB**. A separate **Preview Source** row appears if a smaller copy exists. It identifies playback only.

## Check the provider for a YouTube project

1. Choose **Open Project Settings…** for the YouTube project.
2. In **AI Processing**, read **Video analysis provider**. Gemini appears as text without a picker or change menu, even with a local playback file or imported audio. Voices for finished narration are separate.
3. Without a verified Gemini key you can still create the project and import your own transcript, summary, descriptions and narration audio. Use timed files or set times manually. Generate, Regenerate, automatic alignment and re-analysis require Gemini, including their menu commands. An OpenAI key alone cannot enable these actions.

## Choose a provider for one local project

1. Select the project and choose **Open Project Settings…**. In **AI Processing**, open **Video analysis provider**. The context menu offers the same choices.
2. Choose **Use default** to follow **Settings → AI → AI Processing**, including per-task choices. Projects without a saved preference use this option automatically. With no global preferences, the default is Gemini.
3. Choose **Gemini** or **OpenAI** to use that provider for this project's transcription, summary, audio descriptions and segment re-analysis. Verify the corresponding key under **Settings → AI** if a provider is disabled. The preference travels with the project. Keys stay on the computer.
4. Close Settings. Changing providers preserves existing results and their labels. It leaves other projects, text tools, narration and YouTube processing unchanged. Generate or regenerate only the results you want.

## Local videos over 2 GB

1. Select a local video over Gemini’s 2 GB limit. Choose **Use OpenAI** and then **Create Project**. Direct opening skips the second step. If every video task already uses verified OpenAI, the warning is skipped. The project keeps the original and selects OpenAI for video analysis. Creation makes no analysis requests.
2. To keep using Gemini at import, choose **Create Smaller AI Copy** or **Choose a Smaller Video**. Cancel leaves the project uncreated.
3. If you select Gemini later and the project needs a smaller copy, the warning appears when you generate, regenerate or re-analyze. Choose **Create Smaller AI Copy** to prepare a local copy and continue with Gemini. The original remains available for playback and export.
4. Alternatively, choose **Use OpenAI Instead** to save OpenAI for this project and continue the requested operation. Check the OpenAI key, selected models and connection if disabled. **Cancel** stops before changing providers or starting the request. Once a usable smaller copy exists, Gemini can reuse it.
5. Switch to OpenAI and generate a result. OpenAI reads frames and audio from the original, even if the smaller copy is selected for playback. If the original is missing, restore it before using OpenAI.
6. Switch back to Gemini. The saved smaller copy is still there. Mixed tasks follow the same rule per provider. Changing the preview never changes the analysis source.
