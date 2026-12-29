using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PickC.Modules.Identity.Domain.Entities;

namespace PickC.Modules.Identity.Infrastructure.Data.Configurations;

public sealed class SignupVerificationGrantConfiguration : IEntityTypeConfiguration<SignupVerificationGrant>
{
    public void Configure(EntityTypeBuilder<SignupVerificationGrant> builder)
    {
        builder.ToTable("SignupVerificationGrant", "Security", table =>
        {
            table.HasCheckConstraint("CK_SignupVerificationGrant_Mobile",
                "LEN([NormalizedMobileNumber]) BETWEEN 8 AND 16 AND DATALENGTH([NormalizedMobileNumber]) = 2 * LEN([NormalizedMobileNumber]) AND LEFT([NormalizedMobileNumber], 1) = N'+' AND SUBSTRING([NormalizedMobileNumber], 2, 20) NOT LIKE N'%[^0-9]%'");
            table.HasCheckConstraint("CK_SignupVerificationGrant_VerifierLength", "DATALENGTH([TokenVerifier]) = 32");
            table.HasCheckConstraint("CK_SignupVerificationGrant_KeyVersion", "[VerifierKeyVersion] BETWEEN 1 AND 255");
            table.HasCheckConstraint("CK_SignupVerificationGrant_Purpose", "[Purpose] = 'SIGNUP'");
            table.HasCheckConstraint("CK_SignupVerificationGrant_Status", "[GrantStatus] IN ('PENDING', 'CONSUMED', 'EXPIRED', 'REVOKED')");
            table.HasCheckConstraint("CK_SignupVerificationGrant_Expiry", "[ExpiresAtUtc] > [IssuedAtUtc] AND [ExpiresAtUtc] <= DATEADD(MINUTE, 10, [IssuedAtUtc])");
            table.HasCheckConstraint("CK_SignupVerificationGrant_Consumption",
                "([GrantStatus] = 'CONSUMED' AND [ConsumedAtUtc] IS NOT NULL) OR ([GrantStatus] <> 'CONSUMED' AND [ConsumedAtUtc] IS NULL)");
        });
        builder.HasKey(grant => grant.GrantId).HasName("PK_SignupVerificationGrant");
        builder.Property(grant => grant.GrantId).HasDefaultValueSql("NEWSEQUENTIALID()");
        builder.Property(grant => grant.NormalizedMobileNumber)
            .HasMaxLength(20).IsUnicode().UseCollation("Latin1_General_100_BIN2").IsRequired();
        builder.Property(grant => grant.TokenVerifier).HasColumnType("varbinary(32)").IsRequired();
        builder.Property(grant => grant.VerifierKeyVersion).HasColumnType("tinyint").HasDefaultValue((byte)1);
        builder.Property(grant => grant.Purpose).HasMaxLength(16).IsUnicode(false).HasDefaultValue("SIGNUP");
        builder.Property(grant => grant.IssuedAtUtc).HasColumnType("datetime2(3)")
            .HasDefaultValueSql("CONVERT(datetime2(3), SYSUTCDATETIME())");
        builder.Property(grant => grant.ExpiresAtUtc).HasColumnType("datetime2(3)").IsRequired();
        builder.Property(grant => grant.ConsumedAtUtc).HasColumnType("datetime2(3)");
        builder.Property(grant => grant.GrantStatus).HasMaxLength(16).IsUnicode(false).HasDefaultValue("PENDING");
        builder.Property(grant => grant.Version).IsRowVersion().IsConcurrencyToken();

        builder.HasOne<PhoneOtpChallenge>()
            .WithMany()
            .HasForeignKey(grant => grant.OtpChallengeId)
            .HasPrincipalKey(challenge => challenge.ChallengeId)
            .HasConstraintName("FK_SignupVerificationGrant_PhoneOtpChallenge");

        builder.HasIndex(grant => grant.OtpChallengeId).IsUnique()
            .HasDatabaseName("UX_SignupVerificationGrant_OtpChallenge");
        builder.HasIndex(grant => grant.TokenVerifier).IsUnique()
            .HasDatabaseName("UX_SignupVerificationGrant_TokenVerifier");
        builder.HasIndex(grant => new { grant.NormalizedMobileNumber, grant.Purpose }).IsUnique()
            .HasDatabaseName("UX_SignupVerificationGrant_ActiveMobile")
            .HasFilter("[GrantStatus] = 'PENDING'");
        builder.HasIndex(grant => new { grant.GrantStatus, grant.ExpiresAtUtc })
            .HasDatabaseName("IX_SignupVerificationGrant_StatusExpiry")
            .IncludeProperties(grant => new { grant.OtpChallengeId, grant.NormalizedMobileNumber, grant.ConsumedAtUtc });
        builder.HasIndex(grant => new { grant.NormalizedMobileNumber, grant.IssuedAtUtc })
            .IsDescending(false, true)
            .HasDatabaseName("IX_SignupVerificationGrant_MobileIssued");
    }
}
