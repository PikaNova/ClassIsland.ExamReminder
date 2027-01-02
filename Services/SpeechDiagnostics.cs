using ClassIsland.Core.Abstractions.Services.SpeechService;
using ClassIsland.Shared;

namespace ClassIsland.ExamReminder.Services;

public sealed record PluginSpeechStatus(bool PluginEnabled, string EngineName, double? HostVolume, IReadOnlyList<string> Reasons);

public static class SpeechDiagnostics
{
    public static string ProviderName(ISpeechService speech) => speech.GetType().Name switch
    {
        "SystemSpeechService" => "系统 TTS",
        "EdgeTtsService" => "Edge TTS",
        "GptSoVitsService" => "GPT-SoVITS",
        _ => speech.GetType().Name
    };

    // A configuration snapshot, not an audio probe or proof of successful playback.
    public static PluginSpeechStatus Capture(bool pluginEnabled)
    {
        var speech = IAppHost.TryGetService<ISpeechService>();
        double? volume = ISpeechService.GlobalSettings?.SpeechVolume;
        var reasons = new List<string>();
        if (!pluginEnabled) reasons.Add("plugin_disabled");
        if (speech is null) reasons.Add("engine_unavailable");
        if (volume is null) reasons.Add("volume_unknown");
        else if (volume <= 0.001) reasons.Add("volume_zero");
        return new(pluginEnabled, speech is null ? string.Empty : ProviderName(speech), volume, reasons);
    }
}
