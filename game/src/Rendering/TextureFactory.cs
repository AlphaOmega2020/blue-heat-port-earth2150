using Earth2150.Formats.Tex;
using Godot;

namespace Earth2150.Rendering;

public static class TextureFactory
{
    /// <summary>Builds a Godot image from a TEX frame, keeping the original mip chain when it is complete.</summary>
    public static Image CreateImage(TexImage frame, bool mipmaps = true)
    {
        var fullChain = frame.Mips.Count == FullMipCount(frame.Width, frame.Height);
        Image image;
        if (mipmaps && fullChain)
        {
            var data = new byte[frame.Mips.Sum(m => m.Length)];
            var offset = 0;
            foreach (var mip in frame.Mips)
            {
                Buffer.BlockCopy(mip, 0, data, offset, mip.Length);
                offset += mip.Length;
            }

            image = Image.CreateFromData(frame.Width, frame.Height, true, Image.Format.Rgba8, data);
        }
        else
        {
            image = Image.CreateFromData(frame.Width, frame.Height, false, Image.Format.Rgba8, frame.Mips[0]);
            if (mipmaps)
                image.GenerateMipmaps();
        }

        return image;
    }

    public static ImageTexture CreateTexture(TexImage frame) => ImageTexture.CreateFromImage(CreateImage(frame));

    /// <summary>True if any texel is meaningfully transparent (used to pick alpha-tested materials).</summary>
    public static bool HasTransparency(TexImage frame)
    {
        var mip = frame.Mips[0];
        for (var i = 3; i < mip.Length; i += 4)
        {
            if (mip[i] < 128)
                return true;
        }

        return false;
    }

    private static int FullMipCount(int width, int height)
    {
        var count = 1;
        while (width > 1 || height > 1)
        {
            width = Math.Max(width / 2, 1);
            height = Math.Max(height / 2, 1);
            count++;
        }

        return count;
    }
}
