using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace IndirimTakip.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PriceIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PriceIndexMonths",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Month = table.Column<DateOnly>(type: "date", nullable: false),
                    Category = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    BrandId = table.Column<int>(type: "integer", nullable: true),
                    Ratio = table.Column<decimal>(type: "numeric", nullable: false),
                    ProductCount = table.Column<int>(type: "integer", nullable: false),
                    BrandCount = table.Column<int>(type: "integer", nullable: false),
                    RisenCount = table.Column<int>(type: "integer", nullable: false),
                    FallenCount = table.Column<int>(type: "integer", nullable: false),
                    ExcludedSizeCount = table.Column<int>(type: "integer", nullable: false),
                    IsProvisional = table.Column<bool>(type: "boolean", nullable: false),
                    ComputedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PriceIndexMonths", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PriceIndexMonths_Brands_BrandId",
                        column: x => x.BrandId,
                        principalTable: "Brands",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PriceIndexMonths_BrandId",
                table: "PriceIndexMonths",
                column: "BrandId");

            migrationBuilder.CreateIndex(
                name: "IX_PriceIndexMonths_Month_Category_BrandId",
                table: "PriceIndexMonths",
                columns: new[] { "Month", "Category", "BrandId" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PriceIndexMonths");
        }
    }
}
