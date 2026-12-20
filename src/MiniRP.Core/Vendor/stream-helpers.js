var __stdStreams = (() => {
  var __defProp = Object.defineProperty;
  var __getOwnPropDesc = Object.getOwnPropertyDescriptor;
  var __getOwnPropNames = Object.getOwnPropertyNames;
  var __hasOwnProp = Object.prototype.hasOwnProperty;
  var __typeError = (msg) => {
    throw TypeError(msg);
  };
  var __export = (target, all) => {
    for (var name in all)
      __defProp(target, name, { get: all[name], enumerable: true });
  };
  var __copyProps = (to, from, except, desc) => {
    if (from && typeof from === "object" || typeof from === "function") {
      for (let key of __getOwnPropNames(from))
        if (!__hasOwnProp.call(to, key) && key !== except)
          __defProp(to, key, { get: () => from[key], enumerable: !(desc = __getOwnPropDesc(from, key)) || desc.enumerable });
    }
    return to;
  };
  var __toCommonJS = (mod) => __copyProps(__defProp({}, "__esModule", { value: true }), mod);
  var __accessCheck = (obj, member, msg) => member.has(obj) || __typeError("Cannot " + msg);
  var __privateGet = (obj, member, getter) => (__accessCheck(obj, member, "read from private field"), getter ? getter.call(obj) : member.get(obj));
  var __privateAdd = (obj, member, value) => member.has(obj) ? __typeError("Cannot add the same private member more than once") : member instanceof WeakSet ? member.add(obj) : member.set(obj, value);
  var __privateSet = (obj, member, value, setter) => (__accessCheck(obj, member, "write to private field"), setter ? setter.call(obj, value) : member.set(obj, value), value);

  // streams.mjs
  var streams_exports = {};
  __export(streams_exports, {
    TextLineStream: () => TextLineStream,
    toArrayBuffer: () => toArrayBuffer,
    toJson: () => toJson,
    toText: () => toText
  });

  // node_modules/@jsr/std__streams/to_text.js
  async function toText(stream) {
    const textDecoder = new TextDecoder();
    const reader = stream.getReader();
    let result = "";
    while (true) {
      const { done, value } = await reader.read();
      if (done) {
        break;
      }
      result += typeof value === "string" ? value : textDecoder.decode(value, {
        stream: true
      });
    }
    result += textDecoder.decode();
    return result;
  }

  // node_modules/@jsr/std__streams/to_json.js
  function toJson(stream) {
    return toText(stream).then(JSON.parse);
  }

  // node_modules/@jsr/std__bytes/concat.js
  function concat(buffers) {
    let length = 0;
    for (const buffer of buffers) {
      length += buffer.length;
    }
    const output = new Uint8Array(length);
    let index = 0;
    for (const buffer of buffers) {
      output.set(buffer, index);
      index += buffer.length;
    }
    return output;
  }

  // node_modules/@jsr/std__streams/to_array_buffer.js
  async function toArrayBuffer(readableStream) {
    const reader = readableStream.getReader();
    const chunks = [];
    while (true) {
      const { done, value } = await reader.read();
      if (done) {
        break;
      }
      chunks.push(value);
    }
    return concat(chunks).buffer;
  }

  // node_modules/@jsr/std__streams/text_line_stream.js
  var _pending, _pendingTrailsCR;
  var TextLineStream = class extends TransformStream {
    /**
     * Constructs a new instance.
     *
     * @param options Options for the stream.
     */
    constructor(options = {
      allowCR: false
    }) {
      const allowCR = options.allowCR ?? false;
      super({
        transform: (chars, controller) => {
          if (chars.length === 0) return;
          if (!chars.includes("\n") && (!allowCR || !__privateGet(this, _pendingTrailsCR) && !chars.includes("\r"))) {
            __privateGet(this, _pending).push(chars);
            return;
          }
          __privateGet(this, _pending).push(chars);
          const text = __privateGet(this, _pending).length === 1 ? __privateGet(this, _pending)[0] : __privateGet(this, _pending).join("");
          __privateGet(this, _pending).length = 0;
          let start = 0;
          let lfIndex = text.indexOf("\n");
          let crIndex = allowCR ? text.indexOf("\r") : -1;
          while (true) {
            if (crIndex !== -1 && crIndex !== text.length - 1 && (lfIndex === -1 || lfIndex - 1 > crIndex)) {
              controller.enqueue(text.slice(start, crIndex));
              start = crIndex + 1;
              crIndex = text.indexOf("\r", start);
              continue;
            }
            if (lfIndex === -1) break;
            const endIndex = text[lfIndex - 1] === "\r" ? lfIndex - 1 : lfIndex;
            controller.enqueue(text.slice(start, endIndex));
            start = lfIndex + 1;
            lfIndex = text.indexOf("\n", start);
            if (crIndex !== -1 && crIndex < start) {
              crIndex = text.indexOf("\r", start);
            }
          }
          if (start < text.length) {
            const leftover = start === 0 ? text : text.slice(start);
            __privateGet(this, _pending).push(leftover);
            __privateSet(this, _pendingTrailsCR, allowCR && leftover.endsWith("\r"));
          } else {
            __privateSet(this, _pendingTrailsCR, false);
          }
        },
        flush: (controller) => {
          if (__privateGet(this, _pending).length === 0) return;
          let currentLine = __privateGet(this, _pending).length === 1 ? __privateGet(this, _pending)[0] : __privateGet(this, _pending).join("");
          if (allowCR && currentLine.endsWith("\r")) {
            currentLine = currentLine.slice(0, -1);
          }
          controller.enqueue(currentLine);
        }
      });
      __privateAdd(this, _pending, []);
      __privateAdd(this, _pendingTrailsCR, false);
    }
  };
  _pending = new WeakMap();
  _pendingTrailsCR = new WeakMap();
  return __toCommonJS(streams_exports);
})();

const { toText, toJson, toArrayBuffer, TextLineStream } = __stdStreams;
