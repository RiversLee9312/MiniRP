# Code Mode execution guide

## Activate Skills and run a script

Code Mode is active from the first model request. Call the model tool `activate_skill` with the exact IDs of any additional Skills the task needs. The tool result provides their instructions directly.

```json
{"names":["assets","library"]}
```

The next model request includes the newly active functions in the `exec` catalog. Its `code` field accepts an async JavaScript function body, so `await` and `return` work at the top level. Pass the body directly, without a Markdown code fence or a function declaration around it.

```js
const library = await inspect_skill("library");
return library.tools.map(({ name, signature }) => ({ name, signature }));
```

## Discover tools and their argument types

The `exec` tool description lists the active Skills and their function names. Within a script, `await inspect_skill()` returns active Skill IDs. `await inspect_skill(skillId)` returns that Skill's instructions and the tools' descriptions, signatures, and JSON Schema parameters. Use JSON Schema for limits and precise argument rules.

Use `await skills[skillId][toolName](args)` for a business tool. Brackets work for Skill IDs and tool names containing hyphens. Each function takes one object, and tools that take no arguments can be called with `()`. If a Skill is inactive, activate it before sending another `exec` call.

## Combine calls

Await dependent calls in order. In this example, the search supplies an Asset URL for the subsequent read.

```js
const library = skills.library;
const hits = await library.search_library({
  library: "minirp://assets/minirp.base/codemode-library",
  query: "execution"
});
const [hit] = hits.items;
return hit ? await library.read_library_entry({ asset_url: hit.asset_url }) : hits;
```

Use `Promise.all` for independent work. A tool that commits a submission belongs after the operations it depends on. Await all calls before returning.

```js
const [assets, library] = await Promise.all([
  inspect_skill("assets"),
  inspect_skill("library")
]);
return [...assets.tools, ...library.tools].map(tool => tool.name);
```

## Handle failures and pending calls

A rejected tool call can carry a diagnostic in `error.toolResult`. Use its code, details, and next step to decide what to retry. Check the current state before repeating an operation with side effects after an interruption.

```js
try {
  return await skills.library.read_library_entry({
    asset_url: "minirp://assets/minirp.base/codemode-guide"
  });
} catch (error) {
  return error.toolResult ?? { error: error.message };
}
```

A long operation can return a pending receipt with a hook and call ID. Use the communications Skill to watch for completion or query the Outbox as needed.

## Keep scripts and results small

Each call uses a fresh V8 isolate. Keep working values in local variables, and use session memory or a writable library for values that must survive. Use authorized tools for files, network requests and other host operations. Project large results inside the script and return the few values needed for the next decision. When the final `exec` result exceeds the available result budget, the host can return an Asset URL and preview. Use `assets.grep` to read the saved result. For a large Asset or library document, use `assets.grep` to locate the relevant lines.
