// Only the trusted interpreter sees the host realm. No guest source is appended to this bundle.
import "core-js/actual/url/index.js"
import "core-js/actual/url-search-params/index.js"
import "core-js/actual/atob.js"
import "core-js/actual/btoa.js"
import "core-js/actual/promise/with-resolvers.js"
import "core-js/actual/regexp/escape.js"
import "core-js/actual/typed-array/from-base64.js"
import "core-js/actual/typed-array/to-base64.js"
import "core-js/actual/typed-array/set-from-base64.js"
import "core-js/actual/typed-array/from-hex.js"
import "core-js/actual/typed-array/to-hex.js"
import "core-js/actual/typed-array/set-from-hex.js"
import { Headers } from "headers-polyfill"
import { AbortController } from "abort-controller/dist/abort-controller.mjs"
import { TextEncoder, TextDecoder } from "@exodus/bytes/encoding-lite.js"

globalThis.Headers ??= Headers
globalThis.AbortController ??= AbortController
globalThis.TextEncoder ??= TextEncoder
globalThis.TextDecoder ??= TextDecoder
globalThis.performance ??= { now: () => Date.now() }
