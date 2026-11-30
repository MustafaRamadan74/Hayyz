using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;

namespace Hayyiz.Data;

internal static class SourceModel
{
    public static void Configure(ModelBuilder model)
    {
        using var stream = typeof(SourceModel).Assembly.GetManifestResourceStream("Hayyiz.Data.Schema.baseline-v1.json")
            ?? throw new InvalidOperationException("Missing source schema.");
        using var document = JsonDocument.Parse(stream);
        foreach (var domain in document.RootElement.GetProperty("coded_domains").EnumerateObject())
        {
            var codes = model.SharedTypeEntity<Dictionary<string, object>>(domain.Name);
            codes.ToTable(domain.Name, "ref");
            codes.IndexerProperty<int>("code").ValueGeneratedNever();
            codes.IndexerProperty<string>("label").IsRequired();
            codes.HasKey("code");
        }
        foreach (var table in document.RootElement.GetProperty("tables").EnumerateArray())
        {
            var name = table.GetProperty("name").GetString()!;
            var entity = model.SharedTypeEntity<Dictionary<string, object>>(name);
            entity.ToTable(name, table.GetProperty("shape").ValueKind == JsonValueKind.Null ? "ref" : "gis");
            foreach (var field in table.GetProperty("fields").EnumerateArray())
            {
                var column = field[0].GetString()!;
                var store = field[2].GetString()!;
                var nullable = field[3].GetBoolean();
                var type = field[1].GetString() switch
                {
                    "esriFieldTypeOID" => typeof(int),
                    "esriFieldTypeInteger" => typeof(int),
                    "esriFieldTypeSmallInteger" => typeof(short),
                    "esriFieldTypeDouble" => typeof(double),
                    "esriFieldTypeDate" => typeof(DateTime),
                    "esriFieldTypeGeometry" => typeof(MultiPolygon),
                    "esriFieldTypeString" => typeof(string),
                    _ => throw new InvalidOperationException($"Unknown source type for {name}.{column}")
                };
                if (nullable && type.IsValueType) type = typeof(Nullable<>).MakeGenericType(type);
                var property = entity.IndexerProperty(type, column).IsRequired(!nullable);
                if (column == "OBJECTID") property.HasColumnType("integer").UseIdentityByDefaultColumn();
                else property.HasColumnType(store);
                if (field[6].GetString() is string alias) property.HasComment(alias);
                if (field[5].GetString() is string domain)
                    entity.HasOne(domain, null).WithMany().HasForeignKey(column).OnDelete(DeleteBehavior.Restrict);
            }
            entity.HasKey("OBJECTID");
        }
        var issues = model.SharedTypeEntity<Dictionary<string, object>>("source_discrepancies");
        issues.ToTable("source_discrepancies", "imports");
        foreach (var column in new[] { "source_hash", "layer_name", "row_hash", "reason" })
            issues.IndexerProperty<string>(column).IsRequired();
        issues.IndexerProperty<long>("source_oid");
        issues.IndexerProperty<string>("payload").HasColumnType("jsonb").IsRequired();
        issues.HasKey("source_hash", "layer_name", "source_oid", "row_hash");
    }
}
