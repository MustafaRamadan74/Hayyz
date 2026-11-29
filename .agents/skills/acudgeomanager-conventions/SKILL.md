---
name: acudgeomanager-conventions
description: Project-local Hayyiz layout, database and review rules adapted from the supplied conventions skill.
---

# Hayyiz conventions

- Keep ASP.NET Core 11 MVC controllers in src/Hayyiz.Api, application types in src/Hayyiz.Application and EF Core/Npgsql mappings and parameterized spatial SQL in src/Hayyiz.Data. Keep development provisioning in src/Hayyiz.Seed.
- Use Next.js 16 App Router, strict TypeScript, Tailwind and OpenLayers in web. Default to English. Implement Arabic direction and per-value handling at the stage specified in the playbook.
- In the schema stage, map one physical table per source layer with the original field names. Store 2D MultiPolygon features in EPSG:22992 and calculate planar measures in metres.
- Keep EF migrations forward-only after application. Check existing data before introducing constraints. Keep stage 01 probes in the dedicated test database.
- Store versioned attachment bytes in PostgreSQL. Introduce editing and publishing through the specified review workflow and enforce server-side grants.
- Keep local secrets, attachments and operational databases outside Git. Verify the locked build, actual PostGIS queries and relevant browser flows before reporting results.
- Use the stage plan and owner decisions in the parent playbook and local stage record to resume work.
