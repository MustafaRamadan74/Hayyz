using Hayyiz.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
var connection = builder.Configuration.GetConnectionString("Hayyiz")
    ?? throw new InvalidOperationException("Configure ConnectionStrings__Hayyiz before starting the API.");
builder.Services.AddDbContext<HayyizDbContext>(options =>
    options.UseNpgsql(connection, provider => provider.UseNetTopologySuite()));
builder.Services.AddIdentityCore<HayyizUser>()
    .AddRoles<IdentityRole<Guid>>()
    .AddEntityFrameworkStores<HayyizDbContext>();
builder.Services.AddScoped<ReviewPublication>();
builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();

var app = builder.Build();
app.UseExceptionHandler();
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "Hayyiz API v1"));
}
app.MapControllers();
app.Run();
