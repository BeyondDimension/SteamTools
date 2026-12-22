using BD.WTTS.Client.Resources;
using BD.WTTS.Models;

namespace BD.WTTS.UI;

static class TrayAccelerationText
{
    internal const string NoSample = "—";

    internal static string StatusText(TrayToggleState state) => state switch
    {
        TrayToggleState.Loading => Strings.Tray_AcceleratorLoading,
        TrayToggleState.Preparing => Strings.Tray_AcceleratorPreparing,
        TrayToggleState.Off => Strings.Off,
        TrayToggleState.Starting => Strings.Tray_AcceleratorStarting,
        TrayToggleState.On => Strings.On,
        TrayToggleState.Stopping => Strings.Tray_AcceleratorStopping,
        _ => Strings.Tray_AcceleratorUnavailable,
    };

    internal static string FormatTraffic(double bytesPerSecond, long totalBytes)
    {
        var (rate, rateUnit) = IOPath.GetDisplayFileSize(bytesPerSecond);
        var (total, totalUnit) = IOPath.GetDisplayFileSize(totalBytes);
        return $"{rate:0.#} {rateUnit}/s · {total:0.#} {totalUnit}";
    }
}
