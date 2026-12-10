namespace ACUD.Api.Security;

internal static class PdfFonts
{
    private static readonly Lazy<string> Css = new(BuildCss);

    public static string CairoStyleRules => Css.Value;

    private static string BuildCss()
    {
        var assembly = typeof(PdfFonts).Assembly;
        var sb = new System.Text.StringBuilder();
        AppendFont(sb, assembly, "ACUD.Api.Assets.Fonts.cairo-arabic-400-normal.woff2", 400);
        AppendFont(sb, assembly, "ACUD.Api.Assets.Fonts.cairo-arabic-700-normal.woff2", 700);
        AppendFont(sb, assembly, "ACUD.Api.Assets.Fonts.cairo-latin-400-normal.woff2", 400);
        AppendFont(sb, assembly, "ACUD.Api.Assets.Fonts.cairo-latin-700-normal.woff2", 700);
        return sb.ToString();
    }

    private static void AppendFont(System.Text.StringBuilder sb, System.Reflection.Assembly assembly, string name, int weight)
    {
        using var stream = assembly.GetManifestResourceStream(name);
        if (stream is null) return;
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        var b64 = Convert.ToBase64String(ms.ToArray());
        sb.Append($"@font-face{{font-family:'Cairo';font-style:normal;font-weight:{weight};font-display:swap;src:url('data:font/woff2;base64,{b64}') format('woff2');}}\n");
    }
}
