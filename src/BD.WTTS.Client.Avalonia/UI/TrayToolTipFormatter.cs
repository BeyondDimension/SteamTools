using BD.WTTS.Client.Resources;
using BD.WTTS.Models;

namespace BD.WTTS.UI;

static class TrayToolTipFormatter
{
    // NOTIFYICONDATAW.szTip has 128 UTF-16 code units, including the terminating null.
    internal const int MaxLength = 127;
    const string NoTraffic = $"\n↑ {TrayAccelerationText.NoSample}\n↓ {TrayAccelerationText.NoSample}";
    static readonly string appTitle = $"{AssemblyInfo.Trademark} {NormalizeVersion(AssemblyInfo.InformationalVersion, AssemblyInfo.FileVersion)}";

    internal static string Format(TrayToggleState state, TrayTrafficSample? sample) =>
        Format(Strings.CommunityFix, TrayAccelerationText.StatusText(state), state, sample);

    internal static string Format(string label, string status, TrayToggleState state, TrayTrafficSample? sample)
    {
        var traffic = state == TrayToggleState.On ? NoTraffic : string.Empty;
        var remaining = MaxLength - appTitle.Length - 1;
        if (status.Length > remaining - traffic.Length)
            status = state.ToString();

        // Keep both rows complete even if a rate is too large to display in the available space.
        if (state == TrayToggleState.On && sample is { } value)
        {
            var upload = TrayAccelerationText.FormatTraffic(value.UploadBytesPerSecond, value.UploadedBytes);
            var download = TrayAccelerationText.FormatTraffic(value.DownloadBytesPerSecond, value.DownloadedBytes);
            var rows = $"\n↑ {upload}\n↓ {download}";
            if (rows.Length <= remaining - status.Length)
                traffic = rows;
        }

        // Omit the label if its translation would crowd out the status or the traffic rows.
        if (label.Length + 2 <= remaining - status.Length - traffic.Length)
            status = $"{label}: {status}";

        return $"{appTitle}\n{status}{traffic}";
    }

    internal static string NormalizeVersion(string? informationalVersion, string fileVersion)
    {
        var version = GetVersionPart(informationalVersion);
        if (version.Length == 0)
            version = GetVersionPart(fileVersion);
        return $"v{version}";
    }

    static string GetVersionPart(string? version)
    {
        if (version == null)
            return string.Empty;
        var metadata = version.IndexOf('+');
        return (metadata < 0 ? version : version[..metadata]).Trim().TrimStart('v', 'V').TrimStart();
    }

    internal static string LimitToWindowsLength(string text)
    {
        if (text.Length <= MaxLength)
            return text;
        var length = char.IsHighSurrogate(text[MaxLength - 1]) ? MaxLength - 1 : MaxLength;
        return text[..length];
    }
}
