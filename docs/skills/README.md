# Stage 01 skill sources

The parent workspace contains the original ACUD-skills.zip archive. Stage 01 installs the following directories from its ACUD-skills/.agents/skills folder into this project's .agents/skills folder, including the C# reference material.

| Folder | Use in this stage |
| --- | --- |
| writing-plans | Track the stage, dependencies and executable acceptance steps in docs/phase-01.md. |
| acudgeomanager-conventions | Adapt the legacy project layout and storage rules to the Hayyiz playbook. |
| csharp-expert | Select the controller, EF Core and xUnit implementation and verify on the pinned SDK. |
| verification-before-completion | Use fresh build, database restart and browser results for the stage report. |

The local project conventions were rewritten for Hayyiz. The supplied archive remains the source for subsequent stages. Upstream attribution and licensing notices are in THIRD_PARTY.md and licenses/.

Stage 02 also uses supabase-postgres-best-practices and test-driven-development from the archive's core folder and optimizing-ef-core-queries from optional-skills. Their local copies include their supplied references. The importer batches source reads and primary-key lookups, checks domain constraints and uses isolated regression fixtures for retry and conflict behavior.

Stage 04 adds the project-local sharp-edges and dotnet-webapi skills from the core archive. The implementation uses ASP.NET Core Identity stores, explicit keys and grants and a database transaction for approval and audit.

Stage 12 adds the archive's frontend-design, ui-ux-pro-max and react-best-practices skills plus optional-skills/accessibility. They guide the role layouts, local theme, RTL text, keyboard splitter, mobile drawers and browser checks.

Stage 13 uses frontend-design and adds composition-patterns, webapp-testing and web-design-guidelines from the archive. Browser checks use the repository's pinned Playwright suite and disposable database, with a local renderer for parcel PDFs.
