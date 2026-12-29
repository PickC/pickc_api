/*
    PickC - Signup Verification Grant Table
    DEVELOPMENT DATABASE ONLY

    Target:
        Server: localhost (DESKTOP-7JIVQTN)
        Database: PickC_Development

    Creates:
        Security.SignupVerificationGrant

    Requires:
        Security.PhoneOtpChallenge

    Does NOT modify:
        Master.Customer
        Security.PhoneOtpChallenge
        JWT or refresh-token tables

    Token contract:
        Public token = GrantId + 32-byte random secret.

        TokenVerifier = HMAC-SHA256(
            server secret key,
            domain separator + GrantId + OtpChallengeId
            + normalized mobile + purpose + random secret
        )

    Never store the raw signup token.
*/

SET NOCOUNT ON;
SET XACT_ABORT ON;

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
GO

-- =====================================================
-- 1. DATABASE SAFETY CHECKS
-- =====================================================

IF DB_NAME() <> N'PickC_Development'
    THROW 51100,
        'Execution restricted to PickC_Development.',
        1;

IF CONVERT(nvarchar(128), SERVERPROPERTY('ServerName'))
    <> N'DESKTOP-7JIVQTN'
    THROW 51102,
        'Execution restricted to the approved local SQL Server.',
        1;

IF OBJECT_ID(
    N'[Security].[PhoneOtpChallenge]', N'U'
) IS NULL
    THROW 51101,
        'Security.PhoneOtpChallenge must exist.',
        1;

-- Refuse partial or repeat deployments.
IF OBJECT_ID(
    N'[Security].[SignupVerificationGrant]', N'U'
) IS NOT NULL
    THROW 51103,
        'SignupVerificationGrant already exists. No changes made.',
        1;
GO

-- =====================================================
-- 2. CREATE TABLE AND INDEXES
-- =====================================================

BEGIN TRY
    BEGIN TRANSACTION;

    CREATE TABLE [Security].[SignupVerificationGrant]
    (
        [GrantId] uniqueidentifier NOT NULL
            CONSTRAINT [DF_SignupVerificationGrant_GrantId]
            DEFAULT (NEWSEQUENTIALID()),

        [OtpChallengeId] uniqueidentifier NOT NULL,

        [NormalizedMobileNumber] nvarchar(20)
            COLLATE Latin1_General_100_BIN2 NOT NULL,

        [TokenVerifier] varbinary(32) NOT NULL,

        [VerifierKeyVersion] tinyint NOT NULL
            CONSTRAINT [DF_SignupVerificationGrant_KeyVersion]
            DEFAULT (1),

        [Purpose] varchar(16) NOT NULL
            CONSTRAINT [DF_SignupVerificationGrant_Purpose]
            DEFAULT ('SIGNUP'),

        [IssuedAtUtc] datetime2(3) NOT NULL
            CONSTRAINT [DF_SignupVerificationGrant_IssuedAt]
            DEFAULT (
                CONVERT(datetime2(3), SYSUTCDATETIME())
            ),

        [ExpiresAtUtc] datetime2(3) NOT NULL,

        [ConsumedAtUtc] datetime2(3) NULL,

        [GrantStatus] varchar(16) NOT NULL
            CONSTRAINT [DF_SignupVerificationGrant_Status]
            DEFAULT ('PENDING'),

        [Version] rowversion NOT NULL,

        -- Primary key
        CONSTRAINT [PK_SignupVerificationGrant]
            PRIMARY KEY CLUSTERED ([GrantId]),

        -- Foreign key to verified OTP challenge
        CONSTRAINT [FK_SignupVerificationGrant_PhoneOtpChallenge]
            FOREIGN KEY ([OtpChallengeId])
            REFERENCES [Security].[PhoneOtpChallenge]
                ([ChallengeId]),

        -- E.164 mobile format: + followed by 7-15 digits
        CONSTRAINT [CK_SignupVerificationGrant_Mobile]
            CHECK
            (
                LEN([NormalizedMobileNumber]) BETWEEN 8 AND 16
                AND DATALENGTH([NormalizedMobileNumber])
                    = 2 * LEN([NormalizedMobileNumber])
                AND LEFT([NormalizedMobileNumber], 1) = N'+'
                AND SUBSTRING(
                    [NormalizedMobileNumber], 2, 20
                ) NOT LIKE N'%[^0-9]%'
            ),

        -- HMAC-SHA256 produces 32 bytes
        CONSTRAINT [CK_SignupVerificationGrant_VerifierLength]
            CHECK (DATALENGTH([TokenVerifier]) = 32),

        CONSTRAINT [CK_SignupVerificationGrant_KeyVersion]
            CHECK ([VerifierKeyVersion] BETWEEN 1 AND 255),

        CONSTRAINT [CK_SignupVerificationGrant_Purpose]
            CHECK ([Purpose] = 'SIGNUP'),

        CONSTRAINT [CK_SignupVerificationGrant_Status]
            CHECK
            (
                [GrantStatus] IN
                (
                    'PENDING',
                    'CONSUMED',
                    'EXPIRED',
                    'REVOKED'
                )
            ),

        -- Grant lifetime must be greater than zero
        -- and cannot exceed 10 minutes
        CONSTRAINT [CK_SignupVerificationGrant_Expiry]
            CHECK
            (
                [ExpiresAtUtc] > [IssuedAtUtc]
                AND [ExpiresAtUtc]
                    <= DATEADD(MINUTE, 10, [IssuedAtUtc])
            ),

        -- Consumption timestamp must match status
        CONSTRAINT [CK_SignupVerificationGrant_Consumption]
            CHECK
            (
                (
                    [GrantStatus] = 'CONSUMED'
                    AND [ConsumedAtUtc] IS NOT NULL
                )
                OR
                (
                    [GrantStatus] <> 'CONSUMED'
                    AND [ConsumedAtUtc] IS NULL
                )
            )
    );

    -- =================================================
    -- 3. UNIQUE INDEXES
    -- =================================================

    -- One signup grant per OTP challenge
    CREATE UNIQUE INDEX
        [UX_SignupVerificationGrant_OtpChallenge]
    ON [Security].[SignupVerificationGrant]
        ([OtpChallengeId]);

    -- Prevent duplicate token verifiers
    CREATE UNIQUE INDEX
        [UX_SignupVerificationGrant_TokenVerifier]
    ON [Security].[SignupVerificationGrant]
        ([TokenVerifier]);

    -- Only one pending signup grant per mobile
    CREATE UNIQUE INDEX
        [UX_SignupVerificationGrant_ActiveMobile]
    ON [Security].[SignupVerificationGrant]
        ([NormalizedMobileNumber], [Purpose])
    WHERE [GrantStatus] = 'PENDING';

    -- =================================================
    -- 4. LOOKUP INDEXES
    -- =================================================

    -- Supports grant expiration and cleanup
    CREATE INDEX
        [IX_SignupVerificationGrant_StatusExpiry]
    ON [Security].[SignupVerificationGrant]
        ([GrantStatus], [ExpiresAtUtc])
    INCLUDE
        (
            [OtpChallengeId],
            [NormalizedMobileNumber],
            [ConsumedAtUtc]
        );

    -- Supports mobile-based operational lookup
    CREATE INDEX
        [IX_SignupVerificationGrant_MobileIssued]
    ON [Security].[SignupVerificationGrant]
        (
            [NormalizedMobileNumber],
            [IssuedAtUtc] DESC
        );

    COMMIT TRANSACTION;

    PRINT 'SignupVerificationGrant created successfully.';

END TRY
BEGIN CATCH

    IF XACT_STATE() <> 0
        ROLLBACK TRANSACTION;

    THROW;

END CATCH;
GO

-- =====================================================
-- 5. READ-ONLY POST-CREATION VERIFICATION
-- =====================================================

SELECT
    DB_NAME() AS DatabaseName,
    OBJECT_SCHEMA_NAME(object_id) AS SchemaName,
    OBJECT_NAME(object_id) AS TableName
FROM sys.tables
WHERE object_id = OBJECT_ID(
    N'[Security].[SignupVerificationGrant]', N'U'
);

SELECT
    c.name AS ColumnName,
    t.name AS SqlType,
    c.max_length,
    c.is_nullable
FROM sys.columns AS c
JOIN sys.types AS t
    ON c.user_type_id = t.user_type_id
WHERE c.object_id = OBJECT_ID(
    N'[Security].[SignupVerificationGrant]', N'U'
)
ORDER BY c.column_id;

SELECT
    i.name AS IndexName,
    i.is_unique,
    i.is_primary_key,
    i.has_filter,
    i.filter_definition
FROM sys.indexes AS i
WHERE i.object_id = OBJECT_ID(
    N'[Security].[SignupVerificationGrant]', N'U'
);

SELECT COUNT_BIG(*) AS InitialGrantCount
FROM [Security].[SignupVerificationGrant];