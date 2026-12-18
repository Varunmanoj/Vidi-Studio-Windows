using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Vidi_Studio_Windows.Models;
using Vidi_Studio_Windows.Services;

namespace Vidi_Studio_Windows.ViewModels;

internal enum LargeVideoAction { Cancel, CreateCopy, UseOpenAI }

/// <summary>Per-section processing state for the Transcript, Summary, and Audio Description sections.</summary>
public enum SectionProcessingState
{
    Idle,
    Queued,
    Processing
}


public sealed partial class StudioViewModel : INotifyPropertyChanged
{
    public SettingsStore Settings { get; } = new();
    public EngineClient Engine { get; }
    public ObservableCollection<StudioProject> Projects { get; } = new();
    public ObservableCollection<ExportSession> ExportSessions => ExportSession.Active;
    private readonly ProjectListVisibility projectListVisibility;
    private readonly HashSet<string> externalFolders = new(StringComparer.OrdinalIgnoreCase);
    // Projects are cached by folder so refreshed views, filtering, and the
    // integrity timer reuse the same instances instead of rebuilding every
    // card. Rebuilding the collection made the gallery flicker while idle.
    private readonly Dictionary<string, StudioProject> knownProjects = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ProjectStamp> projectStamps = new(StringComparer.OrdinalIgnoreCase);
    private string appliedSearch = "";
    private string appliedSource = "all";
    private readonly record struct ProjectStamp(bool FolderExists, long ManifestTicks);
    private StudioProject? project;
    public StudioProject? Project { get => project; set { project = value; Settings.YouTubeProject = value?.IsYouTube == true; Changed(); } }
    private bool busy;
    public bool Busy { get => busy; private set { busy = value; if (!value) { HasAnnouncedProcessing = false; generationAnnouncements.Reset(); } Changed(); Changed(nameof(Idle)); Changed(nameof(IsAnalyzing)); Changed(nameof(ProcessingStageTitle)); } }
    internal bool HasAnnouncedProcessing { get; set; }
    private bool announcesGenerationStages;
    private readonly GenerationProcessingAnnouncement generationAnnouncements = new();
    internal string? GenerationAnnouncementStage =>
        IsAnalyzing && announcesGenerationStages && ProcessingSection is { } section && processingPlan.Contains(section)
            ? section : null;
    internal string? TakeGenerationAnnouncement() => generationAnnouncements.Take(GenerationAnnouncementStage);
    public bool Idle => !Busy;
    public bool IsExporting { get; private set; }
    private string status = "Import a video or open an existing project to begin.";
    public string Status { get => status; private set { status = value; Changed(); } }
    /// <summary>Shows a message in the status bar, for example when live narration cannot speak.</summary>
    public double? AICopyProgress { get; private set; }
    public void ReportStatus(string message) => Status = message;
    public string? ContentTransferCommand { get; private set; }
    public (string ProjectId, string Provider, string Model)? ActiveAIProcessing { get; private set; }
    private double? contentTransferProgress;
    public double? ContentTransferProgress { get => contentTransferProgress; private set { contentTransferProgress = value; Changed(); } }
    private string? processingSection;
    public string? ProcessingSection
    {
        get => processingSection;
        private set { processingSection = value; Changed(); Changed(nameof(ProcessingStageTitle)); }
    }
    private string? videoPreparation;
    public string? VideoPreparation
    {
        get => videoPreparation;
        private set { videoPreparation = value; Changed(); Changed(nameof(ProcessingStageTitle)); }
    }
    private readonly List<string> processingPlan = new();
    public IReadOnlyList<string> ProcessingPlan => processingPlan;
    /// <summary>True while an analysis stage that belongs to a section is running.</summary>
    public bool IsAnalyzing => Busy && !IsExporting && processingPlan.Count > 0;
    public bool IsSynthesizingNarration { get; private set; }
    public string? NarratingSegmentId { get; private set; }
    public int? NarratingSegmentIndex { get; private set; }
    public int NarratingTotalCount { get; private set; }
    private readonly HashSet<string> narratingQueueIds = new(StringComparer.Ordinal);
    public IReadOnlyCollection<string> NarratingQueueIds => narratingQueueIds;
    public string ActiveNarrationStatusText => NarratingSegmentIndex is { } idx && NarratingTotalCount > 0
        ? $"Generating audio for AD segment {idx} of {NarratingTotalCount}…"
        : "Generating narration audio…";
    /// <summary>Short, user-facing stage label for the status bar; the Files API upload step takes precedence.</summary>
    public string ProcessingStageTitle
    {
        get
        {
            if (ContentTransferCommand == "translate-results") return "Translating content";
            if (ContentTransferCommand == "copy-results") return "Copying content";
            if (ContentTransferCommand == "attach-youtube-playback") return "Copying local playback video";
            if (videoPreparation == "uploading") return "Uploading video";
            if (videoPreparation == "processing") return "Preparing video";
            if (IsSynthesizingNarration) return ActiveNarrationStatusText;
            return processingSection switch
            {
                "transcript" => "Generating transcript",
                "summary" => "Generating summary",
                "descriptions" => "Generating audio descriptions",
                _ => processingPlan.Count > 0 ? "Processing" : "Processing project"
            };
        }
    }
    private void ApplyNarrationStateToProject()
    {
        if (Project is not { } p) return;
        for (var i = 0; i < p.Cues.Count; i++)
        {
            var cue = p.Cues[i];
            cue.AdNumber = i + 1;
            cue.IsNarrating = IsSynthesizingNarration && NarratingSegmentId == cue.Id;
            cue.IsQueuedForNarration = IsSynthesizingNarration && NarratingSegmentId != cue.Id && narratingQueueIds.Contains(cue.Id);
        }
    }
    internal AiConnection ActiveAIConnection => OnlineRequirements.Connection(Settings.Get("aiProvider"), Settings.Get("vertexAuth"));
    private IEnumerable<AiConnection> ConfiguredAIConnections()
    {
        if (DeveloperKeyVerification.Accepts(Settings.Get("apiKey"))) yield return AiConnection.Developer;
    }
    private bool VertexProjectRestricted
    {
        get
        {
            var project = Settings.Get("vertexProject");
            return (project.Length == 0 && Settings.GetBool("vertexConnected")) || VertexProjectAvailability.Blocks(project);
        }
    }
    private bool DeveloperKeyRequired => ActiveAIConnection == AiConnection.Developer && !DeveloperKeyVerification.Accepts(Settings.Get("apiKey"));
    private IEnumerable<AiConnection> ReadyAIConnections() =>
        DeveloperKeyRequired ? Enumerable.Empty<AiConnection>() : ConfiguredAIConnections().Where(connection =>
            OnlineRequirements.Usable(connection, ActiveAIConnection, VertexProjectRestricted, AiIssueMessage != null));
    public bool HasApiKey => !DeveloperKeyRequired && ConfiguredAIConnections().Any();
    public bool IsApiKeyInvalid => !HasApiKey && Settings.DeveloperKeyInvalid;
    public string? AiIssueTitle { get; private set; }
    public string? AiIssueMessage { get; private set; }
    public string? AiIssueKind { get; private set; }
    public bool AiProcessingBlocked => (DeveloperKeyRequired || VertexProjectRestricted || AiIssueMessage != null) && !ReadyAIConnections().Any();
    public bool ConnectionFailure { get; private set; }
    public event Func<string, Task>? ConnectivityNotification;
    private async Task NotifyConnectivityAsync(string reason)
    {
        ConnectionFailure = true; Status = reason;
        if (ConnectivityNotification is { } notify) await notify(reason);
    }
    internal bool ShowsCloudStorageCommands => false;
    internal bool UsesSeparateGoogleCloud(StudioProject? project) => false;
    public bool CanNarrate => OnlineRequirements.NarrationAvailable(CurrentNarrationEngine(), ConnectivityService.Shared.Available) &&
        (CurrentNarrationEngine() switch {
        "openai" => ProviderRouting.Available(Settings.Data, "tts_audio", Settings.Speech) &&
            ProviderRouting.Choices(Settings.Data, "tts_audio").Contains(Settings.SpeechValue("openAISpeechModel")) &&
            ProviderRouting.Strings(Settings.Data["providerCatalog"]?["voices"]).Contains(Settings.SpeechValue("openAIVoice")),
        "gemini" => ReadyAIConnections().Any(connection => OnlineRequirements.Supports(connection, false, true)) &&
            ConnectivityService.Shared.Available(OnlineService.Gemini),
        "elevenlabs" => !string.IsNullOrWhiteSpace(Settings.Get("elevenlabsApiKey")) && Settings.Get("elevenlabsKeyStatus") != "invalid" && SettingsStore.GetString(Settings.Speech["elevenlabsSpeech"]?["voice"]).Length > 0 && ConnectivityService.Shared.Available(OnlineService.ElevenLabs),
        "sarvam" => !string.IsNullOrWhiteSpace(Settings.Get("sarvamApiKey")) && Settings.Get("sarvamKeyStatus") != "invalid" && ConnectivityService.Shared.Available(OnlineService.Sarvam),
        _ => true
    });
    internal bool ShowsGeminiVideoTools => Project is { } project && ProviderRouting.ShowsGeminiVideoTools(Settings.Data, project);
    internal bool CanUseGeminiFiles => ShowsGeminiVideoTools &&
        ConnectivityService.Shared.Available(OnlineService.Gemini) && ReadyAIConnections().Any();
    public bool CanUseTextAI => CanUseAIForProject(Project, "rewrite-cue");
    public bool CanUseAI => CanUseAIForProject(Project, "analyze");
    public bool CanUse(string command) => command is "prepare-analysis-video" or "check-video-availability"
        ? CanUseGeminiFiles : CanUseAIForProject(Project, command);
    internal bool CanUseAIForProject(StudioProject? project, string command = "analyze", IEnumerable<string>? extra = null)
    {
        if (project?.RequiresLocalYouTubePlayback == true && OnlineRequirements.PrivateYouTubeAnalysisCommand(command)) return false;
        var tasks = ProviderRouting.ForCommand(command, extra);
        if (project?.IsYouTube == true && tasks.Length > 0 && !DeveloperKeyVerification.Accepts(Settings.Get("apiKey"))) return false;
        return tasks.Length > 0 && tasks.All(task => ProviderRouting.OpenAI(Settings.Data, project, task)
            ? ProviderRouting.Available(Settings.Data, task)
            : ConnectivityService.Shared.Available(OnlineService.Gemini) && ReadyAIConnections().Any());
    }
    public string? OnlineReason(string command, IEnumerable<string>? extra = null) => OnlineRequirements.Services(command, Project, Settings, extra).Select(ConnectivityService.Shared.Reason).FirstOrDefault(s => s != null);
    public void RefreshConnectivity() { Changed(nameof(CanUseAI)); }
    public void ClearAiIssue()
    {
        if (AiIssueMessage == null) return;
        AiIssueTitle = null; AiIssueMessage = null; AiIssueKind = null;
        Changed(nameof(AiIssueTitle)); Changed(nameof(AiIssueMessage)); Changed(nameof(AiIssueKind));
        Changed(nameof(AiProcessingBlocked)); Changed(nameof(CanUseAI));
    }
    private void DetectAiIssue(string? detail, AiConnection connection)
    {
        if (AIServiceIssueDetector.Detect(detail, connection) is not { } issue) return;
        AiIssueTitle = issue.Title; AiIssueMessage = issue.Message; AiIssueKind = issue.Kind;
        Changed(nameof(AiIssueTitle)); Changed(nameof(AiIssueMessage)); Changed(nameof(AiIssueKind));
        Changed(nameof(AiProcessingBlocked)); Changed(nameof(CanUseAI));
    }
    public string ApiPlan => Settings.ApiPlan;
    private CancellationTokenSource? operation;
    private NarrationFailureReport? pendingNarrationFailures;
    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? ProjectReloaded;
    /// <summary>Raised after a narration run finished with one or more skipped descriptions.</summary>
    public event EventHandler<NarrationFailureReport>? NarrationFailures;
    public StudioViewModel() { Engine = new(Settings); projectListVisibility = new(Settings); LoadExternalFolders(); }
    private void LoadExternalFolders()
    {
        externalFolders.Clear();
        if (Settings.Data["projectLocations"] is not System.Text.Json.Nodes.JsonArray saved) return;
        foreach (var entry in saved)
        {
            var path = entry is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
            if (string.IsNullOrWhiteSpace(path)) continue;
            try { externalFolders.Add(ProjectFolderIdentity.Normalize(path)); } catch (ArgumentException) { }
        }
    }
    private void SaveExternalFolders()
    {
        Settings.Data["projectLocations"] = new System.Text.Json.Nodes.JsonArray(
            externalFolders.OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .Select(path => (System.Text.Json.Nodes.JsonNode?)System.Text.Json.Nodes.JsonValue.Create(path)).ToArray());
        Settings.Save();
    }
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));

    internal void NotifySettingsChanged()
    {
        Changed(nameof(HasApiKey));
        Changed(nameof(IsApiKeyInvalid));
        Changed(nameof(ApiPlan));
    }

    public string LanguageFilter { get; set; } = "all";
    public string AIProviderFilter { get; set; } = "all";
    public string ProjectSort { get; set; } = "opened";
    public IReadOnlyList<string> ProjectFilterAIProviders { get; private set; } = new[] { "all" };
    public IReadOnlyList<OutputLanguage> ProjectFilterLanguages { get; private set; } = Array.Empty<OutputLanguage>();
    public void Reload(string search = "", string source = "all")
    {
        Settings.Reload();
        LoadExternalFolders();
        projectListVisibility.Reload();
        Changed(nameof(HasApiKey));
        Changed(nameof(IsApiKeyInvalid));
        Changed(nameof(ApiPlan));
        var library = Settings.Get("libraryPath");
        // Browsing must not create directories or fail startup when a drive is unavailable.
        var libraryFolders = new List<string>();
        try { if (Directory.Exists(library)) libraryFolders.AddRange(Directory.EnumerateDirectories(library)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Status = "The project library is unavailable. Choose a project location in Settings → Storage."; }
        var knownCloudFolders = knownProjects.Where(entry => entry.Value.CloudVideo != null).Select(entry => entry.Key);
        var folders = ProjectFolderIdentity.DistinctFolders(libraryFolders.Concat(externalFolders).Concat(knownCloudFolders))
            .Where(folder => !projectListVisibility.IsRemoved(folder)).ToList();
        var currentFolders = new HashSet<string>(folders, StringComparer.OrdinalIgnoreCase);
        foreach (var stale in knownProjects.Keys.Where(folder => !currentFolders.Contains(folder)).ToList())
        {
            knownProjects.Remove(stale);
            projectStamps.Remove(stale);
        }
        var loaded = new List<StudioProject>();
        foreach (var folder in folders)
        {
            var knownFolder = externalFolders.Contains(folder);
            var stamp = StampFor(folder);
            if (knownProjects.TryGetValue(folder, out var cached) &&
                projectStamps.TryGetValue(folder, out var cachedStamp) && cachedStamp == stamp)
            {
                // Nothing changed on disk: keep the existing instance so the
                // grid and list rows (and their thumbnails) are not recreated.
                if (cached.Integrity == null)
                    cached.Integrity = ProjectIntegrityAuditor.Audit(cached.ToIntegrityManifest());
                loaded.Add(cached);
                continue;
            }
            var exists = stamp.FolderExists;
            var project = StudioProject.TryLoad(folder);
            if (project == null && cached?.CloudVideo != null)
            {
                project = cached;
                project.IntegrityPlaceholder = true;
            }
            else if (project == null && exists && ProjectIntegrityAuditor.FolderLooksLikeProject(folder))
                project = StudioProject.DamagedPlaceholder(folder);
            else if (project == null && !exists && knownFolder)
                project = StudioProject.DamagedPlaceholder(folder);
            if (project == null)
            {
                knownProjects.Remove(folder);
                projectStamps.Remove(folder);
                continue;
            }
            project.Integrity = ProjectIntegrityAuditor.Audit(project.ToIntegrityManifest());
            knownProjects[folder] = project;
            projectStamps[folder] = stamp;
            loaded.Add(project);
        }
        var languageOptions = OutputLanguage.ProjectFilterOptions(loaded);
        var languageOptionsChanged = !ProjectFilterLanguages.SequenceEqual(languageOptions);
        ProjectFilterLanguages = languageOptions;
        if (LanguageFilter != "all" && !languageOptions.Any(language => language.Id == LanguageFilter)) LanguageFilter = "all";
        var aiProviderOptions = SavedAIProcessing.ProjectFilterOptions(loaded);
        var aiProviderOptionsChanged = !ProjectFilterAIProviders.SequenceEqual(aiProviderOptions);
        ProjectFilterAIProviders = aiProviderOptions;
        if (!aiProviderOptions.Contains(AIProviderFilter)) AIProviderFilter = "all";
        var desired = loaded.Where(p =>
                p.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                && (source == "all" || (p.IsYouTube ? "youtube" : p.CloudVideo != null ? "cloud" : "local") == source)
                && p.MatchesLanguage(LanguageFilter) && p.MatchesAIProvider(AIProviderFilter))
            .ToList();
        ApplyProjectList(ProjectListSort.Apply(desired, ProjectSort, Settings.Data["projectLastOpened"] as System.Text.Json.Nodes.JsonObject).ToList());
        appliedSearch = search;
        appliedSource = source;
        if (languageOptionsChanged) Changed(nameof(ProjectFilterLanguages));
        if (aiProviderOptionsChanged) Changed(nameof(ProjectFilterAIProviders));
    }

    internal IReadOnlyList<StudioProject> ListedProjectsForOpening()
    {
        Reload(appliedSearch, appliedSource);
        return ProjectListSort.Apply(knownProjects.Values, "name", null).ToArray();
    }

    /// <summary>
    /// Reloads the gallery only when a project folder or manifest changed on
    /// disk. The periodic integrity check calls this so an idle gallery is
    /// never cleared and rebuilt.
    /// </summary>
    public bool ReloadIfProjectsChanged(string search = "", string source = "all")
    {
        Settings.Reload();
        LoadExternalFolders();
        projectListVisibility.Reload();
        if (!string.Equals(search, appliedSearch, StringComparison.Ordinal) ||
            !string.Equals(source, appliedSource, StringComparison.Ordinal))
        {
            Reload(search, source);
            return true;
        }
        var library = Settings.Get("libraryPath");
        var folders = ProjectFolderIdentity.DistinctFolders(Directory.Exists(library)
                ? Directory.EnumerateDirectories(library).Concat(externalFolders)
                : externalFolders)
            .Concat(knownProjects.Where(entry => entry.Value.CloudVideo != null).Select(entry => entry.Key))
            .Where(folder => !projectListVisibility.IsRemoved(folder)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var current = new HashSet<string>(folders, StringComparer.OrdinalIgnoreCase);
        if (knownProjects.Keys.Any(folder => !current.Contains(folder)))
        {
            Reload(search, source);
            return true;
        }
        foreach (var folder in folders)
        {
            if (knownProjects.ContainsKey(folder))
            {
                if (!projectStamps.TryGetValue(folder, out var cached) || cached != StampFor(folder))
                {
                    Reload(search, source);
                    return true;
                }
            }
            else if (externalFolders.Contains(folder) || File.Exists(Path.Combine(folder, "project.json")))
            {
                Reload(search, source);
                return true;
            }
        }
        return false;
    }

    private static ProjectStamp StampFor(string folder)
    {
        try
        {
            var exists = Directory.Exists(folder);
            var manifest = Path.Combine(folder, "project.json");
            var ticks = exists && File.Exists(manifest) ? File.GetLastWriteTimeUtc(manifest).Ticks : 0;
            return new ProjectStamp(exists, ticks);
        }
        catch (Exception)
        {
            return new ProjectStamp(false, 0);
        }
    }

    private void ApplyProjectList(IReadOnlyList<StudioProject> desired)
    {
        var unchanged = desired.Count == Projects.Count;
        for (var i = 0; unchanged && i < desired.Count; i++)
            unchanged = ReferenceEquals(Projects[i], desired[i]);
        if (unchanged) return;

        var wanted = new HashSet<StudioProject>(desired, ProjectReferenceComparer.Instance);
        for (var i = Projects.Count - 1; i >= 0; i--)
            if (!wanted.Contains(Projects[i])) Projects.RemoveAt(i);
        for (var i = 0; i < desired.Count; i++)
        {
            if (i < Projects.Count && ReferenceEquals(Projects[i], desired[i])) continue;
            var existing = -1;
            for (var j = i + 1; j < Projects.Count; j++)
                if (ReferenceEquals(Projects[j], desired[i])) { existing = j; break; }
            if (existing >= 0) Projects.Move(existing, i);
            else Projects.Insert(i, desired[i]);
        }
        while (Projects.Count > desired.Count) Projects.RemoveAt(Projects.Count - 1);
    }

    private sealed class ProjectReferenceComparer : IEqualityComparer<StudioProject>
    {
        public static readonly ProjectReferenceComparer Instance = new();
        public bool Equals(StudioProject? x, StudioProject? y) => ReferenceEquals(x, y);
        public int GetHashCode(StudioProject obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
    public void Open(string folder)
    {
        folder = ProjectFolderIdentity.Normalize(folder);
        Settings.Reload(); LoadExternalFolders();
        projectListVisibility.Reload();
        projectListVisibility.Restore(folder);
        if (externalFolders.Add(folder)) SaveExternalFolders();
        var loaded = StudioProject.TryLoad(folder);
        Project = loaded ?? StudioProject.DamagedPlaceholder(folder);
        if (loaded != null)
        {
            var history = Settings.Data["projectLastOpened"] as System.Text.Json.Nodes.JsonObject ?? new();
            history[folder] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
            if (history.Parent == null) Settings.Data["projectLastOpened"] = history;
            Settings.Save();
        }
        Project.Integrity = ProjectIntegrityAuditor.Audit(Project.ToIntegrityManifest());
        if (Idle) Status = Project.Integrity.IsHealthy ? "Ready" : Project.Integrity.Headline;
        Reload();
        if (knownProjects.TryGetValue(folder, out var listed) && listed.Id == Project.Id)
            listed.Integrity = Project.Integrity;
        ProjectReloaded?.Invoke(this, EventArgs.Empty);
    }
    /// <summary>Hides a project from the gallery without changing its files or an open editor.</summary>
    public void RemoveProjectFromList(StudioProject project)
    {
        if (!Idle) return;
        Settings.Reload();
        projectListVisibility.Reload();
        projectListVisibility.Remove(project.Folder);
        Reload(appliedSearch, appliedSource);
        Status = "Removed from list. The project files are unchanged. Use Open Project to add it again.";
    }
    /// <summary>Removes a project entry whose folder no longer exists.</summary>
    public void ForgetProject(StudioProject project)
    {
        LoadExternalFolders();
        if (externalFolders.Remove(project.Folder)) SaveExternalFolders();
        knownProjects.Remove(project.Folder);
        projectStamps.Remove(project.Folder);
        foreach (var entry in Projects.Where(item => string.Equals(item.Folder, project.Folder, StringComparison.OrdinalIgnoreCase)).ToArray())
            Projects.Remove(entry);
        if (Project != null && string.Equals(Project.Folder, project.Folder, StringComparison.OrdinalIgnoreCase))
            Project = null;
    }
    public void RefreshProjectIntegrity(bool includeGallery = false)
    {
        if (Project is { } current)
            current.Integrity = ProjectIntegrityAuditor.Audit(current.ToIntegrityManifest());
        if (!includeGallery) return;
        foreach (var project in Projects)
            project.Integrity = ProjectIntegrityAuditor.Audit(project.ToIntegrityManifest());
    }
    internal void RefreshListedProjectIntegrity(string folder)
    {
        if (knownProjects.TryGetValue(ProjectFolderIdentity.Normalize(folder), out var listed))
            listed.Integrity = ProjectIntegrityAuditor.Audit(listed.ToIntegrityManifest());
    }
    public StudioProject? ExistingProjectForVideo(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return null;
        var fileName = Path.GetFileName(filePath);
        if (string.IsNullOrEmpty(fileName)) return null;
        return Projects.FirstOrDefault(p =>
            !p.IsYouTube &&
            string.Equals(Path.GetFileName(p.Source), fileName, StringComparison.OrdinalIgnoreCase));
    }
    public StudioProject? ExistingProjectForYouTube(string rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl)) return null;
        var candidateId = SharedYouTubeLink.VideoId(rawUrl);
        return Projects.FirstOrDefault(p =>
        {
            if (!p.IsYouTube || string.IsNullOrWhiteSpace(p.YoutubeURL)) return false;
            if (candidateId != null)
            {
                var existingId = SharedYouTubeLink.VideoId(p.YoutubeURL);
                if (existingId != null) return string.Equals(candidateId, existingId, StringComparison.Ordinal);
            }
            return string.Equals(p.YoutubeURL.Trim(), rawUrl.Trim(), StringComparison.OrdinalIgnoreCase);
        });
    }

    public async Task<bool> DeleteProjectFolderAsync(StudioProject project)
    {
        if (Busy) return false;
        Busy = true;
        using var activity = DeletionActivity.Begin("Moving project to Recycle Bin…", project.Name);
        Status = "Moving project to Recycle Bin…";
        try
        {
            if (Directory.Exists(project.Folder)) await DeletionActivity.RecycleAsync(project.Folder);
            ForgetProject(project);
            Status = "Project removed";
            return true;
        }
        catch { Status = "Could not delete project"; throw; }
        finally { Busy = false; }
    }

    public void Cancel() => operation?.Cancel();
    public string CurrentNarrationEngine()
    {
        var mode = Settings.SpeechValue("ttsMode", "windows-core").Trim();
        if (string.IsNullOrEmpty(mode) || mode == "system") return "windows-core";
        return mode;
    }
    public string CurrentNarrationVoice()
    {
        var engine = CurrentNarrationEngine();
        if (engine == "elevenlabs") return SettingsStore.GetString(Settings.Speech["elevenlabsSpeech"]?["voiceName"],SettingsStore.GetString(Settings.Speech["elevenlabsSpeech"]?["voice"]));
        if (engine == "sarvam") return SarvamSpeech.Voice(Settings.Speech);
        if (engine == "openai") return Settings.SpeechValue("openAIVoice", "marin");
        if (engine == "gemini") return Views.GeminiVoices.Selected(Settings.Speech).Name;
        if (engine == "piper")
        {
            var pv = Settings.SpeechValue("piperVoice", Settings.SpeechValue("systemVoice")).Trim();
            return string.IsNullOrEmpty(pv) ? "Piper voice" : pv;
        }
        var sv = Settings.SpeechValue("systemVoice", "").Trim();
        return string.IsNullOrEmpty(sv) ? "System default" : sv;
    }
    public string CurrentNarrationVoiceLabel()
    {
        var voice = CurrentNarrationVoice();
        return CurrentNarrationEngine() == "openai" ? System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(voice) : voice;
    }
    public string CurrentNarrationSummary() =>
        NarrationVoiceFormatting.CombinedLabel(CurrentNarrationVoiceLabel(), CurrentNarrationEngine());

    /// <summary>Builds a detailed report of narration voice and engine usage across segments.</summary>
    public NarrationVoiceReport? NarrationVoiceUsageReport(StudioProject? sourceProject = null)
    {
        if ((sourceProject ?? Project) is not { } p) return null;
        var narratedEntries = new List<(int Index, Segment Cue, string Engine, string Voice, string Path)>();
        var importedEntries = new List<NarrationVoiceSegmentEntry>();
        for (var i = 0; i < p.Cues.Count; i++)
        {
            var cue = p.Cues[i];
            if (!cue.HasAudioFile || string.IsNullOrEmpty(cue.Audio)) continue;
            if (cue.AudioOrigin == "imported")
            {
                var source = string.IsNullOrWhiteSpace(cue.AudioSourceName) ? "Unknown source file" : cue.AudioSourceName;
                importedEntries.Add(new NarrationVoiceSegmentEntry
                {
                    Index = i + 1, Start = cue.Start, End = cue.End,
                    Duration = Math.Max(0, cue.End - cue.Start),
                    Engine = "imported", EngineDisplayName = "Imported audio",
                    Voice = source, VoiceDisplayName = source, AudioFile = cue.Audio,
                    UsesDifferentVoice = false,
                    Reason = $"Imported audio from {source}. It is not generated narration and does not use a selected voice."
                });
                continue;
            }
            var engine = cue.ResolvedAudioEngine ?? "unknown";
            var voice = cue.ResolvedAudioVoice ?? "Unknown voice";
            narratedEntries.Add((i + 1, cue, engine, voice, cue.Audio));
        }
        if (narratedEntries.Count == 0)
        {
            return new NarrationVoiceReport
            {
                Title = importedEntries.Count > 0 ? "Imported narration audio" : "Narration voice details",
                Detail = importedEntries.Count > 0
                    ? "All narration audio in this project is imported. Generated voice settings do not apply to these segments."
                    : "No narration audio has been generated for this project yet.",
                HasDifferentVoices = false,
                AllSegments = importedEntries,
                ImportedCount = importedEntries.Count,
                HasMixedSources = importedEntries.Count > 0,
                ImportedFiles = importedEntries.Select(e => e.VoiceDisplayName).Distinct().OrderBy(v => v).ToList()
            };
        }
        string primaryEngine;
        string primaryVoice;
        if (!string.IsNullOrWhiteSpace(p.NarrationEngine) && !string.IsNullOrWhiteSpace(p.NarrationVoice))
        {
            primaryEngine = p.NarrationEngine.Trim();
            primaryVoice = p.NarrationVoice.Trim();
        }
        else
        {
            primaryEngine = narratedEntries[0].Engine;
            primaryVoice = narratedEntries[0].Voice;
        }
        var primaryLabel = NarrationVoiceFormatting.CombinedLabel(primaryVoice, primaryEngine);
        var allSegments = new List<NarrationVoiceSegmentEntry>();
        var differentSegments = new List<NarrationVoiceSegmentEntry>();
        var grouped = new List<(string Engine, string Voice, bool IsDifferent, List<int> Numbers)>();

        foreach (var item in narratedEntries)
        {
            var matchesPrimary = NarrationVoiceFormatting.VoicesMatch(item.Engine, item.Voice, primaryEngine, primaryVoice);
            var engineDisplay = NarrationVoiceFormatting.EngineDisplayName(item.Engine);
            var voiceDisplay = NarrationVoiceFormatting.VoiceDisplayName(item.Voice);
            var reason = matchesPrimary
                ? $"Uses primary voice {voiceDisplay} ({engineDisplay})"
                : $"Different voice: uses {voiceDisplay} ({engineDisplay}) instead of {primaryLabel}";
            var entry = new NarrationVoiceSegmentEntry
            {
                Index = item.Index,
                Start = item.Cue.Start,
                End = item.Cue.End,
                Duration = Math.Max(0, item.Cue.End - item.Cue.Start),
                Engine = item.Engine,
                EngineDisplayName = engineDisplay,
                Voice = item.Voice,
                VoiceDisplayName = voiceDisplay,
                AudioFile = item.Path,
                UsesDifferentVoice = !matchesPrimary,
                Reason = reason
            };
            allSegments.Add(entry);
            if (!matchesPrimary) differentSegments.Add(entry);
            var existingIdx = grouped.FindIndex(g => NarrationVoiceFormatting.VoicesMatch(g.Engine, g.Voice, item.Engine, item.Voice));
            if (existingIdx >= 0) grouped[existingIdx].Numbers.Add(item.Index);
            else grouped.Add((item.Engine, item.Voice, !matchesPrimary, new List<int> { item.Index }));
        }
        if (!grouped.Any(g => NarrationVoiceFormatting.VoicesMatch(g.Engine, g.Voice, primaryEngine, primaryVoice)))
            grouped.Insert(0, (primaryEngine, primaryVoice, false, new List<int>()));

        var summaries = grouped.Select(g => new NarrationVoiceSummary
        {
            Id = $"{g.Engine}|{g.Voice}",
            Engine = g.Engine,
            EngineDisplayName = NarrationVoiceFormatting.EngineDisplayName(g.Engine),
            Voice = g.Voice,
            VoiceDisplayName = NarrationVoiceFormatting.VoiceDisplayName(g.Voice),
            Count = g.Numbers.Count,
            SegmentNumbers = g.Numbers,
            IsDifferentVoice = g.IsDifferent
        }).ToList();

        allSegments.AddRange(importedEntries);
        var hasDifferent = differentSegments.Count > 0 || summaries.Count(s => s.Count > 0) > 1;
        var hasMixedSources = importedEntries.Count > 0 && narratedEntries.Count > 0;
        var generatedCount = narratedEntries.Count;
        var detail = hasDifferent
            ? $"{differentSegments.Count} of {generatedCount} generated segment{(generatedCount == 1 ? "" : "s")} use a different voice from {primaryLabel}. ({string.Join("; ", summaries.Select(s => $"{s.CombinedLabel}: {s.Count} segment{(s.Count == 1 ? "" : "s")}"))})"
            : $"All {generatedCount} generated audio description segment{(generatedCount == 1 ? "" : "s")} use {primaryLabel}.";
        if (importedEntries.Count > 0)
            detail += $" {importedEntries.Count} segment{(importedEntries.Count == 1 ? "" : "s")} use imported audio.";

        return new NarrationVoiceReport
        {
            Title = hasDifferent || hasMixedSources ? "Narration sources need review" : "Narration voice details",
            Detail = detail,
            PrimaryVoiceLabel = primaryLabel,
            HasDifferentVoices = hasDifferent,
            VoiceSummaries = summaries,
            DifferentSegments = differentSegments,
            AllSegments = allSegments,
            ImportedCount = importedEntries.Count,
            HasMixedSources = hasMixedSources,
            ImportedFiles = importedEntries.Select(e => e.VoiceDisplayName).Distinct().OrderBy(v => v).ToList()
        };
    }
    /// <summary>Builds the narration status report from the open project for on-demand review.</summary>
    public NarrationFailureReport? NarrationIssueReport()
    {
        if (Project is not { } p) return null;
        var report = new NarrationFailureReport { Title = "Narration status" };
        for (var index = 0; index < p.Cues.Count; index++)
        {
            var cue = p.Cues[index];
            var reasons = cue.HasAudioFile ? cue.NarrationUpdateReasons : new List<string>
            {
                !string.IsNullOrEmpty(cue.AudioError) ? cue.AudioError
                    : string.IsNullOrEmpty(cue.Audio) ? "Narration audio has not been generated." : "The generated narration audio file is missing or unavailable."
            };
            if (reasons.Count == 0) report.Generated++;
            else report.Failures.Add(new NarrationFailure { Index = index + 1, Start = cue.Start, End = cue.End, Duration = cue.End - cue.Start, Reason = string.Join("\n", reasons) });
        }
        var total = p.Cues.Count;
        report.Detail = total == 0 ? "There are no audio description segments in this project yet." : report.Failures.Count == 0
            ? $"All {total} audio description segments have current narration audio."
            : $"{report.Failures.Count} of {total} description{(total == 1 ? "" : "s")} need attention.";
        if (p.GeneratedNarrationCount > 0 && p.ImportedNarrationCount > 0)
            report.Warnings.Add($"This project mixes AI-generated narration ({p.GeneratedNarrationCount} segments) and imported narration ({p.ImportedNarrationCount} segments).");
        if (p.ImportedNarrationFiles.Count > 1)
            report.Warnings.Add($"Imported narration comes from {p.ImportedNarrationFiles.Count} different audio files: {string.Join(", ", p.ImportedNarrationFiles)}.");
        if (p.ImportedNarrationCount > 0 && p.GeneratedNarrationCount == 0 && p.UnknownNarrationCount == 0)
            report.Warnings.Add("All narration audio in this project is imported. Generated voice settings do not apply to these segments.");
        if (p.GeneratedNarrationCount > 0 && p.ImportedNarrationCount == 0 && p.UnknownNarrationCount == 0)
            report.Warnings.Add("This project uses only AI-generated narration.");
        if (p.UnknownNarrationCount > 0)
            report.Warnings.Add($"{p.UnknownNarrationCount} narration segment(s) have no recorded source and are labelled Unknown voice.");
        return report;
    }
    public Func<string, string, string, Task<bool>>? ConfirmCloudAction { get; set; }
    internal Func<bool, Task<LargeVideoAction>>? ChooseLargeVideoAction { get; set; }
    internal Func<string, string, string, Task<bool>>? ConfirmRegeneration { get; set; }
    private bool regenerationPromptOpen;

    private async Task<bool> ConfirmSavedRegenerationAsync(string command, StudioProject project, string[] arguments)
    {
        if (StudioProject.GenerationResultKind(command) is not { } kind) return true;
        var languageIndex = Array.IndexOf(arguments, "--language");
        var language = languageIndex >= 0 && languageIndex + 1 < arguments.Length
            ? arguments[languageIndex + 1] : project.OperationLanguage(command);
        var savedProject = StudioProject.TryLoad(project.Folder) ?? project;
        if (!savedProject.HasSavedGenerationResult(command, language)) return true;
        if (ConfirmRegeneration is not { } confirm) return false;

        var action = "Regenerate " + (kind switch
        {
            "transcript" => "Transcript",
            "summary" => "Summary",
            _ => "Audio Descriptions"
        });
        var message = $"This creates a new version in “{project.Name}”. Your saved versions will remain available.";
        regenerationPromptOpen = true;
        try
        {
            return await confirm(action + "?", message, action) && !Busy &&
                Project is { } selected && selected.Id == project.Id && selected.Folder == project.Folder &&
                selected.OperationLanguage(command) == project.OperationLanguage(command);
        }
        finally { regenerationPromptOpen = false; }
    }
    private async Task<bool> AuthorizeAIConnectionAsync(string command, StudioProject? project, bool throwOnProcessingError, IEnumerable<string>? extra)
    {
        if (project?.RequiresLocalYouTubePlayback == true && OnlineRequirements.PrivateYouTubeAnalysisCommand(command))
        {
            Status = YouTubeVideo.PrivateAnalysisMessage;
            if (throwOnProcessingError) throw new ProcessingException(Status);
            return false;
        }
        var tasks = ProviderRouting.ForCommand(command, extra);
        if (project?.IsYouTube == true && tasks.Length > 0 && !DeveloperKeyVerification.Accepts(Settings.Get("apiKey")))
        {
            Status = "Verify the Gemini API key in Settings > AI to generate YouTube results.";
            if (throwOnProcessingError) throw new ProcessingException(Status);
            return false;
        }
        var required = OnlineRequirements.Services(command, project, Settings, extra);
        if (tasks.Any(task => ProviderRouting.OpenAI(Settings.Data, project, task) && !ProviderRouting.Available(Settings.Data, task))) {
            Status = ConnectivityService.Shared.Reason(OnlineService.OpenAI) ?? "Verify the OpenAI key and select a supported model in Settings > AI.";
            if (throwOnProcessingError) throw new ProcessingException(Status);
            return false;
        }
        if (tasks.Length > 0 && !required.Contains(OnlineService.Gemini)) return true;
        if (OnlineRequirements.NarrationCommand(command) && (CurrentNarrationEngine() is "sarvam" or "elevenlabs" or "openai") && !CanNarrate) {
            Status = "Check your personal voice settings.";
            if (throwOnProcessingError) throw new ProcessingException(Status);
            return false;
        }
        if (!OnlineRequirements.RequiresAIConnection(command, CurrentNarrationEngine() is "gemini")) return true;
        bool requiresCloudAnalysis = (project?.ReferencesCloudVideo == true ||
            (long.TryParse(project?.CloudVideo?.GetValueOrDefault("size"), out var size) && size > Views.NewProjectDialog.MaximumLocalVideoBytes))
            && OnlineRequirements.VideoAICommand(command);
        var ready = ReadyAIConnections().Where(connection =>
            OnlineRequirements.Supports(connection, requiresCloudAnalysis,
                                        OnlineRequirements.NarrationCommand(command))).ToList();
        if (ready.Contains(ActiveAIConnection)) return true;
        if (ready.Count == 0)
        {
            Status = DeveloperKeyRequired ? "Verify the Gemini Developer API key in Settings > AI." : requiresCloudAnalysis ? "Connect Vertex AI with Google sign-in in Settings > AI to analyze this Cloud Storage video."
                : OnlineRequirements.NarrationCommand(command) ? "Connect Gemini Developer API or sign in to Google for Vertex AI in Settings > AI to generate Gemini narration."
                : AiIssueMessage ?? "Connect an AI provider in Settings > AI.";
            if (throwOnProcessingError) throw new ProcessingException(Status);
            return false;
        }
        var connection = ActiveAIConnection == AiConnection.Express && ready.Contains(AiConnection.GoogleSignIn) ? AiConnection.GoogleSignIn : ready[0];
        var title = OnlineRequirements.Title(connection);
        var projectId = requiresCloudAnalysis ? project?.CloudVideo?.GetValueOrDefault("project") ?? "" : Settings.Get("vertexProject");
        var message = connection == AiConnection.GoogleSignIn && projectId.Length > 0
            ? $"VidiStudio will select this connection in Settings > AI and use Cloud project “{projectId}”."
            : "VidiStudio will select this connection in Settings > AI and continue.";
        if (ConfirmCloudAction == null || !await ConfirmCloudAction($"Switch to {title}?", message, "Switch and Continue") ||
            Busy || (project != null && Project?.Id != project.Id) || !ReadyAIConnections().Contains(connection)) return false;
        Settings.Set("aiProvider", "developer");
        if (connection != AiConnection.Developer) Settings.Set("vertexAuth", connection == AiConnection.Express ? "express" : "signin");
        Settings.Save();
        ClearAiIssue();
        RefreshConnectivity();
        return true;
    }

    public async Task<List<EngineEvent>> RunAsync(string command, IEnumerable<string>? extra = null, bool needsProject = true,
        bool throwOnProcessingError = false, Action<EngineEvent>? observeProgress = null)
    {
        if (Busy || regenerationPromptOpen) return new();
        if (needsProject && Project == null) { Status = "Open a project first."; return new(); }
        if (command is ("regenerate-ai-copy" or "prepare-analysis-video" or "check-video-availability") && !ShowsGeminiVideoTools)
            return new();
        if (needsProject && Project is { } requestedProject && StudioProject.GenerationResultKind(command) != null)
        {
            var arguments = extra?.ToArray() ?? Array.Empty<string>();
            if (!await ConfirmSavedRegenerationAsync(command, requestedProject, arguments)) return new();
            extra = arguments;
        }
        if (needsProject && Project is { } original && ProviderRouting.NeedsGeminiCopy(Settings.Data, original, command, extra))
        {
            if (ChooseLargeVideoAction is not { } choose) return new();
            bool Available() => ProviderRouting.ForCommand(command, extra).All(task => ProviderRouting.Available(Settings.Data, task));
            LargeVideoAction choice;
            regenerationPromptOpen = true;
            try { choice = await choose(Available()); }
            finally { regenerationPromptOpen = false; }
            if (choice == LargeVideoAction.Cancel || Busy || Project?.Folder != original.Folder || Project.Id != original.Id) return new();
            var useOpenAI = choice == LargeVideoAction.UseOpenAI;
            if (useOpenAI && !Available()) return new();
            var prepared = await RunAsync(useOpenAI ? "set-video-provider" : "regenerate-ai-copy",
                useOpenAI ? new[] { "--project-provider", "openai" } : null, throwOnProcessingError: throwOnProcessingError);
            if (prepared.Count == 0 || Project?.Folder != original.Folder || Project.Id != original.Id ||
                (useOpenAI && Project.VideoAnalysisProvider != "openai") ||
                ProviderRouting.NeedsGeminiCopy(Settings.Data, Project, command, extra)) return new();
        }
        if (!await AuthorizeAIConnectionAsync(command, needsProject ? Project : null, throwOnProcessingError, extra)) return new();
        bool vertexVideoTask = needsProject && Project is { IsYouTube: false } && OnlineRequirements.VideoAICommand(command);
        if (Settings.Get("aiProvider") == "vertex" && Settings.Get("vertexAuth") == "express" && vertexVideoTask) {
            string stage = command == "generate-summary" ? "summary" : command is ("generate-ad-cues" or "reanalyze-segment") ? "audio_descriptions" : "youtube_transcript";
            string modelId = SettingsStore.GetString(Settings.Data["vertexExpressModels"]?[stage], "gemini-3-flash-preview");
            long limit = modelId.StartsWith("gemini-3") ? 256_000_000 : 15_000_000;
            if ((Project?.CloudVideo != null && Project.AnalysisCopy == null) || (Project is { HasLocalSource: true } local && new FileInfo(local.Resolve(local.AnalysisCopy?.Path ?? local.Source)).Length > limit)) {
                string projectId = vertexVideoTask && Project?.ReferencesCloudVideo == true
                    ? Project.CloudVideo?.GetValueOrDefault("project") ?? "" : Settings.Get("vertexProject");
                if (!CredentialStore.HasGoogleSignIn || projectId.Length == 0) throw new InvalidOperationException("Connect Google and choose a Cloud project in Settings > AI for this task.");
                if (ConfirmCloudAction == null || !await ConfirmCloudAction("Use Google sign-in?", $"Vertex AI will use project “{projectId}”.", "Use Google sign-in")) return new();
                Settings.Set("vertexAuth", "signin");
                Settings.Save();
            }
        }
        if (Settings.Get("aiProvider") == "vertex" && vertexVideoTask && Project is { } cloudProject) {
            if (Settings.Get("vertexAuth") != "express" && cloudProject.CloudVideo == null) {
                if (!Settings.GetBool("vertexConnected")) throw new InvalidOperationException("Sign in with Google in Settings > AI.");
                if (ConfirmCloudAction == null || !await ConfirmCloudAction("Upload video to Cloud Storage?", Settings.Get("vertexBucket"), "Upload")) return new();
                if (Project?.Id != cloudProject.Id) return new();
                await RunAsync("cloud-upload", throwOnProcessingError: true);
                if (Project?.Id != cloudProject.Id || Project.CloudVideo == null) return new();
                if (ActiveAIConnection != AiConnection.GoogleSignIn)
                {
                    Status = "The AI connection changed. Run the analysis again with your selected connection.";
                    return new();
                }
            }
        }
        if (needsProject && Project is { } languageProject) {
            var suppliedLanguage = extra?.ToList() ?? new List<string>();
            if (!suppliedLanguage.Contains("--language")) suppliedLanguage.AddRange(new[] { "--language", languageProject.OperationLanguage(command) });
            var languageIndex = suppliedLanguage.IndexOf("--language");
            var sameLanguage = languageIndex < 0 || languageIndex + 1 >= suppliedLanguage.Count || suppliedLanguage[languageIndex + 1] == languageProject.OperationLanguage(command);
            if (sameLanguage && !new[] { "select-language", "select-section-language", "sync-section-languages", "select-result", "assign-result-language", "assign-result-ai-provider", "review-result", "delete-results", "preview-delete-results", "export-batch" }.Contains(command)) {
                foreach (var kind in new[] { "transcript", "summary", "descriptions", "adAudio" }) {
                    var rid = languageProject.ActiveResultID(kind);
                    if (!string.IsNullOrEmpty(rid)) suppliedLanguage.AddRange(new[] { "--selected-" + (kind == "adAudio" ? "ad-audio" : kind) + "-id", rid });
                }
            }
            extra = suppliedLanguage;
        }
        ConnectionFailure = false;
        if (OnlineReason(command, extra) is { } unavailable) { await NotifyConnectivityAsync(unavailable); return new(); }
        string? youtubeMetadataFile = null;
        if (command == "import-youtube") {
            var supplied = extra?.ToList() ?? new List<string>();
            var position = supplied.IndexOf("--url");
            var id = position >= 0 && position + 1 < supplied.Count ? SharedYouTubeLink.VideoId(supplied[position + 1]) : null;
            if (id == null) throw new InvalidOperationException("Enter a valid YouTube video link.");
            var video = await YouTubeService.Shared.VideoAsync(id);
            video.RequireAvailable();
            youtubeMetadataFile = Path.Combine(Path.GetTempPath(), "vidistudio-youtube-" + Guid.NewGuid() + ".json");
            File.WriteAllText(youtubeMetadataFile, video.Data.ToJsonString());
            supplied.AddRange(new[] { "--youtube-metadata", youtubeMetadataFile }); extra = supplied;
        }
        var requestArguments = extra?.ToArray() ?? Array.Empty<string>();
        extra = requestArguments;
        var developerRevision = DeveloperKeyVerification.Revision;
        var requestAIConnection = command == "check-api-key" ? AiConnection.Developer : ActiveAIConnection;
        var usesAIConnection = command == "vertex-check" || OnlineRequirements.Services(command, Project, Settings, requestArguments).Contains(OnlineService.Gemini);
        var requestProjectID = needsProject ? Project?.Id : null;
        string? connectionFailure = null;
        var completionSucceeded = false;
        var hasExportOutput = false;
        var hasGeneratedProject = false;
        var makingAICopy = command == "regenerate-ai-copy" || extra?.Contains("--smaller-ai-copy") == true;
        AICopyProgress = makingAICopy ? 0 : null;
        IsExporting = command.StartsWith("export-", StringComparison.Ordinal) && Project != null;
        ContentTransferCommand = command is "copy-results" or "translate-results" or "attach-youtube-playback" ? command : null;
        ContentTransferProgress = null;
        ConfigureProcessingStages(command, extra);
        VideoPreparation = null;
        if (command == "synthesize-tts" && Project is { } synthProject)
        {
            IsSynthesizingNarration = true;
            NarratingTotalCount = synthProject.Cues.Count;
            narratingQueueIds.Clear();
            var extraList = extra?.ToList() ?? new List<string>();
            var segFlag = extraList.IndexOf("--segment");
            if (segFlag >= 0 && segFlag + 1 < extraList.Count)
            {
                var segId = extraList[segFlag + 1];
                narratingQueueIds.Add(segId);
                NarratingSegmentId = segId;
                var cueIdx = synthProject.Cues.FindIndex(c => c.Id == segId);
                NarratingSegmentIndex = cueIdx >= 0 ? cueIdx + 1 : null;
            }
            else
            {
                var changedOnly = extraList.Contains("--changed");
                var preserveUsable = changedOnly;
                for (var i = 0; i < synthProject.Cues.Count; i++)
                {
                    if (!preserveUsable || !synthProject.Cues[i].AudioReady)
                    {
                        narratingQueueIds.Add(synthProject.Cues[i].Id);
                        if (NarratingSegmentId == null)
                        {
                            NarratingSegmentId = synthProject.Cues[i].Id;
                            NarratingSegmentIndex = i + 1;
                        }
                    }
                }
            }
            ApplyNarrationStateToProject();
            Changed(nameof(IsSynthesizingNarration));
            Changed(nameof(NarratingSegmentId));
            Changed(nameof(NarratingSegmentIndex));
            Changed(nameof(ActiveNarrationStatusText));
        }
        using var deletionActivity = DeletionActivity.BeginForCommand(command, Project?.Name ?? "Project");
        if (makingAICopy) Status = "Preparing smaller AI copy…";
        Busy = true;
        operation = new();
        if (!makingAICopy) Status = command switch
        {
            "import-video" => "Adding the video to your project…",
            "import-youtube" => "Adding the YouTube video…",
            "generate-thumbnails" => "Creating timeline pictures…",
            _ => "Starting…"
        };
        ExportSession? exportSession = null;
        if (command.StartsWith("export-", StringComparison.Ordinal) && Project is { } exportProject)
        {
            exportSession = new(exportProject.Name, Cancel);
            ExportSessions.Add(exportSession);
        }
        try
        {
            Settings.Save();
            var args = new List<string> { command };
            if (needsProject) args.AddRange(new[] { "--project", Project!.Folder });
            if (extra != null) args.AddRange(extra);
            var result = await Engine.RunAsync(args, new Progress<EngineEvent>(e =>
            {
                observeProgress?.Invoke(e);
                if (requestProjectID != null && e.Data.TryGetProperty("activeAIProcessingProvider", out var aiProvider)
                    && aiProvider.ValueKind == System.Text.Json.JsonValueKind.String && aiProvider.GetString() is { } name)
                {
                    ActiveAIProcessing = (requestProjectID, name,
                        e.Data.TryGetProperty("activeAIProcessingModel", out var modelId) ? modelId.GetString() ?? "" : "");
                    Changed(nameof(ActiveAIProcessing));
                }
                if (makingAICopy && e.Progress is { } copyFraction)
                    AICopyProgress = Math.Clamp(copyFraction, 0, 1);
                Status = e.Data.TryGetProperty("error", out var errorFlag) && errorFlag.ValueKind == System.Text.Json.JsonValueKind.True
                    ? new ProcessingException(e.Message, command: command).DisplayMessage(Settings.GetBool("developerMode"), Settings.Get("apiKey"))
                    : e.Message;
                if (e.Data.TryGetProperty("narrationPrimaryVoiceUpdated", out var primaryUpdated) && primaryUpdated.ValueKind == System.Text.Json.JsonValueKind.True && Project != null)
                {
                    try
                    {
                        Project = StudioProject.Load(Project.Folder);
                        ApplyNarrationStateToProject();
                        ProjectReloaded?.Invoke(this, EventArgs.Empty);
                    }
                    catch (Exception ex) { Engine.Log(ex.ToString()); }
                }
                if (ContentTransferCommand != null && e.Data.TryGetProperty("contentTransferProgress", out var transferProgress) &&
                    transferProgress.ValueKind == System.Text.Json.JsonValueKind.Number && transferProgress.TryGetDouble(out var fractionValue) && double.IsFinite(fractionValue))
                    ContentTransferProgress = Math.Max(ContentTransferProgress ?? 0, Math.Clamp(fractionValue, 0, 1));
                if (e.Data.TryGetProperty("processingSection", out var section) && section.ValueKind == System.Text.Json.JsonValueKind.String)
                    ProcessingSection = section.GetString();
                if (e.Data.TryGetProperty("narratingTotal", out var nTotal) && nTotal.ValueKind == System.Text.Json.JsonValueKind.Number && nTotal.TryGetInt32(out var totalVal))
                    NarratingTotalCount = totalVal;
                if (e.Data.TryGetProperty("narratingQueue", out var nQueue) && nQueue.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    narratingQueueIds.Clear();
                    foreach (var q in nQueue.EnumerateArray())
                        if (q.ValueKind == System.Text.Json.JsonValueKind.String && q.GetString() is { } qId)
                            narratingQueueIds.Add(qId);
                }
                if (e.Data.TryGetProperty("narratingSegment", out var nSeg) && nSeg.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    NarratingSegmentId = nSeg.GetString();
                    if (e.Data.TryGetProperty("narratingIndex", out var nIdx) && nIdx.ValueKind == System.Text.Json.JsonValueKind.Number && nIdx.TryGetInt32(out var idxVal))
                        NarratingSegmentIndex = idxVal;
                    ApplyNarrationStateToProject();
                    Changed(nameof(NarratingSegmentId));
                    Changed(nameof(NarratingSegmentIndex));
                    Changed(nameof(ActiveNarrationStatusText));
                    Changed(nameof(ProcessingStageTitle));
                }
                else if (e.Data.TryGetProperty("narratedSegment", out var doneSeg) && doneSeg.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    NarratingSegmentId = narratingQueueIds.FirstOrDefault();
                    if (Project != null && File.Exists(Path.Combine(Project.Folder, "project.json")))
                    {
                        try
                        {
                            Project = StudioProject.Load(Project.Folder);
                            if (NarratingSegmentId != null)
                            {
                                var nextIdx = Project.Cues.FindIndex(c => c.Id == NarratingSegmentId);
                                NarratingSegmentIndex = nextIdx >= 0 ? nextIdx + 1 : null;
                            }
                            else NarratingSegmentIndex = null;
                            ApplyNarrationStateToProject();
                            ProjectReloaded?.Invoke(this, EventArgs.Empty);
                        }
                        catch (Exception ex) { Engine.Log(ex.ToString()); }
                    }
                    Changed(nameof(NarratingSegmentId));
                    Changed(nameof(NarratingSegmentIndex));
                    Changed(nameof(ActiveNarrationStatusText));
                    Changed(nameof(ProcessingStageTitle));
                }
                if (e.Data.TryGetProperty("videoPreparation", out var preparation) && preparation.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    var state = preparation.GetString();
                    VideoPreparation = state == "ready" ? null : state;
                }
                var hasFraction = e.Data.TryGetProperty("exportProgress", out var progress);
                double? fraction = hasFraction && progress.ValueKind == System.Text.Json.JsonValueKind.Number && progress.TryGetDouble(out var number) ? number : null;
                exportSession?.Update(e.Message, fraction, hasFraction);
                if (e.Data.TryGetProperty("narrationFailures", out var failures) && failures.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    var generatedCount = e.Data.TryGetProperty("narrationGenerated", out var generated) && generated.ValueKind == System.Text.Json.JsonValueKind.Number ? generated.GetInt32() : 0;
                    var report = new NarrationFailureReport
                    {
                        Title = "Some descriptions need attention",
                        Generated = generatedCount
                    };
                    foreach (var item in failures.EnumerateArray())
                    {
                        report.Failures.Add(new NarrationFailure
                        {
                            Index = item.TryGetProperty("index", out var index) && index.ValueKind == System.Text.Json.JsonValueKind.Number ? index.GetInt32() : 0,
                            Start = item.TryGetProperty("start", out var start) && start.ValueKind == System.Text.Json.JsonValueKind.Number ? start.GetDouble() : 0,
                            End = item.TryGetProperty("end", out var end) && end.ValueKind == System.Text.Json.JsonValueKind.Number ? end.GetDouble() : 0,
                            Duration = item.TryGetProperty("duration", out var duration) && duration.ValueKind == System.Text.Json.JsonValueKind.Number ? duration.GetDouble() : 0,
                            Reason = item.TryGetProperty("reason", out var reason) && reason.ValueKind == System.Text.Json.JsonValueKind.String ? reason.GetString() ?? "" : ""
                        });
                    }
                    if (report.Failures.Count > 0)
                    {
                        report.Detail = $"Narration finished for {generatedCount} description{(generatedCount == 1 ? "" : "s")}. {report.Failures.Count} could not be created.";
                        pendingNarrationFailures = report;
                    }
                }
            }), operation.Token);
            var imported = result.LastOrDefault(e => e.Data.TryGetProperty("project", out _));
            var folder = imported?.Data.GetProperty("project").GetString() ?? Project?.Folder;
            if (folder != null && File.Exists(Path.Combine(folder, "project.json")))
            {
                Open(folder);
                if (command == "set-video-provider" && Project is { } changedProject)
                    App.VideoProviderChanged(changedProject);
                hasGeneratedProject = imported != null && Project?.Folder == ProjectFolderIdentity.Normalize(folder);
            }
            if (pendingNarrationFailures is { } narrationReport) { pendingNarrationFailures = null; NarrationFailures?.Invoke(this, narrationReport); }
            if (command is "check-api-key" or "list-models" || IsAICommand(command)) ClearAiIssue();
            var exportSummary = result.LastOrDefault(e => e.Data.TryGetProperty("exportSummary", out _));
            Status = makingAICopy ? result.LastOrDefault(e => e.Data.TryGetProperty("project", out _))?.Message ?? "Complete" : exportSummary?.Message ?? "Complete";
            hasExportOutput = result.Any(e => e.Data.TryGetProperty("export", out var path) &&
                path.ValueKind == System.Text.Json.JsonValueKind.String && !string.IsNullOrWhiteSpace(path.GetString()));
            completionSucceeded = !result.Any(e => e.Data.TryGetProperty("error", out var error) &&
                error.ValueKind == System.Text.Json.JsonValueKind.True);
            return result;
        }
        catch (ConnectivityException ex) { Status = ex.Message; connectionFailure = ex.Message; }
        catch (OperationCanceledException) { Status = "Cancelled. Completed results remain saved."; }
        catch (ProcessingException ex)
        {
            var message = ex.DisplayMessage(Settings.GetBool("developerMode"), Settings.Get("apiKey"));
            Status = ex.IssueTitle is { } title ? $"{title}. {message}" : message;
            if (usesAIConnection && !ex.IsMediaAccessFailure && !ex.IsOpenAIFailure && requestAIConnection == ActiveAIConnection)
            {
                if (requestAIConnection == AiConnection.Developer && developerRevision == DeveloperKeyVerification.Revision &&
                    (ex.Diagnostic.Contains("API_KEY_INVALID", StringComparison.OrdinalIgnoreCase) ||
                     ex.Diagnostic.Contains("API key not valid", StringComparison.OrdinalIgnoreCase) ||
                     ex.Diagnostic.Contains("invalid API key", StringComparison.OrdinalIgnoreCase)))
                    DeveloperKeyVerification.Invalidate();
                DetectAiIssue(ex.Diagnostic, requestAIConnection);
            }
            if (throwOnProcessingError) throw;
        }
        catch (Exception ex)
        {
            Engine.Log(ex.ToString());
            Status = "Could not finish. Check Settings and the diagnostic log, then retry.";
            if (usesAIConnection && requestAIConnection == ActiveAIConnection) DetectAiIssue(ex.Message, requestAIConnection);
        }
        finally
        {
            if (youtubeMetadataFile != null) File.Delete(youtubeMetadataFile);
            if (Project != null && File.Exists(Path.Combine(Project.Folder, "project.json")))
            {
                try { Project = StudioProject.Load(Project.Folder); ProjectReloaded?.Invoke(this, EventArgs.Empty); }
                catch (Exception ex) { completionSucceeded = false; Engine.Log(ex.ToString()); Status = "Could not reload the project. Reopen its folder to retry."; }
            }
            if (exportSession != null) ExportSessions.Remove(exportSession);
            IsSynthesizingNarration = false; NarratingSegmentId = null; NarratingSegmentIndex = null; NarratingTotalCount = 0; narratingQueueIds.Clear();
            ApplyNarrationStateToProject();
            Changed(nameof(IsSynthesizingNarration)); Changed(nameof(NarratingSegmentId)); Changed(nameof(NarratingSegmentIndex)); Changed(nameof(ActiveNarrationStatusText));
            ActiveAIProcessing = null;
            Changed(nameof(ActiveAIProcessing));
            ContentTransferCommand = null; ContentTransferProgress = null;
            ProcessingSection = null; VideoPreparation = null; processingPlan.Clear();
            var wasCancelled = operation.IsCancellationRequested;
            AICopyProgress = null;
            operation.Dispose(); operation = null; IsExporting = false; Busy = false;
            CompletionSound.Complete(makingAICopy ? "regenerate-ai-copy" : command, Settings.GetBool("soundAfterExport", true),
                Settings.GetBool("soundAfterGeneration", true), completionSucceeded, wasCancelled,
                hasExportOutput, hasGeneratedProject, Settings.GetBool("soundAfterAICopy", true));
        }
        if (connectionFailure != null) await NotifyConnectivityAsync(connectionFailure);
        return new();
    }
    /// <summary>Combined processing state for a group of section keys (a tab can surface more than one stage).</summary>
    public SectionProcessingState StateFor(IReadOnlyList<string> sections)
    {
        if (!IsAnalyzing || sections.Count == 0) return SectionProcessingState.Idle;
        if (ContentTransferCommand != null) return sections.Any(processingPlan.Contains) ? SectionProcessingState.Processing : SectionProcessingState.Idle;
        var current = processingSection ?? (processingPlan.Count > 0 ? processingPlan[0] : "");
        var currentIndex = processingPlan.IndexOf(current);
        if (currentIndex < 0) return SectionProcessingState.Idle;
        if (sections.Contains(current)) return SectionProcessingState.Processing;
        foreach (var section in sections)
        {
            var index = processingPlan.IndexOf(section);
            if (index > currentIndex) return SectionProcessingState.Queued;
        }
        return SectionProcessingState.Idle;
    }

    private static bool IsAICommand(string command) => command is
        "transcribe" or "generate-summary" or "generate-ad-cues" or "analyze" or "regenerate-all"
        or "reanalyze-segment" or "reanalyze-transcript-segment" or "rewrite-cue" or "capture-frame"
        or "import-youtube" or "align-imported-text" or "synthesize-tts" or "prepare-analysis-video";

    private void ConfigureProcessingStages(string command, IEnumerable<string>? extra)
    {
        processingPlan.Clear();
        processingPlan.AddRange(AnalysisPlan(command, extra));
        announcesGenerationStages = processingPlan.Count > 0 && ContentTransferCommand == null && command != "prepare-analysis-video";
        generationAnnouncements.Reset();
        ProcessingSection = processingPlan.FirstOrDefault() ?? InitialProcessingSection(command);
    }

#if DEBUG
    internal void BeginGenerationForSmokeTest(string command, string[]? args = null)
    {
        ConfigureProcessingStages(command, args);
        Busy = true;
    }

    internal void SetGenerationStageForSmokeTest(string section) => ProcessingSection = section;
    internal void EndGenerationForSmokeTest()
    {
        Busy = false;
        ProcessingSection = null;
        processingPlan.Clear();
    }
#endif

    private static string? InitialProcessingSection(string command) => command switch
    {
        "transcribe" or "reanalyze-transcript-segment" => "transcript",
        "generate-summary" => "summary",
        "generate-ad-cues" or "reanalyze-segment" or "prepare-analysis-video" => "descriptions",
        "analyze" or "regenerate-all" => "transcript",
        _ => null
    };

    /// <summary>Ordered analysis stages for a command, respecting --start-stage.</summary>
    private static List<string> AnalysisPlan(string command, IEnumerable<string>? extra)
    {
        if (command is "copy-results" or "translate-results") {
            var args = extra?.ToList() ?? new List<string>();
            var input = args.IndexOf("--input");
            if (input < 0 || input + 1 >= args.Count) return new();
            try {
                using var request = System.Text.Json.JsonDocument.Parse(File.ReadAllText(args[input + 1]));
                var kinds = request.RootElement.GetProperty("kinds").EnumerateArray().Select(v => v.GetString()).ToHashSet();
                return new[] { "transcript", "summary", "descriptions" }.Where(kinds.Contains).ToList();
            } catch (Exception) { return new(); }
        }
        var stages = command switch
        {
            "analyze" or "regenerate-all" => new List<string> { "transcript", "summary", "descriptions" },
            "transcribe" or "reanalyze-transcript-segment" => new List<string> { "transcript" },
            "generate-summary" => new List<string> { "summary" },
            "generate-ad-cues" or "reanalyze-segment" or "prepare-analysis-video" => new List<string> { "descriptions" },
            _ => new List<string>()
        };
        if (command == "analyze" && extra != null)
        {
            var list = extra.ToList();
            var flag = list.IndexOf("--start-stage");
            if (flag >= 0 && flag + 1 < list.Count)
            {
                var startIndex = stages.IndexOf(list[flag + 1] switch {
                    "transcribe" => "transcript", "generate-summary" => "summary",
                    "generate-ad-cues" => "descriptions", var stage => stage
                });
                if (startIndex > 0) stages = stages.GetRange(startIndex, stages.Count - startIndex);
            }
        }
        return stages;
    }

    public async Task<bool> SaveSegmentsAsync(IEnumerable<Segment> transcript, IEnumerable<Segment> cues)
    {
        var temporary = Path.Combine(SettingsStore.DirectoryPath, Guid.NewGuid() + ".json");
        Directory.CreateDirectory(SettingsStore.DirectoryPath);
        try
        {
            await File.WriteAllTextAsync(temporary, System.Text.Json.JsonSerializer.Serialize(new { transcript, cues }, Json.Options));
            return (await RunAsync("save-segments", new[] { "--input", temporary })).Count > 0;
        }
        finally { File.Delete(temporary); }
    }
    public async Task SaveSummaryAsync(string summary, string? origin = null)
    {
        if (Project == null) throw new InvalidOperationException("Open a project before saving the summary.");
        var temporary = Path.Combine(SettingsStore.DirectoryPath, Guid.NewGuid() + ".json");
        Directory.CreateDirectory(SettingsStore.DirectoryPath);
        try
        {
            // Only the engine writes project data, under its project lock with provenance updates.
            await File.WriteAllTextAsync(temporary, System.Text.Json.JsonSerializer.Serialize(
                new { summary, summaryOrigin = origin }, Json.Options), new System.Text.UTF8Encoding(false));
            var result = await RunAsync("save-summary", new[] { "--input", temporary });
            if (result.Count == 0) throw new IOException(Status);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
