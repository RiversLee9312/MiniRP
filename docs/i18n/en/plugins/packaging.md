<a id="topic-1"></a>

# Packaging, installation and debugging

<!-- doc-languages -->
[简体中文](../../../plugins/packaging.md) · [繁體中文](../../zh-TW/plugins/packaging.md) · **English** · [日本語](../../ja/plugins/packaging.md) · [한국어](../../ko/plugins/packaging.md) · [Español](../../es/plugins/packaging.md) · [Français](../../fr/plugins/packaging.md) · [Deutsch](../../de/plugins/packaging.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Create a certificate, package and verify

Run these commands from the project root. Use a local certificate for development or your own PKCS#12 certificate for release. To share `protected` Assets, set the same groupId in the manifests and sign the packages with the same certificate. Back up the certificate and private key; an installed package must be updated with the same certificate.

On macOS ARM64, the packaging tool loads PFX files in memory. Use a PFX with only the intended signing private key. It can contain the full certificate chain. The tool rejects multiple signing identities to prevent updates from using the wrong certificate.

1. Set `MINIRP_SIGNING_PASSWORD` in the current terminal. The signing tool reads the password from this environment variable. Keep the key outside the package directory. The repository’s `.gitignore` excludes `.keys/` and `.pfx`.
2. Prepare the directories and generate a certificate with a private key. The following example uses PowerShell.

       New-Item -ItemType Directory -Force .keys, artifacts/plugins
       dotnet run --project sdk/MiniRP.Plugin.Tool -- certificate .keys/dev.pfx

3. Package the plugin and check its package name and certificate SHA-256 fingerprint.

       dotnet run --project sdk/MiniRP.Plugin.Tool -- pack examples/stream-assets/plugin .keys/dev.pfx artifacts/plugins/stream-example.plugin
       dotnet run --project sdk/MiniRP.Plugin.Tool -- verify artifacts/plugins/stream-example.plugin

The packager refuses to overwrite existing output. Use a new output name or move the previous artifact. Packages are ZIP files limited to 128 MiB both compressed and unpacked, with up to 256 entries. The detached CMS signature is stored in `META-INF/minichat.p7s`. Its input is UTF-8: the first line is `MCPLUGIN/2`, followed by entries in ascending ordinal order by name. Each line contains the uppercase hexadecimal SHA-256 digest, a TAB, the exact entry name and LF, including an LF at the end. The signature entry itself is excluded. The certificate identifies the signer and may be self-signed.

For a `.mjs` entry point, put imported files in the matching locations under the source directory or map draft files to the corresponding package paths. Every module is signed. Packaging checks the manifest and file limits. Imports and execution are checked when debugging the draft or running the installed plugin. Invoke an Action that uses the import and verify its actual result. See [multi-file JavaScript](getting-started.md#topic-4).

<a id="topic-3"></a>

## Install and verify

- On Android or in the desktop WebUI, open Settings → Plugins and choose a signed `.plugin` file. Check the package name, signing fingerprint, permissions and allowed network origins before confirming.
- Open the details of a third-party plugin to enable or disable it, change the preset scope, export the original signed package or uninstall it. Built-in plugins stay enabled and have no separate package. If an enabled plugin in scope declares a run command, choose Run in its details. Declared settings and Markdown pages are also available there.
- `stream-example` → `sizes.library` → `sizes` → `api.environment.chat + "/last-size"`
- To migrate an older package, use `manifest.library`, keep the package name, short ID and signing certificate, update Skills and documentation as described in [migration](foundations.md), then sign it again. Databases from old unsigned packages remain separate from signed package identities.

<a id="topic-4"></a>

## Owning preset

Before signing a preset-owned plugin, write `presetId` into `manifest.library` with the preset’s lowercase UUID. For a plugin project created and published by PresetAgent, the host fills this field. Preset and save archives include the owning preset’s original signed packages. Import re-verifies signatures and initially scopes newly installed plugins to that preset. Ownership governs which preset exports the plugin. The host separately manages runtime scope. For older published drafts, local deployment records can verify ownership and signature.

<a id="topic-5"></a>

## Debug and publish

PresetAgent manages drafts in the current preset with `PluginDev.projectList`, `projectOpen`, and `projectCreate`. To activate the Skill, call `activateSkill` with `{"names":[{"type":"skill","href":"minirp://skills/minirp.base/PluginDev"}]}`. Open the intended draft in the next model request. Close all draft handles before switching projects or running the checks below.

```js
const dev = await api.Skills.open("PluginDev")
return await dev.pluginDebug({})
```

That call signs, validates and loads the draft. A successful load only shows that the entry point loads; invoke the Skill to verify behavior. To test an internal handler, pass the Hook URL declared in the draft as `handler` and supply the fields the handler reads in `event`. The default event name is `actions.invoke`. The returned `result` is the direct handler invocation result. To test a Skill, open it with `api.Skills.open` and invoke an Action from an authorized plugin or activate the Skill from a matching agent role and call it in Code Mode. See [developing in a preset plugin project](getting-started.md#topic-2).

The optional `handler` in a debug invocation is a HookURL for a handler declared in the same package. Use `parseURL("minirp://hooks/<owner>/<handler>", "hook")` with the actual package name and handler ID, or reuse the corresponding HookURL object already obtained. The host supplies a HookURL object in the debug event’s `event.url`.

Ordinary draft debugging provides `preset` and the current call’s `session`. It can access isolated settings and databases, plus this project’s resources and Actions. For cards involving `chat` or `room` state, initialize data with `handler` in one `api.OpenUI.preview` call and render the card there. Verify real networking, file pickers, models, Harness or coordination with other plugins after installation at the relevant entry point.

On a successful capture, `api.OpenUI.preview` can return the PNG’s `assetUrl`. Read it with `api.Assets.openRead` and close it when done.

If a database scope is unavailable, the receipt lists the requested scope and those supplied by the event. Verify Actions requiring `chat` or `room` from an entry point that supplies that context. For card tests, the card preview can initialize isolated chat data.

<a id="topic-6"></a>

### Verify a deployed plugin

1. When the user explicitly requests publication, invoke `pluginPublish`. For an independently runnable test, pass the `handler`, `event` and `expectedResultJson` already verified on the draft. The host tests the signed draft with isolated data and installs it only after success. If `handler` is omitted, it checks that the script loads. Updates preserve existing settings. In particular, check availability in the current preset.

The first time you use `pluginDebug`, omit the expected result and check the actual return value against the requirement. If the receipt is `{"ok":true,"result":{"count":2}}`, pass `"expectedResultJson":"{\"count\":2}"` when publishing. The host parses the JSON and compares fields, types and array order exactly. Existing calls can pass a JSON value directly through `expectedResult`. Provide only one of the two fields.
2. Pick a real user entry point and a test dataset. If a Skill is declared for ChatAgent, ask the character in a test chat under the target preset to report “handover complete” and show the state card. Inspect the trace and card text. PresetAgent can activate and invoke its own Skills. For plugins with `plugin.command`, choose Run in the plugin details on Android or in the desktop WebUI. For settings, attachments or host events, open settings, select a test attachment or trigger the event respectively.
3. Check the outcome the user cares about. Read saved state back. For a notification to another agent, check the recipient’s message or actual state change. Record the entry point, input, expected value and observed value. A `queued` or `accepted` receipt only indicates queuing.

Publishing returns the plugin’s `id`, `packageName`, `enabled`, `scope` and `verification`. After installation, the host repeats the check with fresh isolated data. `verification` reports the `generation` actually tested and its result. `verification.ok:false` means installation succeeded but the post-install check failed. Call `pluginVerify` with the same arguments to retest the installed version. It reads the installed code under the same isolation constraints as draft debugging.

On mismatch the receipt identifies the failing stage and includes the complete expected and actual JSON types and contents without truncating diagnostics. Check fields, types and array order. If a string was expected but an object or array returned, check whether serialized text was passed to `expectedResult`. When an error is returned as an `exec` result, only the `exec` projection to the model compresses it to the budget and provides an Asset URL for the complete result.

Deployment and project repair are both handled by PresetAgent in the same preset. PresetAgent can verify its own entry points directly. If another role owns the entry or a client click is required, specify the conversation or screen, the action and the expected result. Mark pending observations as unverified. If results differ, fix and retest in the same plugin project using the actual value or UI behavior.

<a id="topic-7"></a>

### Manual troubleshooting

Use the packager first to catch manifest and signature errors. Then test installation, Hooks, resource reads and cancellation separately. Prefer `api.Assets.openRead` for large resources, consume chunks incrementally and cancel the reader on exit. Persist state across calls or processes through `api.Library` and keep rebuildable caches in module variables. For resource sharing between two plugins, test matching certificates, different certificates and private Assets.

On plugin failure the host reports `plugin_error` with the plugin short ID and error message. Handle rejected host API Promises explicitly in callbacks. A Hook and resource generation in the same plugin can interleave. Consider ordering across `await` when updating shared state. For upgrades and reproduction, record the SDK API version, package name, certificate fingerprint and relevant Hook URLs.

## Upgrading old plugins

The packager always writes `skillContractVersion: 5` into the signed manifest; ordinary runtimes and package readers reject older versions before reading the legacy guide or executing JavaScript. The original signed archive and signer identity never change. To obtain an editable v5 draft from an authentic legacy signed archive, keep the old plugin disabled and use the explicit offline migration command:

```sh
dotnet run --project sdk/MiniRP.Plugin.Tool -- migrate <legacy.plugin> <new-draft-dir> [expected-signer-fingerprint]
```

Only this explicit entry reads the legacy guide; it rejects bad signatures, malformed guides and occupied destinations, and never runs old JavaScript. Pack and verify the draft with the original signer; another signer is rejected. Preserve the original archive and data. If an older subscription lacks the current contract or verifiable authorization, register it again with a standard Flow; messages already delivered to the Inbox remain. The preset repair and settings entry remains available while the old plugin is disabled; other presets continue unaffected.

Legacy `PluginAgent` workers and their records remain read-only history, and the old `agent-plugin` template cannot spawn workers. The host registers recognizable drafts as copies, preserving the original package name, source, signing material, and deployment record. PresetAgent finds entries marked `legacy: true` with `PluginDev.projectList()` and opens the draft to repair it.

Inspect the original project’s source, package name, signature and preset scope first. Keep old packages disabled and never run the old entry point to migrate itself. A parseable legacy `manifest.json` is converted to `manifest.library`; when a manifest is damaged or conflicts with an existing `manifest.library`, inspect, back up and repair it with ContainerFS—builds fail until the conflict is resolved. When source is missing, the host creates a minimal repair starter in the registered copy; when signing material is missing, report the gap and keep the original package instead of re-signing or widening grants to bypass validation. Continue using the project’s saved original signer and publish back to the same plugin ID and package identity, preserving other plugins, user data, worlds and history.

For breaking changes, migrate by plugin and preset. Verify that the new version reads successfully, old data remains recoverable and the installed entry point works before restoring dependent features. Test damaged packages alongside valid packages, interruption during an update and repeating the same upgrade.
