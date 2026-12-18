using Microsoft.AspNetCore.Identity;

namespace Flitzer.Application;

public class AppUser : IdentityUser<Guid>
{
    public required string DisplayName { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
