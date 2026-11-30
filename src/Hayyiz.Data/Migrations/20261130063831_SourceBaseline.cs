using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NetTopologySuite.Geometries;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Hayyiz.Data.Migrations;

/// <inheritdoc />
public partial class _20261130063831_SourceBaseline : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "gis");

        migrationBuilder.EnsureSchema(
            name: "ref");

        migrationBuilder.EnsureSchema(
            name: "imports");

        migrationBuilder.AlterDatabase()
            .Annotation("Npgsql:PostgresExtension:postgis", ",,");

        migrationBuilder.CreateTable(
            name: "au_lut_allocation_status",
            schema: "ref",
            columns: table => new
            {
                OBJECTID = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                id = table.Column<int>(type: "integer", nullable: true, comment: "id"),
                name = table.Column<string>(type: "text", nullable: true, comment: "name"),
                name_arabic = table.Column<string>(type: "text", nullable: true, comment: "name_arabic")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_au_lut_allocation_status", x => x.OBJECTID);
            });

        migrationBuilder.CreateTable(
            name: "au_lut_district_zone",
            schema: "ref",
            columns: table => new
            {
                OBJECTID = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                id = table.Column<int>(type: "integer", nullable: true, comment: "id"),
                name = table.Column<string>(type: "text", nullable: true, comment: "name"),
                name_arabic = table.Column<string>(type: "text", nullable: true, comment: "name_arabic")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_au_lut_district_zone", x => x.OBJECTID);
            });

        migrationBuilder.CreateTable(
            name: "au_lut_imp_status",
            schema: "ref",
            columns: table => new
            {
                OBJECTID = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                description = table.Column<string>(type: "varchar(100)", nullable: true, comment: "description"),
                id = table.Column<int>(type: "integer", nullable: true, comment: "id"),
                name = table.Column<string>(type: "varchar(100)", nullable: true, comment: "name"),
                name_arabic = table.Column<string>(type: "varchar(100)", nullable: true, comment: "name_arabic")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_au_lut_imp_status", x => x.OBJECTID);
            });

        migrationBuilder.CreateTable(
            name: "au_lut_status_review",
            schema: "ref",
            columns: table => new
            {
                OBJECTID = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                discrption = table.Column<string>(type: "text", nullable: true, comment: "discrption"),
                id = table.Column<int>(type: "integer", nullable: true, comment: "id"),
                name = table.Column<string>(type: "varchar(255)", nullable: true, comment: "name"),
                name_arabic = table.Column<string>(type: "varchar(255)", nullable: true, comment: "name_arabic")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_au_lut_status_review", x => x.OBJECTID);
            });

        migrationBuilder.CreateTable(
            name: "lu_lut_landuse_third",
            schema: "ref",
            columns: table => new
            {
                OBJECTID = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                id = table.Column<int>(type: "integer", nullable: true, comment: "id"),
                landuse_id = table.Column<int>(type: "integer", nullable: true, comment: "landuse_id"),
                landuse_secondary_id = table.Column<int>(type: "integer", nullable: true, comment: "landuse_secondary_id"),
                landuse_thirdly_id = table.Column<int>(type: "integer", nullable: true, comment: "landuse_thirdly_id"),
                name = table.Column<string>(type: "varchar(255)", nullable: true, comment: "name"),
                name_arabic = table.Column<string>(type: "varchar(255)", nullable: true, comment: "name_arabic")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_lu_lut_landuse_third", x => x.OBJECTID);
            });

        migrationBuilder.CreateTable(
            name: "primary_use",
            schema: "ref",
            columns: table => new
            {
                code = table.Column<int>(type: "integer", nullable: false),
                label = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_primary_use", x => x.code);
            });

        migrationBuilder.CreateTable(
            name: "secondary_use",
            schema: "ref",
            columns: table => new
            {
                code = table.Column<int>(type: "integer", nullable: false),
                label = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_secondary_use", x => x.code);
            });

        migrationBuilder.CreateTable(
            name: "source_discrepancies",
            schema: "imports",
            columns: table => new
            {
                source_hash = table.Column<string>(type: "text", nullable: false),
                layer_name = table.Column<string>(type: "text", nullable: false),
                source_oid = table.Column<long>(type: "bigint", nullable: false),
                row_hash = table.Column<string>(type: "text", nullable: false),
                payload = table.Column<string>(type: "jsonb", nullable: false),
                reason = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_source_discrepancies", x => new { x.source_hash, x.layer_name, x.source_oid, x.row_hash });
            });

        migrationBuilder.CreateTable(
            name: "au_cluster",
            schema: "gis",
            columns: table => new
            {
                OBJECTID = table.Column<int>(type: "integer", nullable: false, comment: "OBJECTID")
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                Shape = table.Column<MultiPolygon>(type: "geometry(MultiPolygon,22992)", nullable: true, comment: "Shape"),
                Shape_Area = table.Column<double>(type: "double precision", nullable: true, comment: "Shape_Area"),
                Shape_Length = table.Column<double>(type: "double precision", nullable: true, comment: "Shape_Length"),
                area = table.Column<double>(type: "double precision", nullable: true, comment: "area"),
                data_provider = table.Column<string>(type: "varchar(255)", nullable: true, comment: "data_provider"),
                date_created = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "date_created"),
                date_modified = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "date_modified"),
                district_id = table.Column<int>(type: "integer", nullable: true, comment: "district_id"),
                geom_Area = table.Column<double>(type: "double precision", nullable: true, comment: "geom_Area"),
                geom_Length = table.Column<double>(type: "double precision", nullable: true, comment: "geom_Length"),
                id = table.Column<int>(type: "integer", nullable: true, comment: "id"),
                landuse_id = table.Column<int>(type: "integer", nullable: true, comment: "landuse_id"),
                last_data_provider = table.Column<string>(type: "varchar(255)", nullable: true, comment: "last_data_provider"),
                name = table.Column<string>(type: "varchar(255)", nullable: true, comment: "name"),
                name_arabic = table.Column<string>(type: "varchar(255)", nullable: true, comment: "name_arabic"),
                neighboring_id = table.Column<int>(type: "integer", nullable: true, comment: "neighboring_id"),
                notes = table.Column<string>(type: "text", nullable: true, comment: "notes"),
                phase_id = table.Column<int>(type: "integer", nullable: true, comment: "phase_id"),
                planning_sector_id = table.Column<int>(type: "integer", nullable: true, comment: "planning_sector_id"),
                republic_ruling_id = table.Column<int>(type: "integer", nullable: true, comment: "republic_ruling_id"),
                source = table.Column<string>(type: "text", nullable: true, comment: "source"),
                specific_landuse_id = table.Column<int>(type: "integer", nullable: true, comment: "specific_landuse_id"),
                type_of_drawing_id = table.Column<int>(type: "integer", nullable: true, comment: "type_of_drawing_id")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_au_cluster", x => x.OBJECTID);
                table.ForeignKey(
                    name: "FK_au_cluster_primary_use_landuse_id",
                    column: x => x.landuse_id,
                    principalSchema: "ref",
                    principalTable: "primary_use",
                    principalColumn: "code",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_au_cluster_secondary_use_specific_landuse_id",
                    column: x => x.specific_landuse_id,
                    principalSchema: "ref",
                    principalTable: "secondary_use",
                    principalColumn: "code",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "au_district_project",
            schema: "gis",
            columns: table => new
            {
                OBJECTID = table.Column<int>(type: "integer", nullable: false, comment: "OBJECTID")
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                ID_sheets = table.Column<string>(type: "varchar(50)", nullable: true, comment: "ID_sheets"),
                Receiving_entity = table.Column<int>(type: "integer", nullable: true, comment: "Receiving_entity"),
                Shape = table.Column<MultiPolygon>(type: "geometry(MultiPolygon,22992)", nullable: true, comment: "Shape"),
                Shape_Area = table.Column<double>(type: "double precision", nullable: true, comment: "Shape_Area"),
                Shape_Length = table.Column<double>(type: "double precision", nullable: true, comment: "Shape_Length"),
                allocation_date = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "allocation_date"),
                built_up_area = table.Column<double>(type: "double precision", nullable: true, comment: "built_up_area"),
                capmas_id = table.Column<string>(type: "text", nullable: true, comment: "capmas_id"),
                code = table.Column<string>(type: "varchar(250)", nullable: true, comment: "code"),
                comment = table.Column<string>(type: "varchar(100)", nullable: true, comment: "comment"),
                consultant_name = table.Column<string>(type: "varchar(100)", nullable: true, comment: "consultant_name"),
                contact_email = table.Column<string>(type: "varchar(100)", nullable: true, comment: "contact_email"),
                contact_phone = table.Column<string>(type: "varchar(100)", nullable: true, comment: "contact_phone"),
                contractor_name = table.Column<string>(type: "varchar(100)", nullable: true, comment: "contractor_name"),
                data_provider = table.Column<string>(type: "varchar(255)", nullable: true, comment: "data_provider"),
                date_created = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "date_created"),
                date_modified = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "date_modified"),
                dateministerialroling = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "dateministerialroling"),
                deliverydate = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "deliverydate"),
                developer_id = table.Column<int>(type: "integer", nullable: true, comment: "developer_id"),
                developer_name = table.Column<string>(type: "varchar(100)", nullable: true, comment: "developer_name"),
                distinct_field = table.Column<short>(type: "smallint", nullable: true, comment: "distinct_field"),
                financial_area = table.Column<double>(type: "double precision", nullable: true, comment: "financial_area"),
                financial_area_feddan = table.Column<double>(type: "double precision", nullable: true, comment: "financial_area_feddan"),
                geom_Area = table.Column<double>(type: "double precision", nullable: true, comment: "geom_Area"),
                geom_Length = table.Column<double>(type: "double precision", nullable: true, comment: "geom_Length"),
                gross_area = table.Column<double>(type: "double precision", nullable: true, comment: "gross_area"),
                gross_area_feddan = table.Column<double>(type: "double precision", nullable: true, comment: "gross_area_feddan"),
                id = table.Column<int>(type: "integer", nullable: true, comment: "id"),
                implementation_period = table.Column<double>(type: "double precision", nullable: true, comment: "implementation_ period"),
                landuse_type_id = table.Column<int>(type: "integer", nullable: true, comment: "landuse_type_id"),
                last_data_provider = table.Column<string>(type: "varchar(255)", nullable: true, comment: "last_data_provider"),
                max_height = table.Column<double>(type: "double precision", nullable: true, comment: "max_height"),
                ministerial_roling_no = table.Column<int>(type: "integer", nullable: true, comment: "ministerial_roling_no"),
                name = table.Column<string>(type: "varchar(255)", nullable: true, comment: "name"),
                name_arabic = table.Column<string>(type: "varchar(255)", nullable: true, comment: "name_arabic"),
                net_area = table.Column<double>(type: "double precision", nullable: true, comment: "net_area"),
                net_area_feddan = table.Column<double>(type: "double precision", nullable: true, comment: "net_area_feddan"),
                phase_id = table.Column<int>(type: "integer", nullable: true, comment: "phase_id"),
                planning_sector_id = table.Column<int>(type: "integer", nullable: true, comment: "planning_sector_id"),
                project_name = table.Column<string>(type: "varchar(100)", nullable: true, comment: "project_name"),
                project_number = table.Column<string>(type: "varchar(100)", nullable: true, comment: "project_number"),
                republicruling_id = table.Column<int>(type: "integer", nullable: true, comment: "republicruling_id"),
                setback = table.Column<double>(type: "double precision", nullable: true, comment: "setback"),
                source = table.Column<string>(type: "text", nullable: true, comment: "source"),
                specific_landuse_id = table.Column<int>(type: "integer", nullable: true, comment: "specific_landuse_id"),
                statement_of_validity = table.Column<short>(type: "smallint", nullable: true, comment: "statement_of_validity"),
                status = table.Column<string>(type: "varchar(100)", nullable: true, comment: "status"),
                status_id = table.Column<int>(type: "integer", nullable: true, comment: "status_id"),
                type_of_drawing_id = table.Column<int>(type: "integer", nullable: true, comment: "type_of_drawing_id"),
                violation_description = table.Column<string>(type: "varchar(100)", nullable: true, comment: "violation_description"),
                violation_status = table.Column<short>(type: "smallint", nullable: true, comment: "violation_status"),
                zone_id = table.Column<int>(type: "integer", nullable: true, comment: "zone_id")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_au_district_project", x => x.OBJECTID);
                table.ForeignKey(
                    name: "FK_au_district_project_primary_use_landuse_type_id",
                    column: x => x.landuse_type_id,
                    principalSchema: "ref",
                    principalTable: "primary_use",
                    principalColumn: "code",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_au_district_project_secondary_use_specific_landuse_id",
                    column: x => x.specific_landuse_id,
                    principalSchema: "ref",
                    principalTable: "secondary_use",
                    principalColumn: "code",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "au_gross_land_area",
            schema: "gis",
            columns: table => new
            {
                OBJECTID = table.Column<int>(type: "integer", nullable: false, comment: "OBJECTID")
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                Shape = table.Column<MultiPolygon>(type: "geometry(MultiPolygon,22992)", nullable: true, comment: "Shape"),
                Shape_Area = table.Column<double>(type: "double precision", nullable: true, comment: "Shape_Area"),
                Shape_Length = table.Column<double>(type: "double precision", nullable: true, comment: "Shape_Length"),
                allocationd_date = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "allocationd_date"),
                data_provider = table.Column<string>(type: "varchar(255)", nullable: true, comment: "data_provider"),
                date_created = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "date_created"),
                date_modified = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "date_modified"),
                date_of_delivery = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "date_of_delivery"),
                delivery_date = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "delivery_date"),
                developer_name = table.Column<string>(type: "text", nullable: true, comment: "developer_name"),
                geom_Area = table.Column<double>(type: "double precision", nullable: true, comment: "geom_Area"),
                geom_Length = table.Column<double>(type: "double precision", nullable: true, comment: "geom_Length"),
                gross_land_area = table.Column<double>(type: "double precision", nullable: true, comment: "gross_land_area"),
                id = table.Column<int>(type: "integer", nullable: true, comment: "id"),
                landuse_type_id = table.Column<int>(type: "integer", nullable: true, comment: "landuse_type_id"),
                landuse_type_third_id = table.Column<int>(type: "integer", nullable: true, comment: "landuse_type_third_id"),
                last_data_provider = table.Column<string>(type: "varchar(255)", nullable: true, comment: "last_data_provider"),
                max_height = table.Column<double>(type: "double precision", nullable: true, comment: "max_height"),
                parcel_number = table.Column<string>(type: "text", nullable: true, comment: "parcel_number"),
                phase_id = table.Column<int>(type: "integer", nullable: true, comment: "phase_id"),
                planning_sector_id = table.Column<int>(type: "integer", nullable: true, comment: "planning_sector_id"),
                specific_landuse_id = table.Column<int>(type: "integer", nullable: true, comment: "specific_landuse_id")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_au_gross_land_area", x => x.OBJECTID);
                table.ForeignKey(
                    name: "FK_au_gross_land_area_primary_use_landuse_type_id",
                    column: x => x.landuse_type_id,
                    principalSchema: "ref",
                    principalTable: "primary_use",
                    principalColumn: "code",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_au_gross_land_area_secondary_use_specific_landuse_id",
                    column: x => x.specific_landuse_id,
                    principalSchema: "ref",
                    principalTable: "secondary_use",
                    principalColumn: "code",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "au_setback_area",
            schema: "gis",
            columns: table => new
            {
                OBJECTID = table.Column<int>(type: "integer", nullable: false, comment: "OBJECTID")
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                Shape = table.Column<MultiPolygon>(type: "geometry(MultiPolygon,22992)", nullable: true, comment: "Shape"),
                Shape_Area = table.Column<double>(type: "double precision", nullable: true, comment: "Shape_Area"),
                Shape_Length = table.Column<double>(type: "double precision", nullable: true, comment: "Shape_Length"),
                allocationd_date = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "allocationd_date"),
                data_provider = table.Column<string>(type: "varchar(255)", nullable: true, comment: "data_provider"),
                date_created = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "date_created"),
                date_modified = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "date_modified"),
                date_of_delivery = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "date_of_delivery"),
                delivery_date = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "delivery_date"),
                developer_name = table.Column<string>(type: "text", nullable: true, comment: "developer_name"),
                geom_Area = table.Column<double>(type: "double precision", nullable: true, comment: "geom_Area"),
                geom_Length = table.Column<double>(type: "double precision", nullable: true, comment: "geom_Length"),
                id = table.Column<int>(type: "integer", nullable: true, comment: "id"),
                landuse_type_id = table.Column<int>(type: "integer", nullable: true, comment: "landuse_type_id"),
                landuse_type_third_id = table.Column<int>(type: "integer", nullable: true, comment: "landuse_type_third_id"),
                last_data_provider = table.Column<string>(type: "varchar(255)", nullable: true, comment: "last_data_provider"),
                max_height = table.Column<double>(type: "double precision", nullable: true, comment: "max_height"),
                parcel_number = table.Column<string>(type: "text", nullable: true, comment: "parcel_number"),
                phase_id = table.Column<int>(type: "integer", nullable: true, comment: "phase_id"),
                planning_sector_id = table.Column<int>(type: "integer", nullable: true, comment: "planning_sector_id"),
                setback_area = table.Column<double>(type: "double precision", nullable: true, comment: "setback_area"),
                specific_landuse_id = table.Column<int>(type: "integer", nullable: true, comment: "specific_landuse_id")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_au_setback_area", x => x.OBJECTID);
                table.ForeignKey(
                    name: "FK_au_setback_area_primary_use_landuse_type_id",
                    column: x => x.landuse_type_id,
                    principalSchema: "ref",
                    principalTable: "primary_use",
                    principalColumn: "code",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_au_setback_area_secondary_use_specific_landuse_id",
                    column: x => x.specific_landuse_id,
                    principalSchema: "ref",
                    principalTable: "secondary_use",
                    principalColumn: "code",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "cp_parcel",
            schema: "gis",
            columns: table => new
            {
                OBJECTID = table.Column<int>(type: "integer", nullable: false, comment: "OBJECTID")
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                ID_sheets = table.Column<string>(type: "varchar(50)", nullable: true, comment: "ID_sheets"),
                Receiving_entity = table.Column<int>(type: "integer", nullable: true, comment: "Receiving_entity"),
                Shape = table.Column<MultiPolygon>(type: "geometry(MultiPolygon,22992)", nullable: true, comment: "Shape"),
                Shape_Area = table.Column<double>(type: "double precision", nullable: true, comment: "Shape_Area"),
                Shape_Length = table.Column<double>(type: "double precision", nullable: true, comment: "Shape_Length"),
                allocationd_date = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "allocationd_date"),
                capmas_id = table.Column<string>(type: "text", nullable: true, comment: "capmas_id"),
                cluster_id = table.Column<int>(type: "integer", nullable: true, comment: "cluster_id"),
                code = table.Column<string>(type: "varchar(250)", nullable: true, comment: "code"),
                consultant_name = table.Column<string>(type: "varchar(100)", nullable: true, comment: "consultant_name"),
                contact_email = table.Column<string>(type: "varchar(100)", nullable: true, comment: "contact_email"),
                contact_phone = table.Column<string>(type: "varchar(100)", nullable: true, comment: "contact_phone"),
                contractor_name = table.Column<string>(type: "varchar(100)", nullable: true, comment: "contractor_name"),
                data_provider = table.Column<string>(type: "varchar(255)", nullable: true, comment: "data_provider"),
                date_created = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "date_created"),
                date_modified = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "date_modified"),
                date_of_delivery = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "date_of_delivery"),
                density_of_people = table.Column<int>(type: "integer", nullable: true, comment: "density_of_people"),
                developer_id = table.Column<int>(type: "integer", nullable: true, comment: "developer_id"),
                developer_name = table.Column<string>(type: "varchar(300)", nullable: true, comment: "developer_name"),
                distinct_field = table.Column<short>(type: "smallint", nullable: true, comment: "distinct_field"),
                district_id = table.Column<int>(type: "integer", nullable: true, comment: "district_id"),
                district_name = table.Column<string>(type: "varchar(50)", nullable: true, comment: "district_name"),
                financial_area = table.Column<double>(type: "double precision", nullable: true, comment: "financial_area"),
                financial_area_feddan = table.Column<double>(type: "double precision", nullable: true, comment: "financial_area_feddan"),
                geom_Area = table.Column<double>(type: "double precision", nullable: true, comment: "geom_Area"),
                geom_Length = table.Column<double>(type: "double precision", nullable: true, comment: "geom_Length"),
                gross_area_feddan = table.Column<double>(type: "double precision", nullable: true, comment: "gross_area_feddan"),
                id = table.Column<int>(type: "integer", nullable: true, comment: "id"),
                implementation_period = table.Column<double>(type: "double precision", nullable: true, comment: "implementation_period"),
                landuse_type_id = table.Column<int>(type: "integer", nullable: true, comment: "landuse_type_id"),
                landuse_type_third_id = table.Column<int>(type: "integer", nullable: true, comment: "landuse_type_third_id"),
                last_data_provider = table.Column<string>(type: "varchar(255)", nullable: true, comment: "last_data_provider"),
                license_date = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "license_date"),
                license_status = table.Column<short>(type: "smallint", nullable: true, comment: "license_status"),
                max_height = table.Column<double>(type: "double precision", nullable: true, comment: "max_height"),
                max_height_floors = table.Column<int>(type: "integer", nullable: true, comment: "max_height_floors"),
                neighboring_id = table.Column<int>(type: "integer", nullable: true, comment: "neighboring_id"),
                net_area = table.Column<double>(type: "double precision", nullable: true, comment: "net_area"),
                net_area_feddan = table.Column<double>(type: "double precision", nullable: true, comment: "net_area_feddan"),
                parcel_number = table.Column<string>(type: "varchar(100)", nullable: true, comment: "parcel_number"),
                parking_lot_capacity = table.Column<double>(type: "double precision", nullable: true, comment: "parking_lot_capacity"),
                parking_lot_need = table.Column<string>(type: "varchar(100)", nullable: true, comment: "parking_lot_need"),
                phase_id = table.Column<int>(type: "integer", nullable: true, comment: "phase_id"),
                planning_sector_id = table.Column<int>(type: "integer", nullable: true, comment: "planning_sector_id"),
                project_name = table.Column<string>(type: "varchar(100)", nullable: true, comment: "project_name"),
                republic_ruling_id = table.Column<int>(type: "integer", nullable: true, comment: "republic_ruling_id"),
                setback = table.Column<double>(type: "double precision", nullable: true, comment: "setback"),
                source = table.Column<string>(type: "text", nullable: true, comment: "source"),
                specific_landuse_id = table.Column<int>(type: "integer", nullable: true, comment: "specific_landuse_id"),
                statement_of_validity = table.Column<short>(type: "smallint", nullable: true, comment: "statement_of_validity"),
                status_id = table.Column<int>(type: "integer", nullable: true, comment: "status_id"),
                total_area = table.Column<double>(type: "double precision", nullable: true, comment: "total_area"),
                type_of_drawing_id = table.Column<int>(type: "integer", nullable: true, comment: "type_of_drawing_id"),
                valid_from = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "valid_from"),
                valid_to = table.Column<DateTime>(type: "timestamp without time zone", nullable: true, comment: "valid_to"),
                violation_description = table.Column<string>(type: "varchar(100)", nullable: true, comment: "violation_description"),
                violation_status = table.Column<short>(type: "smallint", nullable: true, comment: "violation_status")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_cp_parcel", x => x.OBJECTID);
                table.ForeignKey(
                    name: "FK_cp_parcel_primary_use_landuse_type_id",
                    column: x => x.landuse_type_id,
                    principalSchema: "ref",
                    principalTable: "primary_use",
                    principalColumn: "code",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_cp_parcel_secondary_use_specific_landuse_id",
                    column: x => x.specific_landuse_id,
                    principalSchema: "ref",
                    principalTable: "secondary_use",
                    principalColumn: "code",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_au_cluster_landuse_id",
            schema: "gis",
            table: "au_cluster",
            column: "landuse_id");

        migrationBuilder.CreateIndex(
            name: "IX_au_cluster_specific_landuse_id",
            schema: "gis",
            table: "au_cluster",
            column: "specific_landuse_id");

        migrationBuilder.CreateIndex(
            name: "IX_au_district_project_landuse_type_id",
            schema: "gis",
            table: "au_district_project",
            column: "landuse_type_id");

        migrationBuilder.CreateIndex(
            name: "IX_au_district_project_specific_landuse_id",
            schema: "gis",
            table: "au_district_project",
            column: "specific_landuse_id");

        migrationBuilder.CreateIndex(
            name: "IX_au_gross_land_area_landuse_type_id",
            schema: "gis",
            table: "au_gross_land_area",
            column: "landuse_type_id");

        migrationBuilder.CreateIndex(
            name: "IX_au_gross_land_area_specific_landuse_id",
            schema: "gis",
            table: "au_gross_land_area",
            column: "specific_landuse_id");

        migrationBuilder.CreateIndex(
            name: "IX_au_setback_area_landuse_type_id",
            schema: "gis",
            table: "au_setback_area",
            column: "landuse_type_id");

        migrationBuilder.CreateIndex(
            name: "IX_au_setback_area_specific_landuse_id",
            schema: "gis",
            table: "au_setback_area",
            column: "specific_landuse_id");

        migrationBuilder.CreateIndex(
            name: "IX_cp_parcel_landuse_type_id",
            schema: "gis",
            table: "cp_parcel",
            column: "landuse_type_id");

        migrationBuilder.CreateIndex(
            name: "IX_cp_parcel_specific_landuse_id",
            schema: "gis",
            table: "cp_parcel",
            column: "specific_landuse_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "au_cluster",
            schema: "gis");

        migrationBuilder.DropTable(
            name: "au_district_project",
            schema: "gis");

        migrationBuilder.DropTable(
            name: "au_gross_land_area",
            schema: "gis");

        migrationBuilder.DropTable(
            name: "au_lut_allocation_status",
            schema: "ref");

        migrationBuilder.DropTable(
            name: "au_lut_district_zone",
            schema: "ref");

        migrationBuilder.DropTable(
            name: "au_lut_imp_status",
            schema: "ref");

        migrationBuilder.DropTable(
            name: "au_lut_status_review",
            schema: "ref");

        migrationBuilder.DropTable(
            name: "au_setback_area",
            schema: "gis");

        migrationBuilder.DropTable(
            name: "cp_parcel",
            schema: "gis");

        migrationBuilder.DropTable(
            name: "lu_lut_landuse_third",
            schema: "ref");

        migrationBuilder.DropTable(
            name: "source_discrepancies",
            schema: "imports");

        migrationBuilder.DropTable(
            name: "primary_use",
            schema: "ref");

        migrationBuilder.DropTable(
            name: "secondary_use",
            schema: "ref");

        migrationBuilder.AlterDatabase()
            .OldAnnotation("Npgsql:PostgresExtension:postgis", ",,");
    }
}
