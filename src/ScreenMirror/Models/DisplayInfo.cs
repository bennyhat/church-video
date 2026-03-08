using System.Drawing;
using Vortice.DXGI;
using static Vortice.DXGI.DXGI;

namespace ScreenMirror.Models;

/// <summary>
/// Represents a physical display output discovered via DXGI.
/// Maps DXGI adapter/output indices to WinForms Screen objects.
/// </summary>
public sealed class DisplayInfo
{
    public required int AdapterIndex { get; init; }
    public required int OutputIndex { get; init; }
    public required string DeviceName { get; init; }
    public required string DisplayName { get; init; }
    public required Rectangle Bounds { get; init; }
    public required bool IsPrimary { get; init; }

    public override string ToString() =>
        $"{DisplayName} ({Bounds.Width}×{Bounds.Height}){(IsPrimary ? " ★ Primary" : "")}";

    /// <summary>
    /// Enumerates all active display outputs using DXGI, mapping each to
    /// its WinForms Screen equivalent for bounds and primary status.
    /// </summary>
    public static List<DisplayInfo> Enumerate()
    {
        var displays = new List<DisplayInfo>();

        using var factory = CreateDXGIFactory1<IDXGIFactory1>();

        for (int ai = 0; ; ai++)
        {
            IDXGIAdapter1? adapter;
            try { adapter = factory.GetAdapter1(ai); }
            catch { break; }

            using (adapter)
            {
                var adapterDesc = adapter.Description1;

                for (int oi = 0; ; oi++)
                {
                    IDXGIOutput? output;
                    try { output = adapter.GetOutput(oi); }
                    catch { break; }

                    using (output)
                    {
                        var desc = output.Description;

                        // DXGI gives us raw desktop coordinates (RECT)
                        var bounds = new Rectangle(
                            desc.DesktopCoordinates.Left,
                            desc.DesktopCoordinates.Top,
                            desc.DesktopCoordinates.Right - desc.DesktopCoordinates.Left,
                            desc.DesktopCoordinates.Bottom - desc.DesktopCoordinates.Top);

                        // Match to WinForms Screen by DeviceName for primary detection
                        var screen = Screen.AllScreens
                            .FirstOrDefault(s => s.DeviceName == desc.DeviceName);

                        displays.Add(new DisplayInfo
                        {
                            AdapterIndex = ai,
                            OutputIndex = oi,
                            DeviceName = desc.DeviceName,
                            DisplayName = $"Display {displays.Count + 1} — {adapterDesc.Description.TrimEnd('\0')}",
                            Bounds = bounds,
                            IsPrimary = screen?.Primary ?? false,
                        });
                    }
                }
            }
        }

        return displays;
    }
}
