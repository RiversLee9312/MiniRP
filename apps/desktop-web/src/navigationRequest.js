// A command acknowledgement only queues navigation. Keep the request active
// until its snapshot has been displayed or it is explicitly cancelled.
export function createNavigationRequest(publish, onCancel = () => {}) {
  let active = null;

  function end(attempt, reason) {
    if (!active || active.attempt !== attempt) return false;
    const { controller } = active;
    active = null;
    if (reason !== "complete") {
      controller.abort();
      onCancel();
    }
    if (reason === "complete" || reason === "cancel") publish(null);
    return true;
  }

  return {
    get current() { return active?.attempt; },
    async start(attempt, command) {
      end(active?.attempt, "replaced");
      const controller = new AbortController();
      active = { attempt, controller };
      publish(attempt);
      try {
        return await command(controller.signal);
      } catch (error) {
        if (end(attempt, "cancel")) throw error;
      }
    },
    complete(attempt) { end(attempt, "complete"); },
    cancel(attempt = active?.attempt) { end(attempt, "cancel"); },
    dispose() { end(active?.attempt, "dispose"); },
  };
}
