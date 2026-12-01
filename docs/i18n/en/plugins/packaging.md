<a id="topic-1"></a>

# Packaging, installation and debugging

<!-- doc-languages -->
[简体中文](../../../plugins/packaging.md) · [繁體中文](../../zh-TW/plugins/packaging.md) · **English** · [日本語](../../ja/plugins/packaging.md) · [한국어](../../ko/plugins/packaging.md) · [Español](../../es/plugins/packaging.md) · [Français](../../fr/plugins/packaging.md) · [Deutsch](../../de/plugins/packaging.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Create a certificate, package and verify

Run these commands from the project root. Use a local certificate for development. For a release you can use your own PKCS#12 certificate. Sign packages with the same certificate to share `protected` Assets among plugins. Back up the certificate and private key: updating an installed package requires the same certificate.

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

- On Android, select a signed `.plugin` in Settings → Plugins. Check the package name, certificate fingerprint, permissions and network origins in the confirmation. After installation you can run the sample and open its declared Markdown page from settings.
- Tap a plugin under Android Settings → Plugins to see its details. You can enable or disable third-party plugins, change their preset scope, export them or uninstall them. Export saves the original signed `.plugin` via the system file picker. On the desktop use `/plugin-export stream-example stream-example.plugin`. Built-in plugins stay enabled and have no separate installer.
- On the desktop enter `/plugin-install path/to/stream-example.plugin`, inspect with `/plugins`, run with `/plugin-run stream-example` and uninstall with `/plugin-remove stream-example`. Interactive file selection needs a graphical desktop session.
- Open a chat before testing the example. It generates and consumes 1,000,003 bytes in chunks, then writes the size to `stream-example/last-size` in the plugin’s chat DB. Verify it from another debug Hook with `api.db.get({scope:"chat",key:"stream-example/last-size"})`.
- To migrate an older package, add `packageName`, set `apiVersion:2`, register callbacks centrally in `actions.handlers`, change all event and callback declarations to Hook URLs and sign again. The install API accepts signed v2 packages. A compatibility path reads older installed packages. Legacy unsigned DBs remain separate from the new signing identity.

<a id="topic-4"></a>

## Owning preset

Before signing a preset-owned plugin, write `presetId` into `manifest.json` with the preset’s lowercase UUID. For a plugin created through preset delegation, the host fills this field. Preset and save archives include the owning preset’s original signed packages. Import re-verifies signatures and initially scopes newly installed plugins to that preset. Ownership governs which preset exports the plugin. The host separately manages runtime scope. For older published drafts, local deployment records can verify ownership and signature.

<a id="topic-5"></a>

## Debug and publish

After activating `plugin-dev`, PluginAgent uses `plugin_debug({})` to sign, validate and load a draft. To check behavior, pass the declared Action URL as `handler` and put the fields read by its handler in `event`. The default event name is `actions.invoke`. The returned `result` is the result of this direct handler invocation. The host creates `skill.tool` events when a real agent calls a tool and checks the role, Skill activation and resource authorization then. See [working on a draft for the first time](getting-started.md#topic-2) for runnable arguments and expected values.

Ordinary draft debugging provides `preset` and the current call’s `session`. It can access isolated settings and databases, plus this project’s resources and Actions. For cards involving `chat` or `room` state, initialize data with `handler` in one `plugin_card_preview` call and render the card there. Verify real networking, file pickers, models, Harness or coordination with other plugins after installation at the relevant entry point.

If a database scope is unavailable, the receipt lists the requested scope and those supplied by the event. Verify Actions requiring `chat` or `room` from an entry point that supplies that context. For card tests, the card preview can initialize isolated chat data.

<a id="topic-6"></a>

### Verify a deployed plugin

1. When the delegation requests deployment, invoke `plugin_publish`. For an independently runnable test, pass the `handler`, `event` and `expected_result_json` already verified on the draft. The host tests the signed draft with isolated data and installs it only after success. If `handler` is omitted, it checks that the script loads. Updates preserve existing settings. In particular, check availability in the current preset.

The first time you use `plugin_debug`, omit the expected result and check the actual return value against the requirement. If the receipt is `{"ok":true,"result":{"count":2}}`, pass `"expected_result_json":"{\"count\":2}"` when publishing. The host parses the JSON and compares fields, types and array order exactly. Existing calls can pass a JSON value directly through `expected_result`. Provide only one of the two fields.
2. Pick a real user entry point and a test dataset. If a Skill is declared for ChatAgent, ask the character in a test chat under the target preset to report “handover complete” and show the state card. Inspect the trace and card text. PresetAgent can activate and invoke its own Skills. For plugins with `plugin.command`, use Run in Android plugin details or enter `/plugin-run <插件短 ID>` on the desktop. For settings, attachments or host events, open settings, select a test attachment or trigger the event respectively.
3. Check the outcome the user cares about. Read saved state back. For a notification to another agent, check the recipient’s message or actual state change. Record the entry point, input, expected value and observed value. A `queued` or `accepted` receipt only indicates queuing.

Publishing returns the plugin’s `id`, `packageName`, `enabled`, `scope` and `verification`. After installation, the host repeats the check with fresh isolated data. `verification` reports the `generation` actually tested and its result. `verification.ok:false` means installation succeeded but the post-install check failed. Call `plugin_verify` with the same arguments to retest the installed version. It reads the installed code under the same isolation constraints as draft debugging.

On mismatch the receipt identifies the failing stage and summarizes the expected and actual JSON types and contents. Check fields, types and array order. If a string was expected but an object or array returned, check whether serialized text was passed to `expected_result`. To inspect a very long result in full, call `plugin_debug` or `plugin_verify` with the same arguments but omit the expected result field.

PluginAgent sessions provide built-in plugin skills. Give PresetAgent the deployment result and steps for testing the real entry point. PresetAgent can verify its own entry points directly. If another role owns the entry or a client click is required, specify the conversation or screen, the action and the expected result. Mark pending observations as unverified. If results differ, return the actual value or UI behavior to the original PluginAgent so it can fix and retest the same project.

<a id="topic-7"></a>

### Manual troubleshooting

Use the packager first to catch manifest and signature errors. Then test installation, Hooks, resource reads and cancellation separately. Prefer `assets.open` for large resources, consume chunks incrementally and cancel the reader on exit. Persist state across calls or processes through `api.db` and keep rebuildable caches in module variables. For resource sharing between two plugins, test matching certificates, different certificates and private Assets.

On plugin failure the host reports `plugin_error` with the plugin short ID and error message. Handle rejected host API Promises explicitly in callbacks. A Hook and resource generation in the same plugin can interleave. Consider ordering across `await` when updating shared state. For upgrades and reproduction, record the SDK API version, package name, certificate fingerprint and relevant Hook URLs.
