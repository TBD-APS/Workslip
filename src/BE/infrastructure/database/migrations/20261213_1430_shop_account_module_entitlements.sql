SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.OrganizationModuleEntitlements', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.OrganizationModuleEntitlements
    (
        OrganizationId uniqueidentifier NOT NULL,
        ModuleKey nvarchar(64) NOT NULL,
        CONSTRAINT PK_OrganizationModuleEntitlements PRIMARY KEY (OrganizationId, ModuleKey),
        CONSTRAINT FK_OrganizationModuleEntitlements_Organization FOREIGN KEY (OrganizationId) REFERENCES dbo.Organizations (Id),
        CONSTRAINT CK_OrganizationModuleEntitlements_ModuleKey CHECK (
            LEN(ModuleKey) BETWEEN 1 AND 64
            AND ModuleKey NOT LIKE N'%[^a-z0-9-]%'
        )
    );
END;

COMMIT TRANSACTION;
