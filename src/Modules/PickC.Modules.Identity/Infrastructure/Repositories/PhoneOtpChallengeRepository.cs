using Microsoft.EntityFrameworkCore;
using PickC.Modules.Identity.Domain.Entities;
using PickC.Modules.Identity.Infrastructure.Data;
using System.Data;

namespace PickC.Modules.Identity.Infrastructure.Repositories;

public interface IPhoneOtpChallengeRepository
{
    Task AddAsync(PhoneOtpChallenge challenge, CancellationToken ct = default);
    Task<OtpChallengeSendResult> TryCreateOrResendSignupChallengeAsync(
        PhoneOtpChallenge proposedChallenge,
        DateTime nowUtc,
        DateTime rollingWindowStartUtc,
        Func<Guid, byte[]> verifierFactory,
        CancellationToken ct = default);
    Task<PhoneOtpChallenge?> FindLatestSignupAsync(string normalizedMobileNumber, CancellationToken ct = default);
    Task<bool> TryConsumeAsync(Guid challengeId, byte[] version, DateTime consumedAtUtc, DateTime nowUtc, CancellationToken ct = default);
    Task<SignupGrantPersistOutcome> TryConsumeAndCreateSignupGrantAsync(
        Guid challengeId,
        byte[] version,
        DateTime consumedAtUtc,
        DateTime nowUtc,
        SignupVerificationGrant grant,
        CancellationToken ct = default);
    Task<bool> TryRegisterFailedAttemptAsync(Guid challengeId, byte[] version, DateTime nowUtc, CancellationToken ct = default);
}

public enum SignupGrantPersistOutcome
{
    Created,
    ChallengeChanged,
    ExistingPendingGrant
}

public enum OtpChallengeSendOutcome
{
    Created,
    Resent,
    Cooldown,
    RateLimited
}

public sealed record OtpChallengeSendResult(
    OtpChallengeSendOutcome Outcome,
    PhoneOtpChallenge? Challenge,
    DateTime? ResendAvailableAtUtc = null);

public sealed class PhoneOtpChallengeRepository : IPhoneOtpChallengeRepository
{
    private readonly IdentityDbContext _context;

    public PhoneOtpChallengeRepository(IdentityDbContext context)
    {
        _context = context;
    }

    public async Task AddAsync(PhoneOtpChallenge challenge, CancellationToken ct = default)
    {
        _context.PhoneOtpChallenges.Add(challenge);
        await _context.SaveChangesAsync(ct);
    }

    public async Task<OtpChallengeSendResult> TryCreateOrResendSignupChallengeAsync(
        PhoneOtpChallenge proposedChallenge,
        DateTime nowUtc,
        DateTime rollingWindowStartUtc,
        Func<Guid, byte[]> verifierFactory,
        CancellationToken ct = default)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        var challenges = await _context.PhoneOtpChallenges
            .Where(challenge =>
                challenge.NormalizedMobileNumber == proposedChallenge.NormalizedMobileNumber &&
                challenge.Purpose == "SIGNUP")
            .OrderByDescending(challenge => challenge.IssuedAtUtc)
            .ToListAsync(ct);

        // The rolling-window policy is five sends per normalized mobile number per hour.
        var rollingSendCount = challenges
            .Where(challenge => challenge.LastSentAtUtc >= rollingWindowStartUtc)
            .Sum(challenge => (int)challenge.SendCount);

        if (rollingSendCount >= 5)
        {
            await transaction.RollbackAsync(ct);
            return new OtpChallengeSendResult(OtpChallengeSendOutcome.RateLimited, null);
        }

        var latest = challenges.FirstOrDefault();
        if (latest is { ChallengeStatus: "PENDING" } && latest.ExpiresAtUtc > nowUtc)
        {
            if (latest.ResendAvailableAtUtc > nowUtc)
            {
                await transaction.RollbackAsync(ct);
                return new OtpChallengeSendResult(
                    OtpChallengeSendOutcome.Cooldown,
                    null,
                    latest.ResendAvailableAtUtc);
            }

            if (latest.SendCount >= 5)
            {
                await transaction.RollbackAsync(ct);
                return new OtpChallengeSendResult(OtpChallengeSendOutcome.RateLimited, null);
            }

            latest.OtpVerifier = verifierFactory(latest.ChallengeId);
            latest.VerifierKeyVersion = proposedChallenge.VerifierKeyVersion;
            latest.IssuedAtUtc = nowUtc;
            latest.ExpiresAtUtc = proposedChallenge.ExpiresAtUtc;
            latest.AttemptCount = 0;
            latest.ConsumedAtUtc = null;
            latest.LastSentAtUtc = nowUtc;
            latest.ResendAvailableAtUtc = proposedChallenge.ResendAvailableAtUtc;
            latest.SendCount++;
            latest.ChallengeStatus = "PENDING";

            await _context.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return new OtpChallengeSendResult(OtpChallengeSendOutcome.Resent, latest);
        }

        if (latest is { ChallengeStatus: "PENDING" } && latest.ExpiresAtUtc <= nowUtc)
            latest.ChallengeStatus = "EXPIRED";

        proposedChallenge.ChallengeStatus = "PENDING";
        _context.PhoneOtpChallenges.Add(proposedChallenge);
        await _context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new OtpChallengeSendResult(OtpChallengeSendOutcome.Created, proposedChallenge);
    }

    public Task<PhoneOtpChallenge?> FindLatestSignupAsync(
        string normalizedMobileNumber,
        CancellationToken ct = default)
    {
        return _context.PhoneOtpChallenges
            .AsNoTracking()
            .Where(challenge =>
                challenge.NormalizedMobileNumber == normalizedMobileNumber &&
                challenge.Purpose == "SIGNUP")
            .OrderByDescending(challenge => challenge.IssuedAtUtc)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<bool> TryConsumeAsync(
        Guid challengeId,
        byte[] version,
        DateTime consumedAtUtc,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        var affected = await _context.PhoneOtpChallenges
            .Where(challenge =>
                challenge.ChallengeId == challengeId &&
                challenge.Version == version &&
                challenge.Purpose == "SIGNUP" &&
                challenge.ChallengeStatus == "PENDING" &&
                challenge.ConsumedAtUtc == null &&
                challenge.ExpiresAtUtc > nowUtc)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(challenge => challenge.ChallengeStatus, "CONSUMED")
                .SetProperty(challenge => challenge.ConsumedAtUtc, consumedAtUtc), ct);

        return affected == 1;
    }

    public async Task<SignupGrantPersistOutcome> TryConsumeAndCreateSignupGrantAsync(
        Guid challengeId,
        byte[] version,
        DateTime consumedAtUtc,
        DateTime nowUtc,
        SignupVerificationGrant grant,
        CancellationToken ct = default)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        var affected = await _context.PhoneOtpChallenges
            .Where(challenge =>
                challenge.ChallengeId == challengeId &&
                challenge.Version == version &&
                challenge.Purpose == "SIGNUP" &&
                challenge.ChallengeStatus == "PENDING" &&
                challenge.ConsumedAtUtc == null &&
                challenge.ExpiresAtUtc > nowUtc)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(challenge => challenge.ChallengeStatus, "CONSUMED")
                .SetProperty(challenge => challenge.ConsumedAtUtc, consumedAtUtc), ct);

        if (affected != 1)
        {
            await transaction.RollbackAsync(ct);
            return SignupGrantPersistOutcome.ChallengeChanged;
        }

        // Retire expired pending grants while holding serializable key-range locks;
        // the filtered unique index then remains available for this new grant.
        await _context.SignupVerificationGrants
            .Where(existing => existing.NormalizedMobileNumber == grant.NormalizedMobileNumber &&
                               existing.Purpose == "SIGNUP" &&
                               existing.GrantStatus == "PENDING" &&
                               existing.ExpiresAtUtc <= nowUtc)
            .ExecuteUpdateAsync(setters => setters.SetProperty(existing => existing.GrantStatus, "EXPIRED"), ct);

        var activeGrantExists = await _context.SignupVerificationGrants
            .AnyAsync(existing => existing.NormalizedMobileNumber == grant.NormalizedMobileNumber &&
                                  existing.Purpose == "SIGNUP" &&
                                  existing.GrantStatus == "PENDING", ct);
        if (activeGrantExists)
        {
            await transaction.RollbackAsync(ct);
            return SignupGrantPersistOutcome.ExistingPendingGrant;
        }

        _context.SignupVerificationGrants.Add(grant);
        await _context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return SignupGrantPersistOutcome.Created;
    }

    public async Task<bool> TryRegisterFailedAttemptAsync(
        Guid challengeId,
        byte[] version,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        var affected = await _context.PhoneOtpChallenges
            .Where(challenge =>
                challenge.ChallengeId == challengeId &&
                challenge.Version == version &&
                challenge.Purpose == "SIGNUP" &&
                challenge.ChallengeStatus == "PENDING" &&
                challenge.ConsumedAtUtc == null &&
                challenge.ExpiresAtUtc > nowUtc &&
                challenge.AttemptCount < 5)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(challenge => challenge.AttemptCount, challenge => (byte)(challenge.AttemptCount + 1))
                .SetProperty(
                    challenge => challenge.ChallengeStatus,
                    challenge => challenge.AttemptCount >= 4 ? "LOCKED" : "PENDING"), ct);

        return affected == 1;
    }
}
