using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PickC.Modules.Identity.Application.DTOs;
using PickC.Modules.Identity.Application.Services;
using PickC.Modules.Identity.Domain.Entities;
using PickC.Modules.Identity.Domain.Interfaces;
using PickC.Modules.Identity.Infrastructure.Data;

namespace PickC.IntegrationTests;

public sealed class CustomerAuthenticationTests
{
    private const string MobileNo = "+15555550123";
    private const string LegacyPassword = "Legacy-test-password-42!";
    private const string HashedPassword = "Hashed-test-password-93!";

    [Fact]
    public async Task LoginCustomerAsync_AuthenticatesWithHashAndIgnoresLegacyPassword()
    {
        var hasher = CreateHasher();
        var hash = hasher.HashPassword(HashedPassword);
        var fixture = await CreateFixtureAsync(new CustomerCredential
        {
            MobileNo = MobileNo,
            Password = LegacyPassword,
            PasswordHash = hash
        }, hasher);

        var response = await fixture.Service.LoginCustomerAsync(
            MobileNo, HashedPassword, null, null);

        AssertSuccessfulLogin(response, fixture);
        AssertCredentialUnchanged(fixture, LegacyPassword, hash);
    }

    [Fact]
    public async Task LoginCustomerAsync_DoesNotFallBackToLegacyPasswordWhenHashFails()
    {
        var hash = CreateHasher().HashPassword(HashedPassword);
        var fixture = await CreateFixtureAsync(new CustomerCredential
        {
            MobileNo = MobileNo,
            Password = LegacyPassword,
            PasswordHash = hash
        });

        var response = await fixture.Service.LoginCustomerAsync(
            MobileNo, LegacyPassword, null, null);

        await AssertFailedLoginAsync(response, fixture);
        AssertCredentialUnchanged(fixture, LegacyPassword, hash);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-framework-hash")]
    public async Task LoginCustomerAsync_RejectsNonNullInvalidHashWithoutLegacyFallback(
        string invalidHash)
    {
        var fixture = await CreateFixtureAsync(new CustomerCredential
        {
            MobileNo = MobileNo,
            Password = LegacyPassword,
            PasswordHash = invalidHash
        });

        var response = await fixture.Service.LoginCustomerAsync(
            MobileNo, LegacyPassword, null, null);

        await AssertFailedLoginAsync(response, fixture);
        AssertCredentialUnchanged(fixture, LegacyPassword, invalidHash);
    }

    [Fact]
    public async Task LoginCustomerAsync_AllowsRehashNeededWithoutChangingCredential()
    {
        var legacyHasher = new PasswordHasher<CustomerCredential>(
            Options.Create(new PasswordHasherOptions
            {
                CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV2
            }));
        var legacyHash = legacyHasher.HashPassword(
            new CustomerCredential { MobileNo = MobileNo }, HashedPassword);
        var fixture = await CreateFixtureAsync(new CustomerCredential
        {
            MobileNo = MobileNo,
            Password = LegacyPassword,
            PasswordHash = legacyHash
        });

        var response = await fixture.Service.LoginCustomerAsync(
            MobileNo, HashedPassword, null, null);

        AssertSuccessfulLogin(response, fixture);
        AssertCredentialUnchanged(fixture, LegacyPassword, legacyHash);
    }

    [Fact]
    public async Task LoginCustomerAsync_AuthenticatesLegacyAccountWithoutMigratingCredential()
    {
        var fixture = await CreateFixtureAsync(new CustomerCredential
        {
            MobileNo = MobileNo,
            Password = LegacyPassword,
            PasswordHash = null
        });

        var response = await fixture.Service.LoginCustomerAsync(
            MobileNo, LegacyPassword, null, null);

        AssertSuccessfulLogin(response, fixture);
        AssertCredentialUnchanged(fixture, LegacyPassword, null);
    }

    [Fact]
    public async Task LoginCustomerAsync_RejectsIncorrectLegacyPasswordWithoutChangingCredential()
    {
        var fixture = await CreateFixtureAsync(new CustomerCredential
        {
            MobileNo = MobileNo,
            Password = LegacyPassword,
            PasswordHash = null
        });

        var response = await fixture.Service.LoginCustomerAsync(
            MobileNo, "incorrect-synthetic-password", null, null);

        await AssertFailedLoginAsync(response, fixture);
        AssertCredentialUnchanged(fixture, LegacyPassword, null);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task LoginCustomerAsync_RejectsEmptySubmittedPassword(string password)
    {
        var fixture = await CreateFixtureAsync(new CustomerCredential
        {
            MobileNo = MobileNo,
            Password = LegacyPassword
        });

        var response = await fixture.Service.LoginCustomerAsync(
            MobileNo, password, null, null);

        await AssertFailedLoginAsync(response, fixture);
        AssertCredentialUnchanged(fixture, LegacyPassword, null);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task LoginCustomerAsync_RejectsUnusableLegacyCredential(string legacyPassword)
    {
        var fixture = await CreateFixtureAsync(new CustomerCredential
        {
            MobileNo = MobileNo,
            Password = legacyPassword,
            PasswordHash = null
        });

        var response = await fixture.Service.LoginCustomerAsync(
            MobileNo, LegacyPassword, null, null);

        await AssertFailedLoginAsync(response, fixture);
        AssertCredentialUnchanged(fixture, legacyPassword, null);
    }

    [Fact]
    public async Task LoginCustomerAsync_NonexistentCustomerDoesNotGenerateTokens()
    {
        var fixture = await CreateFixtureAsync(customer: null);

        var response = await fixture.Service.LoginCustomerAsync(
            MobileNo, LegacyPassword, null, null);

        await AssertFailedLoginAsync(response, fixture);
    }

    [Fact]
    public async Task LoginCustomerAsync_ResponseDoesNotExposeCredentialFields()
    {
        var hash = CreateHasher().HashPassword(HashedPassword);
        var fixture = await CreateFixtureAsync(new CustomerCredential
        {
            MobileNo = MobileNo,
            Password = LegacyPassword,
            PasswordHash = hash
        });

        var response = await fixture.Service.LoginCustomerAsync(
            MobileNo, HashedPassword, null, null);

        Assert.NotNull(response);
        var json = JsonSerializer.Serialize(response);
        Assert.DoesNotContain("\"Password\"", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"PasswordHash\"", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(LegacyPassword, json, StringComparison.Ordinal);
        Assert.DoesNotContain(hash, json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoginDriverAsync_RetainsExistingLegacyPasswordBehavior()
    {
        await using var context = CreateContext();
        var tokenService = new RecordingJwtTokenService();
        context.DriverCredentials.Add(new DriverCredential
        {
            DriverId = "synthetic-driver-1",
            Password = LegacyPassword,
            MobileNo = "5555550123",
            VehicleNo = "TEST-123",
            Status = true
        });
        await context.SaveChangesAsync();
        var service = CreateService(context, tokenService);

        var response = await service.LoginDriverAsync(
            "synthetic-driver-1", LegacyPassword, null, null);

        Assert.NotNull(response);
        Assert.Equal("DRIVER", response.UserType);
        Assert.Equal(1, tokenService.AccessTokenGenerationCount);
        Assert.Equal(1, tokenService.RefreshTokenGenerationCount);
    }

    private static CustomerPasswordHasher CreateHasher() =>
        new(new PasswordHasher<CustomerCredential>());

    private static async Task<Fixture> CreateFixtureAsync(
        CustomerCredential? customer,
        ICustomerPasswordHasher? hasher = null)
    {
        var context = CreateContext();
        if (customer is not null)
        {
            context.CustomerCredentials.Add(customer);
            await context.SaveChangesAsync();
        }

        var tokenService = new RecordingJwtTokenService();
        var service = CreateService(context, tokenService, hasher);
        return new Fixture(context, service, tokenService, customer);
    }

    private static IdentityDbContext CreateContext() => new(
        new DbContextOptionsBuilder<IdentityDbContext>()
            .UseInMemoryDatabase($"CustomerAuthenticationTests-{Guid.NewGuid():N}")
            .Options);

    private static AuthService CreateService(
        IdentityDbContext context,
        RecordingJwtTokenService tokenService,
        ICustomerPasswordHasher? hasher = null) =>
        new(
            context,
            tokenService,
            Options.Create(new JwtSettings
            {
                AccessTokenExpirationMinutes = 60,
                RefreshTokenExpirationDays = 30
            }),
            hasher ?? CreateHasher());

    private static void AssertSuccessfulLogin(LoginResponseDto? response, Fixture fixture)
    {
        Assert.NotNull(response);
        Assert.Equal("CUSTOMER", response.UserType);
        Assert.Equal(MobileNo, response.UserId);
        Assert.Equal(3600, response.ExpiresIn);
        Assert.Equal(1, fixture.TokenService.AccessTokenGenerationCount);
        Assert.Equal(1, fixture.TokenService.RefreshTokenGenerationCount);
    }

    private static async Task AssertFailedLoginAsync(LoginResponseDto? response, Fixture fixture)
    {
        Assert.Null(response);
        Assert.Equal(0, fixture.TokenService.AccessTokenGenerationCount);
        Assert.Equal(0, fixture.TokenService.RefreshTokenGenerationCount);
        Assert.Equal(0, await fixture.Context.CustomerLogins.CountAsync());
        Assert.Equal(0, await fixture.Context.RefreshTokens.CountAsync());
    }

    private static void AssertCredentialUnchanged(
        Fixture fixture,
        string expectedPassword,
        string? expectedHash)
    {
        Assert.NotNull(fixture.Customer);
        Assert.Equal(expectedPassword, fixture.Customer.Password);
        Assert.Equal(expectedHash, fixture.Customer.PasswordHash);
    }

    private sealed record Fixture(
        IdentityDbContext Context,
        AuthService Service,
        RecordingJwtTokenService TokenService,
        CustomerCredential? Customer);

    private sealed class RecordingJwtTokenService : IJwtTokenService
    {
        public int AccessTokenGenerationCount { get; private set; }
        public int RefreshTokenGenerationCount { get; private set; }

        public string GenerateAccessToken(string userId, string userType, string mobileNo)
        {
            AccessTokenGenerationCount++;
            return "synthetic-access-token";
        }

        public string GenerateRefreshToken()
        {
            RefreshTokenGenerationCount++;
            return "synthetic-refresh-token";
        }

        public System.Security.Claims.ClaimsPrincipal? ValidateToken(string token) => null;
    }
}
