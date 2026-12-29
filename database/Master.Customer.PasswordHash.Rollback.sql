/*
    PickC - Customer PasswordHash Column Rollback
    DEVELOPMENT DATABASE ONLY

    Target:
        Server: localhost (DESKTOP-7JIVQTN)
        Database: PickC_Development

    Drops only [Master].[Customer].[PasswordHash], and only when every value
    is NULL. Preserves [Master].[Customer].[Password] and all customer rows.
*/

SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRY
    IF DB_NAME() <> N'PickC_Development'
        THROW 51120,
            'Execution restricted to PickC_Development.',
            1;

    IF CONVERT(nvarchar(128), SERVERPROPERTY('MachineName'))
            <> N'DESKTOP-7JIVQTN'
        OR CONVERT(nvarchar(128), SERVERPROPERTY('ServerName'))
            <> N'DESKTOP-7JIVQTN'
        THROW 51121,
            'Execution restricted to the approved local SQL Server.',
            1;

    BEGIN TRANSACTION;

    IF OBJECT_ID(N'[Master].[Customer]', N'U') IS NULL
        THROW 51122,
            'Rollback refused: Master.Customer does not exist.',
            1;

    IF NOT EXISTS
    (
        SELECT 1
        FROM sys.columns AS c
        INNER JOIN sys.types AS t
            ON t.user_type_id = c.user_type_id
        WHERE c.object_id = OBJECT_ID(N'[Master].[Customer]', N'U')
          AND c.name = N'Password'
          AND t.name = N'nvarchar'
          AND c.max_length = 30
          AND c.is_nullable = 0
    )
        THROW 51123,
            'Rollback refused: Master.Customer.Password is not nvarchar(15) NOT NULL.',
            1;

    IF NOT EXISTS
    (
        SELECT 1
        FROM sys.columns AS c
        INNER JOIN sys.types AS t
            ON t.user_type_id = c.user_type_id
        WHERE c.object_id = OBJECT_ID(N'[Master].[Customer]', N'U')
          AND c.name = N'PasswordHash'
          AND t.name = N'nvarchar'
          AND c.max_length = 1024
          AND c.is_nullable = 1
    )
        THROW 51124,
            'Rollback refused: the expected nullable nvarchar(512) PasswordHash column does not exist.',
            1;

    -- Hold an exclusive table lock during the check so values cannot become
    -- populated between this guard and the column drop.
    IF EXISTS
    (
        SELECT 1
        FROM [Master].[Customer] WITH (TABLOCKX, HOLDLOCK)
        WHERE [PasswordHash] IS NOT NULL
    )
        THROW 51125,
            'Rollback refused: PasswordHash contains non-NULL values.',
            1;

    ALTER TABLE [Master].[Customer]
        DROP COLUMN [PasswordHash];

    COMMIT TRANSACTION;

    PRINT 'Master.Customer.PasswordHash removed successfully.';
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0
        ROLLBACK TRANSACTION;

    THROW;
END CATCH;
