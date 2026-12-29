/*
    PickC development database only.
    Review this script before execution. It intentionally does not contain a USE
    statement so the caller must select the intended database explicitly.

    Scope:
      - Creates [Security].[PhoneOtpChallenge] and its indexes/constraints only.
      - Does not alter [Master].[Customer] or any existing OTP columns.
      - Does not create customer rows.
*/

SET NOCOUNT ON;
SET XACT_ABORT ON;

-- Required session options for the filtered unique index and deterministic
-- index creation. These settings must be applied in the same session that
-- executes the CREATE INDEX statements.
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
GO

IF DB_NAME() <> N'PickC_Development'
    THROW 51000, 'This script is restricted to the PickC_Development database.', 1;

BEGIN TRANSACTION;

IF SCHEMA_ID(N'Security') IS NULL
BEGIN
    EXEC(N'CREATE SCHEMA [Security] AUTHORIZATION [dbo];');
END;

IF OBJECT_ID(N'[Security].[PhoneOtpChallenge]', N'U') IS NULL
BEGIN
    CREATE TABLE [Security].[PhoneOtpChallenge]
    (
        [ChallengeId] uniqueidentifier NOT NULL
            CONSTRAINT [DF_PhoneOtpChallenge_ChallengeId] DEFAULT (NEWSEQUENTIALID()),

        -- Canonical mobile value produced by the application, preferably E.164.
        [NormalizedMobileNumber] nvarchar(20) COLLATE Latin1_General_100_BIN2 NOT NULL,

        -- HMAC-SHA256(secret key, challenge context + OTP); never the OTP itself.
        [OtpVerifier] varbinary(32) NOT NULL,

        -- Identifies the externally managed HMAC key used for this verifier.
        [VerifierKeyVersion] tinyint NOT NULL
            CONSTRAINT [DF_PhoneOtpChallenge_VerifierKeyVersion] DEFAULT (1),

        [IssuedAtUtc] datetime2(3) NOT NULL
            CONSTRAINT [DF_PhoneOtpChallenge_IssuedAtUtc] DEFAULT (CONVERT(datetime2(3), SYSUTCDATETIME())),

        [ExpiresAtUtc] datetime2(3) NOT NULL
            CONSTRAINT [DF_PhoneOtpChallenge_ExpiresAtUtc]
            DEFAULT (CONVERT(datetime2(3), DATEADD(MINUTE, 5, SYSUTCDATETIME()))),

        [AttemptCount] tinyint NOT NULL
            CONSTRAINT [DF_PhoneOtpChallenge_AttemptCount] DEFAULT (0),

        [ConsumedAtUtc] datetime2(3) NULL,

        [LastSentAtUtc] datetime2(3) NOT NULL
            CONSTRAINT [DF_PhoneOtpChallenge_LastSentAtUtc] DEFAULT (CONVERT(datetime2(3), SYSUTCDATETIME())),

        [ResendAvailableAtUtc] datetime2(3) NOT NULL
            CONSTRAINT [DF_PhoneOtpChallenge_ResendAvailableAtUtc]
            DEFAULT (CONVERT(datetime2(3), DATEADD(SECOND, 60, SYSUTCDATETIME()))),

        -- Increment on each resend of the same active challenge. The application
        -- must also enforce its rolling-window send policy across challenge rows.
        [SendCount] tinyint NOT NULL
            CONSTRAINT [DF_PhoneOtpChallenge_SendCount] DEFAULT (1),

        [Purpose] varchar(16) NOT NULL
            CONSTRAINT [DF_PhoneOtpChallenge_Purpose] DEFAULT ('SIGNUP'),

        [ChallengeStatus] varchar(16) NOT NULL
            CONSTRAINT [DF_PhoneOtpChallenge_ChallengeStatus] DEFAULT ('PENDING'),

        -- SQL Server-maintained optimistic concurrency token.
        [Version] rowversion NOT NULL,

        CONSTRAINT [PK_PhoneOtpChallenge]
            PRIMARY KEY CLUSTERED ([ChallengeId]),

        CONSTRAINT [CK_PhoneOtpChallenge_MobileE164Format]
            CHECK
            (
                LEN([NormalizedMobileNumber]) BETWEEN 8 AND 16
                AND DATALENGTH([NormalizedMobileNumber]) = 2 * LEN([NormalizedMobileNumber])
                AND LEFT([NormalizedMobileNumber], 1) = N'+'
                AND SUBSTRING([NormalizedMobileNumber], 2, 20) NOT LIKE N'%[^0-9]%'
            ),

        CONSTRAINT [CK_PhoneOtpChallenge_VerifierLength]
            CHECK (DATALENGTH([OtpVerifier]) = 32),

        CONSTRAINT [CK_PhoneOtpChallenge_VerifierKeyVersion]
            CHECK ([VerifierKeyVersion] BETWEEN 1 AND 255),

        CONSTRAINT [CK_PhoneOtpChallenge_AttemptCount]
            CHECK ([AttemptCount] <= 5),

        CONSTRAINT [CK_PhoneOtpChallenge_SendCount]
            CHECK ([SendCount] BETWEEN 1 AND 5),

        CONSTRAINT [CK_PhoneOtpChallenge_Purpose]
            CHECK ([Purpose] = 'SIGNUP'),

        CONSTRAINT [CK_PhoneOtpChallenge_Status]
            CHECK ([ChallengeStatus] IN ('PENDING', 'CONSUMED', 'EXPIRED', 'LOCKED', 'SUPERSEDED')),

        CONSTRAINT [CK_PhoneOtpChallenge_ExpiryAfterIssue]
            CHECK ([ExpiresAtUtc] > [IssuedAtUtc]),

        CONSTRAINT [CK_PhoneOtpChallenge_ResendAfterLastSent]
            CHECK ([ResendAvailableAtUtc] >= [LastSentAtUtc]),

        CONSTRAINT [CK_PhoneOtpChallenge_ConsumedTimestamp]
            CHECK
            (
                ([ChallengeStatus] = 'CONSUMED' AND [ConsumedAtUtc] IS NOT NULL)
                OR ([ChallengeStatus] <> 'CONSUMED' AND [ConsumedAtUtc] IS NULL)
            )
    );
END;

-- Only one active signup challenge may exist for a normalized mobile number.
-- The application should mark an old challenge SUPERSEDED/EXPIRED in the same
-- transaction in which it creates or reuses the next challenge.
IF NOT EXISTS
(
    SELECT 1
    FROM sys.indexes
    WHERE [object_id] = OBJECT_ID(N'[Security].[PhoneOtpChallenge]')
      AND [name] = N'UX_PhoneOtpChallenge_ActiveSignupMobile'
)
BEGIN
    CREATE UNIQUE INDEX [UX_PhoneOtpChallenge_ActiveSignupMobile]
        ON [Security].[PhoneOtpChallenge]
        ([NormalizedMobileNumber], [Purpose])
        WHERE [ChallengeStatus] = 'PENDING';
END;

-- Supports cooldown checks, resend policy checks, and operational lookup.
IF NOT EXISTS
(
    SELECT 1
    FROM sys.indexes
    WHERE [object_id] = OBJECT_ID(N'[Security].[PhoneOtpChallenge]')
      AND [name] = N'IX_PhoneOtpChallenge_MobilePurposeLastSent'
)
BEGIN
    CREATE INDEX [IX_PhoneOtpChallenge_MobilePurposeLastSent]
        ON [Security].[PhoneOtpChallenge]
        ([NormalizedMobileNumber], [Purpose], [LastSentAtUtc] DESC)
        INCLUDE ([ChallengeStatus], [ExpiresAtUtc], [AttemptCount], [SendCount], [ResendAvailableAtUtc]);
END;

-- Supports periodic expiration marking and retention cleanup.
IF NOT EXISTS
(
    SELECT 1
    FROM sys.indexes
    WHERE [object_id] = OBJECT_ID(N'[Security].[PhoneOtpChallenge]')
      AND [name] = N'IX_PhoneOtpChallenge_StatusExpiry'
)
BEGIN
    CREATE INDEX [IX_PhoneOtpChallenge_StatusExpiry]
        ON [Security].[PhoneOtpChallenge]
        ([ChallengeStatus], [ExpiresAtUtc])
        INCLUDE ([ChallengeId], [NormalizedMobileNumber], [ConsumedAtUtc]);
END;

COMMIT TRANSACTION;

SELECT
    DB_NAME() AS [DatabaseName],
    OBJECT_SCHEMA_NAME([object_id]) AS [SchemaName],
    OBJECT_NAME([object_id]) AS [TableName]
FROM sys.tables
WHERE [object_id] = OBJECT_ID(N'[Security].[PhoneOtpChallenge]', N'U');
