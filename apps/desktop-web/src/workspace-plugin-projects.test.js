import assert from "node:assert/strict";
import test from "node:test";
import { applyEvents, initial } from "./workspace.js";

const projectEvent = (preset, selected, name) => ({
  kind: "plugin_projects", preset, selected,
  items: [{ id: selected, name, legacy: false, packageName: "local.minichat." + selected, selected: true }],
});

test("plugin projects update only the active preset and survive same-preset room changes", () => {
  let state = { ...initial, preset: "preset-a" };
  state = applyEvents(state, [projectEvent("preset-b", "other", "Other")]);
  assert.deepEqual(state.pluginProjects, initial.pluginProjects);
  state = applyEvents(state, [projectEvent("preset-a", "first", "First project")]);
  assert.equal(state.pluginProjects.preset, "preset-a");
  assert.equal(state.pluginProjects.selected, "first");
  assert.equal(state.pluginProjects.items[0].name, "First project");
  assert.equal(state.pluginProjects.loaded, true);
  state = applyEvents(state, [{ kind: "home", preset: "preset-a", config: {} }]);
  assert.equal(state.pluginProjects.selected, "first");
  state = applyEvents(state, [projectEvent("preset-a", "second", "Second project")]);
  assert.equal(state.pluginProjects.selected, "second");
  assert.equal(state.pluginProjects.items[0].name, "Second project");
});

test("switching presets clears the previous project list until the new preset replies", () => {
  let state = applyEvents({ ...initial, preset: "preset-a" }, [projectEvent("preset-a", "first", "First")]);
  state = applyEvents(state, [{ kind: "loaded", preset: "preset-b", config: {}, chat: { id: "chat", blocks: [] } }]);
  assert.equal(state.preset, "preset-b");
  assert.deepEqual(state.pluginProjects, { preset: "preset-b", selected: "", items: [], loaded: false });
  state = applyEvents(state, [projectEvent("preset-b", "second", "Second")]);
  assert.equal(state.pluginProjects.selected, "second");
  state = applyEvents(state, [{
    kind: "preset_opened", preset: "preset-a", selected: true, config: {}, blocks: [],
  }]);
  assert.equal(state.preset, "preset-a");
  assert.deepEqual(state.pluginProjects, { preset: "preset-a", selected: "", items: [], loaded: false });
});
