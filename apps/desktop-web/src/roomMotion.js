const trackingTime = 180;

export function retargetRoomProgress(previous, reported) {
  const confirmed = Math.min(1, Math.max(0, reported));
  return { value: previous?.value ?? confirmed, confirmed };
}

export function advanceRoomProgress(target, elapsed) {
  const step = -Math.expm1(-elapsed / trackingTime);
  return target.value + (target.confirmed - target.value) * step;
}
