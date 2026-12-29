/*
    PickC development database only.
    Removes only [Security].[SignupVerificationGrant]. It leaves the Security
    schema and [Security].[PhoneOtpChallenge] untouched.

    This rollback is intentionally refused when grant records exist.
*/

SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

IF DB_NAME() <> N'PickC_Development'
    THROW 51110, 'This script is restricted to the PickC_Development database.', 1;

BEGIN TRY
    BEGIN TRANSACTION;

    IF OBJECT_ID(N'[Security].[SignupVerificationGrant]', N'U') IS NULL
        THROW 51111, 'Rollback refused: Security.SignupVerificationGrant does not exist.', 1;

    -- Hold an exclusive lock while checking emptiness so another session cannot
    -- insert a grant between the check and DROP TABLE.
    IF EXISTS
    (
        SELECT 1
        FROM [Security].[SignupVerificationGrant] WITH (TABLOCKX, HOLDLOCK)
    )
        THROW 51112, 'Rollback refused: SignupVerificationGrant contains records.', 1;

    DROP TABLE [Security].[SignupVerificationGrant];

    COMMIT TRANSACTION;

    PRINT 'Security.SignupVerificationGrant and its dependent indexes/constraints were removed.';
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0
        ROLLBACK TRANSACTION;

    THROW;
END CATCH;
