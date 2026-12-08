using Microsoft.AspNetCore.Identity;

namespace ACUD.Data;

public sealed class ACUDUser : IdentityUser<Guid>
{
    public ACUDUser() => Id = Guid.NewGuid();

    public bool IsActive { get; set; } = true;
}
