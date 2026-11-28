using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VideoAtlas.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddVisualSceneMultimodalRag : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Vision",
                table: "ProviderSelections",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "VideoScenes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    VideoId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SceneNumber = table.Column<int>(type: "INTEGER", nullable: false),
                    Start = table.Column<double>(type: "REAL", nullable: false),
                    End = table.Column<double>(type: "REAL", nullable: false),
                    KeyframeSeconds = table.Column<double>(type: "REAL", nullable: false),
                    ImageFileName = table.Column<string>(type: "TEXT", nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 5000, nullable: false),
                    OnScreenText = table.Column<string>(type: "TEXT", maxLength: 3000, nullable: false),
                    VisionModel = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VideoScenes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VideoScenes_Videos_VideoId",
                        column: x => x.VideoId,
                        principalTable: "Videos",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MultimodalEvidence",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    VideoId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SceneId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Modality = table.Column<string>(type: "TEXT", nullable: false),
                    Start = table.Column<double>(type: "REAL", nullable: false),
                    End = table.Column<double>(type: "REAL", nullable: false),
                    Content = table.Column<string>(type: "TEXT", maxLength: 6000, nullable: false),
                    EmbeddingJson = table.Column<string>(type: "TEXT", nullable: false),
                    EmbeddingModel = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MultimodalEvidence", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MultimodalEvidence_VideoScenes_SceneId",
                        column: x => x.SceneId,
                        principalTable: "VideoScenes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_MultimodalEvidence_Videos_VideoId",
                        column: x => x.VideoId,
                        principalTable: "Videos",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MultimodalEvidence_SceneId",
                table: "MultimodalEvidence",
                column: "SceneId");

            migrationBuilder.CreateIndex(
                name: "IX_MultimodalEvidence_VideoId_Modality_Start",
                table: "MultimodalEvidence",
                columns: new[] { "VideoId", "Modality", "Start" });

            migrationBuilder.CreateIndex(
                name: "IX_VideoScenes_VideoId_SceneNumber",
                table: "VideoScenes",
                columns: new[] { "VideoId", "SceneNumber" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MultimodalEvidence");

            migrationBuilder.DropTable(
                name: "VideoScenes");

            migrationBuilder.DropColumn(
                name: "Vision",
                table: "ProviderSelections");
        }
    }
}
