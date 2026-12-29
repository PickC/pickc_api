using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PickC.Modules.Identity.Domain.Entities;

namespace PickC.Modules.Identity.Infrastructure.Data.Configurations;

public sealed class PhoneOtpChallengeConfiguration : IEntityTypeConfiguration<PhoneOtpChallenge>
{
    public void Configure(EntityTypeBuilder<PhoneOtpChallenge> builder)
    {
        builder.ToTable("PhoneOtpChallenge", "Security");
        builder.HasKey(challenge => challenge.ChallengeId).HasName("PK_PhoneOtpChallenge");
        builder.Property(challenge => challenge.ChallengeId).HasDefaultValueSql("NEWSEQUENTIALID()");
        builder.Property(challenge => challenge.NormalizedMobileNumber)
            .HasMaxLength(20)
            .IsUnicode()
            .UseCollation("Latin1_General_100_BIN2");
        builder.Property(challenge => challenge.OtpVerifier).HasMaxLength(32).IsRequired();
        builder.Property(challenge => challenge.VerifierKeyVersion).HasColumnType("tinyint");
        builder.Property(challenge => challenge.IssuedAtUtc).HasColumnType("datetime2(3)");
        builder.Property(challenge => challenge.ExpiresAtUtc).HasColumnType("datetime2(3)");
        builder.Property(challenge => challenge.AttemptCount).HasColumnType("tinyint");
        builder.Property(challenge => challenge.ConsumedAtUtc).HasColumnType("datetime2(3)");
        builder.Property(challenge => challenge.LastSentAtUtc).HasColumnType("datetime2(3)");
        builder.Property(challenge => challenge.ResendAvailableAtUtc).HasColumnType("datetime2(3)");
        builder.Property(challenge => challenge.SendCount).HasColumnType("tinyint");
        builder.Property(challenge => challenge.Purpose).HasMaxLength(16).IsUnicode(false);
        builder.Property(challenge => challenge.ChallengeStatus).HasMaxLength(16).IsUnicode(false);
        builder.Property(challenge => challenge.Version).IsRowVersion().IsConcurrencyToken();

        builder.HasIndex(challenge => new { challenge.NormalizedMobileNumber, challenge.Purpose })
            .HasDatabaseName("UX_PhoneOtpChallenge_ActiveSignupMobile")
            .IsUnique()
            .HasFilter("[ChallengeStatus]='PENDING'");
        builder.HasIndex(challenge => new { challenge.NormalizedMobileNumber, challenge.Purpose, challenge.LastSentAtUtc })
            .HasDatabaseName("IX_PhoneOtpChallenge_MobilePurposeLastSent")
            .IsDescending(false, false, true)
            .IncludeProperties(challenge => new
            {
                challenge.ChallengeStatus,
                challenge.ExpiresAtUtc,
                challenge.AttemptCount,
                challenge.SendCount,
                challenge.ResendAvailableAtUtc
            });
        builder.HasIndex(challenge => new { challenge.ChallengeStatus, challenge.ExpiresAtUtc })
            .HasDatabaseName("IX_PhoneOtpChallenge_StatusExpiry")
            .IncludeProperties(challenge => new
            {
                challenge.ChallengeId,
                challenge.NormalizedMobileNumber,
                challenge.ConsumedAtUtc
            });
    }
}
