namespace EzgmHub.Models;

/// <summary>
/// Immutable startup hardware capability snapshot passed to the UI and input/optimizer services.
/// Enables full hardware control on AYANEO &amp; AMD Ryzen handhelds while keeping general Windows PCs clean and warning-free.
/// </summary>
public sealed record HardwareCapabilities(
    string Vendor,
    string ModelName,
    bool IsAyaneoDevice,
    bool IsAmdApu,
    bool SupportsTdp,
    bool SupportsFanControl,
    bool SupportsRgb,
    bool SupportsChargeLimit,
    bool SupportsHardwareButtons,
    bool HasBattery
);
