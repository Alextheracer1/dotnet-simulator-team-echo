---
name: sync-markdown-docs
description: >-
  Audits and updates all project Markdown (.md) documentation files (excluding student development journals) so that architecture overviews, Docker Compose services, ports, test counts, and skill mirrors match the current codebase.
---

# Sync Markdown Documentation (`sync-markdown-docs`)

Use this skill whenever features, Docker services, ports, tests, or skills have changed and the repository's Markdown documentation needs to be audited and brought up to date.

## Scope

* **In Scope:**
  * Root documentation: `README.md`, `PROJECT_CONTEXT.md`, `AGENTS.md`
  * Guides & tutorials: `docs/README.md`, `docs/tutorial-*.md`, `docs/lb05-*.md`
  * Module READMEs (when affected by module changes): `Dual-Port-Charger/README.md`, `Battery/README.md`, `PV_Simulator/README.md`, `WindTurbine_Simulator/README.md`, `TeamShared/README.md`, `TeamRabbitMQShared/README.md`, `ModbusDiagnoseClient/README.md`
  * Repository skills and their mirrors: `.agents/skills/*/SKILL.md` and `skills/*/SKILL.md`
* **Out of Scope (Never modify with this skill):**
  * Student development journals in `docs/development-journal/*.md` (use the dedicated `development-journal` skill for those).

---

## Workflow

### 1. Gather Ground Truth from the Codebase
Before editing any `.md` file, verify facts directly against the repository's source-of-truth files:
* **Solution projects:** Count `<Project .../>` entries in `dotNET_Programmierung_2026_Aufgabe_02.slnx`.
* **Docker Compose stack:** Inspect `docker-compose.yml` for core services vs. `profiles: ["tools"]` services, container names, Dockerfiles, and port mappings.
* **Environment variables:** Inspect `.env.example` for documented defaults.
* **WebDashboard container catalog & APIs:** Inspect `WebDashboard/Services/DockerContainerService.cs` and `WebDashboard/Program.cs`.
* **Automated tests:** Check exact test counts across all test suites (`*.Tests` / `*.IntegrationTests`).
* **Available skills:** List `.agents/skills/` and verify mirrors under `skills/`.

### 2. Discover All Relevant Markdown Files
Run the following command to list every Markdown file outside development journals and build artifacts:
```bash
find . -name '*.md' \
  -not -path './.git/*' \
  -not -path './docs/development-journal/*' \
  -not -path '*/bin/*' \
  -not -path '*/obj/*' \
  | sort
```

### 3. Consistency Checklist
Check each affected `.md` file against the verified ground truth:
1. **Project & service counts:** Solution project count, core container count, and tool container count match `.slnx` and `docker-compose.yml` everywhere (badges, tables, directory trees, quickstart commands).
2. **Ports & endpoints:** Verify all ports (`8080`, `8086`, `5672`, `15672`, `1510`, `5005`, `1502–1505`, `6000+`, `6100+`).
3. **Test badges & tables:** Total test count and per-suite test counts match actual test runner output.
4. **Protocols & flags:** LB02 registers (`1–12`), LB05 metadata registers (`30–34`), `SIMULATION_DIRECT_RABBITMQ_TELEMETRY`, and RabbitMQ/InfluxDB conventions are accurately described.
5. **Skill index & mirrors:** `AGENTS.md` section 7 lists all skills in `.agents/skills/`, and every edited `.agents/skills/<name>/SKILL.md` is mirrored identically to `skills/<name>/SKILL.md`.
6. **Valid links:** Ensure internal relative links and file references point to existing files (no broken paths).

### 4. Apply Targeted Updates & Verify
* Make minimal, surgical edits—preserve existing structure, tone, and team attribution.
* Never invent unverified test results or features; only document what is actually implemented and tested.
* Review changes with `git diff --stat` and `git status --short` before finishing.
