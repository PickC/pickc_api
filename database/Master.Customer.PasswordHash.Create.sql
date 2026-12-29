/*
    PickC - Customer PasswordHash Column
    DEVELOPMENT DATABASE ONLY

    Target:
        Server: localhost (DESKTOP-7JIVQTN)
        Database: PickC_Development

    Adds only [Master].[Customer].[PasswordHash] as nvarchar(512) NULL.
    Does not update customer rows or alter [Master].[Customer].[Password].
*/

SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRY
    IF DB_NAME() <> N'PickC_Development'
        THROW 51110,
            'Execution restricted to PickC_Development.',
            1;

    IF CONVERT(nvarchar(128), SERVERPROPERTY('MachineName'))
            <> N'DESKTOP-7JIVQTN'
        OR CONVERT(nvarchar(128), SERVERPROPERTY('ServerName'))
            <> N'DESKTOP-7JIVQTN'
        THROW 51111,
            'Execution restricted to the approved local SQL Server.',
            1;

    BEGIN TRANSACTION;

    IF OBJECT_ID(N'[Master].[Customer]', N'U') IS NULL
        THROW 51112,
            'Master.Customer must exist. No changes made.',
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
        THROW 51113,
            'Master.Customer.Password must be nvarchar(15) NOT NULL. No changes made.',
            1;

    IF EXISTS
    (
        SELECT 1
        FROM sys.columns
        WHERE object_id = OBJECT_ID(N'[Master].[Customer]', N'U')
          AND name = N'PasswordHash'
    )
        THROW 51114,
            'Master.Customer.PasswordHash already exists. No changes made.',
            1;

    ALTER TABLE [Master].[Customer]
        ADD [PasswordHash] nvarchar(512) NULL;

    COMMIT TRANSACTION;

    PRINT 'Master.Customer.PasswordHash created successfully.';
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0
        ROLLBACK TRANSACTION;

    THROW;
END CATCH;
