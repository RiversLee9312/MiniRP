import type { MiniRPApi, CodeModeApi, PathURL } from './index.js';
declare const api: MiniRPApi;
const result = api.Ripgrep.search({string:'abc', pattern:'b', limit:1});
const edited = api.Ripgrep.replace({blob:new Uint8Array([1]), edits:[{start:0,end:1,expect:new Uint8Array([1])}]});
// @ts-expect-error A request must not combine sources.
api.Ripgrep.search({string:'x',path:'minirp://files/x',pattern:'x'});
async function editMatch(api: MiniRPApi | CodeModeApi, root: PathURL) {
  const [hit] = (await api.Ripgrep.search({path:root, pattern:'abc'})).matches;
  if (!hit?.path) return;
  const {path, store, key, pointer, version, start, end} = hit;
  await api.Ripgrep.replace({path:root, edits:[{path, store, key, pointer, version, start, end, replace:'xyz'}]});
  // @ts-expect-error file paths come from ContainerFS, not raw filesystem names.
  await api.Ripgrep.replace({path:root, edits:[{path:'foo.txt', start, end}]});
}
void result; void edited;
