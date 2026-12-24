using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using OneRender.Fonts;
using OneRender.Image;
using OneRender.Style;
using OneRender.Text;

namespace RecursiveAI.OneWebRuntime.Layout;

// The font provider FontProviders.CreateDefault() makes, over font files read once for the process. A document's catalog takes its own
// @font-face rules, so each has one; the packaged files in it are the same bytes, which nothing writes. Read afresh for every document,
// they were some 8 MB of each, frames included.
internal static class PackagedFonts
{
    private static readonly ConcurrentDictionary<FontFaceInfo, byte[]> Files = new();

    public static TextFontProvider CreateProvider()
    {
        var catalog = new FontCatalog(null, new Aliases());
        foreach (FontFaceInfo info in DefaultFonts.Faces)
        {
            Add(catalog, info, Read(info));
        }

        // The faces of the opt-in packages follow, so they only supply what the others lack. A file shared by several faces is read once.
        foreach (OptionalFontPackage package in OptionalFonts.Packages)
        {
            string? file = null;
            byte[] bytes = [];
            foreach (FontFaceInfo info in package.Faces)
            {
                if (info.FileName != file)
                {
                    (file, bytes) = (info.FileName, Read(info));
                }

                if (info.FaceIndex == 0)
                {
                    Add(catalog, info, bytes);
                }
                else
                {
                    catalog.AddFont(OneFont.FontFace.Load(bytes, info.FaceIndex), info.Family, info.Weight, Style(info), info.Stretch);
                }
            }
        }

        // Last, the symbol face of the base package, unless an opt-in package brought the same face.
        foreach (FontFaceInfo info in DefaultFonts.FallbackFaces)
        {
            bool present = false;
            foreach (OptionalFontPackage package in OptionalFonts.Packages)
            {
                foreach (FontFaceInfo face in package.Faces)
                {
                    present |= face.Family == info.Family && face.Weight == info.Weight && face.Slant == info.Slant;
                }
            }

            if (!present)
            {
                Add(catalog, info, Read(info));
            }
        }

        return new TextFontProvider(catalog);
    }

    private static byte[] Read(FontFaceInfo info) => Files.GetOrAdd(info, static face => face.ReadAllBytes());

    private static FontStyleKind Style(FontFaceInfo info) => info.Slant == FontSlant.Italic ? FontStyleKind.Italic : FontStyleKind.Normal;

    private static void Add(FontCatalog catalog, FontFaceInfo info, byte[] bytes) => catalog.AddFont(bytes, info.Family, info.Weight, Style(info), info.Stretch);

    private sealed class Aliases : IFontFamilyAliases
    {
        public bool TryResolve(System.ReadOnlySpan<char> name, [NotNullWhen(true)] out string? family)
        {
            // These name the system UI font in Apple's browsers only. To pages elsewhere they are families that are not installed, and a
            // list of them with no generic family ends in the default serif (CSS Fonts 4 section 5.1).
            if (System.MemoryExtensions.Equals(name, "-apple-system", System.StringComparison.OrdinalIgnoreCase) || System.MemoryExtensions.Equals(name, "BlinkMacSystemFont", System.StringComparison.OrdinalIgnoreCase))
            {
                family = null;
                return false;
            }

            return DefaultFonts.TryResolveFamily(name, out family);
        }
    }
}
