<a id="topic-1"></a>

# Web search

<!-- doc-languages -->
[简体中文](../../../presets/search.md) · [繁體中文](../../zh-TW/presets/search.md) · **English** · [日本語](../../ja/presets/search.md) · [한국어](../../ko/presets/search.md) · [Español](../../es/presets/search.md) · [Français](../../fr/presets/search.md) · [Deutsch](../../de/presets/search.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## How web search works

The preset-wide `search_enabled` boolean is the single web search switch for the whole preset and defaults to on. When enabled, chat characters, EnvAgent and PresetAgent can use the unified `Search` Skill to query real web pages. They share the same search and retrieval configuration and cache instead of delegating to a separate search agent. When disabled, the `Search` Skill, `search` and `openUrl` are unavailable; existing search caches remain readable for the Room or preset and can be used again after re-enabling.

Search queries only the configured search API (DeepSeek, Tavily, Exa or Brave Search), then tries Mwmbl's keyless search API when the provider is unconfigured or fails. The host does not rewrite the query and never drives search engines through the local browser. `search({query, limit?})` returns complete result records; `limit` is the maximum number of hits (1–50, default 8), and fewer may be returned—Tavily and Brave Search return at most 20 results per request. Results and page bodies are written into the read-only `searchCache` Library and managed Assets; Agents and plugins cannot write the cache directly.

`openUrl({url, backend?})` reads page Markdown. The default `auto` first reuses the cache, then follows the host retrieval policy and calls the configured fetch API (DeepSeek, Tavily or Exa); only when the API fails, returns empty text or explicitly reports truncation does it fall back to the model-free local browser. `backend` explicitly selects `api`, `local` or `api_then_local`. The local browser executes page JavaScript and captures complete content; no model clicks, scrolls, drives a search engine or fabricates page text. Local capture waits a bounded time for the body DOM and same-origin embedded frames to stabilize; unreadable embedded frames are marked `partial` and wait timeouts are marked `unknown`, never `complete`. The desktop app uses isolated browser profiles for local page fetching; Android currently provides no isolated browser profile, so automatic fetching uses the API only and rejects explicit `local`. Desktop local capture uses Defuddle 0.19.13 to remove template noise while preserving GFM tables, absolute links and full long articles; same-origin embedded frame bodies are appended to the result.

When creating a preset, PresetAgent asks whether web search is allowed and saves the choice in the boolean `search_enabled` field of `preset.library`. Existing explicit choices or authorization are used directly; otherwise it asks. Legacy `agentic_search` presets allowed search for either legacy value, so reading them migrates to `search_enabled = true` while keeping a backup of the original file.

<a id="topic-3"></a>

### Scope and configuration

- `templates/chat.library → template → root → instructions` defines character or game master behavior, voice, decisions and boundaries with the player.
- Search results and pages are external evidence. Record the world setting in `world.summary`, `world.rules`, `canon` and stage policies. Write chat instructions from the character's perspective and keep behind-the-scenes material in the world and preset configuration.
- `search_enabled` is the only web search switch and applies to the entire preset, not to individual roles or play modes. Turning it off keeps existing caches readable; turning it on enables search again.
