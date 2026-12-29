namespace PickC.Modules.Identity.Domain.Entities;

public class CustomerCredential
{
    public string MobileNo { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string? PasswordHash { get; set; }
}
