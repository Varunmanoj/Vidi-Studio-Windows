import unittest
import xml.etree.ElementTree as ET
from pathlib import Path


class TestFileExplorerActivation(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.root = Path(__file__).resolve().parents[1]
        cls.repo_root = cls.root.parent if cls.root.name == "Vidi-Studio-Windows" else cls.root
        cls.manifest_path = cls.root / "Vidi Studio Windows" / "Package.appxmanifest"
        cls.app_xaml_cs_path = cls.root / "Vidi Studio Windows" / "App.xaml.cs"
        cls.main_window_cs_path = cls.root / "Vidi Studio Windows" / "MainWindow.xaml.cs"
        cls.main_window_commands_cs_path = cls.root / "Vidi Studio Windows" / "MainWindow.Commands.cs"
        cls.view_model_cs_path = cls.root / "Vidi Studio Windows" / "ViewModels" / "StudioViewModel.cs"
        cls.shell_integration_cs_path = cls.root / "Vidi Studio Windows" / "Services" / "ShellIntegration.cs"

        # macOS paths
        cls.mac_root = cls.repo_root / "VidiStudio Mac"
        cls.mac_share_vc_path = cls.mac_root / "VidiStudioShareExtension" / "ShareViewController.swift"
        cls.mac_content_view_path = cls.mac_root / "VidiStudio" / "ContentView.swift"

    def test_app_display_name_is_vidi_studio_without_windows(self):
        manifest_text = self.manifest_path.read_text(encoding="utf-8")
        self.assertNotIn("Vidi Studio Windows", manifest_text, "Manifest should not name the app 'Vidi Studio Windows'")

        tree = ET.parse(self.manifest_path)
        root = tree.getroot()
        ns = {
            "p": "http://schemas.microsoft.com/appx/manifest/foundation/windows10",
            "uap": "http://schemas.microsoft.com/appx/manifest/uap/windows10",
        }
        props_display_name = root.find(".//p:Properties/p:DisplayName", ns)
        self.assertIsNotNone(props_display_name)
        self.assertEqual(props_display_name.text, "Vidi Studio")

        visual_elements = root.find(".//uap:VisualElements", ns)
        self.assertIsNotNone(visual_elements)
        self.assertEqual(visual_elements.attrib.get("DisplayName"), "Vidi Studio")
        self.assertEqual(visual_elements.attrib.get("Description"), "Vidi Studio")

    def test_appxmanifest_declares_file_type_association_and_verbs(self):
        self.assertTrue(self.manifest_path.is_file(), "Package.appxmanifest must exist")
        tree = ET.parse(self.manifest_path)
        root = tree.getroot()

        # Check namespaces
        namespaces = dict([node for _, node in ET.iterparse(str(self.manifest_path), events=['start-ns'])])
        self.assertIn("uap2", namespaces)
        self.assertEqual(namespaces["uap2"], "http://schemas.microsoft.com/appx/manifest/uap/windows10/2")
        self.assertIn("uap3", namespaces)
        self.assertEqual(namespaces["uap3"], "http://schemas.microsoft.com/appx/manifest/uap/windows10/3")
        self.assertIn("com", namespaces)
        self.assertEqual(namespaces["com"], "http://schemas.microsoft.com/appx/manifest/com/windows10")
        self.assertIn("desktop4", namespaces)
        self.assertEqual(namespaces["desktop4"], "http://schemas.microsoft.com/appx/manifest/desktop/windows10/4")
        self.assertIn("desktop5", namespaces)
        self.assertEqual(namespaces["desktop5"], "http://schemas.microsoft.com/appx/manifest/desktop/windows10/5")

        # Check extensions
        ns = {
            "p": "http://schemas.microsoft.com/appx/manifest/foundation/windows10",
            "uap": "http://schemas.microsoft.com/appx/manifest/uap/windows10",
            "uap2": "http://schemas.microsoft.com/appx/manifest/uap/windows10/2",
            "uap3": "http://schemas.microsoft.com/appx/manifest/uap/windows10/3",
            "com": "http://schemas.microsoft.com/appx/manifest/com/windows10",
            "desktop4": "http://schemas.microsoft.com/appx/manifest/desktop/windows10/4",
            "desktop5": "http://schemas.microsoft.com/appx/manifest/desktop/windows10/5",
            "desktop6": "http://schemas.microsoft.com/appx/manifest/desktop/windows10/6",
            "rescap": "http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities",
        }

        extensions = root.findall(".//uap:Extension", ns) + root.findall(".//uap3:Extension", ns) + root.findall(".//desktop4:Extension", ns) + root.findall(".//com:Extension", ns)
        categories = [ext.attrib.get("Category") for ext in extensions]
        self.assertIn("windows.fileTypeAssociation", categories)
        self.assertIn("windows.shareTarget", categories)
        self.assertIn("windows.protocol", categories)
        self.assertIn("windows.comServer", categories)
        self.assertIn("windows.fileExplorerContextMenus", categories)

        fta = root.find(".//uap3:Extension[@Category='windows.fileTypeAssociation']/uap3:FileTypeAssociation", ns)
        if fta is None:
            fta = root.find(".//uap:Extension[@Category='windows.fileTypeAssociation']/uap:FileTypeAssociation", ns)
        self.assertIsNotNone(fta, "FileTypeAssociation must be declared")
        self.assertEqual(fta.attrib.get("Name"), "video")

        supported_types = [ft.text for ft in fta.findall("uap:SupportedFileTypes/uap:FileType", ns)]
        expected_types = [".mp4", ".mov", ".m4v", ".mkv", ".avi", ".webm", ".wmv"]
        for ext in expected_types:
            self.assertIn(ext, supported_types, f"Extension {ext} must be in SupportedFileTypes")

        # Check verb definition
        verb = fta.find("uap2:SupportedVerbs/uap3:Verb", ns)
        self.assertIsNotNone(verb, "Verb must be declared under uap2:SupportedVerbs")
        self.assertEqual(verb.attrib.get("Id"), "DescribeWithVidiStudio")
        self.assertIn('--video "%1"', verb.attrib.get("Parameters", ""))
        self.assertEqual(verb.text, "Describe with Vidi Studio")

        # The development installer retains explicit access for its legacy Explorer commands.
        reg_virt = root.find(".//desktop6:RegistryWriteVirtualization", ns)
        self.assertIsNotNone(reg_virt)
        self.assertEqual(reg_virt.text, "disabled")
        unvirt = root.find(".//rescap:Capability[@Name='unvirtualizedResources']", ns)
        self.assertIsNotNone(unvirt)

        fs_virt = root.find(".//desktop6:FileSystemWriteVirtualization", ns)
        self.assertIsNotNone(fs_virt)
        self.assertEqual(fs_virt.text, "disabled")

        # Check protocol definition
        protocol = root.find(".//uap:Extension[@Category='windows.protocol']/uap:Protocol", ns)
        self.assertIsNotNone(protocol, "Protocol must be declared")
        self.assertEqual(protocol.attrib.get("Name"), "vidistudio")

    def test_modern_context_menu_uses_native_iexplorercommand(self):
        root = ET.parse(self.manifest_path).getroot()
        ns = {
            "com": "http://schemas.microsoft.com/appx/manifest/com/windows10",
            "desktop4": "http://schemas.microsoft.com/appx/manifest/desktop/windows10/4",
            "desktop5": "http://schemas.microsoft.com/appx/manifest/desktop/windows10/5",
        }
        com_class = root.find(".//com:Extension[@Category='windows.comServer']//com:Class", ns)
        self.assertIsNotNone(com_class)
        self.assertEqual(com_class.attrib.get("Path"), "VidiStudio.ShellExtension.dll")
        self.assertEqual(com_class.attrib.get("ThreadingModel"), "STA")

        verb = root.find(".//desktop4:Extension[@Category='windows.fileExplorerContextMenus']//desktop5:Verb", ns)
        self.assertIsNotNone(verb)
        self.assertEqual(verb.attrib.get("Id"), "DescribeWithVidiStudioModern")
        self.assertEqual(verb.attrib.get("Clsid"), com_class.attrib.get("Id"))

        item_type = root.find(".//desktop4:Extension[@Category='windows.fileExplorerContextMenus']//desktop5:ItemType", ns)
        self.assertIsNotNone(item_type)
        self.assertEqual(item_type.attrib.get("Type"), "*")

        extension_root = self.root / "ShellExtension"
        self.assertTrue((extension_root / "VidiStudio.ShellExtension.vcxproj").is_file())
        source = (extension_root / "VidiStudio.ShellExtension.cpp").read_text(encoding="utf-8")
        for expected in ("IExplorerCommand", "GetTitle", "GetState", "Invoke", "ActivateApplication", "--video", "Describe with Vidi Studio"):
            self.assertIn(expected, source)
        project = (self.root / "Vidi Studio Windows" / "Vidi Studio Windows.csproj").read_text(encoding="utf-8")
        self.assertIn(r"..\ShellExtension\VidiStudio.ShellExtension.vcxproj", project)
        self.assertIn("VidiStudio.ShellExtension.dll", project)
        self.assertIn("BuildOptionalShellExtension", project)
        vcxproj = (extension_root / "VidiStudio.ShellExtension.vcxproj").read_text(encoding="utf-8")
        self.assertIn("$(DefaultPlatformToolset)", vcxproj)
        self.assertNotIn("<PlatformToolset>v143</PlatformToolset>", vcxproj)
        exports = (extension_root / "VidiStudio.ShellExtension.def").read_text(encoding="utf-8")
        self.assertIn("DllGetClassObject", exports)
        self.assertIn("DllCanUnloadNow", exports)
        self.assertIn("ModuleDefinitionFile", vcxproj)
        build_script = (self.root / "script" / "build-windows.ps1").read_text(encoding="utf-8")
        self.assertIn("VCTargetsPath", build_script)
        self.assertIn("DefaultPlatformToolset", (self.root / "README.md").read_text(encoding="utf-8"))

        views = self.root / "Vidi Studio Windows" / "Views"
        settings = (views / "SettingsDialog.Compact.cs").read_text(encoding="utf-8")
        self.assertIn("Repair legacy File Explorer context menu", settings)
        self.assertIn("tools.Children.Add(repair)", settings)
        self.assertIn("UpdateAdvancedControlsVisibility", settings)
        self.assertIn("DeveloperModeEnabled", (views / "SettingsDialog.cs").read_text(encoding="utf-8"))

    def test_release_target_and_shared_speech_runtime_do_not_depend_on_build_machine(self):
        script = (self.root / "script" / "build-windows.ps1").read_text()
        self.assertIn("$targetRuntime = 'win-' + $Platform.ToLowerInvariant()", script)
        build = next(line for line in script.splitlines() if line.startswith("& $msbuild "))
        for arg in ("/restore", "/p:Platform=$Platform", "/p:RuntimeIdentifier=$targetRuntime"):
            self.assertIn(arg, build)
        project = ET.parse(self.root / "Vidi Studio Windows" / "Vidi Studio Windows.csproj")
        hosts = project.findall(".//SpeechHostDotnet")
        self.assertIn(r"$(ProgramW6432)\dotnet\sdk", hosts[0].attrib["Condition"])
        self.assertEqual(hosts[-1].text, "dotnet")
        speech = ET.parse(self.root / "SpeechHost" / "SpeechHost.csproj")
        ready = speech.find(".//PublishReadyToRun")
        self.assertEqual(ready.text.lower(), "true")
        for platform in ("ARM64", "x64"):
            self.assertIn(platform, ready.attrib["Condition"])

    def test_store_build_uses_manifest_registration_and_default_write_virtualization(self):
        project = (self.root / "Vidi Studio Windows" / "Vidi Studio Windows.csproj").read_text()
        build_script = (self.root / "script" / "build-windows.ps1").read_text()
        manifest_script = (self.root / "script" / "set-store-manifest.ps1").read_text()
        startup = self.app_xaml_cs_path.read_text()
        shell = self.shell_integration_cs_path.read_text()
        self.assertIn("VIDISTUDIO_STORE_RELEASE", project)
        self.assertIn("'/p:VidiStoreRelease=true'", build_script)
        for entry in ("unvirtualizedResources", "RegistryWriteVirtualization", "FileSystemWriteVirtualization"):
            self.assertIn(entry, manifest_script)
            self.assertIn(entry, build_script)
        self.assertIn("RemoveChild", manifest_script)
        self.assertIn("#if VIDISTUDIO_STORE_RELEASE\n    internal static bool UsesLocalIntegrations => false;", startup)
        self.assertEqual(shell.count("!App.UsesLocalIntegrations || !OperatingSystem.IsWindows()"), 4)

    def test_app_handles_file_and_command_line_activation(self):
        source = self.app_xaml_cs_path.read_text(encoding="utf-8")
        self.assertIn("ExtendedActivationKind.File", source)
        self.assertIn("ExtendedActivationKind.CommandLineLaunch", source)
        self.assertIn("ExtendedActivationKind.Protocol", source)
        self.assertIn("ParseActivationTarget", source)
        self.assertIn("ParseTokens", source)
        self.assertIn("SplitCommandLine", source)
        self.assertIn("ParseProtocolUri", source)
        self.assertIn("OpenVideoFileAsync", source)
        self.assertIn("OpenYouTubeUrlAsync", source)
        self.assertIn("RedirectActivationToAsync", source)

    def test_main_window_has_open_video_and_foreground_helpers(self):
        source = self.main_window_cs_path.read_text(encoding="utf-8")
        self.assertIn("public async Task OpenVideoFileAsync(string videoPath)", source)
        self.assertIn("public async Task OpenYouTubeUrlAsync(string url)", source)
        self.assertIn("public void BringToForeground(bool restoreMinimized = true)", source)
        self.assertIn("ExistingProjectForVideo", source)
        self.assertIn("ExistingProjectForYouTube", source)
        self.assertIn("import-video", source)
        self.assertIn("import-youtube", source)
        # Project creation should be permitted without an API key
        self.assertNotIn("!Model.HasApiKey", source.split("OpenVideoFileAsync")[1].split("ExistingProjectForVideo")[0])
        self.assertIn("ShellIntegration.UpdateContextMenuState", source)

    def test_viewmodel_has_existing_project_matchers(self):
        source = self.view_model_cs_path.read_text(encoding="utf-8")
        self.assertIn("public StudioProject? ExistingProjectForVideo(string filePath)", source)
        self.assertIn("public StudioProject? ExistingProjectForYouTube(string rawUrl)", source)

    def test_shell_integration_service_implements_registry_context_menu_and_unrestricted_explorer(self):
        source = self.shell_integration_cs_path.read_text(encoding="utf-8")
        self.assertIn("public static class ShellIntegration", source)
        self.assertIn("public static void RegisterContextMenu(string? exePath = null)", source)
        self.assertIn("public static void UnregisterContextMenu()", source)
        self.assertIn("public static bool IsContextMenuRegistered()", source)
        self.assertIn("public static void UpdateContextMenuState", source)
        self.assertIn(r"Software\Classes\SystemFileAssociations\video\shell", source)
        self.assertIn("DescribeWithVidiStudio", source)
        self.assertIn("Describe with Vidi Studio", source)
        self.assertIn("SHChangeNotify", source)
        self.assertIn("AppliesTo", source)
        self.assertIn("VidiStudio.Video", source)
        self.assertIn("--video", source)
        self.assertIn('DeleteValue("LegacyDisable"', source)

    def test_powershell_registration_script_exists_and_implements_describe_menu(self):
        script_path = self.root / "script" / "register-context-menu.ps1"
        self.assertTrue(script_path.is_file(), "register-context-menu.ps1 must exist in script/")
        source = script_path.read_text(encoding="utf-8")
        self.assertIn("DescribeWithVidiStudio", source)
        self.assertIn("Describe with Vidi Studio", source)
        self.assertIn("SHChangeNotify", source)
        self.assertIn("AppliesTo", source)
        self.assertIn("VidiStudio.Video", source)
        self.assertIn("OpenWithProgids", source)
        self.assertIn("OpenWithList", source)
        self.assertIn("$Unregister", source)

    def test_in_app_context_menu_and_ai_gating(self):
        source = self.main_window_commands_cs_path.read_text(encoding="utf-8")
        menus = (self.root / 'Vidi Studio Windows/MainWindow.Menus.cs').read_text(encoding='utf-8')
        self.assertIn('Command("new-project"), Command("new-youtube-project")', menus)
        self.assertIn('if (id is "new-project" or "new-youtube-project") return true;', menus)
        self.assertIn('if (!Model.Idle) return false;', menus)
        # Check the gallery project (which can differ from the editor) and
        # permit offline export even when no analysis key has been entered.
        start = source.index('private bool CanRunProjectContextCommand(')
        policy = source[start:source.index('    }', start)]
        self.assertIn('usable = !project.IntegrityPlaceholder', policy)
        self.assertIn('if (!usable) return false;', policy)
        self.assertIn('OnlineRequirements.Services(id, project, Model.Settings)', policy)
        self.assertIn('"analyze" or "transcribe" or "generate-summary" => !project.RequiresLocalYouTubePlayback && Model.CanUseAIForProject(project, id)', policy)
        self.assertIn('"generate-ad-cues" => !project.RequiresLocalYouTubePlayback && Model.CanUseAIForProject(project, id)', policy)
        self.assertIn('if (id is "delete-project" or "trash-project") return CanDeleteProjectVideo(project);', policy)
        self.assertNotIn('Model.CanUseAI &&', policy)
        self.assertIn('if (!CanRunProjectContextCommand(id, project, editorBrowser)) return;', source)
        self.assertIn('await RenameProjectAsync(project)', source)
        self.assertIn('Export_Click(this, new RoutedEventArgs())', source)
        self.assertIn('"segment-one-synthesize" => Model.CanNarrate', menus)
        self.assertIn('"segment-one-rewrite" => Model.CanUseTextAI', menus)
        self.assertIn('case "segment-one-reanalyze":', source)
        self.assertIn('await Model.RunAsync("reanalyze-transcript-segment", new[] { "--input", path })', source)

    def test_redirected_browser_link_is_copied_before_ui_dispatch(self):
        source = self.app_xaml_cs_path.read_text(encoding="utf-8")
        handler = source.split("mainInstance.Activated +=", 1)[1]
        before_dispatch, queued = handler.split("dispatcher.TryEnqueue", 1)
        self.assertIn("ReadActivation(redirectedArgs, null)", before_dispatch)
        self.assertNotIn("redirectedArgs", queued.split("});", 1)[0])
        self.assertIn("HandleIncomingActivationAsync(target, request)", queued)

    def test_startup_logs_launch_milestones_for_silent_failures(self):
        source = self.app_xaml_cs_path.read_text(encoding="utf-8")
        self.assertIn("LogStartup", source)
        # Logging opens Settings. A packaged smoke activation must select its
        # own config and credential namespace before any startup log access.
        self.assertLess(source.index('VIDISTUDIO_UI_SMOKE_DIALOGS_ONLY'), source.index('LogStartup($"OnLaunched'))
        self.assertIn('LogStartup("Launch completed.")', source)
        self.assertIn("OnLaunched", source)
        self.assertIn("Main window created.", source)
        self.assertIn("Startup failed: ", source)
        self.assertIn("diagnostics.log", (self.root / "Vidi Studio Windows" / "Services" / "EngineClient.cs").read_text(encoding="utf-8"))

    def test_macos_share_extension_and_content_view_allow_project_creation_without_api_key(self):
        if self.mac_share_vc_path.is_file():
            share_src = self.mac_share_vc_path.read_text(encoding="utf-8")
            self.assertNotIn("apiKeyRequired", share_src)

        if self.mac_content_view_path.is_file():
            content_src = self.mac_content_view_path.read_text(encoding="utf-8")
            self.assertNotIn("guard studio.hasValidApiKey else", content_src)


if __name__ == "__main__":
    unittest.main()

