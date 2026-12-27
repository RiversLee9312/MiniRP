import { test } from "node:test";
import assert from "node:assert/strict";
import { perceptualLuminance, textContrastOn } from "./perceptual-contrast.js";

test("purple favors light text instead of the darker WCAG 2 ratio choice", () => {
  const contrast = textContrastOn(perceptualLuminance(167, 89, 251));
  assert.equal(contrast.black.toFixed(2), "38.80");
  assert.equal(contrast.white.toFixed(2), "70.78");
});

test("black and white reference contrasts retain their polarity", () => {
  assert.equal(textContrastOn(0).black, 0);
  assert.equal(textContrastOn(1).white, 0);
  assert.equal(textContrastOn(1).black.toFixed(2), "106.04");
  assert.equal(textContrastOn(0).white.toFixed(2), "107.88");
});
