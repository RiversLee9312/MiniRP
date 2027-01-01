# Stream assets plugin

The example in `plugin/` can be installed for any preset. When adapting it for one preset, add the preset UUID to the manifest before signing. The fragment below assigns the example to preset `d4343dda-0747-44c9-9304-329d11e34c22`.

```json
{
  "presetId": "d4343dda-0747-44c9-9304-329d11e34c22"
}
```

See [packaging and installation](../../docs/plugins/packaging.md).

Activate `minirp://skills/example.minichat.stream/Resources` and run this code with `exec`.

```ts
const resources = await api.Skills.open("Resources")
const url = await resources.sampleUrl({})
const { bytes } = await resources.measure({ url })
const about = await resources.aboutUrl({})
return { url, bytes, about }
```

You can also pass an authorized user attachment URL to `measure`. The Skill receives access for that call. Use the `Assets` Skill to inspect metadata. Opening the dynamic About asset reads Markdown via `api.Text.read` and encodes it as UTF-16LE via `api.Text.encode`.

Running the plugin invokes `Updates.announce`, which changes the sample, calls `api.Assets.notifyChanged(url)` and emits `ready`. The manifest binds each event to a typed Action. `Updates.sampleChanged` opens `event.assets.asset` and records the size for the active preset. `Updates.consume` reads `event.sample` and records the size for the active chat. Both use the plugin’s private `sizes.library`.

For a preset-owned background, add `"backgroundVariants": {"square":"scene-square","landscape":"scene-wide","portrait":"scene-tall"}` to the primary media Asset. Declare those three IDs as media Assets in the same manifest. The preset uses the primary Asset URL. [Background manifest example](../../docs/plugins/actions-assets.md#预设聊天背景)
