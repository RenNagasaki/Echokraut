using Echokraut.Localization;

namespace Echokraut.Helper.Functional;

/// <summary>Install-bar texts shared by the AllTalk and EchokrauTTS instance services, in the game language.</summary>
public static class InstallStatusText
{
    internal const string Done = "Done";
    internal const string DownloadingVoices = "Downloading voices...";
    internal const string VoiceProgressFormat = "Voices — {0} ({1}/{2})";
    internal const string FailedFormat = "Failed: {0}";

    internal static readonly string[] Keys = [Done, DownloadingVoices, VoiceProgressFormat, FailedFormat];

    public static string DoneText => Loc.S(Done);
    public static string DownloadingVoicesText => Loc.S(DownloadingVoices);
    public static string VoiceProgress(string label, int current, int total) => string.Format(Loc.S(VoiceProgressFormat), label, current, total);
    public static string Failed(string reason) => string.Format(Loc.S(FailedFormat), reason);
}
