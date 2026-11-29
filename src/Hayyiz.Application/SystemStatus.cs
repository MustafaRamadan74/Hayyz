namespace Hayyiz.Application;

public sealed record HealthStatus(string Status);
public sealed record ReferenceGeometry(string Wkt, int Srid, double AreaSquareMetres);
