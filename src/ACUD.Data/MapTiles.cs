using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace ACUD.Data;

public sealed record MapTile(byte[] Bytes, bool CacheHit);

public sealed class MapTileCache : IDisposable
{
    private readonly MemoryCache tiles = new(new MemoryCacheOptions { SizeLimit = 32 * 1024 * 1024 });
    private int _generation;

    internal int Generation => Volatile.Read(ref _generation);

    internal bool TryRead(object key, out byte[]? bytes) => tiles.TryGetValue(key, out bytes);

    internal void Save(object key, byte[] bytes)
    {
        if (bytes.Length <= 1024 * 1024)
            tiles.Set(key, bytes, new MemoryCacheEntryOptions
            {
                Size = bytes.Length + 512,
                AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(90)
            });
    }

    public void Clear()
    {
        Interlocked.Increment(ref _generation);
        tiles.Compact(1.0);
    }

    public void Dispose() => tiles.Dispose();
}

public sealed class MapTiles(ACUDDbContext db, MapTileCache cache)
{
    public const int MaxZoom = 17;
    private const double HalfGrid = 2097152;

    public static bool Valid(int z, int x, int y) =>
        z is >= 0 and <= MaxZoom && x >= 0 && y >= 0 && x < (1 << z) && y < (1 << z);

    public async Task<string> RevisionAsync(Guid actor, CancellationToken token)
    {
        var value = await db.Database.SqlQuery<string>($"""
            SELECT r.revision::text || ':' || coalesce((
               SELECT string_agg(g.layer_id || ':' || g.scope_id::text, ',' ORDER BY g.layer_id,g.scope_id)
               FROM auth.effective_grants g WHERE g.user_id={actor} AND g.action='View'
            ), '') AS "Value" FROM catalog.map_revision r
            """).SingleAsync(token);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{actor:D}:{cache.Generation}:{value}")));
    }

    public async Task<MapTile?> ReadAsync(Guid actor, string layer, Guid? scope, int z, int x, int y, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var access = await db.Database.SqlQuery<TileAccess>($"""
            SELECT r.revision AS "Revision", array(
                SELECT g.scope_id FROM auth.effective_grants g
                WHERE g.user_id={actor} AND g.layer_id={layer} AND g.action='View'
                    AND ({scope}::uuid IS NULL OR g.scope_id={scope})
                ORDER BY g.scope_id
            ) AS "Scopes"
            FROM catalog.map_revision r
            WHERE EXISTS (SELECT FROM catalog.layers l WHERE l.layer_id={layer} AND l.srid=22992)
            """).SingleOrDefaultAsync(token);
        if (access is null || access.Scopes.Length == 0) return null;

        var generation = cache.Generation;
        var key = new TileKey(generation, actor, layer, string.Join(',', access.Scopes), access.Revision, z, x, y);
        if (cache.TryRead(key, out var cached) && cached is not null)
            return new MapTile(cached, true);

        var width = HalfGrid * 2 / (1 << z);
        var left = -HalfGrid + x * width;
        var top = HalfGrid - y * width;
        var buffer = width / 64;
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            WITH tile AS (
                SELECT ST_MakeEnvelope({left},{top-width},{left+width},{top},22992) AS bounds
            ), candidates AS (
                SELECT f.feature_id, f.shape
                FROM catalog.feature_read f JOIN gis.feature_registry r USING (feature_id)
                CROSS JOIN tile t
                WHERE f.layer_id={layer} AND NOT r.archived AND f.shape && ST_Expand(t.bounds,{buffer})
                    AND EXISTS (SELECT FROM auth.feature_scopes s WHERE s.feature_id=f.feature_id
                        AND s.scope_id=ANY({access.Scopes}))
                ORDER BY f.feature_id LIMIT 15000
            ), encoded AS MATERIALIZED (
                SELECT c.feature_id::text AS feature_id, ST_AsMVTGeom(c.shape,t.bounds::box2d,4096,64,true) AS geom
                FROM candidates c CROSS JOIN tile t
            )
            SELECT coalesce(ST_AsMVT(encoded,'features',4096,'geom'),''::bytea) AS "Value"
            FROM encoded WHERE geom IS NOT NULL
            """).SingleAsync(token);
        await transaction.CommitAsync(token);
        cache.Save(key, bytes);
        return new MapTile(bytes, false);
    }

    private sealed record TileAccess(long Revision, Guid[] Scopes);
    private sealed record TileKey(int Generation, Guid Actor, string Layer, string Scopes, long Revision, int Z, int X, int Y);
}
