using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text;
using System.Text.Json;
using ACUD.Api.Assistant.Layouts;
using ACUD.Api.Security;
using ACUD.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ACUD.Api.Controllers;

public sealed record UpdateLayoutTemplateInput(
    [StringLength(160)] string? Name = null,
    [StringLength(16)] string? Orientation = null,
    string? SlotsJson = null,
    bool? IsActive = null);

[ApiController]
[Route("api/v1/layouts/templates")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class LayoutTemplatesController(
    ACUDDbContext db,
    AccessCatalog access,
    SvgMapBuilder mapBuilder,
    IHttpClientFactory clients) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken token)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await CanViewLayoutsAsync(actor, token)) return Forbid();

        var items = await db.LayoutTemplates
            .AsNoTracking()
            .Where(t => t.IsActive)
            .OrderByDescending(t => t.CreatedAt)
            .Select(t => new
            {
                t.TemplateId,
                t.Name,
                t.Orientation,
                t.MimeType,
                t.WidthPx,
                t.HeightPx,
                t.SlotsJson,
                t.CreatedAt,
                t.IsActive,
                BackgroundUrl = $"/api/v1/layouts/templates/{t.TemplateId}/background"
            })
            .ToListAsync(token);

        return Ok(items);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Read(Guid id, CancellationToken token)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await CanViewLayoutsAsync(actor, token)) return Forbid();

        var item = await db.LayoutTemplates
            .AsNoTracking()
            .Where(t => t.TemplateId == id)
            .Select(t => new
            {
                t.TemplateId,
                t.Name,
                t.Orientation,
                t.MimeType,
                t.WidthPx,
                t.HeightPx,
                t.SlotsJson,
                t.CreatedAt,
                t.IsActive,
                BackgroundUrl = $"/api/v1/layouts/templates/{t.TemplateId}/background"
            })
            .SingleOrDefaultAsync(token);

        return item is null ? NotFound() : Ok(item);
    }

    [HttpGet("{id:guid}/background")]
    public async Task<IActionResult> Background(Guid id, CancellationToken token)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await CanViewLayoutsAsync(actor, token)) return Forbid();

        var tpl = await db.LayoutTemplates
            .AsNoTracking()
            .Where(t => t.TemplateId == id)
            .Select(t => new { t.BackgroundBytes, t.MimeType })
            .SingleOrDefaultAsync(token);

        if (tpl is null || tpl.BackgroundBytes.Length == 0) return NotFound();
        return File(tpl.BackgroundBytes, tpl.MimeType);
    }

    [HttpPost]
    [RequestSizeLimit(16 * 1024 * 1024)]
    public async Task<IActionResult> Create(
        [FromForm] string name,
        [FromForm] string orientation = "portrait",
        [FromForm] int widthPx = 1240,
        [FromForm] int heightPx = 1754,
        [FromForm] string? slotsJson = null,
        IFormFile? background = null,
        CancellationToken token = default)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await CanManageTemplatesAsync(actor, token)) return Forbid();
        if (string.IsNullOrWhiteSpace(name)) return BadRequest(new { message = "Template name is required." });

        var normOrientation = string.Equals(orientation, "landscape", StringComparison.OrdinalIgnoreCase) ? "landscape" : "portrait";
        byte[] bgBytes;
        string mime = "image/png";

        if (background is { Length: > 0 })
        {
            if (background.Length > 15 * 1024 * 1024)
                return StatusCode(413, new { message = "Template background exceeds 15 MiB." });

            using var ms = new MemoryStream((int)background.Length);
            await background.CopyToAsync(ms, token);
            bgBytes = ms.ToArray();
            mime = DetectImageMime(bgBytes) ?? "";
            if (string.IsNullOrEmpty(mime))
                return BadRequest(new { message = "Supply a valid PNG, JPEG, or WebP background image." });
        }
        else
        {
            // Clean 1x1 white PNG pixel placeholder when creating custom layout skeleton
            bgBytes = Convert.FromHexString("89504e470d0a1a0a0000000d4948445200000001000000010802000000907753de0000000c49444154789c63f8ffff3f0005fe02fe0def46b80000000049454e44ae426082");
        }

        var slots = string.IsNullOrWhiteSpace(slotsJson)
            ? DefaultSlotsJson(normOrientation)
            : ValidateSlotsJson(slotsJson);
        if (slots is null) return BadRequest(new { message = "Invalid slotsJson schema." });

        var entity = new LayoutTemplateEntity
        {
            TemplateId = Guid.NewGuid(),
            Name = name.Trim(),
            Orientation = normOrientation,
            BackgroundBytes = bgBytes,
            MimeType = mime,
            WidthPx = Math.Clamp(widthPx, 400, 8000),
            HeightPx = Math.Clamp(heightPx, 400, 8000),
            SlotsJson = slots,
            CreatedBy = actor,
            CreatedAt = DateTimeOffset.UtcNow,
            IsActive = true
        };

        db.LayoutTemplates.Add(entity);
        await db.SaveChangesAsync(token);

        return CreatedAtAction(nameof(Read), new { id = entity.TemplateId }, new
        {
            entity.TemplateId,
            entity.Name,
            entity.Orientation,
            entity.MimeType,
            entity.WidthPx,
            entity.HeightPx,
            entity.SlotsJson,
            entity.CreatedAt,
            entity.IsActive,
            BackgroundUrl = $"/api/v1/layouts/templates/{entity.TemplateId}/background"
        });
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateLayoutTemplateInput input, CancellationToken token)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await CanManageTemplatesAsync(actor, token)) return Forbid();

        var tpl = await db.LayoutTemplates.SingleOrDefaultAsync(t => t.TemplateId == id, token);
        if (tpl is null) return NotFound();

        if (!string.IsNullOrWhiteSpace(input.Name)) tpl.Name = input.Name.Trim();
        if (!string.IsNullOrWhiteSpace(input.Orientation))
            tpl.Orientation = string.Equals(input.Orientation, "landscape", StringComparison.OrdinalIgnoreCase) ? "landscape" : "portrait";
        if (!string.IsNullOrWhiteSpace(input.SlotsJson))
        {
            var valid = ValidateSlotsJson(input.SlotsJson);
            if (valid is null) return BadRequest(new { message = "Invalid slotsJson schema." });
            tpl.SlotsJson = valid;
        }
        if (input.IsActive is bool active) tpl.IsActive = active;

        await db.SaveChangesAsync(token);
        return Ok(new
        {
            tpl.TemplateId,
            tpl.Name,
            tpl.Orientation,
            tpl.MimeType,
            tpl.WidthPx,
            tpl.HeightPx,
            tpl.SlotsJson,
            tpl.IsActive
        });
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken token)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await CanManageTemplatesAsync(actor, token)) return Forbid();

        var tpl = await db.LayoutTemplates.SingleOrDefaultAsync(t => t.TemplateId == id, token);
        if (tpl is null) return NotFound();
        tpl.IsActive = false;
        await db.SaveChangesAsync(token);
        return NoContent();
    }

    [HttpPost("{id:guid}/detect-slots")]
    public async Task<IActionResult> DetectSlots(Guid id, CancellationToken token)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await CanManageTemplatesAsync(actor, token)) return Forbid();

        var tpl = await db.LayoutTemplates.AsNoTracking().SingleOrDefaultAsync(t => t.TemplateId == id, token);
        if (tpl is null) return NotFound();

        // The editor uses these anchors to locate borders and sample the template's background.
        var detected = TemplateOverlayRenderer.ParseSlots(DefaultSlotsJson(tpl.Orientation));
        return Ok(new
        {
            templateId = tpl.TemplateId,
            orientation = tpl.Orientation,
            slots = detected
        });
    }

    [HttpGet("render-parcel")]
    public async Task<IActionResult> RenderParcel(
        [FromQuery] string parcelId,
        [FromQuery] Guid? templateId = null,
        [FromQuery] string orientation = "landscape",
        [FromQuery] string format = "pdf",
        [FromQuery] string lang = "ar",
        CancellationToken token = default)
    {
        var actor = SessionAuthentication.UserId(User);
        if (!await CanViewLayoutsAsync(actor, token)) return Forbid();
        if (string.IsNullOrWhiteSpace(parcelId)) return BadRequest();

        var parcelSvg = await mapBuilder.LoadParcelSvgAsync(actor, parcelId, token);
        if (parcelSvg is null) return NotFound();

        var arabic = string.Equals(lang, "ar", StringComparison.OrdinalIgnoreCase);
        LayoutTemplateEntity? tpl = null;
        if (templateId is Guid tid)
            tpl = await db.LayoutTemplates.AsNoTracking().SingleOrDefaultAsync(t => t.TemplateId == tid && t.IsActive, token);

        var effOrientation = tpl?.Orientation ?? (string.Equals(orientation, "landscape", StringComparison.OrdinalIgnoreCase) ? "landscape" : "portrait");
        var svgMarkup = tpl is not null && tpl.Name != StandardLayoutRenderer.RegisteredName
            ? TemplateOverlayRenderer.RenderCompositeSvg(tpl, parcelSvg, embedInlineBase64: true, null)
            : StandardLayoutRenderer.BuildSvg(parcelSvg, effOrientation, arabic).SvgMarkup;

        if (string.Equals(format, "svg", StringComparison.OrdinalIgnoreCase))
        {
            return File(Encoding.UTF8.GetBytes(svgMarkup), "image/svg+xml; charset=utf-8", $"acud-layout-{parcelSvg.ParcelNumber}.svg");
        }

        var printer = clients.CreateClient("parcel-pdf");
        if (printer.BaseAddress is null) return StatusCode(503);

        var html = StandardLayoutRenderer.WrapPrintHtml(svgMarkup, effOrientation, arabic);
        using var reqContent = new StringContent(html, Encoding.UTF8, "text/html");
        using var res = await printer.PostAsync("/render", reqContent, token);
        if (res.StatusCode != HttpStatusCode.OK) return StatusCode(503);

        var pdfBytes = await res.Content.ReadAsByteArrayAsync(token);
        Response.Headers.ContentLanguage = arabic ? "ar" : "en";
        Response.Headers.ContentDisposition = $"attachment; filename=\"acud-layout-{parcelSvg.ParcelNumber}.pdf\"";
        return File(pdfBytes, "application/pdf", $"acud-layout-{parcelSvg.ParcelNumber}.pdf");
    }

    private async Task<bool> CanViewLayoutsAsync(Guid actor, CancellationToken token)
    {
        var grants = await access.ListAsync(actor, token);
        return grants.Any(g => g.Action is nameof(AccessAction.View) or nameof(AccessAction.ManageLayout) or nameof(AccessAction.UseAssistant));
    }

    private async Task<bool> CanManageTemplatesAsync(Guid actor, CancellationToken token)
    {
        var grants = await access.ListAsync(actor, token);
        if (grants.Any(g => g.Action is nameof(AccessAction.ManageLayout) or nameof(AccessAction.PublishLayout) or nameof(AccessAction.ManageUsers)))
            return true;
        return await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM auth.user_roles ur JOIN auth.roles r ON r."Id" = ur."RoleId"
                WHERE ur."UserId" = {actor} AND r."Name" IN ('System Administrator','Board Member','GIS Reviewer','GIS Editor','Planning Sector Engineer')
            ) AS "Value"
            """).SingleAsync(token);
    }

    private static string? DetectImageMime(byte[] bytes)
    {
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) return "image/png";
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return "image/jpeg";
        if (bytes.Length >= 12 && bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F'
            && bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P') return "image/webp";
        return null;
    }

    private static string? ValidateSlotsJson(string raw)
    {
        try
        {
            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var slots = JsonSerializer.Deserialize<LayoutSlotDefinition[]>(raw, options);
            if (slots is not { Length: >= 1 and <= 7 } || !slots.Any(s => s?.Key == "map")) return null;
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var slot in slots)
            {
                if (slot is null || slot.Key is not ("map" or "parcel_number" or "district_name" or "project_name" or "total_area" or "landuse" or "developer")
                    || !keys.Add(slot.Key) || slot.Label?.Length > 100
                    || slot.XPct < 0 || slot.YPct < 0 || slot.WPct < 2 || slot.HPct < 2
                    || slot.XPct + slot.WPct > 100.001 || slot.YPct + slot.HPct > 100.001
                    || slot.FontSizePx is < 4 or > 160 || slot.FontWeight is < 100 or > 900
                    || !IsHexColor(slot.MaskBackgroundColor) || !IsHexColor(slot.TextColor))
                    return null;
            }
            return JsonSerializer.Serialize(slots, options);
        }
        catch (JsonException) { return null; }
    }

    private static bool IsHexColor(string? value) =>
        value is { Length: 7 } && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit);

    private static string DefaultSlotsJson(string orientation) => orientation == "landscape"
        ? """[{"key":"map","label":"Parcel Vector Map","xPct":4,"yPct":16,"wPct":58,"hPct":74,"maskBackgroundColor":"#f8fafc","fontSizePx":14},{"key":"parcel_number","label":"Parcel Code","xPct":4,"yPct":4,"wPct":58,"hPct":9,"maskBackgroundColor":"#ffffff","fontSizePx":26,"fontWeight":800},{"key":"district_name","label":"District","xPct":65,"yPct":16,"wPct":31,"hPct":12,"maskBackgroundColor":"#f8fafc","fontSizePx":17,"fontWeight":700},{"key":"total_area","label":"Area (m2 & Feddan)","xPct":65,"yPct":31,"wPct":31,"hPct":15,"maskBackgroundColor":"#f8fafc","fontSizePx":16,"fontWeight":700},{"key":"landuse","label":"Land Use","xPct":65,"yPct":49,"wPct":31,"hPct":15,"maskBackgroundColor":"#f8fafc","fontSizePx":15,"fontWeight":600},{"key":"developer","label":"Developer & License","xPct":65,"yPct":67,"wPct":31,"hPct":23,"maskBackgroundColor":"#f8fafc","fontSizePx":14,"fontWeight":500}]"""
        : """[{"key":"map","label":"Parcel Vector Map","xPct":6,"yPct":14,"wPct":88,"hPct":50,"maskBackgroundColor":"#f8fafc","fontSizePx":14},{"key":"parcel_number","label":"Parcel Code","xPct":6,"yPct":4,"wPct":42,"hPct":7,"maskBackgroundColor":"#ffffff","fontSizePx":24,"fontWeight":800},{"key":"district_name","label":"District","xPct":52,"yPct":4,"wPct":42,"hPct":7,"maskBackgroundColor":"#ffffff","fontSizePx":17,"fontWeight":700},{"key":"total_area","label":"Area (m2 & Feddan)","xPct":6,"yPct":67,"wPct":42,"hPct":8,"maskBackgroundColor":"#f8fafc","fontSizePx":16,"fontWeight":700},{"key":"landuse","label":"Land Use","xPct":52,"yPct":67,"wPct":42,"hPct":8,"maskBackgroundColor":"#f8fafc","fontSizePx":15,"fontWeight":600},{"key":"developer","label":"Developer & License","xPct":6,"yPct":78,"wPct":88,"hPct":12,"maskBackgroundColor":"#ffffff","fontSizePx":14,"fontWeight":500}]""";
}
