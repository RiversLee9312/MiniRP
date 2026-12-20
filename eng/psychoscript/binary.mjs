// V8 hosts may predate the typed-array Base64 methods used by the shared codec.
import "core-js/actual/typed-array/from-base64.js"
import "core-js/actual/typed-array/to-base64.js"
import "core-js/actual/url/index.js"
import { AbortController } from "abort-controller/dist/abort-controller.mjs"
import { parseURL } from "../../sdk/javascript/index.js"
import { TextEncoder, TextDecoder, TextEncoderStream, TextDecoderStream } from "@exodus/bytes/encoding-lite.js"

globalThis.AbortController ??= AbortController
globalThis.parseURL ??= parseURL
globalThis.TextEncoder ??= TextEncoder
globalThis.TextDecoder ??= TextDecoder
globalThis.TextEncoderStream ??= TextEncoderStream
globalThis.TextDecoderStream ??= TextDecoderStream
