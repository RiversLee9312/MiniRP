<a id="topic-1"></a>

# Workspace identifiers and migration

<!-- doc-languages -->
[简体中文](../../../project/workspace-identifiers.md) · [繁體中文](../../zh-TW/project/workspace-identifiers.md) · **English** · [日本語](../../ja/project/workspace-identifiers.md) · [한국어](../../ko/project/workspace-identifiers.md) · [Español](../../es/project/workspace-identifiers.md) · [Français](../../fr/project/workspace-identifiers.md) · [Deutsch](../../de/project/workspace-identifiers.md)
<!-- /doc-languages -->

The core assigns lowercase UUIDs to each Preset, Room and Chat. A regular conversation shares one UUID for its Room and Chat. In ensemble mode, the Room and each Chat receive separate UUIDs at creation. Plugins obtain actual IDs from the [Harness API](../plugins/harness.md) or Environment. Names and role labels are for display and search.

On first opening an older workspace, the host migrates it before opening the catalog, sessions or plugins. It records the plan in `identity-migration.json` and marks it complete when finished. It moves session and SQLite recovery files, updates known references in branches, preset sessions, worlds, scopes, cards and subscriptions, then rebuilds the list indexes. Original JSON is kept in `identity-backup/`. Restarting resumes an unfinished plan.

The host migrates the locations and fields it manages. If plugin-owned data contains old IDs, use the listing API or current event context to look up the new UUIDs and update the entries. When database names collide or ownership is unclear, the host keeps the originals for the plugin author to reconcile.

## Isolating breaking changes

Migrate one preset, plugin project and storage format at a time. Check the version, ownership and readability before writing a temporary copy. Read it back and verify it before switching over. Keep the original for rollback. A damaged preset or worker must leave other presets and repair tools accessible. While a preset is being upgraded, pause normal chat for that preset. Users can still open its editor, configure a model, switch presets or resume a repair.

Check entry points, role templates and referenced plugin assets for compatibility. The upgrader must work with the host’s built-in capabilities while the affected plugin is disabled. When introducing an incompatible format, update detection, migration, rollback, export metadata and reopening tests together. Simulate missing dependencies, malformed input, power loss, concurrent access and repeated upgrades. Verify that each change is published once and other presets remain untouched.

## Active rooms and portable archives

Active rooms live at `conversations/<preset>/<room>.library`. `RoomLibrary` updates `head`, `blocks`, `messages` and `ruler` in one SQLite transaction. Pages in `blocks` and `messages` hold up to 80 records. Saves skip pages whose hashes match. Opening a room reads the header and page summaries first. Subsequent reads check the revision before fetching records. Writing or exporting a complete document can still read the entire history.

On first selection of a legacy JSON room, `Workspace.Select` writes a temporary database, reads the document back and checks it before publishing the database. It preserves the modification time and moves the original to `migration/room-v1.json` under the room directory. For older Python data it also saves `migration/python-v1.json` before conversion. If an interruption leaves both files in place, the database takes precedence. Keep both files for recovery if the database is damaged. Replacing it with the old copy could discard newer edits.

Room and full save exports keep the main room document at `conversations/<preset>/<room>.json`. Imports rebuild the database in a staging directory. Legacy Python documents stay in their original form until first selection. For matching room IDs, check document content for conflicts. SQLite byte layout can vary even for identical documents.

## Branch storage and rollback

Rooms and presets share content-addressed storage for their history. Each file manifest lists its 32 KiB blocks in order, with the original length and checksum. Versions reuse identical blocks. Restoring a branch works even after its parent has been deleted. When maintenance first migrates a raw or gzip snapshot, it compares the reconstructed bytes with the original before publishing the manifest and retains the original file.

Execution logs share the snapshot’s version boundary. A branch inherits earlier calls and receipts. Calls still running at the fork are marked interrupted. When a user adds a message to a paused turn, the snapshot taken before sending also preserves staged changes, the pending turn and which notifications have been consumed. A branch must never inherit active run markers, subscriptions or external provider sessions. Temporary databases for compaction remain isolated from execution logs.

Exports with branches use v2 and include each block once. Import checks file scope, manifests, hashes and expanded size. Keep the original archive before upgrading because older clients cannot read v2. Current clients can still import v1. During an upgrade repair, legacy `PluginAgent` workers and their records remain read-only history, the old working database remains available for inspection, and old calls do not replay automatically. The host registers copies of recognizable legacy drafts as projects in the current preset. PresetAgent opens and repairs the affected drafts with `PluginDev`, preserving the original signer and scope.
