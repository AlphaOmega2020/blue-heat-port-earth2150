using EarthTool.Common.Operations;
using EarthTool.MSH.Assets;
using EarthTool.MSH.Services;

namespace Earth2150.Formats.Msh;

/// <summary>Decodes MSH files through EarthTool's validated MSH v1 decoder.</summary>
public static class MeshDecoder
{
    private static readonly MshReader Reader = new();

    /// <param name="framedBytes">MSH bytes including the FF A1 D0 info header (see <see cref="Wd.WdArchive.ReadFramed"/>).</param>
    public static OperationResult<MeshAsset> Decode(byte[] framedBytes)
    {
        using var stream = new MemoryStream(framedBytes, writable: false);
        return Reader.ReadAsync(stream).GetAwaiter().GetResult();
    }
}
