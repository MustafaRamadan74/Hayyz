namespace ACUD.Data;

public static class Round7Footprints
{
    public static string Bind(string sql)
    {
        using var data = typeof(Round7Footprints).Assembly.GetManifestResourceStream("ACUD.Data.Schema.round7-nac-footprints.json")
            ?? throw new InvalidOperationException("Missing NAC footprint data.");
        using var reader = new StreamReader(data);
        return sql.Replace("__ROUND7_FOOTPRINTS__", reader.ReadToEnd(), StringComparison.Ordinal);
    }
}