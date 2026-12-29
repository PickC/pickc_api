using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PickC.Modules.Identity;
using PickC.Modules.Identity.Application.Services;
using PickC.Modules.Identity.Domain.Entities;
using PickC.Modules.Identity.Domain.Interfaces;
using PickC.Modules.Identity.Infrastructure.Data;
using PickC.Modules.Master.Domain.Entities;
using PickC.Modules.Master.Infrastructure.Data;

namespace PickC.IntegrationTests;

public sealed class CustomerPasswordHasherTests
{
    private const string SyntheticPassword = "Synthetic-PickC-password-42!";

    private static CustomerPasswordHasher CreateHasher() =>
        new(new PasswordHasher<CustomerCredential>());

    [Fact]
    public void HashPassword_ReturnsAHashThatIsNotThePlaintext()
    {
        var hash = CreateHasher().HashPassword(SyntheticPassword);

        hash.Should().NotBe(SyntheticPassword);
        hash.Should().NotContain(SyntheticPassword);
    }

    [Fact]
    public void VerifyPassword_AcceptsTheCorrectPassword()
    {
        var hasher = CreateHasher();
        var hash = hasher.HashPassword(SyntheticPassword);

        hasher.VerifyPassword(hash, SyntheticPassword)
            .Should().Be(PasswordVerificationResult.Success);
    }

    [Fact]
    public void VerifyPassword_RejectsAnIncorrectPassword()
    {
        var hasher = CreateHasher();
        var hash = hasher.HashPassword(SyntheticPassword);

        hasher.VerifyPassword(hash, "Different-synthetic-password")
            .Should().Be(PasswordVerificationResult.Failed);
    }

    [Fact]
    public void HashPassword_UsesDifferentSaltsForTheSamePassword()
    {
        var hasher = CreateHasher();

        var firstHash = hasher.HashPassword(SyntheticPassword);
        var secondHash = hasher.HashPassword(SyntheticPassword);

        firstHash.Should().NotBe(secondHash);
    }

    [Theory]
    [InlineData("not-base64")]
    [InlineData("")]
    [InlineData("AA==")]
    [InlineData("AQIDBA==")]
    public void VerifyPassword_RejectsMalformedHashesWithoutThrowing(string malformedHash)
    {
        PasswordVerificationResult result = default;
        var action = () => result = CreateHasher().VerifyPassword(malformedHash, SyntheticPassword);

        action.Should().NotThrow();
        result.Should().Be(PasswordVerificationResult.Failed);
    }

    [Fact]
    public void VerifyPassword_ReportsWhenAStoredHashNeedsRehashing()
    {
        var legacyHasher = new PasswordHasher<CustomerCredential>(
            Options.Create(new PasswordHasherOptions
            {
                CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV2
            }));
        var legacyHash = legacyHasher.HashPassword(new CustomerCredential(), SyntheticPassword);

        CreateHasher().VerifyPassword(legacyHash, SyntheticPassword)
            .Should().Be(PasswordVerificationResult.SuccessRehashNeeded);
    }

    [Fact]
    public void HashPassword_RejectsNullEmptyAndWhitespacePasswords()
    {
        var hasher = CreateHasher();

        ((Action)(() => hasher.HashPassword(null))).Should().Throw<ArgumentException>();
        ((Action)(() => hasher.HashPassword(string.Empty))).Should().Throw<ArgumentException>();
        ((Action)(() => hasher.HashPassword("   "))).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void VerifyPassword_ReturnsFailedForNullOrEmptyInputs()
    {
        var hasher = CreateHasher();

        hasher.VerifyPassword(null, SyntheticPassword).Should().Be(PasswordVerificationResult.Failed);
        hasher.VerifyPassword(string.Empty, SyntheticPassword).Should().Be(PasswordVerificationResult.Failed);
        hasher.VerifyPassword("valid-looking-hash", null).Should().Be(PasswordVerificationResult.Failed);
        hasher.VerifyPassword("valid-looking-hash", string.Empty).Should().Be(PasswordVerificationResult.Failed);
    }

    [Fact]
    public void ServiceResultsDoNotExposePasswordDetails()
    {
        var hasher = CreateHasher();
        var hash = hasher.HashPassword(SyntheticPassword);
        var result = hasher.VerifyPassword(hash, "incorrect-synthetic-password");

        hash.Should().NotContain(SyntheticPassword);
        result.Should().Be(PasswordVerificationResult.Failed);
        result.ToString().Should().NotContain(SyntheticPassword);
        result.ToString().Should().NotContain(hash);
    }

    [Fact]
    public void IdentityModule_RegistersCustomerHasherWithoutChangingDriverHasherRegistration()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PickC"] = "Server=localhost;Database=unused;Trusted_Connection=True;TrustServerCertificate=True"
            })
            .Build();
        var services = new ServiceCollection();

        services.AddIdentityModule(configuration);

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<ICustomerPasswordHasher>().Should().NotBeNull();
        services.Should().NotContain(descriptor =>
            descriptor.ServiceType == typeof(IPasswordHasher<DriverCredential>));
    }

    [Fact]
    public void CustomerMappings_TargetTheNullableNvarchar512PasswordHashColumn()
    {
        using var masterContext = new MasterDbContext(
            new DbContextOptionsBuilder<MasterDbContext>()
                .UseSqlServer("Server=localhost;Database=PasswordHashMappingTests;Trusted_Connection=True;TrustServerCertificate=True")
                .Options);
        using var identityContext = new IdentityDbContext(
            new DbContextOptionsBuilder<IdentityDbContext>()
                .UseSqlServer("Server=localhost;Database=PasswordHashMappingTests;Trusted_Connection=True;TrustServerCertificate=True")
                .Options);

        AssertPasswordHashMapping(masterContext.Model, typeof(Customer));
        AssertPasswordHashMapping(identityContext.Model, typeof(CustomerCredential));
        AssertPasswordMapping(masterContext.Model, typeof(Customer));
        AssertPasswordMapping(identityContext.Model, typeof(CustomerCredential));
    }

    private static void AssertPasswordHashMapping(
        Microsoft.EntityFrameworkCore.Metadata.IModel model,
        Type entityType)
    {
        var entity = model.FindEntityType(entityType)
            ?? throw new InvalidOperationException($"Entity mapping was not found for {entityType.Name}.");
        entity.GetTableName().Should().Be("Customer");
        entity.GetSchema().Should().Be("Master");

        var property = entity.FindProperty("PasswordHash")
            ?? throw new InvalidOperationException("PasswordHash mapping was not found.");
        property.GetColumnType().Should().Be("nvarchar(512)");
        property.GetMaxLength().Should().Be(512);
        property.IsNullable.Should().BeTrue();
    }

    private static void AssertPasswordMapping(
        Microsoft.EntityFrameworkCore.Metadata.IModel model,
        Type entityType)
    {
        var entity = model.FindEntityType(entityType)
            ?? throw new InvalidOperationException($"Entity mapping was not found for {entityType.Name}.");
        var property = entity.FindProperty("Password")
            ?? throw new InvalidOperationException("Password mapping was not found.");

        property.GetColumnType().Should().Be("nvarchar(15)");
        property.GetMaxLength().Should().Be(15);
        property.IsNullable.Should().BeFalse();
    }
}
