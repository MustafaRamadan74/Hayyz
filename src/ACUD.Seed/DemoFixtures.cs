using ACUD.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ACUD.Seed;

internal static class DemoFixtures
{
    private static readonly Guid Clerk = DemoAccount.Active[0].Id;
    private static readonly Guid Editor = DemoAccount.Active[1].Id;
    private const string Bundle = "small-v1";

    public static async Task ApplyAsync(ACUDDbContext db, string profile, bool legacyFixtures = false)
    {
        if (profile is "city50" or "nac259")
        {
            await ApplyCityAsync(db);
            if (profile == "nac259") await ApplyNacAsync(db);
            return;
        }
        var extra = profile switch
        {
            "small" => 0,
            "medium" => 1000,
            "stress" => 10000,
            _ => throw new InvalidOperationException("Select a seed profile: small, medium, stress, city50 or nac259.")
        };
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(22992, 601)");
        var accountIds = (legacyFixtures ? DemoAccount.Legacy : DemoAccount.Active).Select(account => account.Id).ToArray();
        if (await db.Users.CountAsync(user => accountIds.Contains(user.Id)) != accountIds.Length)
            throw new InvalidOperationException("Run accounts provision --if-missing before adding demo fixtures.");
        await db.Database.ExecuteSqlAsync($"""
            SELECT set_config('hayyiz.actor_id', {DemoAccount.Active[3].Id.ToString()}, true)
            """);
        if (!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT FROM demo.completed_bundles WHERE bundle_key={Bundle}) AS "Value"
                """).SingleAsync())
        {
            await ExecuteResourceAsync(db, "demo-small.sql");
            await AddDocumentsAsync(db);
            await AddImportSamplesAsync(db);
            await db.Database.ExecuteSqlAsync($"INSERT INTO demo.completed_bundles (bundle_key) VALUES ({Bundle})");
        }
        const string operationalGrants = "operational-grants-v1";
        if (!legacyFixtures && !await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM demo.completed_bundles WHERE bundle_key={operationalGrants}) AS "Value"
            """).SingleAsync())
        {
            await ExecuteResourceAsync(db, "demo-operational.sql");
            await db.Database.ExecuteSqlAsync($"INSERT INTO demo.completed_bundles (bundle_key) VALUES ({operationalGrants})");
        }
        if (extra > 0)
        {
            await db.Database.ExecuteSqlAsync($"""
                SELECT set_config('hayyiz.perf_count', {extra.ToString(System.Globalization.CultureInfo.InvariantCulture)}, true)
                """);
            await ExecuteResourceAsync(db, "demo-perf.sql");
        }
        await transaction.CommitAsync();
        Console.WriteLine($"Demo fixtures are ready for profile {profile}.");
    }

    private static async Task ApplyNacAsync(ACUDDbContext db)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(22992, 601)");
        await db.Database.ExecuteSqlAsync($"SELECT set_config('hayyiz.actor_id', {DemoAccount.Active[3].Id.ToString()}, true)");
        await ExecuteResourceAsync(db, "demo-nac259.sql");
        await transaction.CommitAsync();
        Console.WriteLine("NAC seed checked: 259 new-source parcels and the original City50 records.");
    }

    private static async Task ApplyCityAsync(ACUDDbContext db)
    {
        const string bundle = "city50-v1";
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(22992, 601)");
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM demo.completed_bundles WHERE bundle_key={bundle}) AS "Value"
            """).SingleAsync())
        {
            Console.WriteLine("The city50 fixtures already exist.");
            return;
        }
        var accountIds = DemoAccount.Active.Select(account => account.Id).ToArray();
        if (await db.Users.CountAsync(user => accountIds.Contains(user.Id)) != accountIds.Length)
            throw new InvalidOperationException("Provision the demo accounts before adding city50 fixtures.");
        await db.Database.ExecuteSqlAsync($"""
            SELECT set_config('hayyiz.actor_id', {DemoAccount.Active[3].Id.ToString()}, true)
            """);
        await ExecuteResourceAsync(db, "demo-city50.sql");
        if (Environment.GetEnvironmentVariable("ACUD_ENVIRONMENT") == "HostedDemo")
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO docs.mirror_destinations (scope_id,root_id,preferred)
                SELECT scope_id,'hosted-demo',true FROM auth.scopes WHERE scope_id IN
                    ('a6100000-0000-4000-8000-000000000001','a6100000-0000-4000-8000-000000000002')
                ON CONFLICT DO NOTHING;
                """);
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM demo.completed_bundles WHERE bundle_key={Bundle}) AS "Value"
            """).SingleAsync())
            await ExecuteResourceAsync(db, "demo-city-grants.sql");
        const string operationalGrants = "operational-grants-v1";
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM demo.completed_bundles WHERE bundle_key={operationalGrants}) AS "Value"
            """).SingleAsync())
        {
            await ExecuteResourceAsync(db, "demo-operational.sql");
            await db.Database.ExecuteSqlAsync($"INSERT INTO demo.completed_bundles (bundle_key) VALUES ({operationalGrants})");
        }
        await AddCityDocumentsAsync(db);
        await db.Database.ExecuteSqlAsync($"INSERT INTO demo.completed_bundles (bundle_key) VALUES ({bundle})");
        await transaction.CommitAsync();
        Console.WriteLine("The city50 fixture includes 25 parcels per scope.");
    }

    private static async Task AddCityDocumentsAsync(ACUDDbContext db)
    {
        var allocation = await AddFeatureDocumentAsync(db, 50, "city50-1", "City allocation",
            "allocation.pdf", "application/pdf");
        await AppendVersionAsync(db, allocation, "revision.pdf", "application/pdf", 2);
        await AddFeatureDocumentAsync(db, 51, "city50-2", "City allocation workbook",
            "allocation.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        await AddFeatureDocumentAsync(db, 52, "city50-3", "City parcel photo", "survey.jpg", "image/jpeg");
        await AddFeatureDocumentAsync(db, 53, "city50-4", "City training notice", "city50-notice.png", "image/png");
    }

    private static async Task ExecuteResourceAsync(ACUDDbContext db, string name)
    {
        using var reader = new StreamReader(DevelopmentSetup.Resource(name));
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction()
            ?? throw new InvalidOperationException("Fixture SQL requires an active transaction.");
        var sql = await reader.ReadToEndAsync();
        if (name == "demo-nac259.sql")
        {
            using var dataset = new StreamReader(DevelopmentSetup.Resource("nac_real_lands_final.geojson"));
            var geoJson = await dataset.ReadToEndAsync();
            if (geoJson.Contains("$nac259$", StringComparison.Ordinal)) throw new InvalidOperationException("Invalid NAC dataset delimiter.");
            sql = sql.Replace("__NAC259_GEOJSON__", geoJson, StringComparison.Ordinal);
        }
        command.CommandText = name == "demo-city50.sql" ? Round7Footprints.Bind(sql) : sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task AddDocumentsAsync(ACUDDbContext db)
    {
        await AddFeatureDocumentAsync(db, 1, "parcel-a-20", "Allocation decision", "allocation.pdf", "application/pdf");
        await AddFeatureDocumentAsync(db, 2, "parcel-a-20", "Handover record", "handover.pdf", "application/pdf");
        await AddFeatureDocumentAsync(db, 3, "parcel-a-20", "Survey plan", "survey.jpg", "image/jpeg");
        var revised = await AddFeatureDocumentAsync(db, 4, "parcel-a-21", "Revised document", "handover.pdf", "application/pdf");
        await AppendVersionAsync(db, revised, "revision.pdf", "application/pdf", 2);

        var messageDocument = Numbered("a6500000", 5);
        var message = Numbered("a6410000", 1);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO docs.documents (document_id,context,title,created_by)
            VALUES ({messageDocument},'message','Survey attachment',{Clerk});
            INSERT INTO chat.message_documents (message_id,document_id) VALUES ({message},{messageDocument});
            """);
        await AppendVersionAsync(db, messageDocument, "survey.jpg", "image/jpeg", 1);
    }

    private static async Task<Guid> AddFeatureDocumentAsync(ACUDDbContext db, int index, string key,
        string title, string filename, string contentType)
    {
        var document = Numbered("a6500000", index);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO docs.documents (document_id,context,title,created_by)
            VALUES ({document},'feature',{title},{Clerk});
            INSERT INTO docs.feature_documents (feature_id,document_id)
            SELECT feature_id,{document} FROM demo.feature_keys WHERE fixture_key={key};
            """);
        await AppendVersionAsync(db, document, filename, contentType, 1);
        return document;
    }

    private static async Task AppendVersionAsync(ACUDDbContext db, Guid document, string filename, string contentType, int version)
    {
        // The document key scopes upload-key uniqueness. These timestamps keep the two sample versions one day apart.
        var key = Numbered("a6510000", version);
        var date = new DateOnly(2025, 1, 10 + version);
        var bytes = await ReadSampleAsync(filename);
        var created = await db.Database.SqlQuery<int>($"""
            SELECT docs.append_version({document},{Clerk},{key},{filename},{contentType},{bytes},{date}) AS "Value"
            """).SingleAsync();
        var timestamp = new DateTime(2025, 1, 10 + version, 9, 0, 0, DateTimeKind.Utc);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE docs.document_versions SET uploaded_at={timestamp} WHERE document_id={document} AND version_no={created}
            """);
    }

    private static async Task AddImportSamplesAsync(ACUDDbContext db)
    {
        (string File, string Layer, string? Crs)[] files =
        [
            ("allocation.csv", "Demo imports CSV", null),
            ("allocation.xlsx", "Demo imports XLSX", null),
            ("parcels.zip", "Demo import parcels", "EPSG:22992"),
            ("points.zip", "Demo import points", "EPSG:22992"),
            ("survey.dxf", "Demo CAD reference", "EPSG:22992")
        ];
        for (var i = 0; i < files.Length; i++)
        {
            var (file, layer, crs) = files[i];
            var job = Numbered("a6600000", i + 1);
            var bytes = await ReadSampleAsync(file);
            var status = i == 2 ? "preview_ready" : "queued";
            var checkpoint = i == 2 ? 3 : 1;
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO imports.jobs (job_id,requested_by,client_job_id,original_filename,source_content,
                                          requested_layer_name,source_crs,status,next_source_row)
                VALUES ({job},{Editor},{job},{file},{bytes},{layer},{crs},{status},{checkpoint});
                """);
        }
        var parcelJob = Numbered("a6600000", 3);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO imports.proposed_layer_fields (job_id,ordinal,field_name,data_type,nullable)
                VALUES ({parcelJob},1,'parcel_number','text',false);
            INSERT INTO imports.staged_features (job_id,source_row,source_key,source_values,mapped_values,shape,status,errors)
                VALUES ({parcelJob},1,'IMPORT 01',jsonb_build_object('parcel_no','IMPORT 01'),
                        jsonb_build_object('parcel_number','IMPORT 01'),
                        ST_Multi(ST_MakeEnvelope(650300,750200,650340,750230,22992)),'ready',jsonb_build_array()),
                       ({parcelJob},2,'IMPORT 02',jsonb_build_object('parcel_no','IMPORT 02'),NULL,
                        ST_Multi(ST_GeomFromText('POLYGON((650350 750200,650390 750240,650350 750240,650390 750200,650350 750200))',22992)),
                        'rejected',jsonb_build_array(jsonb_build_object('code','self_intersection')));
            """);
    }

    private static async Task<byte[]> ReadSampleAsync(string filename)
    {
        await using var stream = DevelopmentSetup.Resource("sample." + filename);
        using var bytes = new MemoryStream();
        await stream.CopyToAsync(bytes);
        return bytes.ToArray();
    }

    private static Guid Numbered(string prefix, int index) => Guid.Parse($"{prefix}-0000-4000-8000-{index:D12}");
}
