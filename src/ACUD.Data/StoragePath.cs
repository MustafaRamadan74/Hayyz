using System.Text;

namespace ACUD.Data;

public sealed record IntakeStorage(string DefaultRootId, long? MaxStoredSourceBytes);

public static class StoragePath
{
    private static readonly HashSet<string> Devices = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static string Filename(string name)
    {
        var extension = Path.GetExtension(name);
        return Segment(Path.GetFileNameWithoutExtension(name), 96) + (extension.Length <= 12 ? extension : "");
    }

    public static string Segment(string value, int maximum)
    {
        var output = new StringBuilder();
        foreach (var rune in value.Normalize().EnumerateRunes())
        {
            if (output.Length + rune.Utf16SequenceLength > maximum) break;
            if (Rune.IsLetterOrDigit(rune) || rune.Value is '-' or '_') output.Append(rune);
            else if (output.Length > 0 && output[^1] != '-') output.Append('-');
        }
        var result = output.ToString().Trim('-');
        if (result.Length == 0) return "file";
        return Devices.Contains(result) ? "_" + result : result;
    }
}
