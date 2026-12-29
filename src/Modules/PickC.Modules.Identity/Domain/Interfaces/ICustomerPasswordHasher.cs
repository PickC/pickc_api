using Microsoft.AspNetCore.Identity;

namespace PickC.Modules.Identity.Domain.Interfaces;

public interface ICustomerPasswordHasher
{
    string HashPassword(string? password);

    PasswordVerificationResult VerifyPassword(
        string? hashedPassword,
        string? providedPassword);
}
