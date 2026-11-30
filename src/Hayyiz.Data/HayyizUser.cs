using Microsoft.AspNetCore.Identity;

namespace Hayyiz.Data;

public sealed class HayyizUser : IdentityUser<Guid>
{
    public HayyizUser() => Id = Guid.NewGuid();

    public bool IsActive { get; set; } = true;
}
