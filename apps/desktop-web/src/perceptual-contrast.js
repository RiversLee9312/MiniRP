// APCA 0.0.98G reference equations for black or white title text on opaque sRGB.
const channels = Array.from({ length: 256 }, (_, channel) => (channel / 255) ** 2.4);
const blackThreshold = .022;
const softBlack = y => y < blackThreshold ? y + (blackThreshold - y) ** 1.414 : y;
const blackLightness = softBlack(0) ** .57;
const magnitude = value => value < .1 ? 0 : (value - .027) * 100;

export function perceptualLuminance(red, green, blue) {
  return .2126729 * channels[red] + .7151522 * channels[green] + .072175 * channels[blue];
}

export function textContrastOn(luminance) {
  const y = softBlack(luminance);
  return {
    black: magnitude((y ** .56 - blackLightness) * 1.14),
    white: magnitude((1 - y ** .65) * 1.14),
  };
}
