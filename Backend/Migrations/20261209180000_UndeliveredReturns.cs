using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTracker.API.Data;

#nullable disable

namespace ProjectTracker.API.Migrations
{
    /// <summary>
    /// Stock › Return stock: undelivered goods booked back into a warehouse against their invoice.
    /// One return per company + invoice (unique index) so the same invoice can't be returned twice.
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261209180000_UndeliveredReturns")]
    public partial class UndeliveredReturns : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF OBJECT_ID('UndeliveredReturns','U') IS NULL
BEGIN
    CREATE TABLE UndeliveredReturns (
        Id int IDENTITY(1,1) PRIMARY KEY,
        InvoiceNumber nvarchar(50) NOT NULL,
        Company nvarchar(10) NOT NULL CONSTRAINT DF_UndeliveredReturns_Company DEFAULT '',
        CustomerName nvarchar(255) NULL,
        WarehouseId int NOT NULL,
        LoadId int NULL,
        LoadNumber nvarchar(50) NULL,
        Reason nvarchar(100) NOT NULL,
        Notes nvarchar(1000) NULL,
        CreatedBy int NOT NULL,
        CreatedByName nvarchar(150) NULL,
        CreatedAt datetime2 NOT NULL CONSTRAINT DF_UndeliveredReturns_CreatedAt DEFAULT SYSUTCDATETIME()
    );
    CREATE UNIQUE INDEX IX_UndeliveredReturns_Company_InvoiceNumber ON UndeliveredReturns(Company, InvoiceNumber);
END;

IF OBJECT_ID('UndeliveredReturnLines','U') IS NULL
BEGIN
    CREATE TABLE UndeliveredReturnLines (
        Id int IDENTITY(1,1) PRIMARY KEY,
        UndeliveredReturnId int NOT NULL
            CONSTRAINT FK_UndeliveredReturnLines_UndeliveredReturns REFERENCES UndeliveredReturns(Id) ON DELETE CASCADE,
        CommodityId int NOT NULL,
        ProductCode nvarchar(100) NULL,
        ProductDescription nvarchar(500) NULL,
        InvoicedQuantity decimal(18,4) NOT NULL,
        ReturnedQuantity decimal(18,4) NOT NULL,
        MovementId int NULL
    );
    CREATE INDEX IX_UndeliveredReturnLines_UndeliveredReturnId ON UndeliveredReturnLines(UndeliveredReturnId);
END;
");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF OBJECT_ID('UndeliveredReturnLines','U') IS NOT NULL DROP TABLE UndeliveredReturnLines;
IF OBJECT_ID('UndeliveredReturns','U') IS NOT NULL DROP TABLE UndeliveredReturns;
");
        }
    }
}
