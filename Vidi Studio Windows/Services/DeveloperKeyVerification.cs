using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Windows.Storage;

namespace Vidi_Studio_Windows.Services;

// UI-thread state shared by all editors. A saved verdict belongs only to the key Google accepted.
internal static class DeveloperKeyVerification
{
    private static string Fingerprint(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.Trim())));
    private static readonly string Slot = "VerifiedGeminiDeveloperKey-" + Fingerprint(SettingsStore.ConfigPath);
    private static string? verified = ApplicationData.Current.LocalSettings.Values[Slot] as string;
    internal static EngineEvent? Catalog { get; private set; }
    internal static Guid Revision { get; private set; } = Guid.NewGuid();

    internal static bool Accepts(string key) =>
        verified != null && !string.IsNullOrWhiteSpace(key) && verified == Fingerprint(key);

    internal static Guid Invalidate()
    {
        Revision = Guid.NewGuid();
        var refresh = verified != null;
        verified = null;
        Catalog = null;
        ApplicationData.Current.LocalSettings.Values.Remove(Slot);
        if (refresh) App.RefreshAIAvailability();
        return Revision;
    }

    internal static bool HasVerifiedCatalog(EngineEvent response) =>
        response.Data.TryGetProperty("keyValid", out var verdict) && verdict.ValueKind == JsonValueKind.True &&
        response.Data.TryGetProperty("models", out var catalog) && catalog.ValueKind == JsonValueKind.Array &&
        catalog.GetArrayLength() > 0 &&
        !(response.Data.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.True);

    internal static void Accept(string key, Guid revision, EngineEvent? catalog = null)
    {
        if (revision != Revision || string.IsNullOrWhiteSpace(key)) return;
        verified = Fingerprint(key);
        Catalog = catalog;
        ApplicationData.Current.LocalSettings.Values[Slot] = verified;
        App.RefreshAIAvailability();
    }
}
