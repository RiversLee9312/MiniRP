# Script bundles

Run `npm ci --ignore-scripts` and `npm run build` in this directory with Node.js and Python 3 on PATH. The build updates the two compressed resources in `src/MiniRP.Core/Vendor` and merges the license texts from the bundled dependencies into the About catalog. Check the filenames and hashes in the catalog when upgrading dependencies.

- `entry.mjs` installs PsychoScript and the Web APIs needed in a bare V8 isolate. The agent program enters as data through `CodeModeBootstrap.js`.
- `compiler.mjs` compiles TypeScript drafts with Sucrase and validates the emitted JavaScript with acorn. The command-line packer and in-app draft builder use the same bundle. Installed plugins load only compiled JavaScript.
- Run `npm run check --prefix sdk/javascript` from the repository root after installing the SDK dev dependencies to type-check the TypeScript example.

The host executes only the trusted interpreter or compiler in each temporary isolate. Keep plugin sources and agent input out of the bootstrap code.
