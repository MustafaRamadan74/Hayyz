using System.ComponentModel.DataAnnotations;
using System.Text;
using ExcelDataReader.Exceptions;
using Hayyiz.Api.Security;
using Hayyiz.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.VisualBasic.FileIO;

namespace Hayyiz.Api.Controllers;

public sealed record StageSheetInput(IFormFile File, [Required, StringLength(80)] string LayerId, Guid ScopeId,
    [Required, StringLength(100)] string SourceKey, [Required, StringLength(80)] string CandidateField,
    [StringLength(100)] string? Worksheet);
public sealed record SheetPreview(SheetImport Import, IReadOnlyList<StagedSheetRow> Rows);
public sealed record ProposeSheetLink([Range(2, int.MaxValue)] int RowNo, Guid FeatureId,
    [Range(typeof(long), "1", "9223372036854775807")] long BaseVersion);

[ApiController]
[Route("api/v1/sheets/staging")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class SheetStagingController(ParcelReads parcels, SheetStaging staging, IAuthorizationService authorization,
    ReviewWorkflow review) : ControllerBase
{
    private static readonly HashSet<string> MatchingFields = ["ID_sheets", "parcel_number", "id", "code", "name"];
    private Guid Actor => SessionAuthentication.UserId(User);

    [HttpGet]
    public async Task<ActionResult<List<SheetImport>>> List([FromQuery, Range(1, 10000)] int page = 1,
        CancellationToken token = default) => await staging.ListAsync(Actor, page, token);

    [HttpPost("{id:guid}/proposals")]
    public async Task<IActionResult> Propose(Guid id, ProposeSheetLink selection, CancellationToken token)
    {
        try
        {
            var key = await staging.ProposeAsync(Actor, id, selection.RowNo, selection.FeatureId, selection.BaseVersion, token);
            return CreatedAtAction(nameof(ReviewController.Read), "Review", new { id = key }, await review.ReadAsync(key, Actor, token));
        }
        catch (ReviewWorkflowException error)
        {
            return error.Failure switch
            {
                ReviewFailure.NotFound => NotFound(),
                ReviewFailure.Forbidden => Forbid(),
                ReviewFailure.Conflict => Problem(statusCode: 409, title: error.Message),
                _ => Problem(statusCode: 400, title: error.Message)
            };
        }
    }

    [HttpPost]
    [RequestSizeLimit(SheetFileReader.FileLimit + 65536)]
    public async Task<IActionResult> Stage([FromForm] StageSheetInput input, CancellationToken token)
    {
        var resource = new LayerScopeResource(input.LayerId, input.ScopeId);
        if (!(await authorization.AuthorizeAsync(User, resource, nameof(AccessAction.View))).Succeeded) return NotFound();
        if (!(await authorization.AuthorizeAsync(User, resource, nameof(AccessAction.ProposeEdit))).Succeeded) return Forbid();
        if (input.File.Length == 0) return BadRequest();
        if (input.File.Length > SheetFileReader.FileLimit) return StatusCode(413);
        var fields = await parcels.FieldsAsync(Actor, input.LayerId, token);
        if (!MatchingFields.Contains(input.CandidateField) || !fields.Any(f => f.Name == input.CandidateField))
            return BadRequest(new { message = "Select a supported matching field on the target layer." });
        var filename = Path.GetFileName(input.File.FileName.Replace('\\', '/'));
        if (filename.Length is 0 or > 240) return BadRequest();
        (string? worksheet, List<StagedSheetInput> rows) data;
        try
        {
            using var buffer = new MemoryStream((int)input.File.Length);
            await input.File.CopyToAsync(buffer, token);
            buffer.Position = 0;
            data = SheetFileReader.Read(buffer, Path.GetExtension(filename).ToLowerInvariant(), input.SourceKey, input.Worksheet);
        }
        catch (InvalidDataException error) { return BadRequest(new { message = error.Message }); }
        catch (Exception error) when (error is IOException or ExcelReaderException or MalformedLineException or DecoderFallbackException
            or System.Xml.XmlException or OverflowException)
        {
            return BadRequest(new { message = "The submitted sheet could not be read." });
        }
        var id = await staging.SaveAsync(Actor, input.LayerId, input.ScopeId, filename, data.worksheet,
            input.SourceKey, input.CandidateField, data.rows, token);
        return id == Guid.Empty ? Forbid() : CreatedAtAction(nameof(Preview), new { id }, new { importId = id });
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<SheetPreview>> Preview(Guid id, [FromQuery, Range(1, 1000)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 25, CancellationToken token = default)
    {
        var job = await staging.FindAsync(Actor, id, token);
        return job is null ? NotFound() : new SheetPreview(job, await staging.PreviewAsync(Actor, id, page, pageSize, token));
    }

    [HttpGet("{id:guid}/rows/{rowNo:int:min(2)}/matches")]
    public async Task<ActionResult<StagedSheetRow>> Matches(Guid id, int rowNo, [FromQuery, Range(1, 10000)] int page = 1,
        CancellationToken token = default)
    {
        var matches = await staging.PreviewAsync(Actor, id, 1, 1, token, rowNo, page);
        return matches.Count == 1 ? matches[0] : NotFound();
    }
}
