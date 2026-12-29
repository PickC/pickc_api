/*
    PickC development database only.
    This rollback removes only [Security].[PhoneOtpChallenge]. SQL Server drops
    the table's indexes, default constraints, check constraints, and primary key
    with it. It intentionally leaves the [Security] schema in place because the
    schema may contain other objects, including the Identity migration history.
*/

SET NOCOUNT ON;
SET XACT_ABORT ON;

IF DB_NAME() <> N'PickC_Development'
    THROW 51001, 'This script is restricted to the PickC_Development database.', 1;

BEGIN TRY
    BEGIN TRANSACTION;

    IF OBJECT_ID(N'[Security].[PhoneOtpChallenge]', N'U') IS NULL
        THROW 51002, 'Rollback refused: Security.PhoneOtpChallenge does not exist.', 1;

    -- Hold an exclusive table lock while checking emptiness so another session
    -- cannot insert a record between the check and DROP TABLE.
    IF EXISTS
    (
        SELECT 1
        FROM [Security].[PhoneOtpChallenge] WITH (TABLOCKX, HOLDLOCK)
    )
        THROW 51003, 'Rollback refused: PhoneOtpChallenge contains records.', 1;

    DROP TABLE [Security].[PhoneOtpChallenge];

    COMMIT TRANSACTION;

    PRINT 'Security.PhoneOtpChallenge and its dependent indexes/constraints were removed.';
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0
        ROLLBACK TRANSACTION;

    THROW;
END CATCH;
