using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FridgeFork.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class _20261206_Ai_ModelManagement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AiCallLogs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    FeatureKey = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Mode = table.Column<int>(type: "int", nullable: false),
                    Tier = table.Column<int>(type: "int", nullable: false),
                    RequestedModel = table.Column<string>(type: "varchar(140)", unicode: false, maxLength: 140, nullable: false),
                    ServedModel = table.Column<string>(type: "varchar(140)", unicode: false, maxLength: 140, nullable: true),
                    Outcome = table.Column<int>(type: "int", nullable: false),
                    HttpStatus = table.Column<int>(type: "int", nullable: true),
                    PromptTokens = table.Column<int>(type: "int", nullable: false),
                    CompletionTokens = table.Column<int>(type: "int", nullable: false),
                    ReasoningTokens = table.Column<int>(type: "int", nullable: false),
                    CachedTokens = table.Column<int>(type: "int", nullable: false),
                    CostUsd = table.Column<decimal>(type: "decimal(14,6)", precision: 14, scale: 6, nullable: false),
                    CostEstimated = table.Column<bool>(type: "bit", nullable: false),
                    LatencyMs = table.Column<int>(type: "int", nullable: false),
                    BatchId = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: true),
                    ItemCount = table.Column<int>(type: "int", nullable: false, defaultValue: 1),
                    Source = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiCallLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AiModels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Provider = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    Slug = table.Column<string>(type: "varchar(140)", unicode: false, maxLength: 140, nullable: false, collation: "Latin1_General_100_BIN2"),
                    DisplayName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    Source = table.Column<int>(type: "int", nullable: false),
                    ContextLength = table.Column<int>(type: "int", nullable: true),
                    InputModalitiesJson = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                    SupportedParametersJson = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    PromptPricePerMillionUsd = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: true),
                    CompletionPricePerMillionUsd = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: true),
                    ImagePriceUsd = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: true),
                    RequestPriceUsd = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: true),
                    BatchCapable = table.Column<bool>(type: "bit", nullable: false),
                    SendsTemperature = table.Column<bool>(type: "bit", nullable: false),
                    DisableReasoning = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RefreshedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiModels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AiSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    AiEnabled = table.Column<bool>(type: "bit", nullable: false),
                    RequestsPerMinute = table.Column<int>(type: "int", nullable: false),
                    MaxRequestsPerDay = table.Column<int>(type: "int", nullable: false),
                    MaxRetryAttempts = table.Column<int>(type: "int", nullable: false),
                    RetryBaseDelay = table.Column<TimeSpan>(type: "time", nullable: false),
                    MaxRetryDelay = table.Column<TimeSpan>(type: "time", nullable: false),
                    AttemptTimeout = table.Column<TimeSpan>(type: "time", nullable: false),
                    TotalTimeout = table.Column<TimeSpan>(type: "time", nullable: false),
                    Temperature = table.Column<double>(type: "float", nullable: false),
                    MaxOutputTokens = table.Column<int>(type: "int", nullable: false),
                    BulkMaxOutputTokens = table.Column<int>(type: "int", nullable: false),
                    StructuredOutputs = table.Column<bool>(type: "bit", nullable: false),
                    ConfigVersion = table.Column<long>(type: "bigint", nullable: false),
                    SeededAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiSettings", x => x.Id);
                    table.CheckConstraint("CK_AiSettings_Singleton", "[Id] = 1");
                });

            migrationBuilder.CreateTable(
                name: "AiFeatureRoutes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FeatureKey = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Mode = table.Column<int>(type: "int", nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    PrimaryModelId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FallbackModelId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AttemptTimeout = table.Column<TimeSpan>(type: "time", nullable: true),
                    TotalTimeout = table.Column<TimeSpan>(type: "time", nullable: true),
                    MaxRetries = table.Column<int>(type: "int", nullable: true),
                    TransientRetries = table.Column<int>(type: "int", nullable: true),
                    Temperature = table.Column<double>(type: "float", nullable: true),
                    MaxOutputTokens = table.Column<int>(type: "int", nullable: true),
                    StructuredOutputs = table.Column<bool>(type: "bit", nullable: false),
                    ImageFirst = table.Column<bool>(type: "bit", nullable: false),
                    DataCollectionDeny = table.Column<bool>(type: "bit", nullable: false),
                    Existing = table.Column<bool>(type: "bit", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiFeatureRoutes", x => x.Id);
                    table.CheckConstraint("CK_AiFeatureRoutes_FeatureKey", "LEN([FeatureKey]) > 0");
                    table.CheckConstraint("CK_AiFeatureRoutes_PrimaryNotFallback", "[FallbackModelId] IS NULL OR [FallbackModelId] <> [PrimaryModelId]");
                    table.ForeignKey(
                        name: "FK_AiFeatureRoutes_AiModels_FallbackModelId",
                        column: x => x.FallbackModelId,
                        principalTable: "AiModels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AiFeatureRoutes_AiModels_PrimaryModelId",
                        column: x => x.PrimaryModelId,
                        principalTable: "AiModels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AiModelTestRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModelId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FeatureKey = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Passed = table.Column<bool>(type: "bit", nullable: false),
                    ErrorCode = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    ErrorDetail = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    LatencyMs = table.Column<int>(type: "int", nullable: false),
                    PromptTokens = table.Column<int>(type: "int", nullable: false),
                    CompletionTokens = table.Column<int>(type: "int", nullable: false),
                    CostUsd = table.Column<decimal>(type: "decimal(14,6)", precision: 14, scale: 6, nullable: false),
                    IngredientAccuracy = table.Column<double>(type: "float", nullable: true),
                    ActorId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiModelTestRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AiModelTestRuns_AiModels_ModelId",
                        column: x => x.ModelId,
                        principalTable: "AiModels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AiCallLogs_CreatedAt",
                table: "AiCallLogs",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_AiCallLogs_FeatureKey_CreatedAt",
                table: "AiCallLogs",
                columns: new[] { "FeatureKey", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AiCallLogs_RequestedModel_CreatedAt",
                table: "AiCallLogs",
                columns: new[] { "RequestedModel", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AiFeatureRoutes_FallbackModelId",
                table: "AiFeatureRoutes",
                column: "FallbackModelId");

            migrationBuilder.CreateIndex(
                name: "IX_AiFeatureRoutes_FeatureKey",
                table: "AiFeatureRoutes",
                column: "FeatureKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AiFeatureRoutes_PrimaryModelId",
                table: "AiFeatureRoutes",
                column: "PrimaryModelId");

            migrationBuilder.CreateIndex(
                name: "IX_AiModels_Slug",
                table: "AiModels",
                column: "Slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AiModelTestRuns_ModelId_FeatureKey_CreatedAt",
                table: "AiModelTestRuns",
                columns: new[] { "ModelId", "FeatureKey", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AiCallLogs");

            migrationBuilder.DropTable(
                name: "AiFeatureRoutes");

            migrationBuilder.DropTable(
                name: "AiModelTestRuns");

            migrationBuilder.DropTable(
                name: "AiSettings");

            migrationBuilder.DropTable(
                name: "AiModels");
        }
    }
}
