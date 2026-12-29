using Microsoft.AspNetCore.Identity;
using PickC.Modules.Identity.Domain.Entities;
using PickC.Modules.Identity.Domain.Interfaces;

namespace PickC.Modules.Identity.Application.Services;

public sealed class CustomerPasswordHasher : ICustomerPasswordHasher
{
    private readonly IPasswordHasher<CustomerCredential> _passwordHasher;

    public CustomerPasswordHasher(IPasswordHasher<CustomerCredential> passwordHasher)
    {
        _passwordHasher = passwordHasher;
    }

    public string HashPassword(string? password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        return _passwordHasher.HashPassword(new CustomerCredential(), password);
    }

    public PasswordVerificationResult VerifyPassword(
        string? hashedPassword,
        string? providedPassword)
    {
        if (string.IsNullOrWhiteSpace(hashedPassword)
            || string.IsNullOrEmpty(providedPassword))
        {
            return PasswordVerificationResult.Failed;
        }

        try
        {
            return _passwordHasher.VerifyHashedPassword(
                new CustomerCredential(), hashedPassword, providedPassword);
        }
        catch (Exception exception) when (
            exception is FormatException
                or ArgumentException
                or InvalidOperationException)
        {
            // Treat malformed stored values as failed verification. Do not
            // include credential data or parser details in outward results.
            return PasswordVerificationResult.Failed;
        }
    }
}
