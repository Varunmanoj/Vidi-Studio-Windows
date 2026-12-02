using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Vidi_Studio_Windows.Services;
using Vidi_Studio_Windows.Models;

namespace Vidi_Studio_Windows.ViewModels;

public sealed partial class StudioViewModel
{
    public bool BillingSignedIn { get; private set; }
    private bool billingStatusKnown;
    internal bool BillingHasAvailableCredits => BillingSignedIn && BillingCredits is { Available: > 0 };
    internal bool BillingNeedsSignInOrCredits => billingStatusKnown &&
        (!BillingSignedIn || (!BillingBalanceIsStale && BillingCredits is { Available: 0 }));
    public bool BillingBusy { get; private set; }
    public string BillingSummary { get; private set; } = "Checking account…";
    public string BillingDisplayName { get; private set; } = "";
    public string BillingEmail { get; private set; } = "";
    public string BillingPhone { get; private set; } = "";
    public string BillingDetails { get; private set; } = "";
    public string BillingActivity { get; private set; } = "";
    public (long Available, DateTimeOffset Refreshed)? BillingCredits { get; private set; }
    public bool BillingBalanceIsStale { get; private set; }
    private bool billingMonthlyPlan;
    private string accountVoiceProviders = "";
    private static readonly JsonSerializerOptions CatalogJson = new() { PropertyNameCaseInsensitive = true };
    internal string[] CreditAnalysisOptions(string provider) => Engine.ManagedAnalysisOptions(provider);
    internal string[] CreditTranscriptionOptions => Engine.ManagedTranscriptionOptions;
    internal EngineClient.CreditVoices? CreditNarrationOptions(string engine) => Engine.ManagedVoiceCatalog.GetValueOrDefault(engine);
    internal static string Credits(long units) => (units / 1000m).ToString("0.###");
    public bool CanFundLocalAnalysis => Engine.ManagedModel(Settings.Get("aiProvider")) != null;
    private bool ManagedAnalysis(StudioProject? project) => project is { RequiresLocalYouTubePlayback: false, CloudVideo: null } && CanFundLocalAnalysis;
    internal bool ShowsElevenLabsPlanRequirement => BillingSignedIn && !BillingBalanceIsStale &&
        BillingCredits is { Available: > 0 } && !billingMonthlyPlan;
    private string ManagedNarrationFunding(string unavailable)
    {
        if (!BillingSignedIn) return "Vidi Account";
        var provider = SettingsStore.ManagedNarrationProvider(Settings.Data);
        var name = provider switch { "elevenlabs" => "ElevenLabs", "sarvam" => "Sarvam", _ => "Gemini" };
        var funding = CreditNarrationOptions(provider) != null ? "Vidi credits" :
            provider == "elevenlabs" && ShowsElevenLabsPlanRequirement ? "Monthly plan required" : unavailable;
        return name + " · " + funding;
    }
    public string BillingFunding {
        get {
            var funding = BillingFundingSources;
            return "AI analysis · " + funding.Analysis + "\nNarration · " + funding.Narration;
        }
    }
    internal (string Analysis, string Narration) BillingProviderNames => (
        Settings.Get("aiProvider") == "vertex" ? "Vertex AI" : "Gemini",
        Settings.Get("ttsMode") switch {
            "vidi" => accountVoiceProviders.Length > 0 ? accountVoiceProviders : "Unavailable",
            "gemini" => "Gemini",
            "sarvam" => "Sarvam",
            "elevenlabs" => "ElevenLabs",
            _ => "On device"
        });
    public (string Analysis, string Narration) BillingFundingSources => GetBillingFundingSources();
    internal (string Analysis, string Narration) GetBillingFundingSources(bool googleCloudAnalysis = false) {
        var vidi = Settings.Get("aiProvider") == "vidi";
        var vertex = Settings.Get("aiProvider") == "vertex";
        var express = Settings.Get("vertexAuth") == "express";
        var ai = vertex ? (express ? "Vertex express" : "Vertex " + Settings.Get("vertexProject")) : "Gemini";
        var personal = vertex ? (express ? CredentialStore.Vertex.Read()?.Length > 0 : Settings.Get("vertexProject").Length > 0 && Settings.Get("vertexConnected").Equals("true",StringComparison.OrdinalIgnoreCase)) : Settings.Get("apiKey").Length > 0;
        var unavailable = BillingCredits is not { } balance || BillingBalanceIsStale
            ? "Credit balance unavailable"
            : balance.Available <= 0 ? "No available credits" : "Vidi credits unavailable for this provider";
        var model = Engine.ManagedModel(Settings.Get("aiProvider"));
        var missingCredentials = BillingSignedIn ? " · Personal credentials required" : "";
        var analysis = googleCloudAnalysis ? "Vertex AI · Your Google Cloud project"
            : vidi && !BillingSignedIn ? "Vidi Account"
            : !vidi && personal
            ? ai + (vertex && !express ? " · Your Google Cloud project" : " · Your API key")
            : model != null ? "Gemini · Vidi credits · " + model : ai + (vidi ? " · " + unavailable : missingCredentials);
        var voice = Settings.Get("ttsMode") switch {
            "sarvam" => "Sarvam" + (Settings.Get("sarvamApiKey").Length > 0 ? " · Your API key" : missingCredentials),
            "elevenlabs" => "ElevenLabs" + (Settings.Get("elevenlabsApiKey").Length > 0 ? " · Your API key" : missingCredentials),
            "gemini" => "Gemini voices" + (personal ? " · Personal connection" : missingCredentials),
            "vidi" => ManagedNarrationFunding(unavailable),
            _ => "On device · Free"
        };
        return (analysis, voice);
    }
    private string? walletRevision;
    private int billingGeneration;

    public async Task MonitorWalletAsync(CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested) {
            if (walletRevision != null && !BillingBusy)
                await BillingCommandAsync("account-watch", walletRevision, cancellation);
            else {
                try { await Task.Delay(1000, cancellation); }
                catch (OperationCanceledException) { return; }
            }
        }
    }
    public async Task BillingCommandAsync(string command, string? revision = null, CancellationToken cancellation = default)
    {
        if (BillingBusy) return;
        bool watching = revision != null;
        if (!watching) { billingGeneration++; BillingBusy = true; }
        var generation = billingGeneration;
        bool changed = false;
        try {
            var args = revision == null ? new[] {command} : new[] {command, "--wallet-revision", revision};
            var result = await new EngineClient(Settings).RunAsync(args, cancellation: cancellation);
            if (generation != billingGeneration || cancellation.IsCancellationRequested) return;
            foreach (var entry in result) {
                if (!entry.Data.TryGetProperty("billing",out var data)) continue;
                billingStatusKnown = true;
                BillingSignedIn = data.GetProperty("signedIn").GetBoolean();
                var profile = BillingSignedIn && data.TryGetProperty("profile", out var contact) ? contact : default;
                string ProfileField(string field) => profile.ValueKind == JsonValueKind.Object
                    && profile.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString() ?? "" : "";
                BillingDisplayName = ProfileField("name");
                BillingEmail = ProfileField("email");
                BillingPhone = ProfileField("phone");
                changed = true;
                walletRevision = BillingSignedIn && data.TryGetProperty("revision",out var version) ? version.GetString() : null;
                bool funded = BillingSignedIn && data.TryGetProperty("available",out var balance) && balance.GetInt64() > 0;
                var enabled = data.TryGetProperty("enabled",out var flags);
                var catalog = funded && data.TryGetProperty("managedCatalog", out var received) ? received : default;
                Engine.ManagedAnalysisCatalog = catalog.ValueKind == JsonValueKind.Object && catalog.TryGetProperty("analysis", out var analysisOptions)
                    ? analysisOptions.Deserialize<Dictionary<string, string[]>>(CatalogJson) ?? new() : new();
                Engine.ManagedTranscriptionOptions = catalog.ValueKind == JsonValueKind.Object && catalog.TryGetProperty("speechTranscription", out var speechModels)
                    ? speechModels.Deserialize<string[]>(CatalogJson) ?? [] : [];
                Engine.ManagedVoiceCatalog = catalog.ValueKind == JsonValueKind.Object && catalog.TryGetProperty("narration", out var narrationOptions)
                    ? narrationOptions.Deserialize<Dictionary<string, EngineClient.CreditVoices>>(CatalogJson) ?? new() : new();
                string? ActiveModel(string provider) => funded && enabled && flags.TryGetProperty(provider, out var flag) && flag.GetBoolean()
                    && data.TryGetProperty("models", out var models) && models.TryGetProperty(provider, out var model) ? model.GetString() : null;
                Engine.GeminiModel = ActiveModel("gemini");
                Engine.VertexModel = ActiveModel("vertex");
                Engine.ManagedSarvam = funded && enabled && flags.TryGetProperty("narration",out var sv) && sv.GetBoolean();
                billingMonthlyPlan = BillingSignedIn && data.GetProperty("plan").GetString() == "Monthly";
                Engine.ManagedElevenLabs = funded && enabled && flags.TryGetProperty("elevenlabs",out var el) && el.GetBoolean() && billingMonthlyPlan;
                bool HasProvider(string flag) => enabled && flags.TryGetProperty(flag, out var option) && option.GetBoolean();
                accountVoiceProviders = string.Join(", ", new[] {
                    (Name: "Gemini", Enabled: HasProvider("geminiNarration")),
                    (Name: "Sarvam", Enabled: HasProvider("narration")),
                    (Name: "ElevenLabs", Enabled: billingMonthlyPlan && HasProvider("elevenlabs"))
                }.Where(choice => choice.Enabled).Select(choice => choice.Name));
                if (!BillingSignedIn) {
                    BillingSummary = "Signed out · Personal providers and device voices available";
                    BillingDetails = BillingActivity = "";
                    BillingCredits = null;
                    BillingBalanceIsStale = false;
                    continue;
                }
                var available = data.GetProperty("available").GetInt64();
                BillingSummary = Credits(available);
                var refreshed = DateTimeOffset.FromUnixTimeMilliseconds(data.GetProperty("refreshed").GetInt64());
                BillingCredits = (available, refreshed);
                BillingBalanceIsStale = false;
                BillingDetails = data.GetProperty("plan").GetString() + "\n" + string.Join("\n",data.GetProperty("history").EnumerateArray().Take(10).Select(row =>
                    row.GetProperty("type").GetString() + " · " + Credits(row.GetProperty("amount").GetInt64()) + " credits"));
            }
        } catch {
            if (generation != billingGeneration || cancellation.IsCancellationRequested) return;
            Engine.GeminiModel = Engine.VertexModel = null;
            Engine.ManagedSarvam = Engine.ManagedElevenLabs = false;
            Engine.ManagedAnalysisCatalog.Clear();
            Engine.ManagedVoiceCatalog.Clear();
            Engine.ManagedTranscriptionOptions = [];
            if (walletRevision != null) walletRevision = "refresh";
            changed = true;
            BillingBalanceIsStale = BillingCredits.HasValue;
            BillingSummary = BillingCredits is { } previous
                ? $"{Credits(previous.Available)} · Last refreshed · {previous.Refreshed.LocalDateTime}"
                : "Balance unavailable";
            if (watching) await Task.Delay(5000);
        } finally {
            if (!watching) BillingBusy = false;
            if (changed) { Changed(nameof(BillingSummary)); NotifySettingsChanged(); }
        }
    }
}
