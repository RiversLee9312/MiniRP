<a id="topic-1"></a>

# Workspace identifiers and migration

<!-- doc-languages -->
[简体中文](../../../project/workspace-identifiers.md) · [繁體中文](../../zh-TW/project/workspace-identifiers.md) · **English** · [日本語](../../ja/project/workspace-identifiers.md) · [한국어](../../ko/project/workspace-identifiers.md) · [Español](../../es/project/workspace-identifiers.md) · [Français](../../fr/project/workspace-identifiers.md) · [Deutsch](../../de/project/workspace-identifiers.md)
<!-- /doc-languages -->

The core assigns lowercase UUIDs to each Preset, Room and Chat. A regular conversation shares one UUID for its Room and Chat. In ensemble mode, the Room and each Chat receive separate UUIDs at creation. Plugins obtain actual IDs from the [Harness API](../plugins/harness.md) or Environment. Names and role labels are for display and search.

On first opening an older workspace, the host migrates it before opening the catalog, sessions or plugins. It records the plan in `identity-migration.json` and marks it complete when finished. It moves session and SQLite recovery files, updates known references in branches, preset sessions, worlds, scopes, cards and subscriptions, then rebuilds the list indexes. Original JSON is kept in `identity-backup/`. Restarting resumes an unfinished plan.

The host migrates the locations and fields it manages. If plugin-owned data contains old IDs, use the listing API or current event context to look up the new UUIDs and update the entries. When database names collide or ownership is unclear, the host keeps the originals for the plugin author to reconcile.
